param([Parameter(Mandatory)][string]$PackageDirectory, [Parameter(Mandatory)][string]$Stem)
$ErrorActionPreference = 'Stop'
$names = @("$Stem.nupkg", "$Stem.snupkg")
$items = @(Get-ChildItem -LiteralPath $PackageDirectory -Force)
if ($items.Count -ne 2 -or @($items | Where-Object { $_.PSIsContainer -or $_.LinkType -or $_.Name -cnotin $names }).Count) {
    throw "Expected only $($names -join ' and ') in the package directory."
}
foreach ($name in $names) { Get-Item -LiteralPath (Join-Path $PackageDirectory $name) }
