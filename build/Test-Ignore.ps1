param([string]$Repository = (Split-Path $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$generated = @('.vs/test', '.idea/test', 'local.user', 'local.suo', 'local.userprefs', 'TestResults/run.txt',
    'src/Example/Properties/launchSettings.json', 'src/Example/obj/project.assets.json', 'src/Example/bin/example.dll',
    'app.log', 'file.cache', 'out/example.nupkg', 'out/example.snupkg', 'artifacts/run/file.txt',
    'local-packages/feed.txt', '.env.local')
$sources = @('README.md','src/KeelMatrix.MailDelta/MailDeltaSession.cs')
$tracked = @(git -C $Repository ls-files --cached -- '.gitignore' ':(glob)**/.gitignore')
if ($LASTEXITCODE) { throw 'Could not list tracked ignore files.' }
$matchesByPath = @{}
$rules = git -C $Repository check-ignore --no-index -v -- @generated @sources
if ($LASTEXITCODE -gt 1) { throw 'Could not evaluate repository ignore rules.' }
foreach ($rule in $rules) {
    if ($rule -cmatch '^(?<source>.+?):\d+:(?<pattern>[^\t]+)\t(?<path>.+)$' -and
        $Matches.source -cin $tracked -and !$Matches.pattern.StartsWith('!')) {
        $matchesByPath[$Matches.path] = $true
    }
}
foreach ($path in $generated) {
    if (!$matchesByPath[$path]) { throw "A repository ignore rule must protect $path." }
}
foreach ($path in $sources) {
    if ($matchesByPath[$path]) { throw "Source must remain visible: $path" }
}
