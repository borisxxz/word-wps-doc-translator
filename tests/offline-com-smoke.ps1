[CmdletBinding(DefaultParameterSetName = "Host")]
param(
    [Parameter(ParameterSetName = "Host")]
    [ValidateSet("Word", "WPS", "Both")]
    [string]$HostApp = "Both",
    [Parameter(ParameterSetName = "Host")]
    [switch]$ExportOnly,
    [Parameter(Mandatory, ParameterSetName = "SelfTest")]
    [switch]$SelfTest,
    [Parameter(ParameterSetName = "SelfTest")]
    [switch]$IncludeQueue,
    [Parameter(Mandatory, ParameterSetName = "Bundle")]
    [string]$Bundle,
    [Parameter(ParameterSetName = "Host")]
    [Parameter(ParameterSetName = "SelfTest")]
    [ValidateSet("x64", "x86")]
    [string]$Platform,
    [string]$BinDir
)

# No registration or saved translation profile. Only the Host parameter set
# can activate Office. Keep the source allowlist shared by the kit and runner.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (!$BinDir) { $BinDir = Join-Path $root "dist\win-com" }
$BinDir = (Resolve-Path -LiteralPath $BinDir).ProviderPath
$sourceNames = @("win-com/OfficeComInterop.cs", "win-com/RibbonIcons.cs", "win-com/RustCoreBridge.cs",
    "win-com/Connect.cs", "win-com/TranslatorPaneControl.cs", "win-com/WordTranslateAdapter.cs",
    "tests/OfflineServices.cs", "tests/OfflineDesktop.cs", "tests/OfflineBatchSmoke.cs",
    "tests/OfflineTableHost.cs", "tests/OfflineDocumentSmoke.cs", "tests/OfflineExportSmoke.cs", "tests/OfflineComSmoke.cs")

function Get-SmokePlatform([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Invalid Windows binary: $Path" }
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid Windows binary: $Path" }
        switch ($reader.ReadUInt16()) {
            0x8664 { return "x64" }
            0x014c { return "x86" }
            default { throw "Unsupported host or core architecture: $Path" }
        }
    } finally { $reader.Dispose() }
}

function Get-OfficePlatform([string]$Kind) {
    $progId = if ($Kind -eq "Word") { "Word.Application" } else { "KWPS.Application" }
    $type = [type]::GetTypeFromProgID($progId)
    if ($null -eq $type) { throw "$progId is not registered. Check the installed host." }
    $key = "HKEY_CLASSES_ROOT\CLSID\{$($type.GUID)}\LocalServer32"
    $server = [Microsoft.Win32.Registry]::GetValue($key, "", "")
    if ($server -notmatch '^\s*"?([^"]+?\.exe)"?(?:\s|$)' -or !(Test-Path -LiteralPath $Matches[1] -PathType Leaf)) {
        throw "Cannot resolve $progId. Specify -Platform x64 or x86 for the installed host."
    }
    Get-SmokePlatform $Matches[1]
}

function Get-SmokeCore([string]$Arch) {
    $dll = Join-Path $BinDir "native\$Arch\doc_translator_core.dll"
    if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Missing $Arch core. Build with -RequireX86 or extract the complete kit." }
    if ((Get-SmokePlatform $dll) -ne $Arch) { throw "Expected a $Arch Rust core." }
    return $dll
}

if ($PSCmdlet.ParameterSetName -eq "Bundle") {
    # Fixed names, order and timestamps. Assemble before creating a new file,
    # so a missing source or an existing ZIP can never be overwritten.
    Add-Type -AssemblyName System.IO.Compression
    $files = [ordered]@{
        "README.md" = Join-Path $root "docs\windows-com-smoke.md"
        "LICENSE" = Join-Path $root "LICENSE"
        "tests/offline-com-smoke.ps1" = $PSCommandPath
    }
    foreach ($relative in $sourceNames) { $files[$relative] = Join-Path $root $relative }
    foreach ($arch in "x64", "x86") { $files["dist/win-com/native/$arch/doc_translator_core.dll"] = Get-SmokeCore $arch }
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Bundle)
    $buffer = [IO.MemoryStream]::new()
    try {
        $zip = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($entry in $files.GetEnumerator()) {
                $content = [IO.File]::ReadAllBytes($entry.Value)
                $item = $zip.CreateEntry($entry.Key)
                $item.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $output = $item.Open()
                try { $output.Write($content, 0, $content.Length) } finally { $output.Dispose() }
            }
        } finally { $zip.Dispose() }
        $file = [IO.File]::Open($destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $buffer.WriteTo($file) } finally { $file.Dispose() }
    } finally { $buffer.Dispose() }
    Get-FileHash -LiteralPath $destination -Algorithm SHA256
    return
}

$jobs = @()
if ($PSCmdlet.ParameterSetName -eq "SelfTest") {
    $archs = if ($Platform) { $Platform } elseif ([Environment]::Is64BitOperatingSystem) { "x64", "x86" } else { "x86" }
    $mode = if ($IncludeQueue) { "--queue-test" } else { "--self-test" }
    foreach ($arch in $archs) { $jobs += @{ Kind = $mode; Arch = $arch } }
} else {
    if ($ExportOnly -and !$PSBoundParameters.ContainsKey("HostApp")) {
        throw "ExportOnly starts Office. Specify -HostApp Word, WPS or Both."
    }
    foreach ($kind in "Word", "WPS") {
        if ($HostApp -ne "Both" -and $HostApp -ne $kind) { continue }
        $arch = if ($Platform) { $Platform } else { Get-OfficePlatform $kind }
        $mode = if ($ExportOnly) { "$kind-export" } else { $kind }
        $jobs += @{ Kind = $mode; Arch = $arch }
    }
}
foreach ($job in $jobs) {
    if ($job.Arch -eq "x64" -and ![Environment]::Is64BitOperatingSystem) { throw "x64 needs a 64-bit Windows system." }
    $job.Core = Get-SmokeCore $job.Arch
}

$framework = if ([Environment]::Is64BitOperatingSystem) { "Framework64" } else { "Framework" }
$csc = Join-Path $env:WINDIR "Microsoft.NET\$framework\v4.0.30319\csc.exe"
$sources = $sourceNames | ForEach-Object { Join-Path $root $_ }
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $tempRoot ("dt_offline_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($job in $jobs) {
        $arch = $job.Arch
        $bin = Join-Path $work $arch
        $exe = Join-Path $bin "OfflineComSmoke.exe"
        if (!(Test-Path -LiteralPath $exe)) {
            New-Item -ItemType Directory -Path $bin | Out-Null
            Copy-Item -LiteralPath $job.Core -Destination $bin
            & $csc /nologo "/platform:$arch" /codepage:65001 "/out:$exe" /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.IO.Compression.dll /r:System.Xml.Linq.dll $sources
            if ($LASTEXITCODE -ne 0) { throw "Offline COM smoke compilation failed for $arch" }
        }
        & $exe $job.Kind
        if ($LASTEXITCODE -ne 0) { throw "Offline COM smoke failed for $($job.Kind) ($arch)" }
    }
} finally {
    $target = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -match '^dt_offline_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
