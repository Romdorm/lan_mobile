$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dir = Join-Path $env:TEMP 'lanwebcam-win-e2e'
$exe = Join-Path $dir 'HeadlessStreamer.exe'
$log = Join-Path $dir 'streamer.log'
$err = Join-Path $dir 'streamer.err.log'

$ffmpeg = $env:FFMPEG
if (-not $ffmpeg -or -not (Test-Path $ffmpeg)) {
    $command = Get-Command ffmpeg -ErrorAction SilentlyContinue
    if ($command) {
        $ffmpeg = $command.Source
    } else {
        $fallback = 'C:\Users\Romdorm\.config\freebuff-desktop\runtimes\ffmpeg\b6.1.1\win32-x64\ffmpeg.exe'
        if (Test-Path $fallback) { $ffmpeg = $fallback }
    }
}
if (-not $ffmpeg -or -not (Test-Path $ffmpeg)) {
    Write-Host 'ffmpeg not found. Install ffmpeg in PATH or set the FFMPEG environment variable.'
    exit 1
}

if (-not (Test-Path $exe)) {
    & (Join-Path $root 'tests\build-headless.ps1')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Get-ChildItem $dir -Filter 'e2e*.png' -ErrorAction SilentlyContinue | Remove-Item -Force

$process = Start-Process -FilePath $exe -ArgumentList '25' -PassThru -RedirectStandardOutput $log -RedirectStandardError $err -WindowStyle Hidden
try {
    Start-Sleep -Seconds 3
    Write-Host '--- ffmpeg capture ---'
    & $ffmpeg -hide_banner -loglevel warning -rtbufsize 256M -f dshow -i 'video=LAN Webcam Virtual Camera' -frames:v 45 -y (Join-Path $dir 'e2e%02d.png') 2>&1 | ForEach-Object { Write-Host $_ }
    Write-Host ('ffmpeg_exit=' + $LASTEXITCODE)
    $images = @(Get-ChildItem $dir -Filter 'e2e*.png' | Sort-Object Name)
    Write-Host ('frames_written=' + $images.Count)
    if ($images.Count -gt 0) {
        Write-Host ('sizes_first=' + $images[0].Length + ' bytes, last=' + $images[$images.Count - 1].Length + ' bytes')
    }
}
finally {
    if (-not $process.HasExited) {
        $process.WaitForExit(15000) | Out-Null
    }
    if (-not $process.HasExited) {
        $process.Kill()
        $process.WaitForExit(5000) | Out-Null
    }
    # If the helper was terminated before its cleanup, remove the per-user registration.
    $instanceKey = 'HKCU:\Software\Classes\CLSID\{860BB310-5D01-11D0-BD3B-00A0C911CE86}\Instance\{5C2CD55C-92AD-4999-8666-912BD3E70010}'
    if (Test-Path $instanceKey) {
        Remove-Item $instanceKey -Recurse -Force
    }
    $classKey = 'HKCU:\Software\Classes\CLSID\{5C2CD55C-92AD-4999-8666-912BD3E70010}'
    if (Test-Path $classKey) {
        Remove-Item $classKey -Recurse -Force
    }
}
Write-Host '--- streamer log ---'
Get-Content $log -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ }
if ((Test-Path $err) -and ((Get-Item $err).Length -gt 0)) {
    Write-Host '--- streamer stderr ---'
    Get-Content $err
}
