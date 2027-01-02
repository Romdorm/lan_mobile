$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$projectRoot = Split-Path -Parent $root
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = Join-Path $env:TEMP 'lanwebcam-win-e2e'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

Copy-Item (Join-Path $root 'vendor\UnityCapture\UnityCaptureFilter64.dll') (Join-Path $dir 'UnityCaptureFilter64.dll') -Force
Copy-Item (Join-Path $root 'lib\QRCoder.dll') (Join-Path $dir 'QRCoder.dll') -Force

$sources = @(
    'src\NativeMethods.cs',
    'src\UnityCaptureSender.cs',
    'src\VirtualCameraRegistration.cs',
    'src\FrameConverter.cs',
    'src\MjpegClient.cs',
    'src\VirtualCamEngine.cs',
    'src\SettingsStore.cs',
    'src\UiTheme.cs',
    'src\ScrcpyController.cs',
    'src\FileServer.cs',
    'src\MainForm.cs',
    'tests\FormSmokeTest.cs'
)
$fullSources = @()
foreach ($source in $sources) {
    $fullSources += (Join-Path $root $source)
}

$indexHtml = Join-Path $projectRoot 'public\index.html'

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
    '/r:System.Windows.Forms.dll',
    ('/r:' + (Join-Path $root 'lib\QRCoder.dll')),
    ('/resource:' + $indexHtml + ',LanWebcam.VirtualCamera.index.html'),
    ('/out:' + (Join-Path $dir 'FormSmokeTest.exe'))
) + $fullSources

& $csc $arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$screenshot = Join-Path $dir 'ui-smoke.png'
if (Test-Path $screenshot) { Remove-Item $screenshot -Force }
& (Join-Path $dir 'FormSmokeTest.exe') $screenshot
exit $LASTEXITCODE
