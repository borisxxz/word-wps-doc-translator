using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// Runs only in the verified private STA child, against managed objects. A
// bookmark or range call may re-enter the pane just as a COM call can.
internal sealed class OfflineDocumentSmoke
{
    private readonly Connect _ribbon = new Connect();
    private readonly TranslatorPaneControl _pane = new TranslatorPaneControl();
    private WordTranslateAdapter _adapter;
    private Document _a, _b, _copy;
    private string _scenario, _exportTemp;
    private int _created;
    private int _started, _ended;
    private Action _onStart, _onSelection, _onSetRange, _onWrite, _onBookmarks, _onFont;
    public OfflineDocumentSmoke Documents { get { return this; } }
    public int Count { get { return ActiveDocument == null ? 0 : (_copy != null && !_copy.Closed ? 3 : 2); } }
    public Document ActiveDocument;
    public Document ActiveWindow { get { return ActiveDocument; } }
    private bool _updating;
    public bool ScreenUpdating
    {
        get { return _updating; }
        set
        {
            _updating = value;
            if (!value && _scenario == "switch at start") ActiveDocument = _b;
        }
    }
    public OfflineDocumentSmoke UndoRecord { get { return this; } }
    public TextRange Selection
    {
        get { Fire(ref _onSelection); return ActiveDocument.Selection; }
    }
    public void StartCustomRecord(string name) { _started++; Fire(ref _onStart); }
    public void EndCustomRecord() { _ended++; }

    // No Office automation, dialog or output file. Returning an existing
    // document models a failed Add and must never result in Close or SaveAs.
    public Document Add(object template, bool newTemplate, int type, bool visible)
    {
        Check(!visible && !newTemplate, "Expected a hidden document");
        _created++;
        if (_scenario == "returns source") return _a;
        if (_scenario == "returns B") return _b;
        _copy = new Document(this, "A") { FullName = "Document1", Text = "" };
        if (_scenario == "active copy") ActiveDocument = _copy;
        if (_scenario == "switch on add") ActiveDocument = _b;
        if (_scenario == "copy bookmark") _onBookmarks = () => ActiveDocument = _b;
        if (_scenario == "after deletion") _onWrite = () => ActiveDocument = _b;
        return _copy;
    }

    public Document Open(string path, bool confirm, bool readOnly, bool recent, object password, object templatePassword,
        bool revert, object writePassword, object templateWritePassword, object format, object encoding, bool visible)
    {
        Check(!confirm && !readOnly && !recent && !visible && !revert, "Unexpected open options");
        Check(Path.GetDirectoryName(path) == Path.GetDirectoryName(Path.Combine(Path.GetTempPath(), "test")) &&
            Path.GetFileName(path).StartsWith("dt_export_", StringComparison.Ordinal), "Expected a disposable file");
        _exportTemp = path;
        Check(File.ReadAllText(path) == _a.Text, "Temporary content differs from the synthetic source");
        if (_scenario == "xml switch") ActiveDocument = _b;
        if (_scenario != "xml open" && _scenario != "saved")
            throw new InvalidOperationException("Open unavailable");
        var copy = Add(null, false, 0, false);
        copy.FullName = path;
        copy.Text = _a.Text;
        return copy;
    }
    private static void Fire(ref Action action)
    {
        Action run = action;
        action = null;
        if (run != null) run();
    }

    public sealed class Document
    {
        internal readonly OfflineDocumentSmoke Host;
        public string FullName;
        public string Name { get { return Path.GetFileName(FullName); } }
        public bool Saved { get { return Host._scenario == "saved"; } }
        public string WordOpenXML { get { return (Host._scenario ?? "").StartsWith("xml ") ? Text : ""; } }
        public bool ReadOnly = false, Final = false;
        public int ProtectionType = -1, VerticalPercentScrolled, Writes, Selections;
        public Document ActivePane { get { return this; } }
        public Document View { get { return this; } }
        public bool ShowHiddenText = true, ShowAll = true, Closed;
        public string SavedPath;
        public int SaveAttempts;
        public Document Content { get { return this; } }
        public void InsertXML(string text)
        {
            Check(Host._copy == this && text == Host._a.Text, "Wrong XML destination or data");
            if (Host._scenario == "xml failed") throw new InvalidOperationException("xml failed");
            Text = text;
        }
        public Document FormattedText
        {
            get
            {
                if (Host._scenario == "read source") Host.ActiveDocument = Host._b;
                return this;
            }
            set
            {
                Check(value == Host._a && this == Host._copy, "Copied the wrong document");
                if (Host._scenario == "copy failed") throw new InvalidOperationException("copy failed");
                Text = value.Text;
                if (Host._scenario == "user bookmark") Bookmarks.Add("UserMark", Selection);
                if (Host._scenario == "lost bookmarks") Bookmarks.Item("_DT_ORIG_1").Delete();
                if (Host._scenario == "above")
                {
                    Original.SetRange(9, 17);
                    Bookmarks.Item("_DT_TR_1").Range.SetRange(0, 9);
                }
            }
        }
        public void SaveAs2(string path, int format)
        {
            if (Host._scenario == "save failed")
            {
                SaveAttempts++;
                throw new InvalidOperationException("save failed");
            }
            if (Host._scenario == "switch on save") Host.ActiveDocument = Host._b;
            if (Host._scenario == "renamed") FullName = path;
            if (Host._scenario == "legacy" || Host._scenario == "switch on save" || Host._scenario == "renamed")
            {
                SaveAttempts++;
                throw new MissingMethodException("SaveAs2 unavailable");
            }
            SaveAs(path, format);
        }
        public void SaveAs(string path, int format)
        {
            SaveAttempts++;
            bool userMark = Host._scenario == "user bookmark";
            Check(this == Host._copy && format == 16 && !TrackRevisions && Bookmarks.Count == (userMark ? 1 : 0) &&
                Bookmarks.Exists("UserMark") == userMark,
                "Saved a live document or a copy with tracking markers");
            SavedPath = path;
        }
        public void Close(bool save)
        {
            Check(!Closed && !save, "Unexpected close");
            Closed = true;
            if (Host.ActiveDocument == this) Host.ActiveDocument = Host._a;
        }
        public readonly OfflineBookmarks<TextRange> Bookmarks;
        public readonly TextRange Selection;
        public readonly TextRange Original;
        public string Text;
        private bool _track = true;
        public bool UngroupedToggle;
        public bool TrackRevisions
        {
            get { return _track; }
            set
            {
                if (Host._scenario == "tracking" && Host._copy == this) return;
                if (value != _track && Host._started == Host._ended) UngroupedToggle = true;
                _track = value;
            }
        }
        public Document(OfflineDocumentSmoke host, string side, bool cell = true)
        {
            Host = host;
            FullName = @"C:\" + side + @"\fixture.docx";
            VerticalPercentScrolled = side == "A" ? 12 : 74;
            string source = "Source " + side, target = "Target " + side;
            Text = source + "\r" + target + (cell ? "\r\a" : "\r");
            Selection = new TextRange(this, 0, source.Length);
            Bookmarks = new OfflineBookmarks<TextRange>(() => Fire(ref host._onBookmarks));
            Original = new TextRange(this, 0, source.Length + 1);
            Bookmarks.Add("_DT_ORIG_1", Original);
            Bookmarks.Add("_DT_TR_1", new TextRange(this, source.Length + 1, Text.Length - (cell ? 2 : 0)));
        }
    }

    public sealed class TextRange
    {
        internal readonly Document Doc;
        public int Start, End, StoryType = 1, Hidden = 1;
        public int StoryLength
        {
            get
            {
                if (Doc.Host._scenario == "without length" || Doc.Host._scenario == "partial without length")
                    throw new NotSupportedException();
                return Doc.Text.Length;
            }
        }
        public TextRange(Document doc, int start, int end) { Doc = doc; Start = start; End = end; }
        public TextRange Font { get { Fire(ref Doc.Host._onFont); return this; } }
        public TextRange Range { get { return this; } }
        public TextRange Duplicate
        {
            get
            {
                if (Doc.Host._scenario == "probe failed" && Doc == Doc.Host._copy)
                    throw new InvalidOperationException("probe failed");
                return (TextRange)MemberwiseClone();
            }
        }
        public void SetRange(int start, int end)
        {
            Start = start;
            End = end;
            if (Doc.Host._started > Doc.Host._ended) Fire(ref Doc.Host._onSetRange);
        }
        public void MoveEnd(int unit, int delta) { End += delta; }
        public void Collapse(int direction) { Start = End; }
        public void Select() { Doc.Host.ActiveDocument = Doc; Doc.Selections++; }
        public string Text
        {
            get { return Doc.Text.Substring(Start, End - Start); }
            set
            {
                if (Doc.Host._scenario == "delete failed") throw new InvalidOperationException("delete failed");
                if (Doc.Host._scenario == "ignored deletion") return;
                if (Doc.Host._scenario == "partial deletion" || Doc.Host._scenario == "partial without length") value = "S";
                if (Doc.Host._scenario == "excess deletion") End++;
                Doc.Text = Doc.Text.Substring(0, Start) + value + Doc.Text.Substring(End);
                End = Start + value.Length;
                Doc.Writes++;
                Fire(ref Doc.Host._onWrite);
            }
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private void ConfirmRestore(bool ribbon, string change)
    {
        int prompts = 0, warnings = 0;
        bool defaultCancel = false;
        string caption = "";
        // Invoke only our own dialog on this private test thread. Never use
        // system-wide input or enumerate windows on the interactive desktop.
        using (var timer = new Timer { Interval = 25 })
        using (var timeout = new System.Threading.Timer(_ => {
            Console.Error.WriteLine("[FAIL] Private restore dialog timed out");
            Environment.Exit(1);
        }, null, 10000, System.Threading.Timeout.Infinite))
        {
            timer.Tick += (s, e) =>
            {
                IntPtr dialog = GetActiveWindow();
                int pid;
                var text = new StringBuilder(128);
                if (dialog == IntPtr.Zero || GetWindowThreadProcessId(dialog, out pid) != GetCurrentThreadId() ||
                    GetClassName(dialog, text, text.Capacity) == 0 || text.ToString() != "#32770") return;
                GetWindowText(dialog, text, text.Capacity);
                string title = text.ToString();
                int button = 1; // IDOK
                if (title == "确认文档还原" || title == "Confirm Restore" || title == "文档还原确认")
                {
                    caption = title;
                    prompts++;
                    var cancel = GetDlgItem(dialog, 2);
                    defaultCancel = cancel != IntPtr.Zero && GetFocus() == cancel;
                    if (change == "cancel") button = 2;
                    if (change == "switch") ActiveDocument = _b;
                    if (change == "reopen") ActiveDocument = new Document(this, "A");
                }
                else if (title == "文档翻译")
                {
                    warnings++;
                    // The single-button warning can use IDCANCEL even for OK.
                    PostMessage(dialog, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                    return;
                }
                else return;
                PostMessage(dialog, 0x111, (IntPtr)button, IntPtr.Zero); // WM_COMMAND
            };
            timer.Start();
            if (ribbon) _ribbon.OnRestoreOriginal(null);
            else Field<Button>(_pane, "_btnRest").PerformClick();
        }
        Check(caption == (ribbon ? "文档还原确认" : Field<bool>(_pane, "_isZh") ? "确认文档还原" : "Confirm Restore"),
            "Unexpected confirmation language or entry point");
        Check(prompts == 1 && defaultCancel, "Expected one restore confirmation defaulting to Cancel");
        if (change == "accept") CheckRestored("\r\a");
        else
        {
            CheckUnchanged();
            if (change == "cancel") Check(warnings == 0 && _started == 0, "Cancelled restore started work");
            else
            {
                Check(ActiveDocument != _a && ActiveDocument.Writes == 0 &&
                    ActiveDocument.Bookmarks.Count == 2 && _started == 0, "Restored another document");
                Check(ribbon ? warnings == 1 : Field<Label>(_pane, "_lblStatus").Text.Contains("Active document changed"),
                    "No explanation for rejected restore");
            }
        }
    }

    private void CheckRestored(string ending)
    {
        Check(_a.Text == "Source A" + ending && _a.Writes == 1 && _a.Bookmarks.Count == 0 &&
            _a.Original.Hidden == 0 && _a.Selections == 0 && _started == 1 && !_a.UngroupedToggle,
            "Incorrect restore, boundary, original visibility or undo group");
    }

    private void CheckUnchanged()
    {
        Check(_a.Writes == 0 && _a.Selections == 0 && _a.Bookmarks.Count == 2, "Unexpected edit or selection in A");
        Check(_a.Original.Hidden == 1, "Changed original visibility on a refused restore");
    }

    private static void Reject(Action action, string expected)
    {
        try { action(); }
        catch (InvalidOperationException ex) { if (ex.Message.Contains(expected)) return; throw; }
        throw new InvalidOperationException("Expected refusal: " + expected);
    }

    private void Restore(string change)
    {
        Action restore = () => _adapter.HandleSyncRpc("doc.restoreOriginal", null);
        if (change == "body" || change == "above")
        {
            if (change == "body") ActiveDocument = _a = new Document(this, "A", false);
            else
            {
                _a.Text = "Target A\rSource A\r\a";
                _a.Bookmarks.Item("_DT_TR_1").Range.SetRange(0, 9);
                _a.Original.SetRange(9, 17);
            }
            restore();
            CheckRestored(change == "body" ? "\r" : "\r\a");
            return;
        }
        string reason = "Active document changed";
        if (change == "probe error")
        {
            reason = "bookmark unavailable";
            _onBookmarks = () => { throw new InvalidOperationException("bookmark unavailable"); };
        }
        if (change == "switch at probe") _onBookmarks = () => ActiveDocument = _b;
        if (change == "switch at range") _onSetRange = () => ActiveDocument = _b;
        if (change == "protection")
        {
            reason = "protected against editing";
            _onSetRange = () => _a.ProtectionType = 2;
        }
        if (change == "missing")
        {
            _onStart = () => _a.Bookmarks.Item("_DT_TR_1").Delete();
            Reject(restore, "Source changed");
            Check(_a.Writes == 0 && _a.Original.Hidden == 1 && _a.Bookmarks.Exists("_DT_ORIG_1"),
                "Lost the original after the translation bookmark disappeared");
            return;
        }
        if (change == "new task")
        {
            bool busy = false;
            Reject(() => _adapter.RestoreOriginal(() => { busy = true; return true; }, () => busy), "Document task changed");
            Check(_started == 0, "Restore overlapped a new task");
            CheckUnchanged();
            return;
        }
        if (change == "story")
        {
            reason = "Source changed";
            _onStart = () => _a.Bookmarks.Item("_DT_TR_1").Range.StoryType = 7;
        }
        if (change == "edited" || change == "moved")
        {
            reason = "Source changed";
            _onStart = () =>
            {
                if (change == "edited") _a.Text = _a.Text.Replace("Target", "Edited");
                else _a.Bookmarks.Item("_DT_TR_1").Range.Start++;
            };
        }
        Reject(restore, reason);
        CheckUnchanged();
        if (change == "edited") Check(_a.Text.Contains("Edited"), "User edit was lost");
    }

    private void Grab(bool change)
    {
        _pane.SwitchToTab(1);
        Field<CheckBox>(_pane, "_chkGrabAutoTr").Checked = false;
        var source = Field<TextBox>(_pane, "_txtHelperSrc");
        source.Text = "Keep";
        if (change) _onSelection = () => ActiveDocument = _b;
        _pane.TriggerGrabHelper();
        Check(source.Text == (change ? "Keep" : "Source A"), "Unexpected selection in the helper");
        if (change) Check(Field<Label>(_pane, "_lblStatus").Text.Contains("Active document changed"), "Missing warning");
        CheckUnchanged();
    }

    private void Helper(bool replace, string change)
    {
        Action write = () => _adapter.HandleSyncRpc(replace ? "doc.replaceSelection" : "doc.insertAtCursor",
            new Payload { { "text", "Fresh" } });
        if (change == "ok" || change == "switch after write")
        {
            if (change != "ok") _onWrite = () => ActiveDocument = _b;
            write();
            Check(_a.Text == (replace ? "" : "Source A") + "Fresh\rTarget A\r\a" && _a.Writes == 1 &&
                _started == 1 && !_a.UngroupedToggle, "Unexpected helper write or undo group");
            Check(change == "ok" ? _a.Selections == 1 : ActiveDocument == _b && _a.Selections == 0,
                "Helper took focus from the active document");
            return;
        }
        string reason = "Active document changed";
        if (change == "switch") _onStart = () => ActiveDocument = _b;
        if (change == "reopen") _onStart = () => ActiveDocument = new Document(this, "A");
        if (change == "close") { _onStart = () => ActiveDocument = null; reason = "No active document"; }
        if (change == "read-only") { _onStart = () => _a.ReadOnly = true; reason = "Read-Only"; }
        if (change == "edited") { _onStart = () => _a.Text = _a.Text.Replace("Source", "Edited"); reason = "Source changed"; }
        Reject(write, reason);
        CheckUnchanged();
        if (change == "reopen") Check(ActiveDocument.Writes == 0, "Wrote to reopened A");
        if (change == "edited") Check(_a.Text.Contains("Edited"), "Replaced a user edit");
    }

    private void ViewMode(string change)
    {
        bool ok = change == "source" || change == "target" || change == "bilingual";
        Action view = () => _adapter.HandleSyncRpc("doc.setViewMode", new Payload { { "mode", ok ? change : "bilingual" } });
        var translation = _a.Bookmarks.Item("_DT_TR_1").Range;
        if (ok)
        {
            view();
            Check(_a.Original.Hidden == (change == "target" ? 1 : 0) && translation.Hidden == (change == "source" ? 1 : 0),
                "Wrong source/translation visibility");
            Check(!_a.ShowHiddenText && _a.ShowAll == (change == "bilingual"), "Unexpected view options");
            Check(_started == 1 && !_a.UngroupedToggle, "View toggled tracking outside its undo record");
            return;
        }
        if (change == "undo") _onStart = () => ActiveDocument = _b;
        if (change == "reopen") _onStart = () => ActiveDocument = new Document(this, "A");
        if (change == "bookmark") _onBookmarks = () => ActiveDocument = _b;
        if (change == "font") _onFont = () => ActiveDocument = _b;
        if (change == "protected") _onFont = () => _a.ReadOnly = true;
        Reject(view, change == "protected" ? "Read-Only" : "Active document changed");
        CheckUnchanged();
        Check(_a.ShowHiddenText && _a.ShowAll && translation.Hidden == 1, "Changed a refused view");
    }

    private void ExportDialog(string change)
    {
        int prompts = 0;
        string path = Path.Combine(Path.GetTempPath(), "dt-synthetic-" + Guid.NewGuid().ToString("N") + ".docx");
        Func<Payload> export = () => _adapter.ExportCopy(new Payload { { "mode", "bilingual" } }, name =>
        {
            Check(name == "fixture_双语对照.docx", "Wrong suggested filename");
            prompts++;
            if (change == "switch") ActiveDocument = _b;
            if (change == "reopen") ActiveDocument = new Document(this, "A");
            if (change == "close") ActiveDocument = null;
            return change == "cancel" ? null : path;
        });
        if (change == "cancel") Check(!(bool)export()["ok"], "Cancel reported success");
        else if (change == "accept") Check((bool)export()["ok"] && _copy.SavedPath == path && _copy.Closed, "Failed to export copy");
        else Reject(() => export(), change == "close" ? "No active document" : "Active document changed");
        Check(prompts == 1 && _created == (change == "accept" ? 1 : 0), "Unexpected export after dialog");
        CheckUnchanged();
    }

    private void Export(string change)
    {
        if (change == "saved")
        {
            // Exercise the File.Copy branch with a unique synthetic source.
            // Documents.Open reads the temporary bytes and never starts Office.
            string path = Path.Combine(Path.GetTempPath(), "dt-synthetic-" + Guid.NewGuid().ToString("N") + ".docx");
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(file)) writer.Write(_a.Text);
            try
            {
                _a.FullName = path;
                ExportCore(change);
                Check(File.ReadAllText(path) == _a.Text, "Source file changed");
            }
            finally { File.Delete(path); }
        }
        else ExportCore(change);
        if (change == "saved" || change.StartsWith("xml "))
            Check(_exportTemp != null && !File.Exists(_exportTemp), "Missing or leaked temporary file");
    }

    private void ExportCore(string change)
    {
        _scenario = change;
        string path = Path.Combine(Path.GetTempPath(), "dt-synthetic-" + Guid.NewGuid().ToString("N") + ".docx");
        if (change == "above")
        {
            _a.Text = "Target A\rSource A\r\a";
            _a.Original.SetRange(9, 17);
            _a.Bookmarks.Item("_DT_TR_1").Range.SetRange(0, 9);
        }
        if (change == "read-only") _a.ReadOnly = true;
        if (change == "orphan") _a.Bookmarks.Item("_DT_TR_1").Delete();
        if (change == "user bookmark") _a.Bookmarks.Add("UserMark", _a.Selection);
        if (change == "bookmark") _onBookmarks = () => ActiveDocument = _b;
        string before = _a.Text;
        var args = new Payload {
            { "mode", change == "bilingual" ? "bilingual" : "target" },
            { "targetPath", change == "same file" ? _a.FullName.ToUpperInvariant() : path }
        };
        Func<Payload> export = () => (Payload)_adapter.HandleSyncRpc("doc.exportCopy", args);
        string error;
        switch (change)
        {
            case "target": case "above": case "bilingual": case "read-only": case "active copy": case "legacy":
            case "saved": case "xml open": case "xml insert": case "user bookmark": case "without length":
                error = null; break;
            case "copy failed": case "delete failed": case "probe failed": case "xml failed": case "save failed":
                error = change; break;
            case "tracking": error = "tracking changes"; break;
            case "ignored deletion": case "partial deletion": case "excess deletion": case "partial without length":
                error = "not removed"; break;
            case "lost bookmarks": case "orphan": error = "bookmarks"; break;
            case "returns source": case "returns B": error = "separate copy"; break;
            case "same file": error = "different path"; break;
            default: error = "Active document changed"; break;
        }
        if (error == null)
        {
            var result = export();
            Check((bool)result["ok"] && (string)result["path"] == path && _copy.SavedPath == path,
                "Incorrect output path");
            Check(_copy.Text == (change == "bilingual" ? before : "Target A\r\a") && _copy.Original.Hidden == 0 &&
                _copy.SaveAttempts == (change == "legacy" ? 2 : 1), "Incorrect exported content or save count");
        }
        else
        {
            Reject(() => export(), error);
            bool triedSave = change == "switch on save" || change == "renamed" || change == "save failed";
            if (_copy != null) Check(_copy.SavedPath == null && _copy.SaveAttempts == (triedSave ? 1 : 0), "Saved or retried after failure");
        }
        bool early = change == "switch at start" || change == "bookmark" || change == "orphan" || change == "same file" || change == "xml switch";
        Check(_created == (early ? 0 : 1) && (_copy == null || _copy.Closed), "Incorrect creation or leaked copy");
        int expectedMarks = change == "orphan" ? 1 : change == "user bookmark" ? 3 : 2;
        Check(_a.Text == before && _a.Original.Hidden == 1 && _a.Bookmarks.Count == expectedMarks &&
            _a.Writes == 0 && _a.Selections == 0 && _started == 0, "Changed the export source");
    }

    private void Run(string name, Action test)
    {
        _onSelection = _onStart = _onSetRange = _onWrite = _onBookmarks = _onFont = null;
        _started = _ended = _created = 0;
        _scenario = _exportTemp = null;
        _copy = null;
        ScreenUpdating = true;
        ActiveDocument = _a = new Document(this, "A");
        _b = new Document(this, "B");
        test();
        Check(ScreenUpdating && _a.TrackRevisions && _b.TrackRevisions && !_a.Bookmarks.ShowHidden && !_b.Bookmarks.ShowHidden,
            "Leaked tracking, bookmark or screen state");
        Check(!_a.Closed && !_b.Closed && _a.SaveAttempts == 0 && _b.SaveAttempts == 0, "Closed or saved a live file");
        Check(_b.ShowAll && _b.ShowHiddenText && _b.Writes == 0 && _b.Selections == 0 &&
            _b.VerticalPercentScrolled == 74 && _b.Bookmarks.Count == 2 && _b.Original.Hidden == 1,
            "Changed the other document or its scroll position");
        Check(_started == _ended && _started <= 1 && NativeHttpProxy.Pending.IsEmpty, "Undo record or request leaked");
        Console.WriteLine("[PASS] " + name);
    }

    private void Exercise()
    {
        Array custom = null;
        _ribbon.OnConnection(this, ext_ConnectMode.ext_cm_AfterStartup, null, ref custom);
        try
        {
            _adapter = Field<WordTranslateAdapter>(_ribbon, "_adapter");
            _pane.CreateControl();
            _pane.AttachAdapter(_adapter);
            _pane.SwitchToTab(0);
            foreach (string entry in new[] { "Chinese pane", "English pane", "Ribbon" })
            {
                bool ribbon = entry == "Ribbon";
                if (!ribbon && Field<bool>(_pane, "_isZh") != (entry == "Chinese pane"))
                    Field<Button>(_pane, "_btnLang").PerformClick();
                Check(ribbon || Field<bool>(_pane, "_isZh") == (entry == "Chinese pane"), "Language did not change");
                foreach (string change in new[] { "cancel", "switch", "reopen", "accept" })
                    Run(entry + " restore confirmation, " + change, () => ConfirmRestore(ribbon, change));
            }
            foreach (string change in new[] { "probe error", "switch at probe", "switch at range", "protection", "edited",
                "moved", "missing", "new task", "story", "body", "above" })
                Run("Bookmark restore, " + change, () => Restore(change));
            Run("Helper read, switch", () => Grab(true));
            Run("Helper read, original", () => Grab(false));
            foreach (string change in new[] { "source", "target", "bilingual", "undo", "bookmark", "font", "reopen", "protected" })
                Run("View, " + change, () => ViewMode(change));
            foreach (string change in new[] { "switch", "close", "reopen", "cancel", "accept" })
                Run("Export path dialog, " + change, () => ExportDialog(change));
            foreach (string change in new[] { "target", "above", "bilingual", "active copy", "read-only", "legacy", "bookmark",
                "switch at start", "read source", "switch on add", "returns source", "returns B", "copy bookmark",
                "after deletion", "switch on save", "renamed", "copy failed", "probe failed", "delete failed",
                "lost bookmarks", "orphan", "same file", "saved", "xml open", "xml insert", "xml failed", "xml switch",
                "tracking", "save failed", "ignored deletion", "partial deletion", "excess deletion",
                "without length", "partial without length", "user bookmark" })
                Run("Export, " + change, () => Export(change));
            foreach (bool replace in new[] { false, true })
            foreach (string change in new[] { "switch", "reopen", "close", "read-only", "switch after write", "ok", "edited" })
            {
                if (change == "edited" && !replace) continue;
                Run((replace ? "Replace" : "Insert") + " helper text, " + change, () => Helper(replace, change));
            }
        }
        finally
        {
            _pane.BeginShutdown();
            _pane.Dispose();
            _ribbon.OnDisconnection(ext_DisconnectMode.ext_dm_UserClosed, ref custom);
        }
    }

    internal static void RunChecks() { new OfflineDocumentSmoke().Exercise(); }
}

internal sealed class OfflineBookmarks<T>
{
    private readonly Action _onRead;
    private readonly List<Bookmark> _items = new List<Bookmark>();
    public bool ShowHidden = false;
    public OfflineBookmarks(Action onRead = null) { _onRead = onRead; }
    public int Count { get { if (_onRead != null) _onRead(); return _items.Count; } }
    public Bookmark Item(int index) { return _items[index - 1]; }
    public Bookmark Item(string name) { return _items.Find(b => b.Name == name); }
    public bool Exists(string name) { return Item(name) != null; }
    public void Add(string name, T range) { _items.Add(new Bookmark(this, name, range)); }
    public OfflineBookmarks<T> Snapshot(Func<T, T> duplicate)
    {
        var copy = new OfflineBookmarks<T>(_onRead);
        foreach (var item in _items) copy.Add(item.Name, duplicate(item.Range));
        return copy;
    }

    public sealed class Bookmark
    {
        private readonly OfflineBookmarks<T> _owner;
        public readonly string Name;
        public readonly T Range;
        public Bookmark(OfflineBookmarks<T> owner, string name, T range) { _owner = owner; Name = name; Range = range; }
        public void Delete() { _owner._items.Remove(this); }
    }
}
