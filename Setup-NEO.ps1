[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Uninstall', 'Prepare')][string] $Mode,
    [string] $ConfigDirectory
)

$ErrorActionPreference = 'Stop'
$chinese = (Get-UICulture).TwoLetterISOLanguageName -eq 'zh'
$entryName = 'HOTAS-NEO-Vibration'
$packageDirectory = Split-Path -Parent $PSScriptRoot
$settingsPath = Join-Path $packageDirectory 'settings.json'

function Text([string] $ChineseText, [string] $EnglishText) {
    if ($chinese) { return $ChineseText }
    return $EnglishText
}

function Get-SetupFileHash([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        [Convert]::ToBase64String($sha256.ComputeHash($stream))
    } finally {
        $sha256.Dispose()
        $stream.Dispose()
    }
}

function Save-SetupFile([string] $Staged, [string] $Target, [string] $OriginalHash, [switch] $SkipBackup) {
    if ($OriginalHash) {
        if ((Get-SetupFileHash $Target) -cne $OriginalHash) {
            throw (Text '文件在安装期间被修改。请关闭 MSFS 或设置窗口后重试。' 'The file changed during setup. Close MSFS or the settings window and retry.')
        }
        if ($SkipBackup) {
            [IO.File]::Replace($Staged, $Target, [NullString]::Value)
        } else {
            $backup = "$Target.HOTAS-NEO.$([DateTime]::UtcNow.ToString('yyyyMMddHHmmssfffffff')).bak"
            [IO.File]::Replace($Staged, $Target, $backup)
        }
    } else {
        [IO.File]::Move($Staged, $Target)
    }
}

function Test-SdkFile([string] $Kind, [string] $Path) {
    $executable = Join-Path $PSScriptRoot 'NeoHaptics.exe'
    $arguments = '--verify-sdk-file {0} "{1}"' -f $Kind, $Path
    $result = Start-Process -FilePath $executable -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    return $result.ExitCode -eq 0
}

function Find-Library([string] $Kind, [string] $Name, [string[]] $Candidates, [string] $Instructions) {
    $unsupportedVersion = $false
    foreach ($path in ($Candidates | Select-Object -Unique)) {
        if ($path -notmatch '^[A-Za-z]:[\\/]' -or [IO.Path]::GetFileName($path) -ine $Name -or
            -not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $file = (Get-Item -LiteralPath $path).FullName
        if (Test-SdkFile $Kind $file) {
            Write-Host ((Text '已找到' 'Found') + " $Name")
            return $file
        }
        $unsupportedVersion = $true
    }

    if ($unsupportedVersion) {
        Write-Warning ((Text '找到同名文件，但当前版本不受支持' 'Found an unsupported version') + " ($Name)")
    }
    Write-Host $Instructions
    Add-Type -AssemblyName System.Windows.Forms
    $picker = New-Object System.Windows.Forms.OpenFileDialog
    try {
        $picker.Title = (Text '请选择' 'Select') + " $Name"
        $picker.Filter = "$Name|$Name"
        $picker.CheckFileExists = $true
        $picker.RestoreDirectory = $true
        while ($picker.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            if ($picker.FileName -match '^[A-Za-z]:[\\/]' -and [IO.Path]::GetFileName($picker.FileName) -ieq $Name -and
                (Test-SdkFile $Kind $picker.FileName)) { return $picker.FileName }
            $message = (Text '这个文件无法使用，请选择已支持的版本。' 'This file cannot be used. Select a supported version.') + "`n`n" + $Instructions
            [void] [System.Windows.Forms.MessageBox]::Show($message, $picker.Title)
        }
    } finally {
        $picker.Dispose()
    }
    throw (Text '已取消。' 'Cancelled.')
}

function Find-SimConnect([string] $ConfiguredPath, [string] $ProgramFilesX86) {
    $bundled = Join-Path $PSScriptRoot 'Third-Party\Microsoft-SimConnect\SimConnect.dll'
    if ((Test-Path -LiteralPath $bundled -PathType Leaf) -and (Test-SdkFile 'simconnect' $bundled)) {
        Write-Host (Text '已找到便携包内置的 SimConnect.dll' 'Found the bundled SimConnect.dll')
        return $bundled
    }

    $uninstallKeys = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )
    $installedApps = foreach ($key in $uninstallKeys) {
        try { Get-ItemProperty -Path $key -ErrorAction SilentlyContinue } catch [System.Security.SecurityException], [System.UnauthorizedAccessException] { }
    }
    $sdkRoots = @(
        $env:MSFS2024_SDK
        (Join-Path $env:SystemDrive 'MSFS 2024 SDK')
        $env:MSFS_SDK
        (Join-Path $env:SystemDrive 'MSFS SDK')
        (Join-Path $env:ProgramFiles 'MSFS 2024 SDK')
        (Join-Path $ProgramFilesX86 'MSFS 2024 SDK')
        ($installedApps | Where-Object DisplayName -Match 'Flight Simulator.*SDK|MSFS.*SDK' | ForEach-Object { $_.InstallLocation })
    ) | Where-Object { $_ -match '^[A-Za-z]:[\\/]' }
    $candidates = @($ConfiguredPath, $bundled) + @($sdkRoots | ForEach-Object {
        [IO.Path]::Combine($_, 'SimConnect SDK\lib\SimConnect.dll')
    })
    $hint = Text '未找到可用的 SimConnect.dll。请在 MSFS 2024 SDK 的 SimConnect SDK\lib 文件夹中选择它。' 'A supported SimConnect.dll was not found. Select it from the MSFS 2024 SDK, under SimConnect SDK\lib.'
    Find-Library 'simconnect' 'SimConnect.dll' $candidates $hint
}

function Initialize-Settings {
    $exists = Test-Path -LiteralPath $settingsPath -PathType Leaf
    $hash = ''
    if ($exists) { $hash = Get-SetupFileHash $settingsPath }
    $template = Join-Path $PSScriptRoot 'settings.example.json'
    $source = if ($exists) { $settingsPath } else { $template }
    $json = [IO.File]::ReadAllText($source)
    try {
        $settings = ConvertFrom-Json -InputObject $json
    } catch {
        if ($Mode -eq 'Prepare' -and $exists) {
            # The application's parser also accepts commented and trailing-comma profiles.
            return
        }
        throw
    }
    $programFilesX86 = [Environment]::GetFolderPath('ProgramFilesX86')
    $sdk = Join-Path $programFilesX86 'Thrustmaster\TMSDK\tm_api_lib_x64.dll'
    if (-not (Test-Path -LiteralPath $sdk -PathType Leaf) -or -not (Test-SdkFile 'thrustmaster' $sdk)) {
        $message = Text '未找到受支持的图马思特 SDK（tm_api_lib_x64.dll）。请安装图马思特官网的 NEO PC 驱动后重试。' 'A supported Thrustmaster SDK (tm_api_lib_x64.dll) was not found. Install the official NEO PC driver and retry.'
        $driverUrl = 'https://ts.thrustmaster.com/download/pub/webupdate/TFlightHotas/2026_TFHT_3.exe'
        throw ($message + [Environment]::NewLine + $driverUrl)
    }
    $simConnect = Find-SimConnect $settings.simConnectDllPath $programFilesX86

    if ($exists -and $settings.simConnectDllPath -ceq $simConnect) { return }
    $settings.simConnectDllPath = $simConnect

    $temp = "$settingsPath.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $settings -Depth 20) + [Environment]::NewLine)
        $stockSettings = $json -ceq [IO.File]::ReadAllText($template)
        Save-SetupFile $temp $settingsPath $hash -SkipBackup:$stockSettings
    } finally {
        [IO.File]::Delete($temp)
    }
}

function Update-SimulatorStartup([string] $Path, [string] $Executable, [string] $Arguments) {
    $exists = Test-Path -LiteralPath $Path -PathType Leaf
    if (-not $exists -and $Mode -eq 'Uninstall') { return $false }
    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $hash = ''
    if ($exists) {
        $hash = Get-SetupFileHash $Path
        $readerSettings = New-Object System.Xml.XmlReaderSettings
        $readerSettings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
        $readerSettings.XmlResolver = $null
        $reader = [Xml.XmlReader]::Create($Path, $readerSettings)
        try { $xml.Load($reader) } finally { $reader.Dispose() }
        if ($xml.DocumentElement.Name -cne 'SimBase.Document' -or $xml.DocumentElement.GetAttribute('Type') -ine 'Launch') {
            throw (Text '现有 exe.xml 的格式无法识别。' 'The existing exe.xml format was not recognized.')
        }
    } else {
        $xml.LoadXml('<?xml version="1.0" encoding="UTF-8"?><SimBase.Document Type="Launch" version="1,0"><Descr>Launch</Descr><Filename>exe.xml</Filename><Disabled>False</Disabled><Launch.ManualLoad>False</Launch.ManualLoad></SimBase.Document>')
    }

    $root = $xml.DocumentElement
    if ($Mode -eq 'Install' -and $root.SelectSingleNode('Disabled').InnerText -ieq 'True') {
        Write-Warning (Text 'MSFS 的 exe.xml 禁用了所有启动项。请启用后再测试。' 'All exe.xml startup entries are disabled. Enable them before testing.')
    }
    $entries = @($root.SelectNodes("Launch.Addon[Name='$entryName']"))
    if ($Mode -eq 'Uninstall' -and $entries.Count -eq 0) { return $false }
    if ($Mode -eq 'Install' -and $entries.Count -eq 1 -and
        $entries[0].SelectSingleNode('Path').InnerText -ceq $Executable -and
        $entries[0].SelectSingleNode('CommandLine').InnerText -ceq $Arguments -and
        $entries[0].SelectSingleNode('Disabled').InnerText -ieq 'False') { return $false }

    foreach ($entry in $entries) { [void] $root.RemoveChild($entry) }
    if ($Mode -eq 'Install') {
        $entry = $xml.CreateElement('Launch.Addon')
        $fields = [ordered]@{ Name = $entryName; Disabled = 'False'; Path = $Executable; CommandLine = $Arguments }
        foreach ($field in $fields.GetEnumerator()) {
            $node = $xml.CreateElement($field.Key)
            $node.InnerText = $field.Value
            [void] $entry.AppendChild($node)
        }
        [void] $root.AppendChild($entry)
    }

    $temp = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $xml.Save($temp)
        Save-SetupFile $temp $Path $hash
    } finally {
        [IO.File]::Delete($temp)
    }
    return $true
}

try {
    if ($packageDirectory -match '[^\x20-\x7E]') {
        Write-Warning (Text '当前路径含中文或其他非 ASCII 字符。建议移动到英文路径（例如 D:\Games\HOTAS-NEO），再运行安装。' 'The folder path contains non-ASCII characters. An ASCII path such as D:\Games\HOTAS-NEO is recommended.')
    }
    if ($Mode -eq 'Prepare') {
        Initialize-Settings
        return
    }
    $directories = if ($ConfigDirectory) {
        @( (Get-Item -LiteralPath $ConfigDirectory).FullName )
    } else {
        @(
            (Join-Path $env:APPDATA 'Microsoft Flight Simulator 2024'),
            (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalCache')
        ) | Where-Object {
            (Test-Path -LiteralPath (Join-Path $_ 'UserCfg.opt') -PathType Leaf) -or
            (Test-Path -LiteralPath (Join-Path $_ 'exe.xml') -PathType Leaf)
        }
    }
    $directories = @($directories | Where-Object { $_ })
    if ($directories.Count -eq 0) {
        throw (Text '找不到 MSFS 2024 的用户配置。请至少打开并退出模拟器一次后再试。' 'No MSFS 2024 profile was found. Start and exit the simulator once, then try again.')
    }
    if (Get-Process -Name FlightSimulator2024 -ErrorAction SilentlyContinue) {
        Write-Warning (Text 'MSFS 2024 正在运行。自动启动设置在模拟器下次启动时生效。' 'MSFS 2024 is running. The change applies next time it starts.')
    }
    $executable = Join-Path $PSScriptRoot 'NeoHaptics.exe'
    $arguments = '--tray --config "{0}"' -f $settingsPath
    if ($Mode -eq 'Install') {
        if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
            throw (Text '找不到 NeoHaptics.exe。请从完整解压的安装包运行。' 'NeoHaptics.exe was not found. Run setup from the fully extracted package.')
        }
        if ($directories.Count -gt 1) {
            for ($i = 0; $i -lt $directories.Count; $i++) { Write-Host "[$($i + 1)] $($directories[$i])" }
            $choice = 0
            if (-not [int]::TryParse((Read-Host (Text '请选择要注册的 MSFS 2024 配置编号' 'Choose the MSFS 2024 profile number')), [ref] $choice) -or
                $choice -lt 1 -or $choice -gt $directories.Count) { throw (Text '选择无效。' 'Invalid selection.') }
            $directories = @($directories[$choice - 1])
        }
        Initialize-Settings
    }
    foreach ($directory in $directories) {
        $path = Join-Path $directory 'exe.xml'
        $changed = Update-SimulatorStartup $path $executable $arguments
        if ($Mode -eq 'Install') {
            Write-Host (Text '已注册。HOTAS NEO 将随 MSFS 2024 启动。' 'Registered. HOTAS NEO will start with MSFS 2024.')
        } elseif ($changed) {
            Write-Host (Text '已解除 HOTAS NEO 自动启动注册。' 'HOTAS NEO startup registration removed.')
        } else {
            Write-Host (Text '未找到 HOTAS NEO 自动启动项。' 'No HOTAS NEO startup registration was found.')
        }
        Write-Host $path
    }
    Write-Host (Text '按任意键关闭。' 'Press any key to close.')
} catch {
    Write-Host $_.Exception.Message
    Write-Host (Text '按任意键关闭。' 'Press any key to close.')
    exit 1
}
