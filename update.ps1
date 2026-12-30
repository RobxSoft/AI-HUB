# Updates AI Hub from its git remote: pulls the new code, rebuilds dist\AIHub.exe and (with -Restart) starts it again.
#   powershell -ExecutionPolicy Bypass -File update.ps1              update now (close AI Hub first)
#   powershell -ExecutionPolicy Bypass -File update.ps1 -CheckOnly   only say whether an update is waiting
# AI Hub runs it in two steps when you click "Update and restart", so its agents keep working:
#   -BuildOnly                     pull and build dist\AIHub.next.exe while AI Hub is still open
#   -SwapOnly -WaitPid <pid> -Restart   once AI Hub has closed: put the new exe in place and start it
param(
  [int]$WaitPid = 0,
  [switch]$Restart,
  [switch]$CheckOnly,
  [switch]$BuildOnly,
  [switch]$SwapOnly,
  [string]$RestartArgs = ""
)
$ErrorActionPreference = 'Stop'
if (-not $RestartArgs) { $RestartArgs = $env:AIHUB_RESTART_ARGS }
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'dist\AIHub.exe'
$logDir = Join-Path $env:APPDATA 'AI-Hub'
New-Item -ItemType Directory -Force $logDir | Out-Null
$logFile = Join-Path $logDir 'update.log'

function Write-Log([string]$m) {
  $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  ' + $m
  Write-Host $line
  Add-Content -Path $logFile -Value $line -Encoding utf8
}
function Invoke-Git {
  # PowerShell 5.1 turns git's stderr lines into errors under 'Stop': judge by the exit code instead.
  $ErrorActionPreference = 'Continue'
  $out = & git -C $root @args 2>&1 | Out-String
  if ($LASTEXITCODE -ne 0) { throw ("git " + ($args -join ' ') + " failed:`n" + $out.Trim()) }
  return $out.Trim()
}
function Start-Hub {
  if (-not $Restart) { return }
  if (-not (Test-Path $exe)) { Write-Log "No $exe to start."; return }
  if ($RestartArgs) { Start-Process -FilePath $exe -ArgumentList $RestartArgs -WorkingDirectory $root }
  else { Start-Process -FilePath $exe -WorkingDirectory $root }
}
function Show-Failure([string]$m) {
  Write-Log "FAILED: $m"
  if ($WaitPid -gt 0) {
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show("AI Hub could not update:`n`n$m`n`nThe previous version is started again. Log: $logFile", 'AI Hub update') | Out-Null
  }
}

if ($SwapOnly) {
  try {
    if ($WaitPid -gt 0) {
      Wait-Process -Id $WaitPid -Timeout 60 -ErrorAction SilentlyContinue
      if (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue) { throw "AI Hub (pid $WaitPid) did not close." }
    }
    $next = Join-Path $root 'dist\AIHub.next.exe'
    if (-not (Test-Path $next)) { throw 'No built update (dist\AIHub.next.exe).' }
    Move-Item -Force $next $exe
    Write-Log "Swapped in the new $exe."
    Start-Hub
    exit 0
  }
  catch { Show-Failure $_.Exception.Message; Start-Hub; exit 1 }
}

try {
  if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git is not installed or not on PATH.' }
  if (-not (Test-Path (Join-Path $root '.git'))) { throw "$root is not a git clone." }
  $branch = Invoke-Git rev-parse --abbrev-ref HEAD
  $upstream = try { Invoke-Git rev-parse --abbrev-ref --symbolic-full-name '@{u}' } catch { '' }
  if (-not $upstream) { throw "Branch '$branch' has no upstream. Run: git -C `"$root`" branch --set-upstream-to origin/$branch" }

  Invoke-Git fetch --quiet | Out-Null
  $behind = [int](Invoke-Git rev-list --count 'HEAD..@{u}')
  if ($CheckOnly) {
    if ($behind -gt 0) { Write-Host "$behind update(s) waiting on ${upstream}:"; Invoke-Git log --oneline 'HEAD..@{u}' | Write-Host }
    else { Write-Host "Up to date with $upstream." }
    exit 0
  }
  if ($behind -eq 0 -and -not $BuildOnly) { Write-Log "Already up to date with $upstream."; Start-Hub; exit 0 }

  $before = Invoke-Git rev-parse --short HEAD
  if ($behind -gt 0) {
    Write-Log "Pulling $behind change(s) from $upstream (at $before)."
    Invoke-Git pull --ff-only --quiet | Out-Null
  }
  $after = Invoke-Git rev-parse --short HEAD
  if ($BuildOnly) {
    $next = Join-Path $root 'dist\AIHub.next.exe'
    if (Test-Path $next) { Remove-Item -Force $next }
    & (Join-Path $root 'build.ps1') -Out $next
    if (-not (Test-Path $next)) { throw 'The build produced no exe.' }
    Write-Log "Built $before -> $after into $next (AI Hub swaps it in when it restarts)."
    exit 0
  }

  if ($WaitPid -gt 0) {
    Write-Log "Waiting for AI Hub (pid $WaitPid) to close."
    Wait-Process -Id $WaitPid -Timeout 120 -ErrorAction SilentlyContinue
    if (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue) { throw "AI Hub (pid $WaitPid) did not close." }
  }

  # Build next to the old exe and swap only on success, so a failed build never leaves a broken AIHub.exe.
  $next = Join-Path $root 'dist\AIHub.next.exe'
  & (Join-Path $root 'build.ps1') -Out $next
  if (-not (Test-Path $next)) { throw 'The build produced no exe.' }
  Move-Item -Force $next $exe
  Write-Log "Updated $before -> $after and rebuilt $exe."
  Start-Hub
  exit 0
}
catch {
  if ($BuildOnly) { Write-Log "FAILED: $($_.Exception.Message)"; Write-Output $_.Exception.Message; exit 1 }
  Show-Failure $_.Exception.Message
  Start-Hub
  exit 1
}
