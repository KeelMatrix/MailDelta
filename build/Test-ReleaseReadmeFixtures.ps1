param([Parameter(Mandatory)][string]$ScratchDirectory)
$ErrorActionPreference = 'Stop'
$scratch = (Get-Item -LiteralPath $ScratchDirectory).FullName
$fixture = (New-Item -ItemType Directory -Path (Join-Path $scratch ([guid]::NewGuid().ToString('N')))).FullName
try {
    $inputDir = (New-Item -ItemType Directory -Path (Join-Path $fixture 'contents')).FullName
    $rootReadme = Join-Path $fixture 'README.md'
    $package = Join-Path $fixture 'KeelMatrix.MailDelta.0.1.0.nupkg'
    '<package><metadata><readme>package.md</readme></metadata></package>' |
        Set-Content -LiteralPath (Join-Path $inputDir 'KeelMatrix.MailDelta.nuspec')
    'An unrelated archive entry.' | Set-Content -LiteralPath (Join-Path $inputDir 'README.md')
    $install = "## Install`n`ndotnet add package KeelMatrix.MailDelta --version 0.1.0"
    $notice = @'
> [!IMPORTANT]
> This project is currently under active development and has not yet
> been released. The NuGet package is not available at this time.
> Installation instructions are provided in anticipation of the first
> public release.
'@
    foreach ($marker in @('', $notice, '![Status: Unreleased](https://img.shields.io/badge/Status-Unreleased-yellow)', '## Installation (Coming Soon)')) {
        $body = "> [!IMPORTANT]`n> Keep checkpoints private.`n`n$marker`n`n$install"
        $body | Set-Content -LiteralPath $rootReadme
        $body | Set-Content -LiteralPath (Join-Path $inputDir 'package.md')
        [IO.Compression.ZipFile]::CreateFromDirectory($inputDir, $package)
        foreach ($parameters in @(@{ RootReadme = $rootReadme }, @{ Package = $package })) {
            try {
                & "$PSScriptRoot/Test-ReleaseReadme.ps1" @parameters
            } catch {
                if ($marker -and $_.Exception.Message -like 'First-release marker in *') { continue }
                throw
            }
            if ($marker) { throw "Accepted first-release marker: $marker" }
        }
        Remove-Item -LiteralPath $package
    }
    'Install the package.' | Set-Content -LiteralPath $rootReadme
    try { & "$PSScriptRoot/Test-ReleaseReadme.ps1" -RootReadme $rootReadme } catch {
        if ($_.Exception.Message -like "Restore the '## Install' heading*") { return }
        throw
    }
    throw 'Accepted a root README without the Install heading.'
} finally {
    if ((Split-Path -Parent $fixture) -ne [IO.Path]::TrimEndingDirectorySeparator($scratch)) { throw 'Unexpected README fixture path.' }
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
