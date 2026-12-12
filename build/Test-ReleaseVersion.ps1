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
    # Interpret wrapping only after selecting the version on the original lines.
    $text = $body -replace '^(?:[ \t]*>)+', ''
    # Strip simple emphasis while keeping standalone * bullets and underscores inside identifiers.
    $text = $text -replace '\*(?=\S)|(?<=\S)\*|(?<!\w)_+|_+(?!\w)', ''
    $prose = ($text -join ' ' -replace '\s+', ' ').ToLowerInvariant()
    # Require a phrase boundary for bare "release pending" to allow "release pending locks".
    $pending = 'release(?: status)?(?: *[:=–—-] *| is )pending|release status pending|release pending(?! \w)'
    $draft = "\b(tbd|not yet published|unreleased|planned|$pending)\b"
    if (!($body -match '^[-*] \S') -or $prose -cmatch $draft) { throw 'Finalize the release notes.' }
    if ($Version -ceq '0.1.0') {
        $content = @($body | Where-Object { $_.Trim() })
        if ($content[0] -cne '### Added' -or @($content | Where-Object { $_ -match '^\s*#' }).Count -ne 1 -or
            $content[1] -cnotmatch '^[-*] \S') { throw 'The first release needs one Added section with finalized bullets.' }
        $history = '\b(now|no longer|previously|formerly|used to|fixed|fixes|corrected|resolved|addressed|this removes|this fixes|changed from)\b'
        if ($prose -cmatch $history) { throw 'Describe first-release capabilities without development history.' }
    }
}

if ($SelfTest) {
    $good = @('## [Unreleased]','## [0.1.0] - 2026-01-01','### Added','- Read folder membership.')
    Assert-ReleaseVersion 'v0.1.0' '0.1.0' $good
    foreach ($case in @(
        @{ Tag='v0.2.0'; Lines=$good },
        @{ Tag='v0.1.0'; Lines=@('## [Unreleased]','- Read folder membership.') },
        @{ Tag='v0.1.0'; Lines=@('## [0.1.0] - 2026-02-30','### Added','- Read folder membership.') },
        @{ Tag='v0.1.0'; Lines=@('## [0.1.0] - 2026-01-01','### Added') }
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
        @{ Lines = $good + @('- No','  longer returns duplicate flags.') }
    )
    foreach ($phrase in @('now','no longer','previously','formerly','used to','fixed','fixes','corrected','resolved','addressed','this removes','this fixes','changed from')) {
        $bodies += @{ Lines = @($first,'### Added',"- $phrase an incomplete inbox.") }
    }
    foreach ($case in $bodies) {
        try { Assert-ReleaseVersion 'v0.1.0' '0.1.0' $case.Lines } catch { continue }
        throw "Invalid first-release notes passed: $($case.Lines)"
    }

    $later = @('## [0.1.1] - 2026-01-02','### Fixed','- Repaired an incorrect result.')
    $unreleased = @('## [Unreleased]','- Release status: pending.','> **Release status:**','> pending.')
    $older = @($first,'### Added','- Not yet','  published.','> Not yet','> __published__.')
    Assert-ReleaseVersion 'v0.1.1' '0.1.1' ($unreleased + $later + $older)

    foreach ($transition in @("> No`n> longer returns duplicate flags.", "> __Changed__`r`n> *from* a single flag.")) {
        $lines = $transition -split '\r?\n'
        Assert-ReleaseVersion 'v0.1.1' '0.1.1' ($later + $lines)
        try { Assert-ReleaseVersion 'v0.1.0' '0.1.0' ($good + $lines) } catch {
            if ($_.Exception.Message -eq 'Describe first-release capabilities without development history.') { continue }
            throw
        }
        throw "First-release history passed: $transition"
    }

    $notices = @(
        'TBD', 'Planned', 'Unreleased', 'Not yet published.'
        "Release status: not yet`n  published."
        "Release status: not`r`n  yet published."
        'Not  yet published.'
        "NOT`tYeT  PUBLISHED."
        'Release status: pending.'
        'Release status: **pending**.'
        '**Release status:** pending.'
        "*Not* **yet**`n  __published__."
        "RELEASE`n  status `t:`r`n  PeNdInG."
        'Release status pending.'
        'Release status is pending.'
        'Release status — pending.'
        'Release: pending.'
        'Release pending.'
        'Release is pending.'
        "> __Release__ *status*:`r`n  > _pending_."
    ) | ForEach-Object { "- $_" }
    $notices += @(
        "> Release status: not yet`n> published."
        "> Release status: not`r`n> yet published."
        "> Release status:`n> pending."
        "> **Release** is`n> __pending__."
        "> > _Release_ status –`r`n> > **pending**."
    )
    foreach ($release in @(@{ Version='0.1.0'; Lines=$good }, @{ Version='0.1.1'; Lines=$later })) {
        $version = $release.Version
        Assert-ReleaseVersion "v$version" $version ($release.Lines + @(
            '- Reports pending mailbox operations.'
            '> Mailbox status:', '> **pending**.'
            '- Can release pending locks.'
            '- Recognizes preplanned work, unknown flags and fixed_size records.'
            '- Release status: pending_count and pendingApproval.'
            '- Returns Yes or No', '* Longer reports include counts.'
            '- Release status: published.'
        ))
        foreach ($notice in $notices) {
            $lines = $release.Lines + '' + ($notice -split '\r?\n')
            try { Assert-ReleaseVersion "v$version" $version $lines } catch {
                if ($_.Exception.Message -eq 'Finalize the release notes.') { continue }
                throw
            }
            throw "Draft release notes passed for ${version}: $notice"
        }
    }
    & "$PSScriptRoot/Test-ReleaseReadmeFixtures.ps1" -ScratchDirectory $ScratchDirectory
    return
}

$root = Split-Path $PSScriptRoot
$version = dotnet msbuild (Join-Path $root 'src/KeelMatrix.MailDelta') -nologo -getProperty:Version
if ($LASTEXITCODE) { throw 'Could not evaluate the package version.' }
Assert-ReleaseVersion $Tag $version (Get-Content (Join-Path $root 'CHANGELOG.md'))
& "$PSScriptRoot/Test-ReleaseReadme.ps1" -RootReadme (Join-Path $root 'README.md')
