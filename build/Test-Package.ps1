param([Parameter(Mandatory)][string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src/KeelMatrix.MailDelta/KeelMatrix.MailDelta.csproj'
$props = dotnet msbuild $project -nologo -getProperty:PackageId,Version,TargetFrameworks,RepositoryUrl,Description,PackageTags,PackageIcon,PackageReadmeFile
if ($LASTEXITCODE) { throw 'Project metadata evaluation failed.' }
$p = ($props | ConvertFrom-Json).Properties
$head = git -C $root rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot identify the source revision.' }
$manifest = Get-Content -Raw (Join-Path $root 'keelmatrix.website.json') | ConvertFrom-Json -AsHashtable
$id = $p.PackageId
$stem = "$id.$($p.Version)"
function Equal-Set($actual, $expected, $label) {
    if (Compare-Object @($actual | Sort-Object) @($expected | Sort-Object) -CaseSensitive) { throw "Unexpected $label. Actual: $actual" }
}
Equal-Set $manifest.packages.Keys @($id) 'website packages'
if ($manifest.schemaVersion -ne 1 -or $manifest.packages[$id].role -cne 'primary' -or
    $manifest.packages[$id].visibility -cne 'public-product') { throw 'Invalid package classification.' }
Equal-Set (Get-ChildItem -File -LiteralPath $PackageDirectory).Name @("$stem.nupkg", "$stem.snupkg") 'output files'

function Read-Entry($entry) {
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}
function Check-File($zip, $name, $source) {
    $entry = $zip.GetEntry($name)
    if (!$entry) { throw "Missing package file $name." }
    $stream = $entry.Open()
    try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
    if ($hash -cne (Get-FileHash -LiteralPath $source).Hash) { throw "Packaged $name differs from source." }
}
$targets = @($p.TargetFrameworks.Split(';'))
Equal-Set $targets @('net8.0','netstandard2.0') 'shipping target frameworks'
$common = @('_rels/.rels', '[Content_Types].xml', "$id.nuspec")
foreach ($extension in @('snupkg','nupkg')) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $PackageDirectory "$stem.$extension"))
    try {
        [xml]$spec = Read-Entry $archive.GetEntry("$id.nuspec")
        $meta = $spec.package.metadata
        if ($meta.id -cne $id -or $meta.version -cne $p.Version -or
            $meta.repository.commit -cne $head -or $meta.repository.type -cne 'git' -or
            $meta.repository.url -cne $p.RepositoryUrl -or $meta.projectUrl -cne $p.RepositoryUrl -or
            $meta.description -cne $p.Description) { throw "Incorrect $extension metadata or provenance." }
        if ($extension -eq 'nupkg' -and ($meta.authors -cne 'KeelMatrix' -or $meta.license.InnerText -cne 'MIT')) { throw 'Incorrect package author or license.' }
        $expected = @($common)
        $metadataFiles = @($archive.Entries.FullName | Where-Object { $_ -cmatch '^package/services/metadata/core-properties/[^/]+\.psmdcp$' })
        if ($metadataFiles.Count -ne 1) { throw 'Expected one core properties file.' }
        $expected += $metadataFiles
        foreach ($tfm in $targets) {
            if ($extension -eq 'snupkg') {
                $name = "lib/$tfm/$id.pdb"
                $expected += $name
                $stream = $archive.GetEntry($name).Open()
                $buffer = [IO.MemoryStream]::new()
                try {
                    $stream.CopyTo($buffer)
                    $buffer.Position = 0
                    $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($buffer)
                    try {
                        $reader = $provider.GetMetadataReader()
                        $links = @(foreach ($handle in $reader.CustomDebugInformation) {
                            $info = $reader.GetCustomDebugInformation($handle)
                            if ($reader.GetGuid($info.Kind) -eq [guid]'CC110556-A091-4D38-9FEC-25AB9A351A6A') {
                                [Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($info.Value)) | ConvertFrom-Json -AsHashtable
                            }
                        })
                        if ($links.Count -ne 1 -or !($links[0].documents.Values -contains "https://raw.githubusercontent.com/KeelMatrix/MailDelta/$head/*")) {
                            throw "Missing exact-revision SourceLink in $name."
                        }
                    } finally { $provider.Dispose() }
                } finally { $buffer.Dispose(); $stream.Dispose() }
            } else {
                $expected += "lib/$tfm/$id.dll", "lib/$tfm/$id.xml"
            }
        }
        if ($extension -eq 'nupkg') {
            Equal-Set ($meta.tags -split ' ') ($p.PackageTags -split ';') 'package tags'
            $groups = @($meta.dependencies.group)
            Equal-Set $groups.targetFramework @('net8.0','.NETStandard2.0') 'dependency groups'
            foreach ($group in $groups) {
                $deps = @('MailKit','System.Text.Json','System.Formats.Asn1')
                if ($group.targetFramework -eq '.NETStandard2.0') { $deps += 'System.Text.Encoding.CodePages' }
                Equal-Set $group.dependency.id $deps 'runtime dependencies'
            }
            foreach ($name in @('README.md','LICENSE','THIRD-PARTY-NOTICES.md')) {
                $source = if ($name -eq 'README.md') { Join-Path (Split-Path $project) $name } else { Join-Path $root $name }
                Check-File $archive $name $source
                $expected += $name
            }
            if ($meta.readme -cne $p.PackageReadmeFile) { throw 'Invalid package README declaration.' }
            # Check the actual pack input and the embedded image without extracting it.
            $icon = Join-Path $root $p.PackageIcon
            Check-File $archive 'icon.png' $icon
            $bytes = [IO.File]::ReadAllBytes($icon)
            if ($bytes.Length -gt 200000 -or $bytes.Length -lt 33 -or
                [Convert]::ToHexString($bytes[0..23]) -cne '89504E470D0A1A0A0000000D494844520000020000000200' -or
                $meta.icon -cne 'icon.png') { throw 'Expected a 512 by 512 PNG icon within 200 KB.' }
            $expected += 'icon.png'
        }
        Equal-Set $archive.Entries.FullName $expected "$extension archive entries"
    } finally { $archive.Dispose() }
}
Write-Output "Verified binary, symbols, source revision, metadata and package files for $stem."
