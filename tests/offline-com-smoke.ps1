param(
    [ValidateSet("Word", "WPS", "Both")]
    [string]$HostApp = "Both"
)

# Run after build.ps1. No registration, installed add-in, saved profile or network needed.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root "dist\win-com\native\x64\doc_translator_core.dll"
if (-not (Test-Path -LiteralPath $native)) { throw "Run build.ps1 first." }
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $tempRoot ("dt_offline_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $exe = Join-Path $work "OfflineComSmoke.exe"
    Copy-Item -LiteralPath $native -Destination $work
    # Intentionally exclude SecretStore, NativeHttpProxy and DiagLog. The harness
    # supplies in-memory substitutes even when a real profile exists on this PC.
    $sources = @("OfficeComInterop", "RibbonIcons", "RustCoreBridge", "TranslatorPaneControl", "WordTranslateAdapter") |
        ForEach-Object { Join-Path $root "win-com\$_.cs" }
    $sources += Join-Path $PSScriptRoot "OfflineServices.cs"
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$exe" /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll $sources (Join-Path $PSScriptRoot "OfflineComSmoke.cs")
    if ($LASTEXITCODE -ne 0) { throw "Offline COM smoke compilation failed" }
    $hosts = if ($HostApp -eq "Both") { "Word", "WPS" } else { $HostApp }
    foreach ($kind in $hosts) {
        & $exe $kind
        if ($LASTEXITCODE -ne 0) { throw "Offline COM smoke failed for $kind" }
    }
} finally {
    $target = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -match '^dt_offline_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
