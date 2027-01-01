$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outDir = Join-Path (Split-Path -Parent $root) 'dist\LAN-Webcam-Windows'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$sources = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName })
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
    ('/out:' + (Join-Path $outDir 'LanWebcamVirtualCamera.exe'))
) + $sources

& $csc $arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $root 'vendor\UnityCapture\UnityCaptureFilter64.dll') (Join-Path $outDir 'UnityCaptureFilter64.dll') -Force
Copy-Item (Join-Path $root 'vendor\UnityCapture\LICENSE.txt') (Join-Path $outDir 'LICENSE-UnityCapture.txt') -Force
Copy-Item (Join-Path $root 'vendor\UnityCapture\SOURCE.txt') (Join-Path $outDir 'SOURCE-UnityCapture.txt') -Force
Copy-Item (Join-Path $root 'README.txt') (Join-Path $outDir 'README.txt') -Force

Write-Host ('Built: ' + (Join-Path $outDir 'LanWebcamVirtualCamera.exe'))
