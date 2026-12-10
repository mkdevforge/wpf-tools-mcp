<#
.SYNOPSIS
Installs the .NET 10 runtimes that the WPF Tools MCP server needs, if they are missing.

.DESCRIPTION
Setup-WpfQaMachine.ps1 runs this script over SSH, in Windows PowerShell 5.1.
It downloads the installers from Microsoft and checks their signatures.
Setup-WpfQaHyperVVm.ps1 downloads them on the host instead.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$tlsProtocol = [Net.SecurityProtocolType]::Tls12
if ([Enum]::IsDefined([Net.SecurityProtocolType], 'Tls13')) {
    $tlsProtocol = $tlsProtocol -bor [Net.SecurityProtocolType]::Tls13
}
[Net.ServicePointManager]::SecurityProtocol = $tlsProtocol

$runtimes = @(
    @{ Name = 'Microsoft.WindowsDesktop.App'; Url = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe' },
    @{ Name = 'Microsoft.AspNetCore.App'; Url = 'https://aka.ms/dotnet/10.0/aspnetcore-runtime-win-x64.exe' }
)
foreach ($runtime in $runtimes) {
    if (Test-Path -Path (Join-Path $env:ProgramFiles "dotnet\shared\$($runtime.Name)\10.*")) {
        "$($runtime.Name) 10: present"
        continue
    }

    # This script runs from a folder that only administrators can change, so no
    # other user can replace the installer.
    $installer = Join-Path $PSScriptRoot "$($runtime.Name).exe"
    # For a VM without internet, the host puts the installer here.
    if (-not (Test-Path -LiteralPath $installer)) { Invoke-WebRequest -Uri $runtime.Url -OutFile $installer -UseBasicParsing }
    $signature = Get-AuthenticodeSignature -FilePath $installer
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        throw "The installer from $($runtime.Url) has no valid Microsoft signature ($($signature.Status))."
    }

    $process = Start-Process -FilePath $installer -ArgumentList '/install /quiet /norestart' -Wait -PassThru
    if ($process.ExitCode -notin 0, 3010) { throw "The installer of $($runtime.Name) exited with code $($process.ExitCode)." }
    "$($runtime.Name) 10: installed"
}
