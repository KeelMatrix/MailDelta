param([Parameter(Mandatory)][string]$PackageDirectory, [Parameter(Mandatory)][string]$ScratchDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot
$scratch = [IO.Path]::TrimEndingDirectorySeparator((Get-Item -LiteralPath $ScratchDirectory).FullName)
$dir = (New-Item -ItemType Directory -Path (Join-Path $scratch ("consumer-" + [guid]::NewGuid().ToString('N')))).FullName
try {
    $cache = Join-Path $dir 'packages'
    $packages = @(Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg' -File)
    if ($packages.Count -ne 1 -or $packages[0].Name -notmatch '^KeelMatrix\.MailDelta\.(\d+\.\d+\.\d+)\.nupkg$') { throw 'Expected one MailDelta package.' }
    $version = $Matches[1]
    $feed = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath $PackageDirectory).Path)
    $sample = Join-Path $root 'samples/TransactionalInbox'
    @"
<configuration>
  <packageSources><clear/><add key="product" value="$feed"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping>
    <packageSource key="product"><package pattern="KeelMatrix.MailDelta"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath (Join-Path $dir 'NuGet.config')
    foreach ($name in @('global.json','Directory.Build.props','Directory.Packages.props','.editorconfig')) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $dir
    }
    $app = (New-Item -ItemType Directory -Path (Join-Path $dir 'samples/TransactionalInbox')).FullName
    Get-ChildItem -LiteralPath $sample -File -Include '*.cs','*.csproj' | Copy-Item -Destination $app
    $tests = (New-Item -ItemType Directory -Path (Join-Path $dir 'tests/InstalledConsumer')).FullName
    Get-ChildItem -LiteralPath (Join-Path $root 'tests/InstalledConsumer') -File -Include '*.cs','*.csproj' | Copy-Item -Destination $tests
    $shared = New-Item -ItemType Directory -Path (Join-Path $dir 'tests/KeelMatrix.MailDelta.Tests')
    Copy-Item -LiteralPath (Join-Path $root 'tests/KeelMatrix.MailDelta.Tests/SearchMembershipTests.cs') -Destination $shared.FullName
    Push-Location $dir
    try {
        foreach ($project in @($app,$tests)) {
            dotnet restore $project --configfile NuGet.config --packages $cache --no-http-cache
            if ($LASTEXITCODE) { throw "Consumer restore failed: $project" }
        }
        $installed = Join-Path $cache "keelmatrix.maildelta/$version"
        if ((Get-FileHash (Join-Path $installed "keelmatrix.maildelta.$version.nupkg")).Hash -ne (Get-FileHash $packages[0].FullName).Hash) { throw 'Consumer restored a different archive.' }
        foreach ($project in @($app,$tests)) {
            dotnet format $project --no-restore --verify-no-changes
            if ($LASTEXITCODE) { throw "Consumer formatting failed: $project" }
            dotnet build $project -c Release --no-restore
            if ($LASTEXITCODE) { throw "Consumer build failed: $project" }
        }
        # Compile a separate consumer against NuGet's complete .NET Standard graph.
        # MailKit itself has TFM-specific signatures, so exercising that asset requires its matching dependencies.
        $compat = (New-Item -ItemType Directory -Path 'standard').FullName
        @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally><CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies></PropertyGroup>
  <ItemGroup><PackageReference Include="KeelMatrix.MailDelta" Version="[$version]"/></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $compat 'Standard.csproj')
        'using KeelMatrix.MailDelta; public static class Reader { public static MailCheckpoint Read(byte[] bytes) => MailCheckpointCodec.Decode(bytes); public static MailKit.Net.Imap.ImapClient CreateClient() => MailDeltaSession.CreateImapClient(); }' |
            Set-Content (Join-Path $compat 'Reader.cs')
        dotnet restore standard/Standard.csproj --configfile NuGet.config --packages $cache
        if ($LASTEXITCODE) { throw 'Standard consumer restore failed.' }
        dotnet build standard/Standard.csproj -c Release --no-restore
        if ($LASTEXITCODE) { throw 'Standard consumer build failed.' }
        $standardBin = Join-Path $compat 'bin/Release/netstandard2.0'
        foreach ($hostTfm in @('net10.0', 'net11.0')) {
            $bin = Join-Path $app "bin/Release/$hostTfm"
            $testBin = Join-Path $tests "bin/Release/$hostTfm"
            foreach ($asset in @('net8.0','netstandard2.0')) {
                $expected = (Get-FileHash (Join-Path $installed "lib/$asset/KeelMatrix.MailDelta.dll")).Hash
                foreach ($output in @($bin,$testBin)) {
                    if ($asset -eq 'netstandard2.0') {
                        Get-ChildItem -LiteralPath $standardBin -Filter '*.dll' -File | Copy-Item -Destination $output -Force
                    }
                    if ((Get-FileHash (Join-Path $output 'KeelMatrix.MailDelta.dll')).Hash -ne $expected) { throw "Incorrect $asset asset in $output." }
                }
                if ($asset -eq 'netstandard2.0') {
                    dotnet exec --additional-deps (Join-Path $standardBin 'Standard.deps.json') --additionalprobingpath $cache (Join-Path $bin 'TransactionalInbox.dll')
                } else {
                    dotnet (Join-Path $bin 'TransactionalInbox.dll')
                }
                if ($LASTEXITCODE) { throw "Sample failed on $hostTfm with $asset." }
                dotnet test $tests -c Release -f $hostTfm --no-build --no-restore -- RunConfiguration.TreatNoTestsAsError=true
                if ($LASTEXITCODE) { throw "Installed tests failed on $hostTfm with $asset." }
                Write-Output "Verified package consumer on $hostTfm with $asset."
                if ($asset -eq 'net8.0') {
                    $db = Join-Path $dir "crash-$hostTfm.sqlite"
                    foreach ($case in @(@('--stop-before-commit',41), @('--check-rollback',0), @('--stop-after-commit',42), @('--check-commit',0))) {
                        dotnet (Join-Path $bin 'TransactionalInbox.dll') $case[0] $db
                        if ($LASTEXITCODE -ne $case[1]) { throw "SQLite recovery check failed: $($case[0]) on $hostTfm." }
                    }
                }
            }
        }
    } finally { Pop-Location }
} finally {
    if ((Split-Path -Parent $dir) -ne $scratch) { throw 'Unexpected consumer scratch path.' }
    Remove-Item -LiteralPath $dir -Recurse -Force
}
