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

# scrcpy is bundled as a zip and extracted next to the program, so the repo stays small.
$scrcpyZip = Join-Path $root 'vendor\scrcpy\scrcpy-win64-v5.2.zip'
if (Test-Path $scrcpyZip) {
    $extractDir = Join-Path $env:TEMP ('lantools-scrcpy-' + [Guid]::NewGuid().ToString('N'))
    Expand-Archive -Path $scrcpyZip -DestinationPath $extractDir -Force
    $inner = Join-Path $extractDir 'scrcpy-win64-v5.2'
    $scrcpyOut = Join-Path $outDir 'scrcpy'
    if (Test-Path $scrcpyOut) { Remove-Item $scrcpyOut -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $scrcpyOut | Out-Null
    if (Test-Path $inner) {
        Copy-Item (Join-Path $inner '*') $scrcpyOut -Recurse -Force
    } else {
        Copy-Item (Join-Path $extractDir '*') $scrcpyOut -Recurse -Force
    }
    Remove-Item $extractDir -Recurse -Force
} else {
    Write-Host 'Warning: scrcpy archive not found: ' + $scrcpyZip
}

Write-Host ('Built: ' + (Join-Path $outDir 'LanTools.exe'))