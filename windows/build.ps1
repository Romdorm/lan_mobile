$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$projectRoot = Split-Path -Parent $root
$outDir = Join-Path $projectRoot 'dist\LanTools-Windows'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$sources = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName })
$indexHtml = Join-Path $projectRoot 'public\index.html'

$arguments = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/unsafe+',
    '/codepage:65001',
    ('/win32manifest:' + (Join-Path $root 'app.manifest')),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Net.dll',
    '/r:System.Web.dll',
    ('/r:' + (Join-Path $root 'lib\QRCoder.dll')),
    ('/resource:' + $indexHtml + ',LanWebcam.VirtualCamera.index.html'),
    ('/out:' + (Join-Path $outDir 'LanTools.exe'))
) + $sources

& $csc $arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $root 'lib\QRCoder.dll') (Join-Path $outDir 'QRCoder.dll') -Force
Copy-Item (Join-Path $root 'vendor\UnityCapture\UnityCaptureFilter64.dll') (Join-Path $outDir 'UnityCaptureFilter64.dll') -Force
Copy-Item (Join-Path $root 'vendor\UnityCapture\LICENSE.txt') (Join-Path $outDir 'LICENSE-UnityCapture.txt') -Force
Copy-Item (Join-Path $root 'vendor\UnityCapture\SOURCE.txt') (Join-Path $outDir 'SOURCE-UnityCapture.txt') -Force

Write-Host ('Built: ' + (Join-Path $outDir 'LanTools.exe'))