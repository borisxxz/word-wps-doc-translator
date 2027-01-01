using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DocTranslatorAddIn
{
    public class WordTranslateAdapter : IDisposable
    {
        private const string OrigPrefix = "_DT_ORIG_";
        private const string TrPrefix = "_DT_TR_";

        private readonly dynamic _app;
        private readonly Dictionary<string, dynamic> _unitRanges = new Dictionary<string, dynamic>();
        private readonly Dictionary<string, string> _unitSources = new Dictionary<string, string>();
        private long _scanGeneration;
        private DocumentIdentity _scannedDocument;
        private bool _scanning;
        private object _undoRecord;
        private TranslationBatch _undoBatch;

        public WordTranslateAdapter(object application)
        {
            _app = application;
        }

        public void Dispose()
        {
            DisposeCachedRanges();
        }

        private static void ReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }

        public void DisposeCachedRanges()
        {
            _scannedDocument = null;
            // A new scan in a different pane supersedes this batch. Close its
            // record now, so its eventual completion cannot close the new one.
            if (_undoBatch != null) EndUndoGroup(_undoBatch);
            foreach (var kv in _unitRanges) ReleaseCom((object)kv.Value);
            _unitRanges.Clear();
            _unitSources.Clear();
        }

        private static string GetDocKey(dynamic doc)
        {
            string namePart = "";
            try { namePart = Convert.ToString(doc.FullName) ?? ""; } catch { }
            if (string.IsNullOrEmpty(namePart))
            {
                try { namePart = Convert.ToString(doc.Name) ?? ""; } catch { }
            }
            string ptrPart = "";
            try
            {
                if (Marshal.IsComObject(doc))
                {
                    IntPtr unk = Marshal.GetIUnknownForObject(doc);
                    ptrPart = unk.ToInt64().ToString();
                    Marshal.Release(unk);
                }
            }
            catch { }
            return ptrPart + "|" + namePart;
        }

        // Keep the identity from before confirmation and scanning. Names alone
        // cannot distinguish a reopened file if COM identity is unavailable.
        internal sealed class DocumentIdentity
        {
            private readonly string _key;
            private readonly object _fallback;

            internal DocumentIdentity(object doc)
            {
                _key = GetDocKey(doc);
                if (_key.StartsWith("|", StringComparison.Ordinal)) _fallback = doc;
            }

            internal bool Matches(object doc)
            {
                return (_fallback == null || ReferenceEquals(_fallback, doc)) && _key == GetDocKey(doc);
            }
        }

        private static void RequireDocument(DocumentIdentity expected, object doc)
        {
            if (expected == null || !expected.Matches(doc))
                throw new InvalidOperationException("活动文档已切换，请切回原文档后重试。 / Active document changed. Switch back and retry.");
        }

        private void CheckActionTarget(DocumentIdentity target, object doc)
        {
            EnsureWritableDocument(doc);
            // A property read can process another Office window's activation.
            RequireDocument(target, (object)GetActiveDocument());
        }

        private bool IsActive(DocumentIdentity target)
        {
            try { return target.Matches((object)GetActiveDocument()); }
            catch { return false; }
        }

        internal DocumentIdentity CheckTranslationTarget(string retryUnitId)
        {
            object doc = GetActiveDocument();
            var target = retryUnitId == null ? new DocumentIdentity(doc) : _scannedDocument;
            EnsureWritableDocument(doc);
            if (retryUnitId != null)
            {
                RequireDocument(target, doc);
                if (!_unitRanges.ContainsKey(retryUnitId))
                    throw new InvalidOperationException("段落已失效，请重新扫描。 / Paragraph expired. Rescan the document.");
            }
            return target;
        }

        // Created once per run, including retries. Use only on the Office STA.
        // A failed run must stay stopped even if A is active again by the time
        // a second reply arrives. The scan remains usable for an explicit retry.
        internal sealed class TranslationBatch
        {
            private readonly WordTranslateAdapter _adapter;
            private readonly DocumentIdentity _target;
            private readonly long _generation;
            private string _error;

            internal TranslationBatch(WordTranslateAdapter adapter, DocumentIdentity target)
            {
                _adapter = adapter;
                _target = target;
                _generation = adapter._scanGeneration;
            }

            internal bool HasCurrentScan
            {
                get { return _target == _adapter._scannedDocument && _generation == _adapter._scanGeneration; }
            }

            internal object CurrentDocument()
            {
                if (_error != null) throw new InvalidOperationException(_error);
                try
                {
                    object doc = _adapter.GetActiveDocument();
                    RequireDocument(_target, doc);
                    // All window panes share the adapter. A rescan, even of
                    // the same file, replaces the original scan identity.
                    if (!HasCurrentScan)
                        throw new InvalidOperationException("段落已失效，请重新扫描。 / Paragraph expired. Rescan the document.");
                    return doc;
                }
                catch (Exception ex)
                {
                    _error = ex.Message;
                    throw;
                }
            }

            internal void CheckWritable(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                EnsureWritableDocument(CurrentDocument());
                // COM property reads can pump messages and change the document.
                CurrentDocument();
                token.ThrowIfCancellationRequested();
            }
        }

        private static void EnsureWritableDocument(dynamic doc)
        {
            try
            {
                if (Convert.ToBoolean(doc.Final))
                    throw new InvalidOperationException("当前文档已标记为最终状态（只读），请先取消标记后再翻译。 / Document is marked as Final.");
            }
            catch (InvalidOperationException) { throw; }
            catch { }

            try
            {
                int pt = Convert.ToInt32(doc.ProtectionType);
                if (pt != -1)
                    throw new InvalidOperationException("当前文档已启用编辑保护，无法写入译文或修改视图。 / Document is protected against editing.");
            }
            catch (InvalidOperationException) { throw; }
            catch { }

            try
            {
                if (Convert.ToBoolean(doc.ReadOnly))
                    throw new InvalidOperationException("当前文档为只读模式，请先另存为可写副本后再翻译。 / Document is Read-Only.");
            }
            catch (InvalidOperationException) { throw; }
            catch { }
        }

        public object HandleSyncRpc(string method, Dictionary<string, object> p)
        {
            switch (method)
            {
                case "doc.checkWritable":
                    {
                        dynamic doc = GetActiveDocument();
                        EnsureWritableDocument(doc);
                        bool track = false;
                        try { track = Convert.ToBoolean(doc.TrackRevisions); } catch { }
                        return new Dictionary<string, object> { { "ok", true }, { "trackRevisions", track } };
                    }
                case "doc.scanUnits":
                    return ScanUnits(p);
                case "doc.applyTranslation":
                    return ApplyTranslation(p);
                case "doc.selectUnit":
                    return SelectUnit(p);
                case "doc.setViewMode":
                    return SetViewMode(p);
                case "doc.restoreOriginal":
                    return RestoreOriginal();
                case "doc.exportCopy":
                    return ExportCopy(p);
                case "doc.getSelectionText":
                    return GetSelectionText();
                case "doc.insertAtCursor":
                    return WriteHelperText(p, false);
                case "doc.replaceSelection":
                    return WriteHelperText(p, true);
                case "doc.beginUndoGroup":
                    return BeginUndoGroup(GetStr(p, "label", "文档翻译"));
                case "doc.endUndoGroup":
                    return EndUndoGroup();
                case "secrets.load":
                    return new Dictionary<string, object> { { "data", SecretStore.Load() } };
                case "secrets.save":
                    SecretStore.Save(p != null && p.ContainsKey("data") ? p["data"] : null);
                    return new Dictionary<string, object> { { "ok", true } };
                default:
                    throw new InvalidOperationException("Unknown RPC method: " + method);
            }
        }

        private dynamic GetActiveDocument()
        {
            if (_app == null) throw new InvalidOperationException("Word/WPS Application not connected.");
            int count = (int)_app.Documents.Count;
            if (count == 0)
            {
                int pv = 0;
                try { pv = Convert.ToInt32(_app.ProtectedViewWindows.Count); } catch { }
                if (pv > 0)
                    throw new InvalidOperationException("当前文档处于「受保护视图」，请先点击顶部黄色栏「启用编辑」后再翻译。 / Document is in Protected View; click 'Enable Editing' first.");
                throw new InvalidOperationException("请先打开一个文档 / No active document open.");
            }
            object active = _app.ActiveDocument;
            if (active == null) throw new InvalidOperationException("请先打开一个文档 / No active document open.");
            return active;
        }

        private static bool GetBool(Dictionary<string, object> p, string key, bool defVal)
        {
            if (p == null || !p.ContainsKey(key) || p[key] == null) return defVal;
            try { return Convert.ToBoolean(p[key]); } catch { return defVal; }
        }

        private static string GetStr(Dictionary<string, object> p, string key, string defVal = "")
        {
            if (p == null || !p.ContainsKey(key) || p[key] == null) return defVal;
            return Convert.ToString(p[key]) ?? defVal;
        }

        private static int GetInt(Dictionary<string, object> p, string key, int defVal = 0)
        {
            if (p == null || !p.ContainsKey(key) || p[key] == null) return defVal;
            try { return Convert.ToInt32(p[key]); } catch { return defVal; }
        }

        private static string CleanText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            return raw.TrimEnd('\r', '\n', '\x07');
        }

        private static string WordColorToHex(int bgr)
        {
            if (bgr < 0 || bgr == 9999999) return "AUTO";
            int r = bgr & 0xFF;
            int g = (bgr >> 8) & 0xFF;
            int b = (bgr >> 16) & 0xFF;
            return string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        private static int HexToWordColor(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return 0;
            string s = hex.Trim().TrimStart('#');
            if (s.Length != 6) return 0;
            int rgb;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out rgb)) return 0;
            int r = (rgb >> 16) & 0xFF;
            int g = (rgb >> 8) & 0xFF;
            int b = rgb & 0xFF;
            return (b << 16) | (g << 8) | r;
        }

        private static string HighlightIndexToName(int idx)
        {
            switch (idx)
            {
                case 0: return "none";
                case 7: return "yellow";
                case 4: return "green";
                case 3: return "turquoise";
                case 5: return "pink";
                case 6: return "red";
                case 2: return "blue";
                case 16: return "gray";
                default: return idx > 0 && idx != 9999999 ? "yellow" : "none";
            }
        }

        private static int NameToHighlightIndex(string name)
        {
            switch ((name ?? "yellow").ToLowerInvariant())
            {
                case "none": return 0;
                case "green": return 4;
                case "turquoise": return 3;
                case "pink": return 5;
                case "red": return 6;
                case "blue": return 2;
                case "gray": return 16;
                default: return 7;
            }
        }

        private static Dictionary<string, object> ReadRunMeta(dynamic rng, int start, int end)
        {
            bool bold = false, italic = false, underline = false, sup = false, sub = false;
            string color = "AUTO", highlight = "none", fontName = "";
            double fontSize = 0;

            try { int v = Convert.ToInt32(rng.Font.Bold); bold = v != 0 && v != 9999999; } catch { }
            try { int v = Convert.ToInt32(rng.Font.Italic); italic = v != 0 && v != 9999999; } catch { }
            try { int v = Convert.ToInt32(rng.Font.Underline); underline = v != 0 && v != 9999999; } catch { }
            try { int v = Convert.ToInt32(rng.Font.Superscript); sup = v != 0 && v != 9999999; } catch { }
            try { int v = Convert.ToInt32(rng.Font.Subscript); sub = v != 0 && v != 9999999; } catch { }
            try { color = WordColorToHex(Convert.ToInt32(rng.Font.Color)); } catch { }
            try { highlight = HighlightIndexToName(Convert.ToInt32(rng.HighlightColorIndex)); } catch { }
            try { fontName = Convert.ToString(rng.Font.Name) ?? ""; } catch { }
            try
            {
                double sz = Convert.ToDouble(rng.Font.Size);
                if (sz > 0 && sz < 10000) fontSize = sz;
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "start", start },
                { "end", end },
                { "bold", bold },
                { "italic", italic },
                { "underline", underline },
                { "superscript", sup },
                { "subscript", sub },
                { "color", color },
                { "highlight", highlight },
                { "fontName", fontName },
                { "fontSize", fontSize }
            };
        }

        private static bool IsRangeMixed(dynamic rng)
        {
            try
            {
                int b = Convert.ToInt32(rng.Font.Bold);
                int it = Convert.ToInt32(rng.Font.Italic);
                int ul = Convert.ToInt32(rng.Font.Underline);
                int c = Convert.ToInt32(rng.Font.Color);
                int hl = Convert.ToInt32(rng.HighlightColorIndex);
                int sup = Convert.ToInt32(rng.Font.Superscript);
                int sub = Convert.ToInt32(rng.Font.Subscript);
                return b == 9999999 || it == 9999999 || ul == 9999999 || c == 9999999 || hl == 9999999 || sup == 9999999 || sub == 9999999;
            }
            catch { return false; }
        }

        private static List<Dictionary<string, object>> ExtractRuns(dynamic paraRange, int textLen)
        {
            var runs = new List<Dictionary<string, object>>();
            if (textLen <= 0) return runs;

            if (!IsRangeMixed(paraRange))
            {
                runs.Add(ReadRunMeta(paraRange, 0, textLen));
                return runs;
            }

            try
            {
                // Accumulate visible-text cursor so hyperlinks/hidden fields never misalign inline <sN> tags!
                dynamic words = paraRange.Words;
                int wc = Convert.ToInt32(words.Count);
                int visPos = 0;
                for (int i = 1; i <= wc && visPos < textLen; i++)
                {
                    dynamic wRng = words.Item(i);
                    try
                    {
                        string wVis = CleanText(Convert.ToString(wRng.Text) ?? "");
                        int wLen = wVis.Length;
                        if (wLen <= 0) continue;
                        int ws = visPos;
                        int we = Math.Min(textLen, visPos + wLen);
                        visPos = we;

                        if (IsRangeMixed(wRng))
                        {
                            dynamic chars = wRng.Characters;
                            int cc = Convert.ToInt32(chars.Count);
                            int cPos = ws;
                            for (int ci = 1; ci <= cc && cPos < we; ci++)
                            {
                                dynamic cRng = chars.Item(ci);
                                try
                                {
                                    string cVis = CleanText(Convert.ToString(cRng.Text) ?? "");
                                    int cLen = cVis.Length;
                                    if (cLen <= 0) continue;
                                    int cs = cPos;
                                    int ce = Math.Min(we, cPos + cLen);
                                    cPos = ce;
                                    if (ce > cs) runs.Add(ReadRunMeta(cRng, cs, ce));
                                }
                                finally { ReleaseCom((object)cRng); }
                            }
                        }
                        else
                        {
                            runs.Add(ReadRunMeta(wRng, ws, we));
                        }
                    }
                    finally { ReleaseCom((object)wRng); }
                }
            }
            catch
            {
                runs.Add(ReadRunMeta(paraRange, 0, textLen));
            }
            return runs;
        }

        private void CollectBookmarkInfo(dynamic doc, out List<Tuple<int, int, int>> trRanges, out Dictionary<string, Tuple<int, int, int>> origRanges, out HashSet<string> existingTrIds)
        {
            trRanges = new List<Tuple<int, int, int>>();
            origRanges = new Dictionary<string, Tuple<int, int, int>>();
            existingTrIds = new HashSet<string>();

            try
            {
                bool prevShow = false;
                try { prevShow = Convert.ToBoolean(doc.Bookmarks.ShowHidden); doc.Bookmarks.ShowHidden = true; } catch { }
                try
                {
                    int bCount = Convert.ToInt32(doc.Bookmarks.Count);
                    for (int i = 1; i <= bCount; i++)
                    {
                        dynamic bm = doc.Bookmarks.Item(i);
                        try
                        {
                            string name = Convert.ToString(bm.Name) ?? "";
                            if (!name.StartsWith(OrigPrefix) && !name.StartsWith(TrPrefix)) continue;
                            dynamic r = bm.Range;
                            try
                            {
                                int st = Convert.ToInt32(r.StoryType);
                                int s = Convert.ToInt32(r.Start);
                                int e = Convert.ToInt32(r.End);
                                if (name.StartsWith(TrPrefix))
                                {
                                    trRanges.Add(Tuple.Create(st, s, e));
                                    existingTrIds.Add(name.Substring(TrPrefix.Length));
                                }
                                else if (name.StartsWith(OrigPrefix))
                                {
                                    origRanges[name.Substring(OrigPrefix.Length)] = Tuple.Create(st, s, e);
                                }
                            }
                            finally { ReleaseCom((object)r); }
                        }
                        finally { ReleaseCom((object)bm); }
                    }
                }
                finally
                {
                    try { doc.Bookmarks.ShowHidden = prevShow; } catch { }
                }
            }
            catch { }
        }

        private static bool IsParagraphInTrRange(dynamic rng, List<Tuple<int, int, int>> trRanges)
        {
            if (trRanges.Count == 0) return false;
            try
            {
                int st = Convert.ToInt32(rng.StoryType);
                int s = Convert.ToInt32(rng.Start);
                int e = Convert.ToInt32(rng.End);
                foreach (var tr in trRanges)
                {
                    if (tr.Item1 == st && s >= tr.Item2 && s < tr.Item3 && e <= tr.Item3 + 2)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool HasExistingTranslation(dynamic rng, Dictionary<string, Tuple<int, int, int>> origRanges, HashSet<string> existingTrIds)
        {
            if (origRanges.Count == 0) return false;
            try
            {
                int st = Convert.ToInt32(rng.StoryType);
                int s = Convert.ToInt32(rng.Start);
                foreach (var kv in origRanges)
                {
                    if (!existingTrIds.Contains(kv.Key)) continue;
                    var o = kv.Value;
                    if (o.Item1 == st && Math.Abs(o.Item2 - s) <= 1)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private void AddUnit(
            List<Dictionary<string, object>> list,
            string id,
            string storyType,
            string label,
            dynamic rng,
            bool incRuns,
            List<Tuple<int, int, int>> trRanges,
            Dictionary<string, Tuple<int, int, int>> origRanges,
            HashSet<string> existingTrIds)
        {
            if (IsParagraphInTrRange(rng, trRanges)) return;

            string raw;
            try { raw = Convert.ToString(rng.Text) ?? ""; }
            catch { return; }
            string text = CleanText(raw);
            if (string.IsNullOrEmpty(text)) return;

            id = _scanGeneration + "_" + id;
            _unitRanges[id] = rng.Duplicate;
            _unitSources[id] = raw;

            list.Add(new Dictionary<string, object>
            {
                { "id", id },
                { "storyType", storyType },
                { "locationLabel", label },
                { "text", text },
                { "alreadyTranslated", HasExistingTranslation(rng, origRanges, existingTrIds) },
                { "runs", incRuns ? ExtractRuns(rng, text.Length) : new List<Dictionary<string, object>>() }
            });
        }

        private void ScanShapeUnits(
            dynamic shapes,
            List<Dictionary<string, object>> units,
            bool incRuns,
            List<Tuple<int, int, int>> trRanges,
            Dictionary<string, Tuple<int, int, int>> origRanges,
            HashSet<string> existingTrIds,
            ref int shapeCounter)
        {
            if (shapes == null) return;
            int shc = 0;
            try { shc = Convert.ToInt32(shapes.Count); } catch { return; }
            for (int s = 1; s <= shc; s++)
            {
                dynamic shp = null;
                try
                {
                    shp = shapes.Item(s);
                    int shType = 0;
                    try { shType = Convert.ToInt32(shp.Type); } catch { }
                    if (shType == 6)
                    {
                        try { ScanShapeUnits(shp.GroupItems, units, incRuns, trRanges, origRanges, existingTrIds, ref shapeCounter); } catch { }
                        continue;
                    }
                    if (shType == 20)
                    {
                        try { ScanShapeUnits(shp.CanvasItems, units, incRuns, trRanges, origRanges, existingTrIds, ref shapeCounter); } catch { }
                        continue;
                    }
                    if (Convert.ToInt32(shp.TextFrame.HasText) != 0)
                    {
                        shapeCounter++;
                        int idxNum = shapeCounter;
                        dynamic tr = shp.TextFrame.TextRange;
                        try
                        {
                            int pc = Convert.ToInt32(tr.Paragraphs.Count);
                            for (int pi = 1; pi <= pc; pi++)
                            {
                                dynamic pr = tr.Paragraphs.Item(pi).Range;
                                try
                                {
                                    AddUnit(units, string.Format("tb_{0}_{1}", idxNum, pi), "textbox", "文本框 #" + idxNum, pr, incRuns, trRanges, origRanges, existingTrIds);
                                }
                                finally { ReleaseCom((object)pr); }
                            }
                        }
                        finally { ReleaseCom((object)tr); }
                    }
                }
                catch { }
                finally { ReleaseCom((object)shp); }
            }
        }

        internal object ScanUnits(Dictionary<string, object> p, DocumentIdentity expected = null, CancellationToken token = default(CancellationToken))
        {
            if (_scanning) throw new InvalidOperationException("正在扫描文档，请稍后重试。 / A scan is already in progress.");
            _scanning = true;
            try
            {
                // Even a rejected rescan expires all previously issued unit IDs.
                DisposeCachedRanges();
                _scanGeneration++;
                token.ThrowIfCancellationRequested();
                object doc = GetActiveDocument();
                if (expected == null) expected = new DocumentIdentity(doc);
                else RequireDocument(expected, doc);
                EnsureWritableDocument(doc);
                var result = CollectUnits(p, doc, expected, token);
                // Selection belongs to the application and can change during a COM call.
                RequireDocument(expected, GetActiveDocument());
                token.ThrowIfCancellationRequested();
                _scannedDocument = expected;
                return result;
            }
            finally
            {
                if (_scannedDocument == null) DisposeCachedRanges();
                _scanning = false;
            }
        }

        private object CollectUnits(Dictionary<string, object> p, dynamic doc, DocumentIdentity expected, CancellationToken token)
        {
            List<Tuple<int, int, int>> trRanges;
            Dictionary<string, Tuple<int, int, int>> origRanges;
            HashSet<string> existingTrIds;
            CollectBookmarkInfo(doc, out trRanges, out origRanges, out existingTrIds);

            var units = new List<Dictionary<string, object>>();
            bool selOnly = GetBool(p, "selectionOnly", false);
            bool incBody = GetBool(p, "body", true);
            bool incTables = GetBool(p, "tables", true);
            bool incHeaders = GetBool(p, "headers", false);
            bool incFooters = GetBool(p, "footers", false);
            bool incTextBoxes = GetBool(p, "textBoxes", true);
            bool incFootnotes = GetBool(p, "footnotes", false);
            bool incRuns = GetBool(p, "includeRuns", true);

            if (selOnly)
            {
                dynamic sel = _app.Selection;
                token.ThrowIfCancellationRequested();
                RequireDocument(expected, GetActiveDocument());
                int selType = 0;
                try { selType = Convert.ToInt32(sel.Type); } catch { }
                if (selType == 7 || selType == 8)
                {
                    try
                    {
                        dynamic sr = sel.ShapeRange.Item(1);
                        if (Convert.ToInt32(sr.TextFrame.HasText) != 0)
                        {
                            dynamic tr = sr.TextFrame.TextRange;
                            int pc2 = Convert.ToInt32(tr.Paragraphs.Count);
                            for (int i = 1; i <= pc2; i++)
                            {
                                dynamic pr = tr.Paragraphs.Item(i).Range;
                                try { AddUnit(units, "sel_" + i, "selection", "选区 P" + i, pr, incRuns, trRanges, origRanges, existingTrIds); }
                                finally { ReleaseCom((object)pr); }
                            }
                            return new Dictionary<string, object> { { "units", units } };
                        }
                    }
                    catch { }
                    throw new InvalidOperationException("当前选中的是图形/图片对象，请先选中要翻译的文字段落。 / Selection is a non-text object.");
                }
                int pc = Convert.ToInt32(sel.Paragraphs.Count);
                for (int i = 1; i <= pc; i++)
                {
                    token.ThrowIfCancellationRequested();
                    dynamic pr = sel.Paragraphs.Item(i).Range;
                    try { AddUnit(units, "sel_" + i, "selection", "选区 P" + i, pr, incRuns, trRanges, origRanges, existingTrIds); }
                    finally { ReleaseCom((object)pr); }
                }
                return new Dictionary<string, object> { { "units", units } };
            }

            if (incBody)
            {
                int pc = Convert.ToInt32(doc.Paragraphs.Count);
                int idx = 0;
                for (int i = 1; i <= pc; i++)
                {
                    token.ThrowIfCancellationRequested();
                    dynamic pr = doc.Paragraphs.Item(i).Range;
                    try
                    {
                        bool inTable = false;
                        try { inTable = Convert.ToBoolean(pr.Information(12)); } catch { }
                        if (inTable) continue;
                        idx++;
                        AddUnit(units, "body_" + i, "body", "正文 P" + idx, pr, incRuns, trRanges, origRanges, existingTrIds);
                    }
                    finally { ReleaseCom((object)pr); }
                }
            }

            if (incTables)
            {
                int tc = 0;
                try { tc = Convert.ToInt32(doc.Tables.Count); } catch { }
                for (int t = 1; t <= tc; t++)
                {
                    token.ThrowIfCancellationRequested();
                    dynamic tbl = null;
                    try
                    {
                        tbl = doc.Tables.Item(t);
                        dynamic cells = tbl.Range.Cells;
                        int cellCount = Convert.ToInt32(cells.Count);
                        for (int ci = 1; ci <= cellCount; ci++)
                        {
                            if (token.IsCancellationRequested) break;
                            dynamic cell = null;
                            try
                            {
                                cell = cells.Item(ci);
                                int r = 0, c = 0;
                                try { r = Convert.ToInt32(cell.RowIndex); c = Convert.ToInt32(cell.ColumnIndex); } catch { }
                                int cpc = Convert.ToInt32(cell.Range.Paragraphs.Count);
                                for (int cp = 1; cp <= cpc; cp++)
                                {
                                    dynamic pr = cell.Range.Paragraphs.Item(cp).Range;
                                    try
                                    {
                                        AddUnit(units, string.Format("tbl_{0}_{1}_{2}_{3}_{4}", t, ci, r, c, cp), "table",
                                            string.Format("表{0} R{1}C{2}", t, r, c), pr, incRuns, trRanges, origRanges, existingTrIds);
                                    }
                                    finally { ReleaseCom((object)pr); }
                                }
                            }
                            catch { }
                            finally { ReleaseCom((object)cell); }
                        }
                    }
                    catch { }
                    finally { ReleaseCom((object)tbl); }
                }
            }

            if (incHeaders || incFooters)
            {
                try
                {
                    int sc = Convert.ToInt32(doc.Sections.Count);
                    for (int s = 1; s <= sc; s++)
                    {
                        dynamic sec = doc.Sections.Item(s);
                        try
                        {
                            for (int hi = 1; hi <= 3; hi++)
                            {
                                if (incHeaders)
                                {
                                    try
                                    {
                                        dynamic h = sec.Headers.Item(hi);
                                        if (Convert.ToBoolean(h.Exists) && (s == 1 || !Convert.ToBoolean(h.LinkToPrevious)))
                                        {
                                            int pc = Convert.ToInt32(h.Range.Paragraphs.Count);
                                            for (int pi = 1; pi <= pc; pi++)
                                            {
                                                dynamic pr = h.Range.Paragraphs.Item(pi).Range;
                                                try { AddUnit(units, string.Format("hdr_{0}_{1}_{2}", s, hi, pi), "header", "页眉 S" + s, pr, incRuns, trRanges, origRanges, existingTrIds); }
                                                finally { ReleaseCom((object)pr); }
                                            }
                                        }
                                    }
                                    catch { }
                                }
                                if (incFooters)
                                {
                                    try
                                    {
                                        dynamic f = sec.Footers.Item(hi);
                                        if (Convert.ToBoolean(f.Exists) && (s == 1 || !Convert.ToBoolean(f.LinkToPrevious)))
                                        {
                                            int pc = Convert.ToInt32(f.Range.Paragraphs.Count);
                                            for (int pi = 1; pi <= pc; pi++)
                                            {
                                                dynamic pr = f.Range.Paragraphs.Item(pi).Range;
                                                try { AddUnit(units, string.Format("ftr_{0}_{1}_{2}", s, hi, pi), "footer", "页脚 S" + s, pr, incRuns, trRanges, origRanges, existingTrIds); }
                                                finally { ReleaseCom((object)pr); }
                                            }
                                        }
                                    }
                                    catch { }
                                }
                            }
                        }
                        finally { ReleaseCom((object)sec); }
                    }
                }
                catch { }
            }

            if (incTextBoxes)
            {
                int shCounter = 0;
                try { ScanShapeUnits(doc.Shapes, units, incRuns, trRanges, origRanges, existingTrIds, ref shCounter); } catch { }
            }

            if (incFootnotes)
            {
                try
                {
                    int fnc = Convert.ToInt32(doc.Footnotes.Count);
                    for (int f = 1; f <= fnc; f++)
                    {
                        dynamic fn = doc.Footnotes.Item(f);
                        try
                        {
                            int pc = Convert.ToInt32(fn.Range.Paragraphs.Count);
                            for (int pi = 1; pi <= pc; pi++)
                            {
                                dynamic pr = fn.Range.Paragraphs.Item(pi).Range;
                                try { AddUnit(units, string.Format("fn_{0}_{1}", f, pi), "footnote", "脚注 #" + f, pr, incRuns, trRanges, origRanges, existingTrIds); }
                                finally { ReleaseCom((object)pr); }
                            }
                        }
                        finally { ReleaseCom((object)fn); }
                    }
                }
                catch { }
                try
                {
                    int enc = Convert.ToInt32(doc.Endnotes.Count);
                    for (int e = 1; e <= enc; e++)
                    {
                        dynamic en = doc.Endnotes.Item(e);
                        try
                        {
                            int pc = Convert.ToInt32(en.Range.Paragraphs.Count);
                            for (int pi = 1; pi <= pc; pi++)
                            {
                                dynamic pr = en.Range.Paragraphs.Item(pi).Range;
                                try { AddUnit(units, string.Format("en_{0}_{1}", e, pi), "endnote", "尾注 #" + e, pr, incRuns, trRanges, origRanges, existingTrIds); }
                                finally { ReleaseCom((object)pr); }
                            }
                        }
                        finally { ReleaseCom((object)en); }
                    }
                }
                catch { }
            }

            return new Dictionary<string, object> { { "units", units } };
        }

        private class ParaFormatSnapshot
        {
            public string FontName = "";
            public string FontNameFarEast = "";
            public string FontNameAscii = "";
            public float FontSize = -1;
            public int Bold = 9999999;
            public int Italic = 9999999;
            public int Underline = 9999999;
            public int Color = 9999999;
            public int Alignment = -1;
            public float LeftIndent = 0;
            public float RightIndent = 0;
            public float FirstLineIndent = 0;
            public int LineSpacingRule = 0;
            public float LineSpacing = 0;
            public float SpaceBefore = 0;
            public float SpaceAfter = 0;
            public bool HadList = false;
            public int OutlineLevel = 10;
        }

        private static ParaFormatSnapshot CaptureParaFormat(dynamic rng)
        {
            var s = new ParaFormatSnapshot();
            dynamic sample = null;
            try
            {
                sample = rng;
                try { if (Convert.ToInt32(rng.Characters.Count) > 0) sample = rng.Characters.Item(1); } catch { }

                try { s.FontName = Convert.ToString(sample.Font.Name) ?? ""; } catch { }
                try { s.FontNameFarEast = Convert.ToString(sample.Font.NameFarEast) ?? ""; } catch { }
                try { s.FontNameAscii = Convert.ToString(sample.Font.NameAscii) ?? ""; } catch { }
                try
                {
                    float sz = Convert.ToSingle(sample.Font.Size);
                    if (sz > 0 && sz < 1000) s.FontSize = sz;
                }
                catch { }

                try { int b = Convert.ToInt32(rng.Font.Bold); if (b != 9999999) s.Bold = b; } catch { }
                try { int it = Convert.ToInt32(rng.Font.Italic); if (it != 9999999) s.Italic = it; } catch { }
                try { int ul = Convert.ToInt32(rng.Font.Underline); if (ul != 9999999) s.Underline = ul; } catch { }
                try { int col = Convert.ToInt32(rng.Font.Color); if (col != 9999999) s.Color = col; } catch { }

                try { s.Alignment = Convert.ToInt32(rng.ParagraphFormat.Alignment); } catch { }
                try { s.LeftIndent = Convert.ToSingle(rng.ParagraphFormat.LeftIndent); } catch { }
                try { s.RightIndent = Convert.ToSingle(rng.ParagraphFormat.RightIndent); } catch { }
                try { s.FirstLineIndent = Convert.ToSingle(rng.ParagraphFormat.FirstLineIndent); } catch { }
                try { s.LineSpacingRule = Convert.ToInt32(rng.ParagraphFormat.LineSpacingRule); } catch { }
                try { s.LineSpacing = Convert.ToSingle(rng.ParagraphFormat.LineSpacing); } catch { }
                try { s.SpaceBefore = Convert.ToSingle(rng.ParagraphFormat.SpaceBefore); } catch { }
                try { s.SpaceAfter = Convert.ToSingle(rng.ParagraphFormat.SpaceAfter); } catch { }
                try { s.HadList = Convert.ToInt32(rng.ListFormat.ListType) != 0; } catch { }
                try { s.OutlineLevel = Convert.ToInt32(rng.ParagraphFormat.OutlineLevel); } catch { }
            }
            catch { }
            finally
            {
                if (!object.ReferenceEquals(sample, rng)) ReleaseCom((object)sample);
            }
            return s;
        }

        private static void ApplyParaFormat(dynamic trTextRng, dynamic trParaRng, ParaFormatSnapshot s, bool stripNumbering)
        {
            if (stripNumbering)
            {
                try
                {
                    if (Convert.ToInt32(trParaRng.ListFormat.ListType) != 0)
                        trParaRng.ListFormat.RemoveNumbers();
                }
                catch { }
                try
                {
                    if (s.OutlineLevel < 10)
                        trParaRng.ParagraphFormat.OutlineLevel = 10;
                }
                catch { }
            }

            try { if (!string.IsNullOrEmpty(s.FontName)) trTextRng.Font.Name = s.FontName; } catch { }
            try { if (!string.IsNullOrEmpty(s.FontNameFarEast)) trTextRng.Font.NameFarEast = s.FontNameFarEast; } catch { }
            try { if (!string.IsNullOrEmpty(s.FontNameAscii)) trTextRng.Font.NameAscii = s.FontNameAscii; } catch { }
            try { if (s.FontSize > 0) trTextRng.Font.Size = s.FontSize; } catch { }
            try { if (s.Bold != 9999999) trTextRng.Font.Bold = s.Bold; } catch { }
            try { if (s.Italic != 9999999) trTextRng.Font.Italic = s.Italic; } catch { }
            try { if (s.Underline != 9999999) trTextRng.Font.Underline = s.Underline; } catch { }
            try { if (s.Color != 9999999) trTextRng.Font.Color = s.Color; } catch { }

            try { if (s.Alignment >= 0) trParaRng.ParagraphFormat.Alignment = s.Alignment; } catch { }
            try { trParaRng.ParagraphFormat.LeftIndent = s.LeftIndent; } catch { }
            try { trParaRng.ParagraphFormat.RightIndent = s.RightIndent; } catch { }
            try { trParaRng.ParagraphFormat.FirstLineIndent = s.HadList ? 0 : s.FirstLineIndent; } catch { }
            try { trParaRng.ParagraphFormat.LineSpacingRule = s.LineSpacingRule; } catch { }
            try { if (s.LineSpacing > 0 && s.LineSpacing < 1000) trParaRng.ParagraphFormat.LineSpacing = s.LineSpacing; } catch { }
            try { if (s.SpaceBefore >= 0 && s.SpaceBefore < 1000) trParaRng.ParagraphFormat.SpaceBefore = s.SpaceBefore; } catch { }
            try { if (s.SpaceAfter >= 0 && s.SpaceAfter < 1000) trParaRng.ParagraphFormat.SpaceAfter = s.SpaceAfter; } catch { }
        }

        private static void ApplyInlineSpans(dynamic trTextRng, IEnumerable styledSpans, Dictionary<string, object> baseStyle, string visualStyle, int textLen)
        {
            if (styledSpans == null) return;
            bool baseBold = baseStyle != null && GetBool(baseStyle, "bold", false);
            bool baseItalic = baseStyle != null && GetBool(baseStyle, "italic", false);
            bool baseUnderline = baseStyle != null && GetBool(baseStyle, "underline", false);

            int baseStart = Convert.ToInt32(trTextRng.Start);
            foreach (object obj in styledSpans)
            {
                var sp = obj as Dictionary<string, object>;
                if (sp == null) continue;
                int s = GetInt(sp, "start");
                int e = GetInt(sp, "end");
                if (s < 0) s = 0;
                if (e > textLen) e = textLen;
                if (e <= s) continue;
                var style = sp.ContainsKey("style") ? sp["style"] as Dictionary<string, object> : null;
                if (style == null) continue;

                dynamic sub = null;
                try
                {
                    sub = trTextRng.Duplicate;
                    sub.SetRange(baseStart + s, baseStart + e);
                    bool b = GetBool(style, "bold", false);
                    bool it = GetBool(style, "italic", false);
                    bool ul = GetBool(style, "underline", false);
                    if (b) sub.Font.Bold = 1; else if (baseBold) sub.Font.Bold = 0;
                    if (it) sub.Font.Italic = 1; else if (baseItalic) sub.Font.Italic = 0;
                    if (ul) sub.Font.Underline = 1; else if (baseUnderline) sub.Font.Underline = 0;
                    if (GetBool(style, "superscript", false)) sub.Font.Superscript = 1;
                    if (GetBool(style, "subscript", false)) sub.Font.Subscript = 1;
                    string col = GetStr(style, "color");
                    if (!string.IsNullOrEmpty(col) && col != "AUTO")
                    {
                        sub.Font.Color = HexToWordColor(col);
                    }
                    string hl = GetStr(style, "highlight", "none");
                    if (visualStyle != "highlight" && !string.IsNullOrEmpty(hl) && hl != "none")
                    {
                        sub.HighlightColorIndex = NameToHighlightIndex(hl);
                    }
                }
                catch { }
                finally { ReleaseCom((object)sub); }
            }
        }

        internal object BeginUndoGroup(string label, TranslationBatch batch = null)
        {
            object record = null;
            if (_undoRecord == null)
            {
                try { record = _app.UndoRecord; } catch { }
            }
            // Both the property getter and StartCustomRecord can run another
            // pane's callbacks. Claim the record before starting it, and never
            // overwrite a newer owner when this call returns.
            if (record != null && _undoRecord == null && (batch == null || batch.HasCurrentScan))
            {
                _undoRecord = record;
                _undoBatch = batch;
                try { ((dynamic)record).StartCustomRecord(label); }
                catch { if (_undoBatch == batch) { _undoRecord = null; _undoBatch = null; } }
            }
            return new Dictionary<string, object> { { "ok", true } };
        }

        internal object EndUndoGroup(TranslationBatch batch = null)
        {
            if (_undoRecord != null && _undoBatch == batch)
            {
                object record = _undoRecord;
                _undoRecord = null;
                _undoBatch = null;
                try { ((dynamic)record).EndCustomRecord(); } catch { }
            }
            return new Dictionary<string, object> { { "ok", true } };
        }

        private object SelectUnit(Dictionary<string, object> p)
        {
            string unitId = GetStr(p, "unitId");
            dynamic rng = null;
            if (string.IsNullOrEmpty(unitId) || !_unitRanges.TryGetValue(unitId, out rng) || rng == null)
                return new Dictionary<string, object> { { "ok", false } };
            try
            {
                var scanned = _scannedDocument;
                if (scanned == null || !scanned.Matches(GetActiveDocument()))
                    return new Dictionary<string, object> { { "ok", false } };
                int storyType = 1;
                try { storyType = Convert.ToInt32(rng.StoryType); } catch { }
                if (storyType >= 6 && storyType <= 11)
                {
                    try { _app.ActiveWindow.View.SeekView = (storyType == 6 || storyType == 7 || storyType == 10) ? 9 : 10; } catch { }
                }
                if (!scanned.Matches(GetActiveDocument()) || !_unitRanges.ContainsKey(unitId))
                    return new Dictionary<string, object> { { "ok", false } };
                rng.Select();
                _app.ActiveWindow.ScrollIntoView(rng, true);
                return new Dictionary<string, object> { { "ok", true } };
            }
            catch (Exception ex)
            {
                DiagLog.Warn("WordTranslateAdapter", "SelectUnit failed: " + ex.Message);
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
        }

        // MoveEnd can consume a CR + cell marker in one or two steps. Confirm
        // the resulting text instead of assuming text length equals range length.
        private static void TrimRangeEnd(dynamic range, string raw)
        {
            const string message = "无法确认单元格或段落边界，未写入 / Cannot safely determine paragraph or cell boundaries.";
            bool pair = raw.EndsWith("\r\x07", StringComparison.Ordinal);
            int count = pair ? 2 : (raw.EndsWith("\r", StringComparison.Ordinal) || raw.EndsWith("\x07", StringComparison.Ordinal) ? 1 : 0);
            string expected = raw.Substring(0, raw.Length - count);
            if (expected.Length == 0 || expected.IndexOf('\x07') >= 0) throw new InvalidOperationException(message);
            if (count == 0) return;
            int before = Convert.ToInt32(range.End);
            range.MoveEnd(1, -1);
            if (pair && Convert.ToString(range.Text) == expected + "\r") range.MoveEnd(1, -1);
            int end = Convert.ToInt32(range.End);
            if (Convert.ToString(range.Text) != expected || end >= before || end <= Convert.ToInt32(range.Start))
                throw new InvalidOperationException(message);
        }

        internal object ApplyTranslation(Dictionary<string, object> p, CancellationToken token = default(CancellationToken), TranslationBatch batch = null)
        {
            token.ThrowIfCancellationRequested();
            dynamic doc = batch == null ? (object)GetActiveDocument() : batch.CurrentDocument();
            EnsureWritableDocument(doc);
            string unitId = GetStr(p, "unitId");
            var payload = p != null && p.ContainsKey("payload") ? p["payload"] as Dictionary<string, object> : null;
            if (string.IsNullOrEmpty(unitId) || payload == null)
                return new Dictionary<string, object> { { "ok", false } };

            dynamic origRng;
            if (!_unitRanges.TryGetValue(unitId, out origRng) || origRng == null)
                return new Dictionary<string, object> { { "ok", false } };

            var scanned = _scannedDocument;
            RequireDocument(scanned, (object)doc);

            // Normalize CRLF, bare CR, and LF -> vertical tab (\v) so paragraph bookmarks are never split unexpectedly
            string translatedText = GetStr(payload, "translatedText").Replace("\r\n", "\v").Replace("\r", "\v").Replace("\n", "\v");
            if (string.IsNullOrWhiteSpace(translatedText))
                return new Dictionary<string, object> { { "ok", false } };

            string placement = GetStr(payload, "placement", "below");
            string visualStyle = GetStr(payload, "visualStyle", "inherit");
            string transColor = GetStr(payload, "translationColor", "#1D4ED8");
            string hlColor = GetStr(payload, "highlightColor", "yellow");
            bool stripNumbering = GetBool(payload, "stripNumbering", true);
            var styledSpans = payload.ContainsKey("styledSpans") ? payload["styledSpans"] as IEnumerable : null;
            var baseStyle = payload.ContainsKey("baseStyle") ? payload["baseStyle"] as Dictionary<string, object> : null;

            ParaFormatSnapshot fmt = CaptureParaFormat(origRng);
            string rawOrig = Convert.ToString(origRng.Text) ?? "";
            string source;
            if (!_unitSources.TryGetValue(unitId, out source) || rawOrig != source)
                throw new InvalidOperationException("原文已修改，请重新扫描 / Source changed. Rescan document.");
            bool isCellEnd = rawOrig.EndsWith("\x07", StringComparison.Ordinal);
            int origStart = Convert.ToInt32(origRng.Start);
            int origEnd = Convert.ToInt32(origRng.End);

            // Probe Range.End BEFORE opening UndoRecord so neither hyperlinks nor 1/2-unit cell marks ever split mid-paragraph
            int insertPos = origEnd;
            if (rawOrig.IndexOf('\x07') >= 0 || rawOrig.EndsWith("\r", StringComparison.Ordinal))
            {
                dynamic endProbe = null;
                try
                {
                    endProbe = origRng.Duplicate;
                    TrimRangeEnd(endProbe, rawOrig);
                    insertPos = Convert.ToInt32(endProbe.End);
                }
                finally { ReleaseCom((object)endProbe); }
            }
            if (insertPos < origStart) insertPos = origStart;
            int origSpanLen = insertPos - origStart;
            string tagId = Guid.NewGuid().ToString("N").Substring(0, 10);

            // Calls to Word/WPS (including SetRange and suspending revisions) can
            // re-enter the pane. Check again immediately before the first mutation.
            Action checkWrite = () =>
            {
                token.ThrowIfCancellationRequested();
                EnsureWritableDocument(doc);
                if (!_unitRanges.ContainsKey(unitId) || Convert.ToString(origRng.Text) != source ||
                    Convert.ToInt32(origRng.Start) != origStart || Convert.ToInt32(origRng.End) != origEnd)
                    throw new InvalidOperationException("原文已修改，请重新扫描 / Source changed. Rescan document.");
                if (batch == null) RequireDocument(scanned, GetActiveDocument());
                else batch.CurrentDocument();
                token.ThrowIfCancellationRequested();
            };

            bool prevUpdate = true;
            bool prevTrack = false;
            bool undoStarted = false;
            try { prevUpdate = Convert.ToBoolean(_app.ScreenUpdating); _app.ScreenUpdating = false; } catch { }
            // WPS can put the revision toggle on its own undo step. Keep both
            // disabling and restoring tracking within the same record as the text.
            try { if (_undoRecord == null) { _app.UndoRecord.StartCustomRecord("文档翻译"); undoStarted = true; } } catch { }
            try { prevTrack = Convert.ToBoolean(doc.TrackRevisions); if (prevTrack) doc.TrackRevisions = false; } catch { }

            try
            {
                if (placement == "replace")
                {
                    dynamic targetRng = origRng.Duplicate;
                    try
                    {
                        targetRng.SetRange(origStart, insertPos);
                        checkWrite();
                        targetRng.Text = translatedText;
                        if (visualStyle == "color") { try { targetRng.Font.Color = HexToWordColor(transColor); } catch { } }
                        else if (visualStyle == "highlight") { try { targetRng.HighlightColorIndex = NameToHighlightIndex(hlColor); } catch { } }
                        ApplyInlineSpans(targetRng, styledSpans, baseStyle, visualStyle, translatedText.Length);
                    }
                    finally { ReleaseCom((object)targetRng); }
                    return new Dictionary<string, object> { { "ok", true } };
                }

                if (placement == "above")
                {
                    dynamic insRng = origRng.Duplicate;
                    dynamic trTextRng = null, trParaRng = null, newOrigRng = null;
                    try
                    {
                        insRng.SetRange(origStart, origStart);
                        checkWrite();
                        insRng.Text = translatedText + "\r";

                        trTextRng = origRng.Duplicate;
                        trTextRng.SetRange(origStart, origStart + translatedText.Length);
                        trParaRng = origRng.Duplicate;
                        trParaRng.SetRange(origStart, origStart + translatedText.Length + 1);

                        ApplyParaFormat(trTextRng, trParaRng, fmt, stripNumbering);
                        if (visualStyle == "color") { try { trTextRng.Font.Color = HexToWordColor(transColor); } catch { } }
                        else if (visualStyle == "highlight") { try { trTextRng.HighlightColorIndex = NameToHighlightIndex(hlColor); } catch { } }
                        ApplyInlineSpans(trTextRng, styledSpans, baseStyle, visualStyle, translatedText.Length);

                        int newOrigStart = origStart + translatedText.Length + 1;
                        newOrigRng = origRng.Duplicate;
                        newOrigRng.SetRange(newOrigStart, newOrigStart + origSpanLen + (isCellEnd ? 0 : 1));
                        try { doc.Bookmarks.Add(TrPrefix + tagId, trParaRng); } catch (Exception bEx) { DiagLog.Warn("Bookmarks", "Add TR(above) failed: " + bEx.Message); }
                        try { doc.Bookmarks.Add(OrigPrefix + tagId, newOrigRng); } catch (Exception bEx) { DiagLog.Warn("Bookmarks", "Add ORIG(above) failed: " + bEx.Message); }
                    }
                    finally
                    {
                        ReleaseCom((object)insRng); ReleaseCom((object)trTextRng); ReleaseCom((object)trParaRng); ReleaseCom((object)newOrigRng);
                    }
                    return new Dictionary<string, object> { { "ok", true } };
                }

                // Default placement: "below"
                dynamic belowIns = origRng.Duplicate;
                dynamic trTxtRng = null, trFullRng = null, origTrackRng = null;
                try
                {
                    belowIns.SetRange(insertPos, insertPos);
                    checkWrite();
                    belowIns.Text = "\r" + translatedText;

                    int trTextStart = insertPos + 1;
                    int trTextEnd = trTextStart + translatedText.Length;

                    trTxtRng = origRng.Duplicate;
                    trTxtRng.SetRange(trTextStart, trTextEnd);
                    trFullRng = origRng.Duplicate;
                    trFullRng.SetRange(trTextStart, trTextEnd + (isCellEnd ? 0 : 1));

                    ApplyParaFormat(trTxtRng, trFullRng, fmt, stripNumbering);
                    if (visualStyle == "color") { try { trTxtRng.Font.Color = HexToWordColor(transColor); } catch { } }
                    else if (visualStyle == "highlight") { try { trTxtRng.HighlightColorIndex = NameToHighlightIndex(hlColor); } catch { } }
                    ApplyInlineSpans(trTxtRng, styledSpans, baseStyle, visualStyle, translatedText.Length);

                    origTrackRng = origRng.Duplicate;
                    origTrackRng.SetRange(origStart, insertPos + 1);

                    try { doc.Bookmarks.Add(OrigPrefix + tagId, origTrackRng); } catch (Exception bEx) { DiagLog.Warn("Bookmarks", "Add ORIG(below) failed: " + bEx.Message); }
                    try { doc.Bookmarks.Add(TrPrefix + tagId, trFullRng); } catch (Exception bEx) { DiagLog.Warn("Bookmarks", "Add TR(below) failed: " + bEx.Message); }
                }
                finally
                {
                    ReleaseCom((object)belowIns); ReleaseCom((object)trTxtRng); ReleaseCom((object)trFullRng); ReleaseCom((object)origTrackRng);
                }
            }
            finally
            {
                if (prevTrack) { try { doc.TrackRevisions = true; } catch { } }
                if (undoStarted) { try { _app.UndoRecord.EndCustomRecord(); } catch { } }
                try { _app.ScreenUpdating = prevUpdate; } catch { }
            }

            return new Dictionary<string, object> { { "ok", true } };
        }

        private List<KeyValuePair<string, int>> GetTrackedBookmarkEntries(object docObj, string prefix)
        {
            dynamic doc = docObj;
            var found = new List<KeyValuePair<string, int>>();
            bool prevShow = false;
            try { prevShow = Convert.ToBoolean(doc.Bookmarks.ShowHidden); doc.Bookmarks.ShowHidden = true; } catch { }
            try
            {
                int cnt = Convert.ToInt32(doc.Bookmarks.Count);
                for (int i = 1; i <= cnt; i++)
                {
                    dynamic bm = doc.Bookmarks.Item(i);
                    try
                    {
                        string name = Convert.ToString(bm.Name) ?? "";
                        if (name.StartsWith(prefix))
                        {
                            int st = 0;
                            try { st = Convert.ToInt32(bm.Range.Start); } catch { }
                            found.Add(new KeyValuePair<string, int>(name, st));
                        }
                    }
                    finally { ReleaseCom((object)bm); }
                }
            }
            finally
            {
                try { doc.Bookmarks.ShowHidden = prevShow; } catch { }
            }
            return found;
        }

        private static int CompareEntriesDesc(KeyValuePair<string, int> a, KeyValuePair<string, int> b)
        {
            return b.Value.CompareTo(a.Value);
        }

        private HashSet<string> TrackedNames(object doc, bool requirePairs)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string prefix in new[] { OrigPrefix, TrPrefix })
                foreach (var entry in GetTrackedBookmarkEntries(doc, prefix)) names.Add(entry.Key);
            if (requirePairs)
            {
                foreach (string name in names)
                {
                    bool orig = name.StartsWith(OrigPrefix, StringComparison.Ordinal);
                    string pair = (orig ? TrPrefix : OrigPrefix) + name.Substring((orig ? OrigPrefix : TrPrefix).Length);
                    if (!names.Contains(pair)) throw BookmarkError();
                }
            }
            return names;
        }

        private static InvalidOperationException BookmarkError()
        {
            return new InvalidOperationException("原文和译文书签不完整，未导出副本。 / Incomplete translation bookmarks. Copy not saved.");
        }

        private static void SetVisibility(object docObj, IEnumerable<string> names, string mode, Action check)
        {
            dynamic doc = docObj;
            foreach (string name in names)
            {
                bool hide = name.StartsWith(OrigPrefix, StringComparison.Ordinal) ? mode == "target" : mode == "source";
                dynamic font = doc.Bookmarks.Item(name).Range.Font;
                try { check(); font.Hidden = hide ? 1 : 0; }
                finally { ReleaseCom((object)font); }
            }
            check();
        }

        private object SetViewMode(Dictionary<string, object> p)
        {
            dynamic doc = GetActiveDocument();
            var target = new DocumentIdentity((object)doc);
            Action check = () => CheckActionTarget(target, (object)doc);
            check();
            string mode = GetStr(p, "mode", "bilingual");
            int prevScroll = -1;
            bool prevUpdate = false, prevTrack = false, prevShow = false;
            object undo = null;
            dynamic pane = null, view = null;
            try
            {
                // Retain the actual window objects. Re-reading ActiveWindow
                // when restoring the scroll position could move another file.
                try { pane = _app.ActiveWindow.ActivePane; prevScroll = Convert.ToInt32(pane.VerticalPercentScrolled); } catch { }
                try { view = _app.ActiveWindow.View; } catch { }
                try { prevShow = Convert.ToBoolean(doc.Bookmarks.ShowHidden); doc.Bookmarks.ShowHidden = true; } catch { }
                var names = TrackedNames((object)doc, false);
                check();
                try { prevUpdate = Convert.ToBoolean(_app.ScreenUpdating); if (prevUpdate) _app.ScreenUpdating = false; } catch { }
                check();
                undo = StartActionUndo("文档翻译视图切换");
                check();
                try { prevTrack = Convert.ToBoolean(doc.TrackRevisions); if (prevTrack) doc.TrackRevisions = false; } catch { }
                check();
                SetVisibility((object)doc, names, mode, check);
                if (view != null)
                {
                    // ShowAll (¶) also reveals hidden text in Word.
                    if (mode != "bilingual")
                    {
                        try { view.ShowAll = false; } catch { }
                        check();
                    }
                    try { view.ShowHiddenText = false; } catch { }
                    check();
                }
            }
            finally
            {
                if (prevTrack) { try { doc.TrackRevisions = true; } catch { } }
                EndActionUndo(undo);
                try { doc.Bookmarks.ShowHidden = prevShow; } catch { }
                if (prevScroll >= 0 && IsActive(target))
                {
                    try { pane.VerticalPercentScrolled = prevScroll; } catch { }
                }
                if (prevUpdate) { try { _app.ScreenUpdating = true; } catch { } }
                ReleaseCom((object)view);
                ReleaseCom((object)pane);
            }

            return new Dictionary<string, object> { { "ok", true }, { "mode", mode } };
        }

        private class DeletePlanEntry
        {
            public string Name;
            public bool DeletePrecedingCr;
            public string Text;
            public int Start, End;
            public int? Story;
        }

        /// Pre-computes safe deletion strategy BEFORE StartCustomRecord so WPS never receives an E_FAIL mid-transaction!
        private List<DeletePlanEntry> BuildSafeDeletePlan(object docObj, string targetPrefix, string pairPrefix)
        {
            dynamic doc = docObj;
            var entries = GetTrackedBookmarkEntries((object)doc, targetPrefix);
            entries.Sort(CompareEntriesDesc);
            var plan = new List<DeletePlanEntry>(entries.Count);

            foreach (var entry in entries)
            {
                var item = new DeletePlanEntry { Name = entry.Key };
                if (!Convert.ToBoolean(doc.Bookmarks.Exists(entry.Key)))
                    throw new InvalidOperationException("书签已变化，请重新扫描 / Source changed. Rescan document.");
                dynamic bm = doc.Bookmarks.Item(entry.Key);
                dynamic rng = null;
                try
                {
                    rng = bm.Range.Duplicate;
                    string raw = Convert.ToString(rng.Text) ?? "";
                    int s = Convert.ToInt32(rng.Start);
                    int e = Convert.ToInt32(rng.End);
                    item.Text = raw;
                    item.Start = s;
                    item.End = e;
                    try { item.Story = Convert.ToInt32(rng.StoryType); } catch { }

                    bool isPlacedBeforePair = false;
                    string pairName = pairPrefix + entry.Key.Substring(targetPrefix.Length);
                    try
                    {
                        if (Convert.ToBoolean(doc.Bookmarks.Exists(pairName)))
                        {
                            int pairS = Convert.ToInt32(doc.Bookmarks.Item(pairName).Range.Start);
                            if (pairS >= e - 1) isPlacedBeforePair = true;
                        }
                    }
                    catch { }

                    if (!isPlacedBeforePair)
                    {
                        bool endsWithCr = raw.EndsWith("\r") && !raw.EndsWith("\x07");
                        int storyEnd = int.MaxValue;
                        try { storyEnd = Convert.ToInt32(rng.StoryLength); }
                        catch { try { storyEnd = Convert.ToInt32(doc.Content.End); } catch { } }
                        bool isAtStoryEnd = (e >= storyEnd);
                        if ((!endsWithCr || isAtStoryEnd) && s > 0)
                        {
                            dynamic prevCh = rng.Duplicate;
                            try
                            {
                                prevCh.SetRange(s - 1, s);
                                item.DeletePrecedingCr = Convert.ToString(prevCh.Text) == "\r";
                            }
                            catch { } // Some WPS stories cannot probe the preceding character.
                            finally { ReleaseCom((object)prevCh); }
                        }
                    }
                }
                finally { ReleaseCom((object)rng); ReleaseCom((object)bm); }
                plan.Add(item);
            }
            return plan;
        }

        private static int StoryLength(dynamic range)
        {
            try { return Convert.ToInt32(range.StoryLength); }
            catch { return 0; }
        }

        private static int ExecuteDeletePlan(object docObj, List<DeletePlanEntry> plan, Action check, bool exporting = false)
        {
            dynamic doc = docObj;
            int removed = 0;
            foreach (var item in plan)
            {
                if (!Convert.ToBoolean(doc.Bookmarks.Exists(item.Name)))
                    throw new InvalidOperationException("书签已变化，请重新扫描 / Source changed. Rescan document.");
                dynamic bm = doc.Bookmarks.Item(item.Name);
                dynamic rng = null;
                try
                {
                    rng = bm.Range.Duplicate;
                    CheckRange((object)rng, item.Start, item.End, item.Text, item.Story);
                    string expected = item.Text;
                    int start = item.Start, end = item.End;
                    if (item.DeletePrecedingCr)
                    {
                        bool trim = item.Text.EndsWith("\r", StringComparison.Ordinal);
                        start--;
                        if (trim) end--;
                        expected = "\r" + (trim ? item.Text.Substring(0, item.Text.Length - 1) : item.Text);
                        rng.SetRange(start, end);
                        CheckRange((object)rng, start, end, expected, item.Story);
                    }
                    if (exporting && (expected.Length == 0 || end <= start)) throw BookmarkError();
                    int before = exporting ? StoryLength((object)rng) : 0;
                    check();
                    rng.Text = "";
                    if (exporting)
                    {
                        // Compare positions in the host's own units, including
                        // any preceding paragraph break in the deletion plan.
                        int after = StoryLength((object)rng);
                        bool exact = before > 0
                            ? after > 0 && before - after == end - start
                            : Convert.ToInt32(rng.Start) == start && Convert.ToInt32(rng.End) == start &&
                                String.IsNullOrEmpty(Convert.ToString(rng.Text));
                        if (!exact)
                            throw new InvalidOperationException("无法确认原文已准确移除，未保存副本。 / Original text was not removed as expected. Copy not saved.");
                    }
                    removed++;
                }
                finally { ReleaseCom((object)rng); ReleaseCom((object)bm); }
                RemoveBookmark((object)doc, item.Name, check);
            }
            return removed;
        }

        // Keep the record returned by the application. Looking it up again in
        // finally could close a different window's undo group after a switch.
        private object StartActionUndo(string label)
        {
            if (_undoRecord != null) return null;
            try
            {
                object record = _app.UndoRecord;
                if (_undoRecord != null) return null;
                ((dynamic)record).StartCustomRecord(label);
                return record;
            }
            catch { return null; }
        }

        private static void EndActionUndo(object record)
        {
            if (record != null) { try { ((dynamic)record).EndCustomRecord(); } catch { } }
        }

        private static void RemoveBookmark(dynamic doc, string name, Action check)
        {
            if (!Convert.ToBoolean(doc.Bookmarks.Exists(name))) return;
            dynamic bookmark = doc.Bookmarks.Item(name);
            try { check(); bookmark.Delete(); }
            finally { ReleaseCom((object)bookmark); }
        }

        private static void CheckRange(dynamic range, int start, int end, string text, int? story = null)
        {
            if (Convert.ToInt32(range.Start) != start || Convert.ToInt32(range.End) != end ||
                (story.HasValue && Convert.ToInt32(range.StoryType) != story.Value) ||
                (Convert.ToString(range.Text) ?? "") != text)
                throw new InvalidOperationException("原文已修改，请重新扫描 / Source changed. Rescan document.");
        }

        internal Dictionary<string, object> RestoreOriginal(Func<bool> confirm = null, Func<bool> busy = null)
        {
            dynamic doc = GetActiveDocument();
            var target = new DocumentIdentity((object)doc);
            if (confirm != null && !confirm()) return null;
            RequireDocument(target, (object)GetActiveDocument());
            Action check = () =>
            {
                CheckActionTarget(target, (object)doc);
                if (_undoBatch != null || (busy != null && busy()))
                    throw new InvalidOperationException("当前任务已变化，请稍后重试。 / Document task changed. Please retry.");
            };
            check();

            int removed = 0;
            int prevScroll = -1;
            bool prevUpdate = false, prevTrack = false, prevShow = false;
            object undo = null;
            try
            {
                try { prevScroll = Convert.ToInt32(_app.ActiveWindow.ActivePane.VerticalPercentScrolled); } catch { }
                try { prevShow = Convert.ToBoolean(doc.Bookmarks.ShowHidden); doc.Bookmarks.ShowHidden = true; } catch { }
                // Probe paragraph boundaries before StartCustomRecord. WPS can
                // invalidate an undo group when a boundary probe fails.
                var originals = GetTrackedBookmarkEntries((object)doc, OrigPrefix);
                var plan = BuildSafeDeletePlan((object)doc, TrPrefix, OrigPrefix);
                check();
                try { prevUpdate = Convert.ToBoolean(_app.ScreenUpdating); if (prevUpdate) _app.ScreenUpdating = false; } catch { }
                undo = StartActionUndo("文档翻译-一键还原");
                try { prevTrack = Convert.ToBoolean(doc.TrackRevisions); if (prevTrack) doc.TrackRevisions = false; } catch { }
                check();

                removed = ExecuteDeletePlan((object)doc, plan, check);

                // Rejected deletions must leave the original view intact.
                foreach (var entry in originals)
                {
                    if (!Convert.ToBoolean(doc.Bookmarks.Exists(entry.Key))) continue;
                    dynamic font = doc.Bookmarks.Item(entry.Key).Range.Font;
                    try { check(); font.Hidden = 0; }
                    finally { ReleaseCom((object)font); }
                    RemoveBookmark((object)doc, entry.Key, check);
                }
                check();
            }
            finally
            {
                if (prevTrack) { try { doc.TrackRevisions = true; } catch { } }
                EndActionUndo(undo);
                try { doc.Bookmarks.ShowHidden = prevShow; } catch { }
                if (prevScroll >= 0 && IsActive(target))
                {
                    try { _app.ActiveWindow.ActivePane.VerticalPercentScrolled = prevScroll; } catch { }
                }
                if (prevUpdate) { try { _app.ScreenUpdating = true; } catch { } }
            }
            return new Dictionary<string, object> { { "ok", true }, { "removed", removed } };
        }

        private static string ChooseExportPath(string fileName)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.FileName = fileName;
                dlg.Filter = "Word Document (*.docx)|*.docx";
                return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
            }
        }

        private object OpenExportFile(string path)
        {
            object miss = Type.Missing;
            return _app.Documents.Open(path, false, false, false, miss, miss, false, miss, miss, miss, miss, false);
        }

        private static bool MissingSaveAs2(Exception error)
        {
            if (error is MissingMemberException || error is NotImplementedException ||
                error is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) return true;
            var com = error as COMException;
            // DISP_E_MEMBERNOTFOUND, DISP_E_UNKNOWNNAME, E_NOTIMPL.
            return com != null && (com.ErrorCode == unchecked((int)0x80020003) ||
                com.ErrorCode == unchecked((int)0x80020006) || com.ErrorCode == unchecked((int)0x80004001));
        }

        internal Dictionary<string, object> ExportCopy(Dictionary<string, object> p, Func<string, string> choosePath = null)
        {
            dynamic doc = GetActiveDocument();
            var source = new DocumentIdentity((object)doc);
            Action checkSource = () => RequireDocument(source, (object)GetActiveDocument());
            bool targetOnly = GetStr(p, "mode", "target") == "target";
            string targetPath = GetStr(p, "targetPath", "");
            if (string.IsNullOrEmpty(targetPath))
            {
                string baseName = "translated";
                try { baseName = Path.GetFileNameWithoutExtension(Convert.ToString(doc.Name)); } catch { }
                if (choosePath == null) choosePath = ChooseExportPath;
                targetPath = choosePath(baseName + (targetOnly ? "_译文.docx" : "_双语对照.docx"));
                if (string.IsNullOrEmpty(targetPath)) return new Dictionary<string, object> { { "ok", false } };
            }

            // A save dialog can pump window messages. Export is read-only on
            // the source, including when the user opened it as read-only.
            checkSource();
            string currentFull = Convert.ToString(doc.FullName) ?? "";
            bool local = Path.IsPathRooted(currentFull);
            if (local && string.Equals(Path.GetFullPath(currentFull), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("不能覆盖原文档，请选择其他路径。 / Choose a different path from the original.");
            var names = TrackedNames((object)doc, targetOnly);
            checkSource();

            string tempPath = null;
            dynamic copyDoc = null;
            bool prevUpdate = false;
            try
            {
                try { prevUpdate = Convert.ToBoolean(_app.ScreenUpdating); if (prevUpdate) _app.ScreenUpdating = false; } catch { }
                checkSource();
                bool saved = false;
                try { saved = Convert.ToBoolean(doc.Saved); } catch { }
                bool copyFile = local && saved && File.Exists(currentFull);
                string xml = "";
                if (!copyFile)
                {
                    try { xml = Convert.ToString(doc.WordOpenXML) ?? ""; } catch { }
                }
                checkSource();
                if (copyFile || xml.Length != 0)
                {
                    string path = Path.Combine(Path.GetTempPath(), "dt_export_" + Guid.NewGuid().ToString("N") +
                        (copyFile ? ".docx" : ".xml"));
                    if (copyFile)
                    {
                        File.Copy(currentFull, path);
                        tempPath = path;
                    }
                    else
                    {
                        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                        {
                            tempPath = path;
                            using (var writer = new StreamWriter(file, Encoding.UTF8)) writer.Write(xml);
                        }
                    }
                }

                int before = Convert.ToInt32(_app.Documents.Count);
                dynamic candidate = null;
                if (tempPath != null)
                {
                    checkSource();
                    try { candidate = OpenExportFile(tempPath); }
                    catch
                    {
                        // A failed XML open can fall back to InsertXML only
                        // if it did not already create a document.
                        if (copyFile || Convert.ToInt32(_app.Documents.Count) != before) throw;
                        checkSource();
                    }
                }
                bool populate = candidate == null;
                if (populate)
                {
                    if (copyFile) throw new InvalidOperationException("无法打开副本。 / Could not open copy.");
                    checkSource();
                    candidate = _app.Documents.Add(Type.Missing, false, 0, false);
                }
                if (candidate == null || source.Matches((object)candidate) ||
                    Convert.ToInt32(_app.Documents.Count) != before + 1)
                    throw new InvalidOperationException("无法确认副本独立，已停止导出。 / Could not verify a separate copy.");

                // Only this verified new document belongs to us. Even a
                // failed InsertXML or FormattedText assignment must close it.
                copyDoc = candidate;
                var stage = new DocumentIdentity((object)copyDoc);
                Action checkCopy = () =>
                {
                    RequireDocument(source, (object)doc);
                    RequireDocument(stage, (object)copyDoc);
                    object active = GetActiveDocument();
                    if (!source.Matches(active)) RequireDocument(stage, active);
                };
                checkCopy();
                if (populate)
                {
                    try { copyDoc.TrackRevisions = false; } catch { }
                    if (xml.Length != 0)
                    {
                        checkCopy();
                        copyDoc.Content.InsertXML(xml);
                    }
                    else
                    {
                        dynamic formatted = doc.Content.FormattedText;
                        dynamic content = copyDoc.Content;
                        checkCopy();
                        content.FormattedText = formatted;
                    }
                }
                checkCopy();
                try { copyDoc.TrackRevisions = false; } catch { }
                if (targetOnly && Convert.ToBoolean(copyDoc.TrackRevisions))
                    throw new InvalidOperationException("无法关闭副本修订。 / Copy is tracking changes.");
                try { copyDoc.Bookmarks.ShowHidden = true; } catch { }
                // In particular, FormattedText may silently omit bookmarks.
                if (!names.SetEquals(TrackedNames((object)copyDoc, targetOnly))) throw BookmarkError();
                checkCopy();
                SetVisibility((object)copyDoc, names, "bilingual", checkCopy);
                if (targetOnly)
                {
                    var plan = BuildSafeDeletePlan((object)copyDoc, OrigPrefix, TrPrefix);
                    if (plan.Count * 2 != names.Count) throw BookmarkError();
                    ExecuteDeletePlan((object)copyDoc, plan, checkCopy, true);
                }
                foreach (string name in names) RemoveBookmark((object)copyDoc, name, checkCopy);
                if (TrackedNames((object)copyDoc, false).Count != 0) throw BookmarkError();
                checkCopy();
                try { copyDoc.SaveAs2(targetPath, 16); }
                catch (Exception ex)
                {
                    // Never retry a cancelled save or an I/O failure as SaveAs.
                    if (!MissingSaveAs2(ex)) throw;
                    checkCopy();
                    copyDoc.SaveAs(targetPath, 16);
                }
            }
            finally
            {
                try
                {
                    if (copyDoc != null) copyDoc.Close(false);
                }
                finally
                {
                    ReleaseCom((object)copyDoc);
                    if (prevUpdate) { try { _app.ScreenUpdating = true; } catch { } }
                    if (tempPath != null) { try { File.Delete(tempPath); } catch { } }
                }
            }
            return new Dictionary<string, object> { { "ok", true }, { "path", targetPath } };
        }

        private object GetSelectionText()
        {
            var target = new DocumentIdentity((object)GetActiveDocument());
            string txt = "";
            try { txt = CleanText(Convert.ToString(_app.Selection.Text) ?? ""); } catch { }
            RequireDocument(target, (object)GetActiveDocument());
            return new Dictionary<string, object> { { "text", txt } };
        }

        private object WriteHelperText(Dictionary<string, object> p, bool replace)
        {
            dynamic doc = GetActiveDocument();
            var target = new DocumentIdentity((object)doc);
            CheckActionTarget(target, (object)doc);
            string text = GetStr(p, "text").Replace("\r\n", "\v").Replace("\r", "\v").Replace("\n", "\v");
            if (!string.IsNullOrEmpty(text))
            {
                object undo = null;
                bool prevTrack = false;
                dynamic range = null;
                try
                {
                    // Selection belongs to the application. Retain its duplicate
                    // before opening an undo record can activate another window.
                    range = _app.Selection.Range.Duplicate;
                    if (replace)
                    {
                        if (Convert.ToInt32(range.End) <= Convert.ToInt32(range.Start))
                            throw new InvalidOperationException("请先在文档中选中要替换的文本 / Please select text in the document first.");
                        TrimRangeEnd(range, Convert.ToString(range.Text) ?? "");
                    }
                    else range.Collapse(0); // wdCollapseEnd
                    int start = Convert.ToInt32(range.Start), end = Convert.ToInt32(range.End);
                    string source = Convert.ToString(range.Text) ?? "";
                    CheckActionTarget(target, (object)doc);
                    undo = StartActionUndo(replace ? "替换选中译文" : "插入译文");
                    if (replace)
                    {
                        try { prevTrack = Convert.ToBoolean(doc.TrackRevisions); if (prevTrack) doc.TrackRevisions = false; } catch { }
                    }
                    CheckRange((object)range, start, end, source);
                    CheckActionTarget(target, (object)doc);
                    range.Text = text;
                    try
                    {
                        if (!replace) range.Collapse(0);
                        if (IsActive(target)) range.Select();
                    }
                    catch { } // The write completed even if the selection cannot be restored.
                }
                finally
                {
                    if (prevTrack) { try { doc.TrackRevisions = true; } catch { } }
                    EndActionUndo(undo);
                    ReleaseCom((object)range);
                }
            }
            return new Dictionary<string, object> { { "ok", true } };
        }
    }
}
