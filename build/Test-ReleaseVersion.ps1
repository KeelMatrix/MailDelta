[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$Tag,
    [Parameter(Mandatory, ParameterSetName = 'Test')][switch]$SelfTest,
    [Parameter(ParameterSetName = 'Test')][string]$ScratchDirectory = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'

function Assert-ReleaseVersion([string]$GitTag, [string]$Version, [string[]]$Lines) {
    if ($GitTag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or $GitTag -cne "v$Version") { throw 'Tag and package version must match.' }
    $heading = $Lines | Where-Object { $_ -match '^## ' -and $_ -cne '## [Unreleased]' } | Select-Object -First 1
    if (!$heading -or $heading -cnotmatch ('^## \[' + [regex]::Escape($Version) + '\] - (\d{4}-\d{2}-\d{2})$')) { throw 'Finalize the changelog version and date.' }
    $dateText = $Matches[1]
    $versionHeading = '^##\s+\[' + [regex]::Escape($Version) + '\]'
    if (@($Lines -match $versionHeading).Count -ne 1) { throw 'Expected exactly one entry for the release version.' }
    $date = [datetime]::ParseExact($dateText, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture)
    if ($date.Date -gt [datetime]::UtcNow.Date) { throw 'Changelog date is in the future.' }
    $body = [System.Collections.Generic.List[string]]::new()
    for ($i = [array]::IndexOf($Lines,$heading) + 1; $i -lt $Lines.Length -and $Lines[$i] -notmatch '^## '; $i++) { $body.Add($Lines[$i]) }
    if (!($body -match '^[-*] \S') -or ($body -match '(?i)\b(TBD|not yet published|unreleased|planned)\b')) { throw 'Finalize the release notes.' }
    if ($Version -ceq '0.1.0') {
        $content = @($body | Where-Object { $_.Trim() })
        if ($content[0] -cne '### Added' -or @($content | Where-Object { $_ -match '^\s*#' }).Count -ne 1 -or
            $content[1] -cnotmatch '^[-*] \S') { throw 'The first release needs one Added section with finalized bullets.' }
        $history = '\b(now|no longer|previously|formerly|used to|fixed|fixes|corrected|resolved|addressed|this removes|this fixes|changed from)\b'
        if (($content -join ' ' -replace '\s+', ' ') -match $history) { throw 'Describe first-release capabilities without development history.' }
    }
}

if ($SelfTest) {
    $good = @('## [Unreleased]','## [0.1.0] - 2026-01-01','### Added','- Read folder membership.')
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
    $first = $good[1]
    $bodies = @(
        @{ Lines = @($first,'- Outside a category.') }
        @{ Lines = @($first,'### Fixed','- Read folder membership.') }
        @{ Lines = $good + @('### Changed','- Read flags.') }
        @{ Lines = $good + @('## [0.1.0] - 2026-01-02','### Added','- Read flags.') }
    )
    foreach ($phrase in @('Planned','now','no longer','previously','formerly','used to','fixed','fixes','corrected','resolved','addressed','this removes','this fixes','changed from')) {
        $bodies += @{ Lines = @($first,'### Added',"- $phrase an incomplete inbox.") }
    }
    foreach ($case in $bodies) {
        try { Assert-ReleaseVersion 'v0.1.0' '0.1.0' $case.Lines } catch { continue }
        throw "Invalid first-release notes passed: $($case.Lines)"
    }
    Assert-ReleaseVersion 'v0.1.1' '0.1.1' @('## [0.1.1] - 2026-01-02','### Fixed','- Repaired an incorrect result.')
    & "$PSScriptRoot/Test-ReleaseReadmeFixtures.ps1" -ScratchDirectory $ScratchDirectory
    return
}

$root = Split-Path $PSScriptRoot
$version = dotnet msbuild (Join-Path $root 'src/KeelMatrix.MailDelta') -nologo -getProperty:Version
if ($LASTEXITCODE) { throw 'Could not evaluate the package version.' }
Assert-ReleaseVersion $Tag $version (Get-Content (Join-Path $root 'CHANGELOG.md'))
& "$PSScriptRoot/Test-ReleaseReadme.ps1" -RootReadme (Join-Path $root 'README.md')
