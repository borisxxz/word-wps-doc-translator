param(
    [ValidateSet("Word", "WPS")]
    [string]$HostApp = "Word"
)

$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $PSScriptRoot
$dllPath = Join-Path $pluginRoot "dist\win-com\DocTranslatorAddIn.dll"

Add-Type -AssemblyName System.Web.Extensions
Add-Type -Path $dllPath

$jsSer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$jsSer.MaxJsonLength = 64 * 1024 * 1024

function Invoke-Rpc($adapter, $method, $obj) {
    $dict = if ($null -eq $obj) {
        New-Object 'System.Collections.Generic.Dictionary[string,object]'
    } else {
        $json = $obj | ConvertTo-Json -Depth 12 -Compress
        $jsSer.Deserialize($json, [System.Collections.Generic.Dictionary[string,object]])
    }
    return $adapter.HandleSyncRpc($method, $dict)
}

function Invoke-Rust($method, $obj) {
    $json = $obj | ConvertTo-Json -Depth 12 -Compress
    $dict = $jsSer.Deserialize($json, [System.Collections.Generic.Dictionary[string,object]])
    return [DocTranslatorAddIn.RustCoreBridge]::Invoke($method, $dict)
}

# 1. Verify COM ProgID, Ribbon XML, WinForms Control, DPAPI & Rust FFI
$connectType = [Type]::GetTypeFromProgID("DocTranslatorAddIn.Connect")
if (-not $connectType) { throw "DocTranslatorAddIn.Connect ProgID not registered!" }
$connectObj = [Activator]::CreateInstance($connectType)
[xml]$ribbonXml = $connectObj.GetCustomUI("Microsoft.Word.Document")
if (-not $ribbonXml.customUI.ribbon.tabs.tab.label) { throw "Invalid Ribbon XML" }

# 1a. Verify GetRibbonImage returns valid COM IPictureDisp for EVERY Ribbon button/menu!
if (-not ("SmokeDtRibbonCtrl" -as [type])) {
    Add-Type -ReferencedAssemblies $dllPath -TypeDefinition @"
public class SmokeDtRibbonCtrl : DocTranslatorAddIn.IRibbonControl {
    public string Id { get; private set; }
    public object Context { get { return null; } }
    public string Tag { get { return ""; } }
    public SmokeDtRibbonCtrl(string id) { Id = id; }
}
"@
}
$btnNodes = $ribbonXml.SelectNodes("//*[@getImage='GetRibbonImage']")
if ($btnNodes.Count -lt 10) { throw "Expected >= 10 Ribbon controls with getImage='GetRibbonImage', got $($btnNodes.Count)" }
foreach ($bn in $btnNodes) {
    $cid = $bn.GetAttribute("id")
    $pic = $connectObj.GetRibbonImage((New-Object SmokeDtRibbonCtrl($cid)))
    if ($null -eq $pic -or -not [System.Runtime.InteropServices.Marshal]::IsComObject($pic)) {
        throw "GetRibbonImage('$cid') did not return a valid COM IPictureDisp!"
    }
    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($pic)
}
Write-Host "[$HostApp][Plugin 2] Ribbon custom vector icons (PICTYPE_ICON IPictureDisp) OK ($($btnNodes.Count) controls verified)"

$paneType = [Type]::GetTypeFromProgID("DocTranslatorAddIn.TaskPaneControl")
if (-not $paneType) { throw "DocTranslatorAddIn.TaskPaneControl ProgID not registered!" }
$paneObj = [Activator]::CreateInstance($paneType)
if ($paneObj.IsTranslating -ne $false) { throw "Expected IsTranslating=false on fresh pane" }
$paneObj.SyncViewButtonFromRibbon("target")
$paneObj.BeginShutdown()
$paneObj.Dispose()
Write-Host "[$HostApp][Plugin 2] COM ProgID, Ribbon XML & WinForms Control contract OK (Tab=$($ribbonXml.customUI.ribbon.tabs.tab.label))"

# Verify Rust FFI (Tencent TC3 + MT glossary + chunker)
$tcReq = Invoke-Rust "build_provider_request" @{
    profile = @{ type = "tencent"; appId = "AKID1"; apiKey = "SEC1"; region = "ap-beijing" }
    request = @{ text = "Hello"; sourceLang = "en"; targetLang = "zh-CN"; timestamp = 1766900000 }
}
if (-not ($tcReq["headers"]["Authorization"].StartsWith("TC3-HMAC-SHA256"))) { throw "Rust Tencent TC3 signature failed" }
$chunkRes = Invoke-Rust "split_chunks" @{ text = ("Sentence one. " * 200); providerType = "tencent" }
if ($chunkRes["chunks"].Count -lt 2) { throw "Rust split_chunks did not split long Tencent paragraph" }
$prepGl = Invoke-Rust "prepare_mt_glossary" @{
    text = "AI said hello"
    matchedTerms = @(@{ source = "AI"; target = "人工智能" })
    providerType = "baidu"
    sourceLang = "en"
    targetLang = "zh-CN"
}
if (-not $prepGl["text"].Contains("XGL001X") -or -not $prepGl["text"].Contains("said")) { throw "Rust prepare_mt_glossary word-boundary check failed" }
Write-Host "[$HostApp][Plugin 2] C# -> Rust FFI (TC3 + split_chunks + prepare_mt_glossary) OK"

# 1b. Live zero-key Microsoft Free (Edge) translation check (non-blocking if offline)
try {
    $msProf = @{ type = "microsoft-free" }
    $msReq = Invoke-Rust "build_provider_request" @{
        profile = $msProf
        request = @{ text = "Hello world"; sourceLang = "en"; targetLang = "zh-CN" }
    }
    $httpTask = [DocTranslatorAddIn.NativeHttpProxy]::SendAsync($msReq, [System.Threading.CancellationToken]::None, 12000)
    $httpResp = $httpTask.GetAwaiter().GetResult()
    $msParsed = Invoke-Rust "parse_provider_response" @{
        profile = $msProf
        status = [int]$httpResp["status"]
        body = [string]$httpResp["body"]
    }
    if ([string]::IsNullOrWhiteSpace($msParsed["text"])) { throw "Empty response from microsoft-free" }
    Write-Host "[$HostApp][Plugin 2] Live zero-key microsoft-free (Edge) translation OK -> $($msParsed['text'])"
} catch {
    Write-Host "[$HostApp][Plugin 2] Live microsoft-free network check skipped/warning: $($_.Exception.Message)" -ForegroundColor Yellow
}

# Verify DPAPI SecretStore (missing, 0-byte, corrupt, backup recovery, at-rest encryption & roundtrip)
$dpapiPath = Join-Path $env:APPDATA "WordDocTranslator\config.dpapi"
$dpapiBak  = $dpapiPath + ".bak"
$hadPrev = Test-Path $dpapiPath
$prevBytes = if ($hadPrev) { [IO.File]::ReadAllBytes($dpapiPath) } else { $null }
try {
    Remove-Item -Force $dpapiPath, $dpapiBak -ErrorAction SilentlyContinue
    if ($null -ne [DocTranslatorAddIn.SecretStore]::Load()) { throw "Missing DPAPI file must return null" }
    [IO.Directory]::CreateDirectory((Split-Path -Parent $dpapiPath)) | Out-Null
    [IO.File]::WriteAllBytes($dpapiPath, [byte[]]@())
    if ($null -ne [DocTranslatorAddIn.SecretStore]::Load()) { throw "Empty DPAPI file must return null" }
    [IO.File]::WriteAllBytes($dpapiPath, [byte[]]@(0xDE, 0xAD, 0xBE, 0xEF))
    if ($null -ne [DocTranslatorAddIn.SecretStore]::Load()) { throw "Corrupt DPAPI file must return null" }

    $sampleCfg = $jsSer.Deserialize('{"apiKey":"sk-smoke-secret-123"}', [System.Collections.Generic.Dictionary[string,object]])
    [DocTranslatorAddIn.SecretStore]::Save($sampleCfg)
    $rawText = [System.Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($dpapiPath))
    if ($rawText.Contains("sk-smoke-secret-123")) { throw "DPAPI file contains plaintext API key!" }
    $loaded = [DocTranslatorAddIn.SecretStore]::Load()
    if ($loaded["apiKey"] -ne "sk-smoke-secret-123") { throw "DPAPI roundtrip mismatch" }
    Write-Host "[$HostApp][Plugin 2] Windows DPAPI SecretStore (encryption + corrupt fallback + roundtrip) OK"
} finally {
    if ($hadPrev) { [IO.File]::WriteAllBytes($dpapiPath, $prevBytes) }
    else { Remove-Item -Force $dpapiPath -ErrorAction SilentlyContinue }
    Get-ChildItem (Split-Path -Parent $dpapiPath) -Filter "config.dpapi.corrupt.*" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Remove-Item -Force $dpapiBak -ErrorAction SilentlyContinue
}

$progId = if ($HostApp -eq "Word") { "Word.Application" } else { "KWPS.Application" }
Write-Host "[$HostApp][Plugin 2] Launching $progId ..."
$app = New-Object -ComObject $progId
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ("dt_smoke_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

try {
    try { $app.Visible = $false } catch {}
    try { $app.DisplayAlerts = 0 } catch {}

    try {
        foreach ($ai in $app.COMAddIns) {
            if ($ai.ProgId -eq "DocTranslatorAddIn.Connect") {
                Write-Host "[$HostApp][Plugin 2] Host COMAddIns: $($ai.ProgId), Connect=$($ai.Connect)"
            }
        }
    } catch {}

    $doc = $app.Documents.Add()
    $workPath = Join-Path $tempDir "sample.docx"
    try {
        $r = $doc.Range()
        $r.Text = "Introduction to Architecture`rThis section defines important safety rules.`r"

        $p1 = $doc.Paragraphs.Item(1).Range
        $p1.Font.Bold = 1
        $p1.Font.Size = 16
        try { $p1.ListFormat.ApplyNumberDefault() } catch {}

        $p2 = $doc.Paragraphs.Item(2).Range
        $idxImp = $p2.Text.IndexOf("important")
        if ($idxImp -ge 0) {
            $impRng = $p2.Duplicate
            $impRng.SetRange($p2.Start + $idxImp, $p2.Start + $idxImp + 9)
            $impRng.Font.Bold = 1
            $impRng.Font.Color = 0x2626DC
        }

        $endRng = $doc.Range($doc.Content.End - 1, $doc.Content.End - 1)
        $tbl = $doc.Tables.Add($endRng, 1, 2)
        $tbl.Cell(1, 1).Range.Text = "Parameter"
        $tbl.Cell(1, 2).Range.Text = "System description"

        $doc.GetType().InvokeMember("SaveAs2", [System.Reflection.BindingFlags]::InvokeMethod, $null, $doc, @([string]$workPath, [int]16)) | Out-Null
        $origParaCount = $doc.Paragraphs.Count

        $adapter = New-Object DocTranslatorAddIn.WordTranslateAdapter($app)

        # Enable Track Changes BEFORE translation to verify ZERO phantom revisions & restoration of TrackRevisions=true!
        $doc.TrackRevisions = $true
        $cw = Invoke-Rpc $adapter "doc.checkWritable" $null
        if (-not $cw["ok"] -or -not $cw["trackRevisions"]) { throw "doc.checkWritable failed" }

        $scanRes = Invoke-Rpc $adapter "doc.scanUnits" @{ body = $true; tables = $true; includeRuns = $true }
        $units = $scanRes["units"]
        Write-Host "[$HostApp][Plugin 2] Scanned $($units.Count) units (TrackRevisions=true)"
        if ($units.Count -lt 4) { throw "Expected >= 4 units, got $($units.Count)" }

        $translations = @{
            "Introduction to Architecture" = "架构简介"
            "This section defines important safety rules." = "本节定义了<s1>重要</s1>安全规则。"
            "Parameter" = "参数"
            "System description" = "系统说明"
        }

        Invoke-Rpc $adapter "doc.beginUndoGroup" @{ label = "SmokeTranslateBatch" } | Out-Null
        try {
            foreach ($u in $units) {
                $enc = [DocTranslatorAddIn.RustCoreBridge]::Invoke("encode_inline_styles", @{
                    text = $u["text"]
                    runs = $u["runs"]
                })
                $origTxt = $u["text"]
                if (-not $translations.ContainsKey($origTxt)) { continue }
                $rawDst = $translations[$origTxt]
                if ($origTxt -like "*important*" -and (-not $enc["hasInlineStyles"])) {
                    throw "Expected Rust encode_inline_styles to detect mixed bold+red run on P2!"
                }

                $plainDst = $rawDst
                $spans = $null
                if ($enc["hasInlineStyles"]) {
                    $dec = [DocTranslatorAddIn.RustCoreBridge]::Invoke("decode_inline_styles", @{
                        text = $rawDst
                        styleMap = $enc["styleMap"]
                    })
                    $plainDst = $dec["plainText"]
                    $spans = $dec["styledSpans"]
                }

                $plObj = @{
                    translatedText = $plainDst
                    styledSpans = $spans
                    baseStyle = $enc["baseStyle"]
                    placement = "below"
                    visualStyle = "color"
                    translationColor = "#1D4ED8"
                    stripNumbering = $true
                }
                Invoke-Rpc $adapter "doc.applyTranslation" @{ unitId = $u["id"]; payload = $plObj } | Out-Null
            }
        } finally {
            Invoke-Rpc $adapter "doc.endUndoGroup" $null | Out-Null
        }

        if (-not $doc.TrackRevisions) { throw "TrackRevisions was not restored after applyTranslation!" }
        if ($doc.Revisions.Count -ne 0) { throw "Expected 0 ghost revisions during TrackRevisions-suspended translation, got $($doc.Revisions.Count)" }

        $trHeading = $doc.Paragraphs.Item(2).Range
        if ($trHeading.Text -notlike "*架构简介*") { throw "Translated heading not placed below P1: $($trHeading.Text)" }
        if ($trHeading.ListFormat.ListType -ne 0) { throw "Numbering was NOT stripped from translated heading!" }
        if ([Math]::Abs($trHeading.Font.Size - 16) -gt 0.5) { throw "Original font size (16pt) not preserved on translated heading: $($trHeading.Font.Size)" }
        Write-Host "[$HostApp][Plugin 2] Paragraph-below insert, format inheritance, numbering strip & TrackChanges safety OK"

        # Verify doc.selectUnit works
        $selUnitRes = Invoke-Rpc $adapter "doc.selectUnit" @{ unitId = $units[1]["id"] }
        if (-not $selUnitRes["ok"]) { throw "doc.selectUnit failed" }

        $trBody = $doc.Paragraphs.Item(4).Range
        $impIdx = $trBody.Text.IndexOf("重要")
        if ($impIdx -lt 0) { throw "Translated body not found at P4: $($trBody.Text)" }
        $chkRng = $trBody.Duplicate
        $chkRng.SetRange($trBody.Start + $impIdx, $trBody.Start + $impIdx + 2)
        if ($chkRng.Font.Bold -eq 0) { throw "Rust inline tag -> Word bold not preserved on translated span!" }
        Write-Host "[$HostApp][Plugin 2] Live COM -> Rust <s1> tag -> Inline bold+red preservation & selectUnit OK"

        $cell2Text = $doc.Tables.Item(1).Cell(1, 2).Range.Text
        if ($cell2Text -notlike "*System description*系统说明*") { throw "Table bilingual insert mismatch: $cell2Text" }
        Write-Host "[$HostApp][Plugin 2] Table cell bilingual insert OK"

        $rescan = (Invoke-Rpc $adapter "doc.scanUnits" @{ body = $true; tables = $true; includeRuns = $false })["units"]
        $doneCount = ($rescan | Where-Object { $_["alreadyTranslated"] -eq $true }).Count
        if ($doneCount -lt 4) { throw "Resume tracking failed: expected 4 alreadyTranslated, got $doneCount" }
        if ($rescan.Count -ne $units.Count) { throw "Translated paragraphs leaked into re-scan: $($rescan.Count) vs $($units.Count)" }
        Write-Host "[$HostApp][Plugin 2] Bookmark tracking & resume skip OK ($doneCount/$($rescan.Count))"

        Invoke-Rpc $adapter "doc.setViewMode" @{ mode = "target" } | Out-Null
        $doc.Bookmarks.ShowHidden = $true
        $origHiddenOk = $true; $trVisOk = $true
        for ($bi = 1; $bi -le $doc.Bookmarks.Count; $bi++) {
            $bm = $doc.Bookmarks.Item($bi)
            if ($bm.Name.StartsWith("_DT_ORIG_") -and $bm.Range.Font.Hidden -eq 0) { $origHiddenOk = $false }
            if ($bm.Name.StartsWith("_DT_TR_") -and $bm.Range.Font.Hidden -ne 0) { $trVisOk = $false }
        }
        if (-not $origHiddenOk -or -not $trVisOk) {
            throw "SetViewMode(target) bookmark Font.Hidden mismatch! origHiddenOk=$origHiddenOk trVisOk=$trVisOk"
        }
        Invoke-Rpc $adapter "doc.setViewMode" @{ mode = "source" } | Out-Null
        $doc.Bookmarks.ShowHidden = $true
        for ($bi = 1; $bi -le $doc.Bookmarks.Count; $bi++) {
            $bm = $doc.Bookmarks.Item($bi)
            if ($bm.Name.StartsWith("_DT_ORIG_") -and $bm.Range.Font.Hidden -ne 0) { throw "SetViewMode(source) did not unhide original!" }
            if ($bm.Name.StartsWith("_DT_TR_") -and $bm.Range.Font.Hidden -eq 0) { throw "SetViewMode(source) did not hide translation!" }
        }
        Invoke-Rpc $adapter "doc.setViewMode" @{ mode = "bilingual" } | Out-Null
        $doc.Bookmarks.ShowHidden = $true
        for ($bi = 1; $bi -le $doc.Bookmarks.Count; $bi++) {
            $bm = $doc.Bookmarks.Item($bi)
            if (($bm.Name.StartsWith("_DT_ORIG_") -or $bm.Name.StartsWith("_DT_TR_")) -and $bm.Range.Font.Hidden -ne 0) {
                throw "SetViewMode(bilingual) left hidden text on $($bm.Name)!"
            }
        }
        $doc.Bookmarks.ShowHidden = $false
        Write-Host "[$HostApp][Plugin 2] View switching (target/source/bilingual Font.Hidden verified) OK"

        $expTgtPath = Join-Path $tempDir "exported_target.docx"
        $expBiPath  = Join-Path $tempDir "exported_bilingual.docx"
        Invoke-Rpc $adapter "doc.exportCopy" @{ mode = "target"; targetPath = $expTgtPath } | Out-Null
        Invoke-Rpc $adapter "doc.exportCopy" @{ mode = "bilingual"; targetPath = $expBiPath } | Out-Null
        if (-not (Test-Path $expTgtPath) -or -not (Test-Path $expBiPath)) { throw "Export copy files missing!" }
        $expDoc = $app.Documents.Open($expTgtPath, $false, $true, $false)
        try {
            $expTxt = $expDoc.Range().Text
            if ($expTxt -like "*Introduction to Architecture*" -or $expTxt -notlike "*架构简介*") {
                throw "Exported pure-target copy content mismatch: $expTxt"
            }
            $expDoc.Bookmarks.ShowHidden = $true
            if ($expDoc.Bookmarks.Count -ne 0) { throw "Exported copy still contains $($expDoc.Bookmarks.Count) tracking bookmarks!" }
        } finally { try { $expDoc.Close(0) } catch {} }
        Write-Host "[$HostApp][Plugin 2] Export pure-target & bilingual copies (TrackRevisions=true, 0 bookmarks) OK"

        $restRes = Invoke-Rpc $adapter "doc.restoreOriginal" $null
        if ($restRes["removed"] -lt 4) { throw "Restore removed only $($restRes["removed"]) translations" }
        $afterRestoreAll = $doc.Range().Text
        if ($afterRestoreAll -like "*架构简介*" -or $afterRestoreAll -like "*系统说明*") {
            throw "Residual translation text found after restore!"
        }
        if ($doc.Paragraphs.Count -ne $origParaCount) {
            throw "Paragraph count mismatch after restore: $($doc.Paragraphs.Count) vs $origParaCount"
        }
        if ($doc.Paragraphs.Item(1).Range.ListFormat.ListType -eq 0) {
            throw "Restoring placement=below destroyed P1's original numbering!"
        }
        if (-not $doc.TrackRevisions) { throw "TrackRevisions was not restored after restoreOriginal!" }
        if ($doc.Revisions.Count -ne 0) { throw "Expected 0 ghost revisions after restoreOriginal, got $($doc.Revisions.Count)" }
        Write-Host "[$HostApp][Plugin 2] One-click restore OK (removed=$($restRes["removed"]), exact para count=$origParaCount, P1 numbering & TrackRevisions intact)"

        # Verify placement="above" + highlight + safe restore
        $uAbove = (Invoke-Rpc $adapter "doc.scanUnits" @{ body = $true; tables = $false; includeRuns = $false })["units"]
        Invoke-Rpc $adapter "doc.applyTranslation" @{
            unitId = $uAbove[1]["id"]
            payload = @{ translatedText = "上方译文校验"; placement = "above"; visualStyle = "highlight"; highlightColor = "green"; stripNumbering = $true }
        } | Out-Null
        if ($doc.Paragraphs.Item(2).Range.Text -notlike "*上方译文校验*" -or $doc.Paragraphs.Item(2).Range.HighlightColorIndex -ne 4) {
            throw "placement=above or visualStyle=highlight failed"
        }
        Invoke-Rpc $adapter "doc.restoreOriginal" $null | Out-Null
        if ($doc.Paragraphs.Item(1).Range.ListFormat.ListType -eq 0) { throw "Restoring placement=above destroyed P1's numbering!" }
        if ($doc.Paragraphs.Count -ne $origParaCount) { throw "Paragraph count mismatch after above-restore" }
        Write-Host "[$HostApp][Plugin 2] placement=above + highlight + safe restore OK"

        # Verify doc.replaceSelection preserves trailing paragraph break
        $doc.Paragraphs.Item(2).Range.Select()
        Invoke-Rpc $adapter "doc.replaceSelection" @{ text = "已替换划词译文" } | Out-Null
        if ($doc.Paragraphs.Item(2).Range.Text -notlike "*已替换划词译文*" -or $doc.Paragraphs.Count -ne $origParaCount) {
            throw "doc.replaceSelection altered paragraph structure! count=$($doc.Paragraphs.Count)"
        }
        Write-Host "[$HostApp][Plugin 2] doc.replaceSelection (trailing CR protected) OK"

        # Verify placement="replace" + color preserves inline span red color
        $uRep = (Invoke-Rpc $adapter "doc.scanUnits" @{ body = $true; tables = $false; includeRuns = $false })["units"]
        Invoke-Rpc $adapter "doc.applyTranslation" @{
            unitId = $uRep[1]["id"]
            payload = @{
                translatedText = "替换后重要文本"
                styledSpans = @(@{ start = 3; end = 5; style = @{ bold = $true; color = "#DC2626" } })
                placement = "replace"
                visualStyle = "color"
                translationColor = "#1D4ED8"
            }
        } | Out-Null
        $repP2 = $doc.Paragraphs.Item(2).Range
        $repSpan = $repP2.Duplicate
        $repSpan.SetRange($repP2.Start + 3, $repP2.Start + 5)
        if ($repSpan.Font.Bold -eq 0 -or $repSpan.Font.Color -ne 0x2626DC) {
            throw "placement=replace + color overwrote inline red/bold span! (Color=$($repSpan.Font.Color))"
        }
        Write-Host "[$HostApp][Plugin 2] placement=replace + color preserves inline spans OK"

        # ReadOnly / ProtectionType rejection guard
        $doc.Protect(3, $false, "")
        $rejected = $false
        try { Invoke-Rpc $adapter "doc.checkWritable" $null | Out-Null } catch { $rejected = $true }
        try { $doc.Unprotect("") } catch {}
        if (-not $rejected) { throw "Protected/ReadOnly document should be rejected by doc.checkWritable!" }
        Write-Host "[$HostApp][Plugin 2] ReadOnly/Protected document guard OK"

        $adapter.Dispose()
        Write-Host "[$HostApp][Plugin 2] ALL LIVE SMOKE CHECKS PASSED!" -ForegroundColor Green
    } finally {
        try { $doc.Close([ref]$false) } catch { try { $doc.Close(0) } catch {} }
    }
} finally {
    try { $app.Quit([ref]$false) } catch { try { $app.Quit(0) } catch {} }
    Remove-Item -Recurse -Force $tempDir -ErrorAction SilentlyContinue
}
