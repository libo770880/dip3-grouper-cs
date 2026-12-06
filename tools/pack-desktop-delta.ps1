param(
  [Parameter(Mandatory=$true)][string] $Base,
  [Parameter(Mandatory=$true)][string] $Target,
  [Parameter(Mandatory=$true)][string] $FromVersion,
  [Parameter(Mandatory=$true)][string] $ToVersion,
  [Parameter(Mandatory=$true)][string] $Output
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
$baseFiles = @(Get-ChildItem -LiteralPath $Base -File -Recurse | Where-Object { & $program $_.FullName.Substring($Base.TrimEnd('\','/').Length + 1) })
$targetFiles = @(Get-ChildItem -LiteralPath $Target -File -Recurse | Where-Object { & $program $_.FullName.Substring($Target.TrimEnd('\','/').Length + 1) })
if (!$baseFiles -or !$targetFiles) { throw 'Base and target must contain program files.' }
$manifest = @($baseFiles | ForEach-Object {
  [pscustomobject]@{ Path=$_.FullName.Substring($Base.TrimEnd('\','/').Length + 1).Replace('\','/'); Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$baseMap = @{}
foreach ($file in $baseFiles) { $baseMap[$file.FullName.Substring($Base.TrimEnd('\','/').Length + 1).Replace('\','/')] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
$changed = @($targetFiles | Where-Object {
  $relative=$_.FullName.Substring($Target.TrimEnd('\','/').Length + 1).Replace('\','/');
  !$baseMap.ContainsKey($relative) -or $baseMap[$relative] -ne (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
})
$parent = Split-Path -Parent $Output
[IO.Directory]::CreateDirectory($parent) | Out-Null
$temp = Join-Path $parent ('.delta-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
try {
  [IO.File]::WriteAllText((Join-Path $temp 'DIP3-delta-manifest.json'), ($manifest | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
  foreach ($file in $changed) {
    $relative=$file.FullName.Substring($Target.TrimEnd('\','/').Length + 1)
    $dest=Join-Path $temp $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $dest
  }
  if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Force }
  [IO.Compression.ZipFile]::CreateFromDirectory($temp, $Output, [IO.Compression.CompressionLevel]::Optimal, $false)
  Write-Output "Delta $FromVersion -> $ToVersion : $($changed.Count) changed files; $( [math]::Round((Get-Item $Output).Length / 1MB,1) ) MiB"
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force }
