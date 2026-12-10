# "wpf-tools-mcp vm" runs a script of this folder through this file, so that an
# error is one plain message, without the position in the script.
$script, $rest = $args
$allowedScripts = @(
    'Setup-WpfQaHyperVVm.ps1',
    'Setup-WpfQaMachine.ps1',
    'Test-WpfQaMachine.ps1',
    'Reset-WpfQaVm.ps1',
    'Invoke-WpfQaTool.ps1',
    'Remove-WpfQaMachine.ps1'
)
try {
    if ($script -notin $allowedScripts) {
        throw "Unknown VM command script '$script'."
    }

    & (Join-Path $PSScriptRoot $script) @rest
    exit 0
}
catch {
    [Console]::Error.WriteLine("Error: $($_.Exception.Message)")
    exit 1
}
