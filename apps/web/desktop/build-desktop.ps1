#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$KeepStage,
    [string]$OutputPath,
    [string]$NodeExe
)

$ErrorActionPreference = 'Stop'

$desktopDir = $PSScriptRoot
$webDir = Split-Path -Parent $desktopDir
$repoRoot = Split-Path -Parent (Split-Path -Parent $webDir)

if (-not $OutputPath) {
    $OutputPath = Join-Path $repoRoot 'CAPlayground.exe'
}
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)

if (-not $NodeExe) {
    $nodeCommand = Get-Command 'node.exe' -ErrorAction SilentlyContinue
    if ($nodeCommand) {
        $NodeExe = $nodeCommand.Source
    } else {
        $NodeExe = Join-Path $env:ProgramFiles 'nodejs\node.exe'
    }
}
if (-not (Test-Path -LiteralPath $NodeExe)) {
    throw "Node.js runtime was not found: $NodeExe"
}
$NodeExe = (Resolve-Path -LiteralPath $NodeExe).Path

$cscCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) {
    throw 'The .NET Framework C# compiler (csc.exe) was not found.'
}

$iconPath = Join-Path $desktopDir 'icon.ico'
$manifestPath = Join-Path $desktopDir 'app.manifest'
$launcherSource = Join-Path $desktopDir 'Launcher.cs'
$assemblyInfoSource = Join-Path $desktopDir 'AssemblyInfo.cs'
$launchScript = Join-Path $desktopDir 'launch.cmd'

if (-not $SkipBuild) {
    Write-Host '[1/5] Building the Next.js application...'
    $env:NEXT_TELEMETRY_DISABLED = '1'
    $buildLog = Join-Path ([System.IO.Path]::GetTempPath()) ('caplayground-next-build-' + [Guid]::NewGuid().ToString('N') + '.log')
    $buildCommand = 'npm.cmd run build > "' + $buildLog + '" 2>&1'
    Push-Location -LiteralPath $webDir
    try {
        # Run through cmd.exe so npm's stderr notices cannot become terminating
        # PowerShell errors when the caller redirects the script output.
        & $env:ComSpec /d /s /c $buildCommand
        $buildExitCode = $LASTEXITCODE
    } finally {
        Pop-Location
    }
    if (Test-Path -LiteralPath $buildLog) {
        Get-Content -LiteralPath $buildLog -Encoding UTF8 | ForEach-Object { Write-Host $_ }
        Remove-Item -LiteralPath $buildLog -Force
    }
    if ($buildExitCode -ne 0) {
        throw "Next.js build failed with exit code $buildExitCode"
    }
} else {
    Write-Host '[1/5] Skipping Next.js build (-SkipBuild).'
}

$standaloneDir = Join-Path $webDir '.next\standalone'
$staticDir = Join-Path $webDir '.next\static'
$publicDir = Join-Path $webDir 'public'

if (-not (Test-Path -LiteralPath (Join-Path $standaloneDir 'server.js'))) {
    throw "Standalone server output was not found at $standaloneDir. Run the Next.js build first."
}
if (-not (Test-Path -LiteralPath $staticDir)) {
    throw "Next.js static assets were not found at $staticDir."
}

$buildDir = Join-Path $desktopDir 'build'
$stageDir = Join-Path $buildDir 'stage'
$payloadZip = Join-Path $buildDir 'payload.zip'
$stubDir = Join-Path $buildDir 'stub'
$stubPath = Join-Path $stubDir 'CAPlayground.exe'

Write-Host '[2/5] Staging the standalone application and Node.js runtime...'
if (Test-Path -LiteralPath $buildDir) {
    Remove-Item -LiteralPath $buildDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$appStageDir = Join-Path $stageDir 'app'
Copy-Item -LiteralPath $standaloneDir -Destination $appStageDir -Recurse -Force

$stageStaticDir = Join-Path $appStageDir '.next\static'
if (Test-Path -LiteralPath $stageStaticDir) {
    Remove-Item -LiteralPath $stageStaticDir -Recurse -Force
}
Copy-Item -LiteralPath $staticDir -Destination $stageStaticDir -Recurse -Force

$stagePublicDir = Join-Path $appStageDir 'public'
if (Test-Path -LiteralPath $stagePublicDir) {
    Remove-Item -LiteralPath $stagePublicDir -Recurse -Force
}
Copy-Item -LiteralPath $publicDir -Destination $stagePublicDir -Recurse -Force

Copy-Item -LiteralPath $NodeExe -Destination (Join-Path $stageDir 'node.exe') -Force
Copy-Item -LiteralPath $launchScript -Destination (Join-Path $stageDir 'launch.cmd') -Force

if (Test-Path -LiteralPath (Join-Path $repoRoot 'LICENSE')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $stageDir 'CAPlayground-LICENSE.txt') -Force
}

$stagedAppFiles = (Get-ChildItem -LiteralPath (Join-Path $stageDir 'app') -Recurse -File -Force | Measure-Object).Count
$stagedBytes = (Get-ChildItem -LiteralPath $stageDir -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum
Write-Host ("      Staged {0} application files; total {1:N1} MB." -f $stagedAppFiles, ($stagedBytes / 1MB))

Write-Host '[3/5] Compressing the runtime payload...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stageDir,
    $payloadZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

$zipBytes = [System.IO.File]::ReadAllBytes($payloadZip)
$zipHash = [System.Security.Cryptography.SHA256]::Create().ComputeHash($zipBytes)
Write-Host ("      Payload: {0:N1} MB" -f ($zipBytes.Length / 1MB))

Write-Host '[4/5] Compiling the Windows launcher...'
New-Item -ItemType Directory -Path $stubDir -Force | Out-Null
$cscArguments = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/codepage:65001',
    ('/win32icon:' + $iconPath),
    ('/win32manifest:' + $manifestPath),
    ('/out:' + $stubPath),
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.IO.Compression.dll',
    '/reference:System.IO.Compression.FileSystem.dll',
    $launcherSource,
    $assemblyInfoSource
)
& $csc @cscArguments
if ($LASTEXITCODE -ne 0) {
    throw "The C# launcher failed to compile (exit code $LASTEXITCODE)."
}
$stubBytes = [System.IO.File]::ReadAllBytes($stubPath)

Write-Host '[5/5] Building CAPlayground.exe...'
$outputDirectory = Split-Path -Parent $OutputPath
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}

$outputStream = [System.IO.File]::Open(
    $OutputPath,
    [System.IO.FileMode]::Create,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::None)
try {
    $outputStream.Write($stubBytes, 0, $stubBytes.Length)
    $outputStream.Write($zipBytes, 0, $zipBytes.Length)

    $footerStream = New-Object System.IO.MemoryStream
    $footerWriter = New-Object System.IO.BinaryWriter($footerStream)
    $footerWriter.Write([System.Text.Encoding]::ASCII.GetBytes('CAPLZIP1'))
    $footerWriter.Write([int64]$stubBytes.Length)
    $footerWriter.Write([int64]$zipBytes.Length)
    $footerWriter.Write([byte[]]$zipHash)
    $footerWriter.Flush()
    $footerBytes = $footerStream.ToArray()
    if ($footerBytes.Length -ne 56) {
        throw "Unexpected launcher footer length: $($footerBytes.Length)"
    }
    $outputStream.Write($footerBytes, 0, $footerBytes.Length)
} finally {
    $outputStream.Dispose()
}

if (-not $KeepStage) {
    Remove-Item -LiteralPath $stageDir -Recurse -Force
    Remove-Item -LiteralPath $stubDir -Recurse -Force
}

$outputInfo = Get-Item -LiteralPath $OutputPath
$outputHash = (Get-FileHash -LiteralPath $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host ''
Write-Host 'Done.'
Write-Host ("  EXE : {0}" -f $outputInfo.FullName)
Write-Host ("  Size: {0:N1} MB" -f ($outputInfo.Length / 1MB))
Write-Host ("  SHA256: {0}" -f $outputHash)
Write-Host ("  Payload SHA256: {0}" -f (($zipHash | ForEach-Object { $_.ToString('x2') }) -join ''))
