[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$Tag,
    [Parameter(Mandatory, ParameterSetName = 'Test')][switch]$SelfTest
)
$ErrorActionPreference = 'Stop'

function Assert-ReleaseVersion([string]$GitTag, [string]$Version, [string[]]$Lines) {
    if ($GitTag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or $GitTag -cne "v$Version") { throw 'Tag and package version must match.' }
    $heading = $Lines | Where-Object { $_ -match '^## ' -and $_ -cne '## [Unreleased]' } | Select-Object -First 1
    if (!$heading -or $heading -cnotmatch ('^## \[' + [regex]::Escape($Version) + '\] - (\d{4}-\d{2}-\d{2})$')) { throw 'Finalize the changelog version and date.' }
    $date = [datetime]::ParseExact($Matches[1], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture)
    if ($date.Date -gt [datetime]::UtcNow.Date) { throw 'Changelog date is in the future.' }
    $body = [System.Collections.Generic.List[string]]::new()
    for ($i = [array]::IndexOf($Lines,$heading) + 1; $i -lt $Lines.Length -and $Lines[$i] -notmatch '^## '; $i++) { $body.Add($Lines[$i]) }
    if (!($body -match '^[-*] \S') -or ($body -match '(?i)\b(TBD|not yet published|unreleased|planned release)\b')) { throw 'Finalize the release notes.' }
}

if ($SelfTest) {
    $good = @('## [Unreleased]','## [0.1.0] - 2026-01-01','- Read folder membership.')
    Assert-ReleaseVersion 'v0.1.0' '0.1.0' $good
    foreach ($case in @(
        @{ Tag='v0.2.0'; Lines=$good },
        @{ Tag='v0.1.0'; Lines=@('## [Unreleased]','- Read folder membership.') },
        @{ Tag='v0.1.0'; Lines=@('## [0.1.0] - 2026-02-30','- Read folder membership.') },
        @{ Tag='v0.1.0'; Lines=@('## [0.1.0] - 2026-01-01','- TBD') }
    )) {
        try { Assert-ReleaseVersion $case.Tag '0.1.0' $case.Lines } catch { continue }
        throw 'Invalid release control was accepted.'
    }
    return
}

$root = Split-Path $PSScriptRoot
$version = dotnet msbuild (Join-Path $root 'src/KeelMatrix.MailDelta') -nologo -getProperty:Version
if ($LASTEXITCODE) { throw 'Could not evaluate the package version.' }
Assert-ReleaseVersion $Tag $version (Get-Content (Join-Path $root 'CHANGELOG.md'))
