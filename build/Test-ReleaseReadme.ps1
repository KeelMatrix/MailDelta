[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName = 'Source')][string]$RootReadme,
    [Parameter(Mandatory, ParameterSetName = 'Archive')][string]$Package
)
$ErrorActionPreference = 'Stop'

function Read-Entry($archive, [string]$name) {
    $entry = $archive.GetEntry($name)
    if (!$entry) { throw "Missing '$name' in $Package." }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

if ($PSCmdlet.ParameterSetName -eq 'Archive') {
    $archive = [IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Package).FullName)
    try {
        [xml]$spec = Read-Entry $archive 'KeelMatrix.MailDelta.nuspec'
        $name = $spec.package.metadata.readme
        if ([string]::IsNullOrWhiteSpace($name)) { throw "Missing README declaration in $Package." }
        $text = Read-Entry $archive $name
        $source = "$Package ($name)"
    } finally { $archive.Dispose() }
} else {
    $text = Get-Content -LiteralPath $RootReadme -Raw
    $source = $RootReadme
}

# Markdown block quotes can wrap a single sentence across several lines.
if ([string]::IsNullOrWhiteSpace($text)) { throw "Empty README in $source." }
$prose = $text -replace '(?m)^[ \t]*>[ \t]?', '' -replace '\s+', ' '
$notice = @(
    'This project is currently under active development and has not yet been released.'
    'The NuGet package is not available at this time.'
    'Installation instructions are provided in anticipation of the first public release.'
)
if (($notice | Where-Object { $prose.Contains($_, [StringComparison]::OrdinalIgnoreCase) }) -or
    $text -match '!\[Status: Unreleased\]|img\.shields\.io/badge/Status-Unreleased-yellow' -or
    $text -match '(?m)^[ \t]*##[ \t]+Installation[ \t]+\(Coming Soon\)') {
    throw "First-release marker in $source."
}
if ($RootReadme -and $text -cnotmatch '(?m)^## Install[ \t]*\r?$') {
    throw "Restore the '## Install' heading in $source."
}
