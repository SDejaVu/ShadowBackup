param(
    [string]$IsccPath = $env:ISCC,
    [string]$Version = '1.0.4'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$folderBuild = Join-Path $root 'dist\ShadowBackup-folder'
if (-not (Test-Path (Join-Path $folderBuild 'ShadowBackup.exe'))) {
    throw 'Publish the folder build to dist\ShadowBackup-folder first (see README.md).'
}

if (-not $IsccPath) {
    $candidates = @(
        'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
        'C:\Program Files\Inno Setup 7\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $IsccPath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $IsccPath -or -not (Test-Path $IsccPath)) {
    throw 'ISCC.exe not found. Install Inno Setup 6/7 or pass -IsccPath.'
}

# Stage documentation for installation. README.txt gets a UTF-8 BOM for older Notepad.
$stage = Join-Path $root 'dist\_installer'
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item (Join-Path $root 'README.md') (Join-Path $stage 'README.md') -Force
$readmeTxt = [IO.File]::ReadAllText((Join-Path $root 'README.txt'), [Text.Encoding]::UTF8)
[IO.File]::WriteAllText((Join-Path $stage 'README.txt'), $readmeTxt, (New-Object Text.UTF8Encoding($true)))

# Inno Setup reads Cyrillic correctly from UTF-8 with BOM.
$sourceIss = Join-Path $PSScriptRoot 'ShadowBackup.iss'
$buildIss = Join-Path $PSScriptRoot '.build-ShadowBackup.iss'
$issText = [IO.File]::ReadAllText($sourceIss, [Text.Encoding]::UTF8)
[IO.File]::WriteAllText($buildIss, $issText, (New-Object Text.UTF8Encoding($true)))
try {
    & $IsccPath '/Q' $buildIss
    if ($LASTEXITCODE -ne 0) { throw "ISCC exited with code $LASTEXITCODE" }
}
finally {
    Remove-Item $buildIss -Force -ErrorAction SilentlyContinue
}

$setup = Join-Path $root "dist\ShadowBackup-$Version-Setup-x64.exe"
if (-not (Test-Path $setup)) { throw "Setup was not produced: $setup" }
Get-Item $setup | Select-Object FullName, Length, LastWriteTime
