using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// Exercise the real WinForms queue on an STA with the matching Rust core.
// Only the Office objects, provider, saved profiles and logs are in memory.
public sealed class OfflineBatchSmoke : IDisposable
{
    private readonly int _thread = Thread.CurrentThread.ManagedThreadId;
    private readonly TranslatorPaneControl _pane;
    private readonly WordTranslateAdapter _adapter;
    private readonly Document _a, _b;
    private Document _active;
    private int _started, _ended;
    private bool _updating = true;
    private Action _onUndoLookup, _onUndo, _onWrite;
    private volatile bool _wrongThread;

    private void CheckThread()
    {
        if (Thread.CurrentThread.ManagedThreadId != _thread)
        {
            _wrongThread = true;
            throw new InvalidOperationException("Office call on a worker thread");
        }
    }

    public OfflineBatchSmoke Documents { get { CheckThread(); return this; } }
    public int Count { get { return _active == null ? 0 : 1; } }
    public Document ActiveDocument { get { CheckThread(); return _active; } }
    public Document Selection { get { return ActiveDocument; } }
    public OfflineBatchSmoke ActiveWindow { get { return this; } }
    public void ScrollIntoView(TextRange range, bool start) { CheckThread(); }
    public OfflineBatchSmoke UndoRecord
    {
        get
        {
            CheckThread();
            Action action = _onUndoLookup;
            _onUndoLookup = null;
            if (action != null) action();
            return this;
        }
    }
    public void StartCustomRecord(string label)
    {
        _started++;
        Action action = _onUndo;
        _onUndo = null;
        if (action != null) action();
    }
    public void EndCustomRecord() { _ended++; }
    public bool ScreenUpdating
    {
        get { CheckThread(); return _updating; }
        set
        {
            CheckThread();
            _updating = value;
            if (value || _onWrite == null) return;
            Action action = _onWrite;
            _onWrite = null;
            action();
        }
    }

    public sealed class Document
    {
        private readonly TextRange[] _paragraphs;
        public readonly string FullName;
        public int Type = 1, ProtectionType = -1;
        public bool TrackRevisions = true, Final;
        public Action OnReadOnly;
        private bool _readOnly;
        public bool ReadOnly
        {
            get
            {
                Action action = OnReadOnly;
                OnReadOnly = null;
                if (action != null) action();
                return _readOnly;
            }
            set { _readOnly = value; }
        }
        public readonly List<string> Writes = new List<string>();
        public Action OnWrite;
        public int Selections;
        public Document Paragraphs { get { return this; } }
        public int Count { get { return _paragraphs.Length; } }
        public TextRange Item(int index) { return _paragraphs[index - 1]; }
        public readonly BookmarkList Bookmarks = new BookmarkList();

        public Document(string path, params string[] sources)
        {
            FullName = path;
            _paragraphs = Array.ConvertAll(sources, source => new TextRange(this, source));
        }
    }

    public sealed class BookmarkList
    {
        public bool ShowHidden;
        public int Count { get { return 0; } }
        public void Add(string name, TextRange range) { }
    }

    public sealed class TextRange
    {
        private readonly Document _doc;
        private readonly string _source;
        public int Start, End, StoryType = 1;
        public TextRange(Document doc, string source) { _doc = doc; _source = source; End = source.Length; }
        public TextRange Range { get { return this; } }
        public TextRange Duplicate { get { return (TextRange)MemberwiseClone(); } }
        public void SetRange(int start, int end) { Start = start; End = end; }
        public void Select() { _doc.Selections++; }
        public string Text
        {
            get { return _source; }
            set
            {
                if (_doc.OnWrite != null) _doc.OnWrite();
                _doc.Writes.Add(_source + "=" + value.Trim());
            }
        }
    }

    private OfflineBatchSmoke(int concurrency, params string[] sources)
    {
        _active = _a = new Document(@"C:\A\fixture.docx", sources);
        _b = new Document(@"C:\B\fixture.docx", "Other paragraph", "Another document");
        _adapter = new WordTranslateAdapter(this);
        _pane = CreatePane(concurrency);
    }

    private TranslatorPaneControl CreatePane(int concurrency)
    {
        var pane = new TranslatorPaneControl { Size = new System.Drawing.Size(490, 760) };
        pane.CreateControl();
        pane.AttachAdapter(_adapter);
        Field<NumericUpDown>("_numConcurrency", pane).Value = concurrency;
        Field<CheckBox>("_chkPreserveInline", pane).Checked = false;
        return pane;
    }

    public void Dispose()
    {
        _pane.BeginShutdown();
        _pane.Dispose();
        _adapter.Dispose();
    }

    private T Field<T>(string name, TranslatorPaneControl pane = null)
    {
        return (T)typeof(TranslatorPaneControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane ?? _pane);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Wait(Func<bool> ready, string phase)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (ready()) return;
            Thread.Sleep(5);
        } while (sw.ElapsedMilliseconds < 10000);
        throw new TimeoutException(phase);
    }

    private TaskCompletionSource<Payload> Next(Func<bool> busy = null)
    {
        if (busy == null) busy = () => _pane.IsTranslating;
        TaskCompletionSource<Payload> reply = null;
        Wait(() => NativeHttpProxy.Pending.TryDequeue(out reply) || !busy(), "Missing request");
        Check(reply != null, "Expected a request. " + Field<Label>("_lblStatus").Text);
        return reply;
    }

    private static void Reply(TaskCompletionSource<Payload> pending, string text, int status = 200)
    {
        pending.SetResult(new Payload {
            { "status", status }, { "body", "[{\"translations\":[{\"text\":\"" + text + "\"}]}]" }
        });
    }

    private void Finished(string phase, int failures, int writes)
    {
        Wait(() => !_pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, phase);
        Check(NativeHttpProxy.Pending.IsEmpty, phase + ": unexpected provider request");
        Check(!_wrongThread, phase + ": host accessed off the UI thread");
        Check(_started > 0 && _ended == _started && _updating && _a.TrackRevisions && _b.TrackRevisions,
            phase + ": missing undo record or leaked host state");
        Check(_a.Writes.Count == writes && _b.Writes.Count == 0, phase + ": unexpected write");
        Check(Field<ListBox>("_lstFailed").Items.Count == failures,
            phase + ": unexpected failures. " + Field<Label>("_lblStatus").Text);
        Console.WriteLine("[PASS] " + phase);
    }

    private static void Queued(string change)
    {
        using (var host = new OfflineBatchSmoke(2, "First paragraph", "Second paragraph", "Third paragraph"))
        {
            host._pane.TriggerTranslate(true);
            var first = host.Next();
            var second = host.Next();
            switch (change)
            {
                case "switch": host._active = host._b; break;
                case "close": host._active = null; break;
                case "reopen": host._active = new Document(host._a.FullName, "Reopened"); break;
                case "read-only": host._a.ReadOnly = true; break;
                case "rescan": host._adapter.ScanUnits(new Payload { { "selectionOnly", true }, { "includeRuns", false } }); break;
                case "cancelled rescan":
                    try
                    {
                        host._adapter.ScanUnits(new Payload(), null, new CancellationToken(true));
                        throw new InvalidOperationException("Cancelled scan accepted");
                    }
                    catch (OperationCanceledException) { }
                    break;
            }
            Reply(second, "Second late reply");
            Reply(first, "First late reply");
            host.Finished("Queued paragraph after " + change, 3, 0);
            if (change != "switch") return;
            var retry = host.Field<Button>("_btnRetryFailed");
            retry.PerformClick();
            host.Finished("Retry refused in B", 3, 0);
            host._active = host._a;
            host.Field<ListBox>("_lstFailed").SelectedIndex = 0;
            Check(host._a.Selections == 1 && host._b.Selections == 0, "Failed to locate in A");
            retry.PerformClick();
            for (int i = 0; i < 3; i++) Reply(host.Next(), "Fresh");
            host.Finished("Retry in A", 0, 3);
            Check(host._a.Writes.TrueForAll(w => w.EndsWith("=Fresh")), "Retry reused a stale response");
        }
    }

    private static void ReturnToA(bool duringWrite)
    {
        using (var host = new OfflineBatchSmoke(2, "One paragraph", "Another paragraph"))
        {
            host._pane.TriggerTranslate(true);
            var first = host.Next();
            var second = host.Next();
            if (duringWrite) host._onWrite = () => host._active = host._b;
            else host._active = host._b;
            Reply(first, "Late");
            Wait(() => host.Field<ListBox>("_lstFailed").Items.Count == 1, "Expected first rejected write");
            host._active = host._a;
            Reply(second, "Later");
            host.Finished("Return after switch during " + (duringWrite ? "write" : "response"), 2, 0);
        }
    }

    private static void CheckCache()
    {
        using (var host = new OfflineBatchSmoke(1, "Pending before settings save"))
        {
            host._pane.TriggerTranslate(true);
            var pending = host.Next();
            // Saving even the same options must invalidate the old cache.
            typeof(TranslatorPaneControl).GetMethod("SaveAllConfig", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(host._pane, null);
            Reply(pending, "Previous");
            host.Finished("Running batch completes after settings save", 0, 1);
            host._pane.TriggerTranslate(true);
            Reply(host.Next(), "Changed");
            host.Finished("Old batch cannot refill the reset cache", 0, 2);
            Check(host._a.Writes[1].EndsWith("=Changed"), "Old response leaked into the reset cache");
        }
        using (var host = new OfflineBatchSmoke(2, "Repeated paragraph", "Repeated paragraph"))
        {
            host._pane.TriggerTranslate(true);
            Reply(host.Next(), "Shared");
            host.Finished("Duplicate paragraphs share one request", 0, 2);
            host._pane.TriggerTranslate(true);
            host.Finished("Committed translation reused without a new request", 0, 4);
            Check(host._a.Writes.TrueForAll(w => w.EndsWith("=Shared")), "Cached content changed");
            host._onUndo = () => host._active = host._b;
            host._pane.TriggerTranslate(true);
            host.Finished("Cached replies rejected after switch", 2, 4);
        }
        using (var host = new OfflineBatchSmoke(3, "Paragraph one", "Paragraph two", "Paragraph three"))
        {
            host._pane.TriggerTranslate(true);
            var first = host.Next();
            var second = host.Next();
            var third = host.Next();
            Reply(first, "Committed");
            Wait(() => host._a.Writes.Count == 1, "First write before abort");
            host._pane.TriggerAbort();
            Reply(third, "Late");
            Reply(second, "Late");
            host.Finished("Abort after first write", 0, 1);
            host._pane.TriggerTranslate(true);
            Reply(host.Next(), "Fresh");
            Reply(host.Next(), "Fresh");
            host.Finished("Only the first translation survives abort", 0, 4);
            Check(host._a.Writes.FindAll(w => w.EndsWith("=Committed")).Count == 2 &&
                host._a.Writes.FindAll(w => w.EndsWith("=Fresh")).Count == 2, "Reused an aborted response");
        }
    }

    private enum PaneOrder { OldFinishesFirst, NewFinishesFirst, DuringUndoLookup, DuringUndoStart }

    private static void CheckSharedAdapter(PaneOrder order)
    {
        // Connect attaches one adapter to all document panes in the application.
        using (var host = new OfflineBatchSmoke(1, "Old document"))
        using (var other = host.CreatePane(2))
        {
            int records = order == PaneOrder.DuringUndoLookup ? 1 : 2;
            host._b.OnWrite = () => Check(host._started == records && host._ended == records - 1, "Write outside B's undo record");
            Action startNew = () => { host._active = host._b; other.TriggerTranslate(true); };
            if (order == PaneOrder.DuringUndoLookup) host._onUndoLookup = startNew;
            if (order == PaneOrder.DuringUndoStart) host._onUndo = startNew;
            host._pane.TriggerTranslate(true);
            TaskCompletionSource<Payload> old = null;
            if (order == PaneOrder.OldFinishesFirst || order == PaneOrder.NewFinishesFirst)
            {
                old = host.Next();
                startNew();
            }
            var first = host.Next(() => other.IsTranslating);
            var second = host.Next(() => other.IsTranslating);
            if (order != PaneOrder.NewFinishesFirst)
            {
                if (old != null) Reply(old, "Late");
                Wait(() => !host._pane.IsTranslating, "Waiting for first pane");
                Check(host._started == records && host._ended == records - 1, "Old pane ended the active pane's undo record");
            }
            Reply(first, "First");
            Reply(second, "Second");
            Wait(() => !other.IsTranslating, "Waiting for second pane");
            if (order == PaneOrder.NewFinishesFirst)
            {
                Check(host._ended == records, "New pane did not close its own undo record");
                host._active = host._a;
                Reply(old, "Late");
                Wait(() => !host._pane.IsTranslating, "Waiting for first pane after return");
            }
            Check(!host._wrongThread && host._started == records && host._ended == records &&
                host._a.Writes.Count == 0 && host._b.Writes.Count == 2 && NativeHttpProxy.Pending.IsEmpty,
                "Overlapping batches did not keep separate undo records");
            Console.WriteLine("[PASS] Overlapping panes keep B's undo record: " + order);
        }
    }

    private static void CheckWithoutDocument()
    {
        using (var host = new OfflineBatchSmoke(1, "Unused"))
        {
            host._active = null;
            host._pane.SwitchToTab(1);
            host.Field<CheckBox>("_chkAutoCopy").Checked = false;
            host.Field<TextBox>("_txtHelperSrc").Text = "Synthetic text";
            var quick = host.Field<Button>("_btnQuickTr");
            quick.PerformClick();
            Reply(host.Next(() => !quick.Enabled), "Helper");
            Wait(() => quick.Enabled, "Waiting for helper");
            Check(host.Field<TextBox>("_txtHelperDst").Text == "Helper", "Helper required a batch");
            Console.WriteLine("[PASS] Helper without an open document");

            host._pane.SwitchToTab(2);
            var test = host.Field<Button>("_btnTestApi");
            test.PerformClick();
            Reply(host.Next(() => !test.Enabled), "Connected");
            Wait(() => test.Enabled, "Waiting for connection check");
            Check(host.Field<Label>("_lblTestRes").Text.EndsWith("Connected"), "Connection test required a batch");
            Check(!host._wrongThread && host._started == 0 && NativeHttpProxy.Pending.IsEmpty, "Unexpected batch activity");
            Console.WriteLine("[PASS] Connection check without an open document");
        }
    }

    private static void Run()
    {
        CheckWithoutDocument();
        foreach (PaneOrder order in Enum.GetValues(typeof(PaneOrder))) CheckSharedAdapter(order);
        using (var host = new OfflineBatchSmoke(1, "Edit protection"))
        {
            host._pane.TriggerTranslate(true);
            var reply = host.Next();
            host._onWrite = () => host._a.ReadOnly = true;
            Reply(reply, "Late");
            host.Finished("Read-only during write preparation", 1, 0);
        }
        foreach (string change in new[] { "switch", "close", "reopen", "read-only", "rescan", "cancelled rescan" }) Queued(change);
        ReturnToA(false);
        ReturnToA(true);
        CheckCache();
        using (var host = new OfflineBatchSmoke(1, "Before first request"))
        {
            host._onUndo = () => host._active = host._b;
            host._pane.TriggerTranslate(true);
            host.Finished("Switch during undo setup", 1, 0);
        }
        using (var host = new OfflineBatchSmoke(1, new string('a', 5200) + " long paragraph"))
        {
            host._pane.TriggerTranslate(true);
            var first = host.Next();
            host._active = host._b;
            Reply(first, "Partial");
            host.Finished("Interruption between chunks", 1, 0);
        }
        foreach (bool cancel in new[] { false, true })
        using (var host = new OfflineBatchSmoke(1, "Nested Office call"))
        {
            host._onUndo = () => host._a.OnReadOnly = () =>
            {
                if (cancel) host._pane.TriggerAbort();
                else host._active = host._b;
            };
            host._pane.TriggerTranslate(true);
            host.Finished((cancel ? "Abort" : "Switch") + " during request check", cancel ? 0 : 1, 0);
        }
        foreach (bool switched in new[] { false, true })
        using (var host = new OfflineBatchSmoke(1, "Glossary example"))
        {
            typeof(TranslatorPaneControl).GetField("_glossaryText", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(host._pane, "Glossary => Terminology");
            host._pane.TriggerTranslate(true);
            var first = host.Next();
            if (switched) host._active = host._b;
            Reply(first, "Missing placeholder");
            if (!switched) Reply(host.Next(), "Fallback");
            host.Finished("Glossary fallback in " + (switched ? "B" : "A"), switched ? 1 : 0, switched ? 0 : 1);
        }
        foreach (bool switched in new[] { false, true })
        using (var host = new OfflineBatchSmoke(1, "Rate limited paragraph"))
        {
            host._pane.TriggerTranslate(true);
            Reply(host.Next(), "", 429);
            if (switched) host._active = host._b;
            else Reply(host.Next(), "Retried");
            host.Finished("429 retry in " + (switched ? "B" : "A"), switched ? 1 : 0, switched ? 0 : 1);
        }
    }

    [STAThread]
    public static int Main()
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        Exception failed = null;
        using (var dispatcher = new Control())
        {
            dispatcher.CreateControl();
            dispatcher.BeginInvoke(new Action(() =>
            {
                try { Run(); }
                catch (Exception ex) { failed = ex; }
                finally { Application.ExitThread(); }
            }));
            Application.Run();
        }
        if (failed == null) return 0;
        Console.Error.WriteLine(failed);
        return 1;
    }
}
