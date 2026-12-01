# Run from an administrator PowerShell window to apply or remove the rule.
[CmdletBinding(SupportsShouldProcess)]
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$program = Join-Path $PSScriptRoot 'publish-tray-v2\NeoHaptics.exe'
$name = 'HOTAS-NEO-Local-Only-Inbound'
$description = 'HOTAS NEO project: block this executable from accepting non-loopback TCP connections.'
$target = 'Windows Firewall rule for ' + $program

if ($Remove) {
    if ($PSCmdlet.ShouldProcess($target, 'Remove NEO inbound block')) {
        $rule = Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
        if ($null -ne $rule) {
            $application = $rule | Get-NetFirewallApplicationFilter
            if ($application.Program -ne $program -or $rule.Description -ne $description) {
                throw 'The rule name is already used by a different rule.'
            }
            $rule | Remove-NetFirewallRule
        }
    }
    return
}

if (-not (Test-Path -LiteralPath $program -PathType Leaf)) {
    throw 'Build the NEO program before applying its firewall rule.'
}
if ($PSCmdlet.ShouldProcess($target, 'Block non-loopback inbound TCP')) {
    $existing = Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
    if ($null -ne $existing) {
        $application = $existing | Get-NetFirewallApplicationFilter
        if ($application.Program -ne $program -or $existing.Description -ne $description) {
            throw 'The rule name is already used by a different rule.'
        }
        return
    }
    $nonLoopback = @('0.0.0.0-126.255.255.255', '128.0.0.0-255.255.255.255', '::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff')
    New-NetFirewallRule -Name $name -DisplayName 'HOTAS NEO: block remote TCP' -Description $description `
        -Direction Inbound -Action Block -Protocol TCP -Profile Any -Program $program -RemoteAddress $nonLoopback
}
