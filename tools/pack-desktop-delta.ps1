param(
  [Parameter(Mandatory=$true)][string] $Base,
  [Parameter(Mandatory=$true)][string] $Target,
  [Parameter(Mandatory=$true)][string] $FromVersion,
  [Parameter(Mandatory=$true)][string] $ToVersion,
  [Parameter(Mandatory=$true)][string] $Output,
  [switch] $ProgramOnly
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($version in @($FromVersion,$ToVersion)) {
  if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $version" }
}
$program = { param($path)
  $leaf = [IO.Path]::GetFileName($path)
  $validDir = $path -notmatch '[/\\]' -or $path -match '^zh-Hans[/\\][^/\\]+$'
  $validDir -and $leaf -match '^[A-Za-z0-9_.-]+\.(dll|json|exe)$' -and
    ($leaf -match '\.dll$|\.deps\.json$|\.runtimeconfig\.json$' -or $leaf -eq 'Dip3Grouper.Desktop.exe')
}
# Whitelist of distributable business data files (mirrors DataCatalog.Specs in Core).
# Per-machine private files (settings.json, favorites, audit-log, price-ai.json, ...) are NEVER packed.
$dataWhitelist = @(
  'config/dip3-config.json',
  'data/config-meta.json',
  'data/zonghe.json',
  'data/mappings.json',
  'data/lixiang.json',
  'data/dezhou-price.json',
  'data/dezhou-draft.json',
  'data/dezhou-pay.json',
  'data/drug-catalog.json',
  'data/drug-policy.json',
  'data/guifan.json',
  'data/zhijian.json',
  'data/wuhao.json'
)
$baseRoot = $Base.TrimEnd('\','/')
$targetRoot = $Target.TrimEnd('\','/')
$baseFiles = @(Get-ChildItem -LiteralPath $baseRoot -File -Recurse | Where-Object { & $program $_.FullName.Substring($baseRoot.Length + 1) })
$targetFiles = @(Get-ChildItem -LiteralPath $targetRoot -File -Recurse | Where-Object { & $program $_.FullName.Substring($targetRoot.Length + 1) })
if (!$baseFiles -or !$targetFiles) { throw 'Base and target must contain program files.' }
# Base manifest stays program-only: users may have edited business data locally,
# and the manifest shape must remain readable by already-released updaters.
$manifest = @($baseFiles | ForEach-Object {
  [pscustomobject]@{ Path=$_.FullName.Substring($baseRoot.Length + 1).Replace('\','/'); Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$baseMap = @{}
foreach ($file in $baseFiles) { $baseMap[$file.FullName.Substring($baseRoot.Length + 1).Replace('\','/')] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
$changed = @($targetFiles | Where-Object {
  $relative=$_.FullName.Substring($targetRoot.Length + 1).Replace('\','/');
  !$baseMap.ContainsKey($relative) -or $baseMap[$relative] -ne (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
})
# Old clients (<= v1.5.18) reject any non-program entry inside a delta, so a delta
# consumed by them MUST be program-only (-ProgramOnly); the new program self-heals
# missing business data from the official repository on first start.
$dataChanged = @()
if (!$ProgramOnly) {
foreach ($rel in $dataWhitelist) {
  $targetFile = Join-Path $targetRoot ($rel.Replace('/','\'))
  if (!(Test-Path -LiteralPath $targetFile -PathType Leaf)) { continue }
  $baseFile = Join-Path $baseRoot ($rel.Replace('/','\'))
  $newHash = (Get-FileHash -LiteralPath $targetFile -Algorithm SHA256).Hash
  $oldHash = ''
  if (Test-Path -LiteralPath $baseFile -PathType Leaf) { $oldHash = (Get-FileHash -LiteralPath $baseFile -Algorithm SHA256).Hash }
  if ($oldHash -ne $newHash) { $dataChanged += $rel }
}
}
$parent = Split-Path -Parent $Output
[IO.Directory]::CreateDirectory($parent) | Out-Null
$temp = Join-Path $parent ('.delta-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
  [IO.File]::WriteAllText((Join-Path $temp 'DIP3-delta-manifest.json'), ($manifest | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
  foreach ($file in $changed) {
    $relative=$file.FullName.Substring($targetRoot.Length + 1)
    $dest=Join-Path $temp $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $dest
  }
  foreach ($rel in $dataChanged) {
    $dest = Join-Path $temp ($rel.Replace('/','\'))
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $targetRoot ($rel.Replace('/','\'))) -Destination $dest
  }
  if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Force }
  [IO.Compression.ZipFile]::CreateFromDirectory($temp, $Output, [IO.Compression.CompressionLevel]::Optimal, $false)
  $count = $changed.Count + $dataChanged.Count
  Write-Output "Delta $FromVersion -> $ToVersion : $count changed files (program $($changed.Count) + data $($dataChanged.Count)); $( [math]::Round((Get-Item $Output).Length / 1MB,1) ) MiB"
  if ($dataChanged.Count -gt 0) { Write-Output ("  data: " + ($dataChanged -join ', ')) }
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force }
