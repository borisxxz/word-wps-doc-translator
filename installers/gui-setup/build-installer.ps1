param(
    [string]$Version = "1.2.0",
    [switch]$SkipCoreBuild
)

$ErrorActionPreference = "Stop"
$setupDir = $PSScriptRoot
$pluginRoot = Split-Path -Parent (Split-Path -Parent $setupDir)

# The package name, wizard, Windows Apps list and file properties must
# describe the same build. Validate the version before using it in paths or C#.
if ($Version -cnotmatch '\A(?<core>[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(?:-[0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*)?(?:\+[0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*)?\z') {
    throw "Expected a version like 1.2.0 or 1.2.1-rc.1."
}
$parts = $Matches.core.Split('.')
foreach ($part in $parts) {
    if ([int]$part -gt 65534 -or ([int]$part).ToString() -cne $part) {
        throw "Invalid Windows version component: $part"
    }
}
$fileVersion = ($parts -join '.') + ".0"

if (-not $SkipCoreBuild) {
    Write-Host "[Installer 2] Building plugin core first..."
    & (Join-Path $pluginRoot "build.ps1") -SkipRustBuild
}

$winComDir = Join-Path $pluginRoot "dist\win-com"
$dllPath = Join-Path $winComDir "DocTranslatorAddIn.dll"
$native64 = Join-Path $winComDir "native\x64\doc_translator_core.dll"
$native32 = Join-Path $winComDir "native\x86\doc_translator_core.dll"
if (-not (Test-Path -LiteralPath $dllPath) -or (-not (Test-Path -LiteralPath $native64) -and -not (Test-Path -LiteralPath $native32))) {
    throw "Missing build output in $winComDir. Run build.ps1 first."
}

$tmpDir = Join-Path ([IO.Path]::GetTempPath()) ("dt_setup_build_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

try {
    # 1. Generate multi-resolution PNG-in-ICO app icon (16, 32, 48, 256)
    Add-Type -AssemblyName System.Drawing
    $icoPath = Join-Path $tmpDir "app.ico"
    $sizes = @(16, 32, 48, 256)
    $pngList = New-Object System.Collections.Generic.List[byte[]]

    foreach ($sz in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::Transparent)
        $s = $sz / 64.0

        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $rad = [float](14 * $s); $d = $rad * 2
        $rx = [float](2 * $s); $ry = [float](2 * $s); $rw = [float](60 * $s); $rh = [float](60 * $s)
        $path.AddArc($rx, $ry, $d, $d, 180, 90)
        $path.AddArc($rx + $rw - $d, $ry, $d, $d, 270, 90)
        $path.AddArc($rx + $rw - $d, $ry + $rh - $d, $d, $d, 0, 90)
        $path.AddArc($rx, $ry + $rh - $d, $d, $d, 90, 90)
        $path.CloseFigure()

        $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF(0, 0)),
            (New-Object System.Drawing.PointF($sz, $sz)),
            [System.Drawing.Color]::FromArgb(15, 118, 110),
            [System.Drawing.Color]::FromArgb(17, 94, 89))
        $g.FillPath($br, $path)

        $fCn = New-Object System.Drawing.Font("Microsoft YaHei UI", [float]([Math]::Max(6.5, 25.0 * $s)), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $fEn = New-Object System.Drawing.Font("Segoe UI", [float]([Math]::Max(6.0, 23.0 * $s)), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $accBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(204, 251, 241))
        $g.DrawString("文", $fCn, [System.Drawing.Brushes]::White, [float](9.0 * $s), [float](9.0 * $s))
        $g.DrawString("A", $fEn, $accBr, [float](35.0 * $s), [float](29.0 * $s))

        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(204, 251, 241), [float]([Math]::Max(1.2, 3.2 * $s)))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $g.DrawLine($pen, [float](16 * $s), [float](45 * $s), [float](29 * $s), [float](45 * $s))
        $g.DrawLine($pen, [float](25 * $s), [float](41 * $s), [float](29.5 * $s), [float](45 * $s))
        $g.DrawLine($pen, [float](25 * $s), [float](49 * $s), [float](29.5 * $s), [float](45 * $s))

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngList.Add($ms.ToArray())
        $ms.Dispose(); $pen.Dispose(); $accBr.Dispose(); $fEn.Dispose(); $fCn.Dispose(); $br.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose()
    }

    $icoFs = [IO.File]::Create($icoPath)
    $bw = New-Object System.IO.BinaryWriter($icoFs)
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dim = if ($sizes[$i] -ge 256) { [byte]0 } else { [byte]$sizes[$i] }
        $bw.Write($dim); $bw.Write($dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$pngList[$i].Length)
        $bw.Write([UInt32]$offset)
        $offset += $pngList[$i].Length
    }
    for ($i = 0; $i -lt $sizes.Count; $i++) { $bw.Write($pngList[$i]) }
    $bw.Close(); $icoFs.Close()

    # 2. Pack Payload.zip
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stageDir = Join-Path $tmpDir "payload"
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    Copy-Item -LiteralPath $dllPath -Destination $stageDir
    Copy-Item -LiteralPath $icoPath -Destination $stageDir
    if (Test-Path -LiteralPath $native64) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stageDir "native\x64") | Out-Null
        Copy-Item -LiteralPath $native64 -Destination (Join-Path $stageDir "native\x64")
    }
    if (Test-Path -LiteralPath $native32) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stageDir "native\x86") | Out-Null
        Copy-Item -LiteralPath $native32 -Destination (Join-Path $stageDir "native\x86")
    }

    $zipPath = Join-Path $tmpDir "Payload.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    # 3. Compile standalone GUI Setup.exe
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
    $outExe = Join-Path $pluginRoot "dist\WordDocTranslator-Setup-v$Version.exe"
    $versionSource = Join-Path $tmpDir "SetupVersion.cs"
    $code = @"
using System.Reflection;
[assembly: AssemblyVersion("$fileVersion")]
[assembly: AssemblyFileVersion("$fileVersion")]
[assembly: AssemblyInformationalVersion("$Version")]
namespace PluginSetup
{
    internal static partial class SetupConfig
    {
        public const string Version = "$Version";
    }
}
"@
    [IO.File]::WriteAllText($versionSource, $code, [Text.Encoding]::UTF8)

    $manifest = Join-Path $tmpDir "setup.manifest"
    $xml = [xml](Get-Content -LiteralPath (Join-Path $setupDir "setup.manifest") -Encoding UTF8 -Raw)
    $xml.assembly.assemblyIdentity.version = $fileVersion
    $xml.Save($manifest)
    $csFiles = @(
        $versionSource,
        (Join-Path $setupDir "SetupConfig.cs"),
        (Join-Path $setupDir "SetupWizard.cs")
    )

    Write-Host "[Installer 2] Compiling single-file GUI installer: $outExe ..."
    & $csc /nologo /target:winexe /optimize+ /codepage:65001 /platform:anycpu /out:$outExe `
        /win32icon:$icoPath `
        /win32manifest:$manifest `
        "/resource:$zipPath,Payload.zip" `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
        $csFiles
    if ($LASTEXITCODE -ne 0) { throw "csc.exe failed ($LASTEXITCODE)" }

    $kb = [Math]::Round((Get-Item -LiteralPath $outExe).Length / 1KB, 1)
    Write-Host "[Installer 2] Built successfully: $outExe ($kb KB)" -ForegroundColor Green
} finally {
    $target = [IO.Path]::GetFullPath($tmpDir)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot -and
        [IO.Path]::GetFileName($target) -match '^dt_setup_build_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
