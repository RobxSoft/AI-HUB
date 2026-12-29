# Builds dist\AIHub.exe (Windows): an Avalonia app on .NET 10, published as one file.
# Needs the .NET 10 SDK: on PATH, in Program Files, or installed per user in %LOCALAPPDATA%\Microsoft\dotnet.
# -Out <path> writes the exe somewhere else (update.ps1 builds dist\AIHub.next.exe and swaps it in on success).
param([string]$Out = "")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# the first dotnet that has a .NET 10 SDK (a runtime-only dotnet on PATH cannot build)
$candidates = @()
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $candidates += $cmd.Source }
$candidates += "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe", "$env:ProgramFiles\dotnet\dotnet.exe"
$dotnet = $null; $seen = @()
foreach ($c in $candidates) {
  if (-not (Test-Path $c)) { continue }
  $sdks = & $c --list-sdks 2>$null
  $seen += "$c (" + (($sdks | ForEach-Object { ($_ -split ' ')[0] }) -join ', ') + ")"
  if ($sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 10 }) { $dotnet = $c; break }
}
if (-not $dotnet) { throw "The .NET 10 SDK was not found (checked: $($seen -join '; ')). Install it from https://dotnet.microsoft.com/download or with: winget install Microsoft.DotNet.SDK.10" }

$rid = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
if (-not $Out) { $Out = "$root\dist\AIHub.exe" }
$pub = Join-Path $root "obj\publish-$rid"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
& $dotnet publish "$root\AIHub.csproj" -c Release -r $rid -o $pub --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
Copy-Item -Force (Join-Path $pub 'AIHub.exe') $Out
Write-Host "Built $Out"
