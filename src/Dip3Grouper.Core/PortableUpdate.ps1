param([string] $planPath, [int] $waitPid)
$ErrorActionPreference = 'Stop'
$plan = Get-Content -Raw -LiteralPath $planPath -Encoding UTF8 | ConvertFrom-Json
$log = Join-Path $plan.Work 'result.txt'
$backup = Join-Path $plan.Work 'backup'
$exe = Join-Path $plan.App 'Dip3Grouper.Desktop.exe'
$journal = [Collections.Generic.List[object]]::new()
# 随更新包下发的业务数据文件（data\、config\）：覆盖前另存一份到 data\_backup\update-<时间>\，
# 与「数据更新」的备份同一位置，可在后台数据更新页一键还原。
$dataStamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$dataBackupRoot = Join-Path (Join-Path $plan.App 'data') '_backup'
$dataBackup = Join-Path $dataBackupRoot ('update-' + $dataStamp)
$dataBackupSeq = 1
while ([IO.Directory]::Exists($dataBackup)) {
  $dataBackup = Join-Path $dataBackupRoot ('update-' + $dataStamp + '-' + $dataBackupSeq)
  $dataBackupSeq++
}
function Assert-NotLink([string] $path) {
  if ((Test-Path -LiteralPath $path) -and
      ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "Refusing to update through a link: $path"
  }
}
function Restart-App {
  $info = [Diagnostics.ProcessStartInfo]::new($exe)
  $info.WorkingDirectory = $plan.App
  $info.UseShellExecute = $false
  $info.CreateNoWindow = $true
  # Quote for Windows CreateProcess; do not pass arguments through a command shell.
  $info.Arguments = (@($plan.RestartArgs) | ForEach-Object {
    '"' + ([regex]::Replace(($_ -replace '(\\*)"', '$1$1\"'), '(\\+)$', '$1$1')) + '"'
  }) -join ' '
  [Diagnostics.Process]::Start($info)
}
try {
  $old = Get-Process -Id $waitPid -ErrorAction SilentlyContinue
  if ($old -and !$old.WaitForExit(90000)) { throw 'Application did not exit; no files were replaced.' }
  Assert-NotLink $plan.App
  foreach ($file in $plan.Files) {
    $name = ([string]$file).Replace('/','\')
    $dest = Join-Path $plan.App $name
    $parent = [IO.Path]::GetDirectoryName($dest)
    Assert-NotLink $parent
    Assert-NotLink $dest
    $past = Join-Path $backup $name
    $exists = [IO.File]::Exists($dest)
    if ($exists) {
      [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($past))
      [IO.File]::Copy($dest, $past, $false)
    }
    if ($exists -and ($name.StartsWith('data\') -or $name.StartsWith('config\'))) {
      try {
        $keep = Join-Path $dataBackup $name
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($keep))
        [IO.File]::Copy($dest, $keep, $false)
      } catch { }
    }
    $journal.Add(@{ Dest=$dest; Past=$past; Exists=$exists })
    [void][IO.Directory]::CreateDirectory($parent)
    $staged = Join-Path (Join-Path $plan.Work 'stage') $name
    $tmp = $dest + '.dip3-' + [Guid]::NewGuid().ToString('N')
    try {
      [IO.File]::Copy($staged, $tmp, $false)
      # PowerShell 会把 $null 转成空字符串传给 string 参数，而 File.Replace 遇空串会报
      # 「路径的形式不合法」；必须用 NullString 才能传真正的 null（不生成备份文件）。
      if ($exists) { [IO.File]::Replace($tmp, $dest, [System.Management.Automation.Language.NullString]::Value) }
      else { [IO.File]::Move($tmp, $dest) }
    } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
  }
  $started = Restart-App
  if ($started.WaitForExit(3000)) { throw "Updated program exited during startup: $($started.ExitCode)" }
  [IO.File]::WriteAllText($log, 'OK')
  foreach ($name in 'stage','backup') {
    try { [IO.Directory]::Delete((Join-Path $plan.Work $name), $true) } catch { }
  }
  try { [IO.File]::Delete((Join-Path $plan.Work 'download.zip')) } catch { }
} catch {
  $reason = $_.Exception.Message
  $failed = $false
  for ($i = $journal.Count - 1; $i -ge 0; $i--) {
    $entry = $journal[$i]
    try {
      if ($entry.Exists) { [IO.File]::Copy($entry.Past, $entry.Dest, $true) }
      elseif ([IO.File]::Exists($entry.Dest)) { [IO.File]::Delete($entry.Dest) }
    } catch { $failed = $true; $reason += "`n" + $_.Exception.Message }
  }
  [IO.File]::WriteAllText($log, $reason)
  if (!$failed -and $journal.Count -gt 0) { try { [void](Restart-App) } catch { } }
  Add-Type -AssemblyName System.Windows.Forms
  [void][Windows.Forms.MessageBox]::Show($reason + "`n`n" + $log, 'DIP3 - Update failed')
  exit 1
}
