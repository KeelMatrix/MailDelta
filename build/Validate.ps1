param([string]$OutputDirectory, [string]$ScratchDirectory = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:KEELMATRIX_NO_TELEMETRY = '1'
$root = Split-Path $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root ('artifacts/' + [guid]::NewGuid().ToString('N')) }
if (Test-Path $OutputDirectory) { throw 'Use a fresh output directory to exclude stale artifacts.' }
$feed = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
Push-Location $root
try {
    & "$PSScriptRoot/Test-Ignore.ps1"
    & "$PSScriptRoot/Test-ReleaseVersion.ps1" -SelfTest
    dotnet restore KeelMatrix.MailDelta.slnx --locked-mode --configfile NuGet.config
    if ($LASTEXITCODE) { throw 'Locked restore or dependency audit failed.' }
    dotnet format KeelMatrix.MailDelta.slnx --verify-no-changes --no-restore
    if ($LASTEXITCODE) { throw 'Formatting or analyzer verification failed.' }
    dotnet build KeelMatrix.MailDelta.slnx -c Release --no-restore -p:ContinuousIntegrationBuild=true
    if ($LASTEXITCODE) { throw 'Release build failed.' }
    dotnet test tests/KeelMatrix.MailDelta.Tests -c Release --no-build --no-restore
    if ($LASTEXITCODE) { throw 'Tests failed.' }
    dotnet run --project samples/TransactionalInbox -c Release --no-build --no-restore
    if ($LASTEXITCODE) { throw 'SQLite transaction sample failed.' }
    dotnet pack src/KeelMatrix.MailDelta -c Release --no-build --no-restore -o $feed -p:ContinuousIntegrationBuild=true
    if ($LASTEXITCODE) { throw 'Package build failed.' }
    & "$PSScriptRoot/Test-Package.ps1" -PackageDirectory $feed
    & "$PSScriptRoot/Test-Consumer.ps1" -PackageDirectory $feed -ScratchDirectory $ScratchDirectory
} finally { Pop-Location }
