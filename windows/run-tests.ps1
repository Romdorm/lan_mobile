$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = Join-Path $env:TEMP 'lanwebcam-win-tests'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

Copy-Item (Join-Path $root 'vendor\UnityCapture\UnityCaptureFilter64.dll') (Join-Path $dir 'UnityCaptureFilter64.dll') -Force

$coreNames = @(
    'NativeMethods.cs',
    'UnityCaptureSender.cs',
    'VirtualCameraRegistration.cs',
    'FrameConverter.cs',
    'MjpegClient.cs'
)
$sources = @()
foreach ($name in $coreNames) {
    $sources += (Join-Path $root ('src\' + $name))
}
$sources += (Join-Path $root 'tests\CoreTests.cs')

$arguments = @(
    '/nologo',
    '/target:exe',
    '/platform:x64',
    '/optimize+',
    '/unsafe+',
    '/codepage:65001',
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    ('/out:' + (Join-Path $dir 'CoreTests.exe'))
) + $sources

& $csc $arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& (Join-Path $dir 'CoreTests.exe')
exit $LASTEXITCODE
