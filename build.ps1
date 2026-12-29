# Builds dist\AIHub.exe: a native WPF app on .NET Framework 4.8 (built into Windows 10/11).
# Needs only the Roslyn C# compiler that ships with Visual Studio / Build Tools 2022.
param([string]$Out = "")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = @(
  "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe",
  "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe",
  "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe",
  "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw "Roslyn csc.exe not found (install Visual Studio 2022 or Build Tools 2022)." }
$ref = "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
if (-not (Test-Path $ref)) { $ref = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319" }
$refs = 'mscorlib','System','System.Core','System.Xml','System.Xaml','WindowsBase','PresentationCore','PresentationFramework','System.Drawing','System.Windows.Forms','System.Web.Extensions' |
  ForEach-Object { "/r:$ref\$_.dll" }
if (-not $Out) { $Out = "$root\dist\AIHub.exe" }
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
$src = Get-ChildItem "$root\src" -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /noconfig /nostdlib+ /target:winexe /platform:anycpu /optimize+ /langversion:latest /codepage:65001 `
  /out:"$Out" /win32manifest:"$root\src\app.manifest" /resource:"$root\src\ui\Styles.xaml,AIHub.Styles.xaml" $refs $src
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $Out"
