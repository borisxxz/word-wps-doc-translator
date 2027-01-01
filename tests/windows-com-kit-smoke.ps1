# Run after build.ps1 -RequireX86. No Office instance, provider or registration.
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
        "dist/win-com/native/x64/doc_translator_core.dll", "dist/win-com/native/x86/doc_translator_core.dll")
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        if (Compare-Object -CaseSensitive $expected @($zip.Entries.FullName)) { throw "Unexpected Windows kit entries" }
    } finally { $zip.Dispose() }
    $unpacked = Join-Path $work ("test [x86+x64] " + [char]0x9a8c + [char]0x6536)
    [IO.Compression.ZipFile]::ExtractToDirectory($bundle, $unpacked)
    foreach ($relative in $expected) {
        $source = if ($relative -eq "README.md") { "docs/windows-com-smoke.md" } else { $relative }
        if ((Get-FileHash -LiteralPath (Join-Path $root $source)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $unpacked $relative)).Hash) { throw "Changed in transit: $relative" }
    }
    Write-Host "[PASS] Exact Windows kit contents, including both native cores"

    $script = Join-Path $unpacked "tests\offline-com-smoke.ps1"
    $entry = $ExecutionContext.InvokeCommand.GetCommand($script, [System.Management.Automation.CommandTypes]::ExternalScript)
    $exportSets = @($entry.ParameterSets | Where-Object { $_.Parameters.Name -contains 'ExportOnly' })
    if ($exportSets.Count -ne 1 -or $exportSets[0].Name -ne 'Host') { throw "ExportOnly must require host mode" }
    $checks = @(& $script -SelfTest)
    $arches = if ([Environment]::Is64BitOperatingSystem) { "x64", "x86" } else { "x86" }
    foreach ($arch in $arches) {
        if (!($checks -match "^\[PASS\].*\($arch\), no Office host$")) { throw "Missing $arch desktop check" }
    }
    if (@($checks -match '^\[PASS\] DOCX fixture,').Count -ne @($arches).Count) { throw "Missing DOCX controls" }
    $checks

    # The extracted runner must refuse missing and mismatched cores before
    # compilation. The builder must also refuse to create a partial kit.
    $bad = Join-Path $work "incomplete"
    $wrong = Join-Path $bad "native\x86"
    New-Item -ItemType Directory -Path $wrong | Out-Null
    $x64 = Join-Path $unpacked "dist\win-com\native\x64\doc_translator_core.dll"
    Copy-Item -LiteralPath $x64 -Destination $wrong
    foreach ($arch in $arches) {
        $failure = ""
        try { & $script -SelfTest -Platform $arch -BinDir $bad | Out-Null }
        catch { $failure = $_.Exception.Message }
        if ($failure -notmatch "Missing $arch core|Expected a $arch Rust core") { throw "Did not reject invalid $arch core" }
    }
    Write-Host "[PASS] Missing or mismatched native cores rejected before host activation"

    function Assert-BundleRejected([string]$reason) {
        $partial = Join-Path $work "incomplete.zip"
        $failure = ""
        try { & $runner -Bundle $partial -BinDir $bad | Out-Null }
        catch { $failure = $_.Exception.Message }
        if (!$failure.StartsWith($reason) -or (Test-Path -LiteralPath $partial)) {
            throw "Expected a failed build with no output: $reason"
        }
    }
    Assert-BundleRejected "Missing x64 core"
    $correct = Join-Path $bad "native\x64"
    New-Item -ItemType Directory -Path $correct | Out-Null
    Copy-Item -LiteralPath $x64 -Destination $correct
    Assert-BundleRejected "Expected a x86 Rust core"
    [IO.File]::WriteAllText((Join-Path $wrong "doc_translator_core.dll"), "Invalid test data")
    Assert-BundleRejected "Invalid Windows binary"
    Write-Host "[PASS] Incomplete, wrong-architecture and invalid cores leave no ZIP"
} finally {
    $target = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -match '^dt_kit_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
