# Run after build.ps1. No Office instance, provider or registration.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$runner = Join-Path $PSScriptRoot "offline-com-smoke.ps1"
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $tempRoot ("dt_kit_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $bundle = Join-Path $work "first.zip"
    $first = & $runner -Bundle $bundle
    $second = & $runner -Bundle (Join-Path $work "second.zip")
    if (!$first.Hash -or $first.Hash -ne $second.Hash) { throw "Non-reproducible Windows kit" }

    $existing = Join-Path $work "existing.zip"
    [IO.File]::WriteAllText($existing, "keep")
    $rejected = $false
    try { & $runner -Bundle $existing | Out-Null } catch { $rejected = $true }
    if (!$rejected -or [IO.File]::ReadAllText($existing) -ne "keep") { throw "Overwrote an existing output" }
    Write-Host "[PASS] Reproducible Windows kit, no overwrite"

    # Check every path and byte before executing anything from the kit.
    $expected = @("LICENSE", "README.md", "tests/offline-com-smoke.ps1",
        "tests/OfflineServices.cs", "tests/OfflineDesktop.cs", "tests/OfflineComSmoke.cs", "tests/OfflineBatchSmoke.cs",
        "tests/OfflineTableHost.cs", "tests/OfflineDocumentSmoke.cs", "tests/OfflineExportSmoke.cs", "win-com/Connect.cs",
        "win-com/WordTranslateAdapter.cs", "win-com/TranslatorPaneControl.cs", "win-com/OfficeComInterop.cs",
        "win-com/RustCoreBridge.cs", "win-com/RibbonIcons.cs",
        "dist/win-com/native/x64/doc_translator_core.dll")
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        if (Compare-Object -CaseSensitive $expected @($zip.Entries.FullName)) { throw "Unexpected Windows kit entries" }
    } finally { $zip.Dispose() }
    $unpacked = Join-Path $work ("test [x64] " + [char]0x9a8c + [char]0x6536)
    [IO.Compression.ZipFile]::ExtractToDirectory($bundle, $unpacked)
    foreach ($relative in $expected) {
        $source = if ($relative -eq "README.md") { "docs/windows-com-smoke.md" } else { $relative }
        if ((Get-FileHash -LiteralPath (Join-Path $root $source)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $unpacked $relative)).Hash) { throw "Changed in transit: $relative" }
    }
    Write-Host "[PASS] Exact Windows kit contents, including only the x64 native core"

    $script = Join-Path $unpacked "tests\offline-com-smoke.ps1"
    $entry = $ExecutionContext.InvokeCommand.GetCommand($script, [System.Management.Automation.CommandTypes]::ExternalScript)
    $exportSets = @($entry.ParameterSets | Where-Object { $_.Parameters.Name -contains 'ExportOnly' })
    if ($exportSets.Count -ne 1 -or $exportSets[0].Name -ne 'Host') { throw "ExportOnly must require host mode" }
    $checks = @(& $script -SelfTest)
    if (@($checks -match '^\[PASS\]').Count -ne 2 -or !($checks -match '^\[PASS\].*\(x64\), no Office host$') -or
        !($checks -match '^\[PASS\] DOCX fixture,')) { throw "Expected x64 desktop and DOCX checks only" }
    $checks

    # The extracted runner must refuse missing and mismatched cores before
    # compilation. The builder must also refuse to create a partial kit.
    $bad = Join-Path $work "incomplete"
    $core = Join-Path $bad "native\x64\doc_translator_core.dll"
    New-Item -ItemType Directory -Path (Split-Path -Parent $core) | Out-Null
    function Assert-CoreRejected([string]$reason) {
        $failure = ""
        try { & $script -SelfTest -BinDir $bad | Out-Null }
        catch { $failure = $_.Exception.Message }
        if (!$failure.StartsWith($reason)) { throw "Expected self-test to reject core: $reason" }
        $partial = Join-Path $work "incomplete.zip"
        $failure = ""
        try { & $runner -Bundle $partial -BinDir $bad | Out-Null }
        catch { $failure = $_.Exception.Message }
        if (!$failure.StartsWith($reason) -or (Test-Path -LiteralPath $partial)) {
            throw "Expected a failed build with no output: $reason"
        }
    }
    Assert-CoreRejected "Missing x64 core"
    # A header-only ARM64 fixture exercises the architecture guard without executing a DLL.
    $header = [byte[]]::new(70)
    $header[0] = 0x4d; $header[1] = 0x5a; $header[60] = 64
    $header[64] = 0x50; $header[65] = 0x45; $header[68] = 0x64; $header[69] = 0xaa
    [IO.File]::WriteAllBytes($core, $header)
    Assert-CoreRejected "Unsupported host or core architecture"
    [IO.File]::WriteAllText($core, "Invalid test data")
    Assert-CoreRejected "Invalid Windows binary"
    Write-Host "[PASS] Invalid native cores rejected before host activation"
    Write-Host "[PASS] Incomplete, wrong-architecture and invalid cores leave no ZIP"
} finally {
    $target = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -match '^dt_kit_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
