[CmdletBinding()]
param([string] $SimConnectDllPath)

$ErrorActionPreference = 'Stop'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$env:DOTNET_CLI_HOME = Join-Path $artifacts 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $artifacts 'nuget-packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$project = Join-Path $PSScriptRoot 'NeoHaptics.csproj'
$version = dotnet msbuild $project -nologo -getProperty:Version
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+$') { throw 'Could not read the package version.' }

$name = "HOTAS-NEO-Vibration-$version-win-x64"
$staging = Join-Path (Join-Path $artifacts ([Guid]::NewGuid().ToString('N'))) $name
$appDirectory = Join-Path $staging 'App'
$archiveName = if ($SimConnectDllPath) { "$name-portable-simconnect.zip" } else { "$name-portable.zip" }
$zip = Join-Path $artifacts $archiveName
$pendingZip = "$staging.zip"
New-Item -ItemType Directory -Path $appDirectory -Force | Out-Null
dotnet publish $project -c Release -r win-x64 --self-contained true --ignore-failed-sources -p:IncludeLocalSettings=false -p:DebugType=None -o $appDirectory
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows x64 package failed.' }
if (Test-Path -LiteralPath (Join-Path $appDirectory 'settings.json')) { throw 'A local configuration entered the package.' }
foreach ($file in @('LICENSE', 'Install-NEO.cmd', 'Uninstall-NEO.cmd', 'Start-NEO.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $staging
}
foreach ($file in @('settings.example.json', 'Setup-NEO.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $appDirectory
}
Copy-Item -LiteralPath (Join-Path $appDirectory 'settings.example.json') -Destination (Join-Path $staging 'settings.json')
if ($SimConnectDllPath) {
    $simConnectDirectory = Join-Path $appDirectory 'Third-Party\Microsoft-SimConnect'
    New-Item -ItemType Directory -Path $simConnectDirectory -Force | Out-Null
    $bundledDll = Join-Path $simConnectDirectory 'SimConnect.dll'
    Copy-Item -LiteralPath $SimConnectDllPath -Destination $bundledDll
    $arguments = '--verify-sdk-file simconnect "{0}"' -f $bundledDll
    $executable = Join-Path $appDirectory 'NeoHaptics.exe'
    $result = Start-Process -FilePath $executable -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($result.ExitCode -ne 0) { throw 'The supplied SimConnect.dll does not match a verified SDK build.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SimConnect-NOTICE.txt') -Destination (Join-Path $simConnectDirectory 'NOTICE.txt')
}
$runtime = Get-Content -LiteralPath (Join-Path $appDirectory 'NeoHaptics.runtimeconfig.json') -Raw | ConvertFrom-Json
foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
    $packName = "$($framework.name.ToLowerInvariant()).runtime.win-x64"
    $pack = Join-Path (Join-Path $env:NUGET_PACKAGES $packName) $framework.version
    $noticeDirectory = Join-Path (Join-Path $appDirectory 'Third-Party') $framework.name
    $notices = Get-ChildItem -LiteralPath $pack -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\..*)?$' }
    if (-not $notices) { throw "Runtime license files were not found in $packName." }
    New-Item -ItemType Directory -Path $noticeDirectory -Force | Out-Null
    $notices | Copy-Item -Destination $noticeDirectory
}
Compress-Archive -LiteralPath $staging -DestinationPath $pendingZip
if (Test-Path -LiteralPath $zip) {
    [IO.File]::Replace($pendingZip, $zip, [NullString]::Value)
} else {
    [IO.File]::Move($pendingZip, $zip)
}
Get-Item -LiteralPath $zip
