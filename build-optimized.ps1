$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fw  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $fw 'WPF'
$out = Join-Path $dir 'whale-lyrics-build.exe'
$outFinal = Join-Path $dir '鲸词桌面歌词-优化版.exe'

$refs = @(
  (Join-Path $wpf 'PresentationFramework.dll'),
  (Join-Path $wpf 'PresentationCore.dll'),
  (Join-Path $wpf 'WindowsBase.dll'),
  (Join-Path $fw  'System.Xaml.dll'),
  (Join-Path $fw  'System.Windows.Forms.dll'),
  (Join-Path $fw  'System.Drawing.dll'),
  (Join-Path $fw  'System.Web.Extensions.dll'),
  (Join-Path $fw  'System.Core.dll'),
  (Join-Path $fw  'Microsoft.VisualBasic.dll'),
  (Join-Path $fw  'System.Runtime.WindowsRuntime.dll'),
  (Join-Path $fw  'System.Runtime.dll'),
  'C:\Windows\System32\WinMetadata\Windows.Foundation.winmd',
  'C:\Windows\System32\WinMetadata\Windows.Media.winmd',
  'C:\Windows\System32\WinMetadata\Windows.Storage.winmd'
)

$srcs = Get-ChildItem $dir -Filter '*.cs' | Where-Object { $_.Name -notmatch '^probe_' } | Select-Object -ExpandProperty FullName
$args = @('/nologo','/target:winexe','/platform:x64','/optimize+',"/out:$out")
$icon = Join-Path $dir '鲸词.ico'
if (Test-Path $icon) { $args += "/win32icon:$icon" }
foreach ($r in $refs) { $args += "/r:$r" }
$args += $srcs
& $csc @args
if ($LASTEXITCODE -ne 0) { throw "编译失败，exit=$LASTEXITCODE" }
if (Test-Path $outFinal) { Remove-Item $outFinal -Force }
Move-Item -LiteralPath $out -Destination $outFinal -Force
Write-Host "已生成 $outFinal"

