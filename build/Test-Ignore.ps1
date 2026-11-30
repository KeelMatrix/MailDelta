param([string]$Repository = (Split-Path $PSScriptRoot))
$ErrorActionPreference = 'Stop'
foreach ($path in @('.vs/test', '.idea/test', 'local.user', 'local.suo', 'local.userprefs', 'TestResults/run.txt',
    'src/Example/Properties/launchSettings.json', 'src/Example/obj/project.assets.json', 'src/Example/bin/example.dll', 'app.log', 'file.cache')) {
    git -C $Repository check-ignore -q --no-index -- $path
    if ($LASTEXITCODE) { throw "Generated path must be ignored: $path" }
}
