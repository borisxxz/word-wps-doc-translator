using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// Intercept the timing of two calls. The host mode supplies real COM objects,
// the queue self-test uses the same batch assertions with in-memory tables.
public sealed partial class OfflineComSmoke
{
    private readonly dynamic app;
    public dynamic Documents { get { return app.Documents; } }
    public dynamic ActiveDocument { get { return app.ActiveDocument; } }
    public dynamic ActiveWindow { get { return app.ActiveWindow; } }
    public dynamic UndoRecord { get { return app.UndoRecord; } }
    private Action onScan, beforeWrite;
    public dynamic Selection
    {
        get
        {
            var action = onScan;
            onScan = null;
            if (action != null) action();
            return app.Selection;
        }
    }
    public bool ScreenUpdating
    {
        get { return app.ScreenUpdating; }
        set
        {
            app.ScreenUpdating = value;
            if (value || beforeWrite == null) return;
            var action = beforeWrite;
            beforeWrite = null;
            action();
        }
    }
    private OfflineComSmoke(object application) { app = application; }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Check((args.Length == 1 || args.Length == 2) &&
                (args[0] == "Word" || args[0] == "WPS" || args[0] == "Word-export" || args[0] == "WPS-export" ||
                    args[0] == "--self-test" || args[0] == "--queue-test"), "Invalid smoke test mode.");
            if (args.Length == 1) return OfflineDesktop.Launch(args[0]);
            IntPtr desktop = OfflineDesktop.InitializeChild(args[1]);
            if (args[0].EndsWith("-export", StringComparison.Ordinal)) RunHost(args[0].Split('-')[0], desktop, true);
            else if (args[0] == "Word" || args[0] == "WPS") RunHost(args[0], desktop, false);
            else
            {
                using (var window = new Form())
                using (var current = Process.GetCurrentProcess())
                {
                    Check(OfflineDesktop.Owner(desktop, window.Handle) == current.Id && !window.Visible,
                        "Wrong owner of the private test window.");
                    OfflineDesktop.CheckHost(current.Id);
                }
                var result = (Payload)RustCoreBridge.Invoke("should_skip", new Payload { { "text", "Synthetic input" }, { "targetLang", "zh-CN" } });
                Check(!Convert.ToBoolean(result["skip"]), "Unexpected Rust result");
                Console.WriteLine("[PASS] Private STA desktop, window ownership and Rust core ({0}), no Office host",
                    Environment.Is64BitProcess ? "x64" : "x86");
                OfflineExportFixture.SelfTest();
                if (args[0] == "--queue-test") RunWithMessages(CheckOfflineQueue);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void RunWithMessages(Action run)
    {
        // All pane callbacks, COM access and assertions stay on the same STA.
        Control.CheckForIllegalCrossThreadCalls = true;
        Exception failed = null;
        using (var dispatcher = new Control())
        {
            dispatcher.CreateControl();
            dispatcher.BeginInvoke(new Action(() =>
            {
                try { run(); }
                catch (Exception ex) { failed = ex; }
                finally { Application.ExitThread(); }
            }));
            Application.Run();
        }
        if (failed != null) throw new InvalidOperationException("Pane smoke failed", failed);
    }

    private static void CheckOfflineQueue()
    {
        Console.WriteLine("[SIMULATED] Checking restore, selection, view and export actions with in-memory documents");
        OfflineDocumentSmoke.RunChecks();
        OfflineBatchSmoke.RunChecks();
        Console.WriteLine("[SIMULATED] Replaying the host batch cases with in-memory tables");
        var host = new OfflineTableHost();
        var a = new OfflineTableHost.Document(host, "A");
        var b = new OfflineTableHost.Document(host, "B");
        a.Activate();
        var runner = new OfflineComSmoke(host);
        using (var adapter = new WordTranslateAdapter(runner))
            runner.CheckBatchCases(adapter, a, b, a.Text, b.Text);
        runner.CheckReopen(a, b, () =>
        {
            var reopened = new OfflineTableHost.Document(host, "B");
            reopened.Activate();
            return reopened;
        });
    }

    private static void RunHost(string kind, IntPtr desktop, bool exportOnly)
    {
        bool word = kind == "Word";
        string name = word ? "WINWORD" : "wps";
        string progId = word ? "Word.Application" : "KWPS.Application";
        var prior = Process.GetProcessesByName(name).Select(p => p.Id).ToArray();
        var docs = new List<object>();
        dynamic app = null;
        bool owned = false;
        try
        {
            app = Activator.CreateInstance(Type.GetTypeFromProgID(progId, true));
            // Existing Office command lines can contain private file names.
            // Ask for command lines only for newly created candidate processes.
            var candidates = Process.GetProcessesByName(name).Select(p => p.Id).Except(prior).ToArray();
            Check(candidates.Length != 0, "No new Office process was created.");
            string filter = string.Join(" OR ", candidates.Select(id => "ProcessId=" + id));
            var fresh = new HashSet<int>();
            using (var processes = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='" +
                name + ".exe' AND (" + filter + ")"))
            foreach (var p in processes.Get())
            {
                int id = Convert.ToInt32(p["ProcessId"]);
                if (Convert.ToString(p["CommandLine"]).IndexOf("/Automation", StringComparison.OrdinalIgnoreCase) >= 0)
                    fresh.Add(id);
            }
            Check(fresh.Count != 0 && !app.Visible && app.Documents.Count == 0 && app.Windows.Count == 0,
                "Could not verify a new, hidden, empty automation instance");
            string hostVersion = null;
            int hostPid = 0;
            Action checkWindow = () =>
            {
                int pid = OfflineDesktop.Owner(desktop, new IntPtr((int)app.ActiveWindow.Hwnd));
                Check(fresh.Contains(pid) && !app.Visible && app.Documents.Count == docs.Count, "Unexpected host window or document");
                Check(hostPid == 0 || hostPid == pid, "The automation process changed.");
                hostPid = pid;
                owned = true;
                string version = OfflineDesktop.CheckHost(pid);
                Check(hostVersion == null || hostVersion == version, "Unexpected host version change.");
                hostVersion = version;
            };
            foreach (string side in new[] { "A", "B" })
            {
                var dir = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, kind, side));
                var path = Path.Combine(dir.FullName, "fixture.docx");
                Check(!File.Exists(path), "Fixture already exists.");
                dynamic doc = app.Documents.Add();
                docs.Add(doc);
                checkWindow();
                app.DisplayAlerts = 0;
                doc.Range().Text = "Heading " + side + "\r";
                int pos = doc.Content.End - 1;
                dynamic table = doc.Tables.Add(doc.Range(pos, pos), 1, 2);
                table.Cell(1, 1).Range.Text = "Left " + side;
                table.Cell(1, 2).Range.Text = "Right " + side;
                doc.SaveAs2(path, 16, false, Type.Missing, false); // exclude from recent files
                Check(String.Equals(doc.FullName, path, StringComparison.OrdinalIgnoreCase), "Unexpected fixture path");
                doc.TrackRevisions = true;
            }
            Console.WriteLine("[{0} {1}, COM {2}] New hidden instance on private desktop, pid={3}", kind, hostVersion, app.Version, hostPid);
            RunWithMessages(() =>
            {
                var runner = new OfflineComSmoke((object)app);
                runner.CheckExports(kind, docs, checkWindow);
                if (exportOnly) return;
                runner.Exercise(docs[0], docs[1]);
                runner.CheckReopen(docs[0], docs[1], () =>
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, kind, "B", "fixture.docx");
                    dynamic previous = docs[1];
                    Check(File.Exists(path) && String.Equals(previous.FullName, path, StringComparison.OrdinalIgnoreCase),
                        "Unexpected document before reopening B");
                    previous.Close(0);
                    docs.RemoveAt(1);
                    checkWindow();
                    object miss = Type.Missing;
                    // No recent-file entry and no visible window.
                    dynamic reopened = app.Documents.Open(path, false, false, false, miss, miss, false, miss, miss, miss, miss, false);
                    docs.Add(reopened);
                    reopened.Activate();
                    checkWindow();
                    return reopened;
                });
            });
        }
        finally
        {
            foreach (dynamic doc in docs) doc.Close(0);
            if (owned && app.Documents.Count == 0 && !app.Visible) app.Quit(0);
        }
    }

    private static void Wait(Func<bool> ready, string phase)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (ready()) return;
            Thread.Sleep(5);
        } while (timer.ElapsedMilliseconds < 10000);
        throw new TimeoutException(phase);
    }

    private static T Field<T>(TranslatorPaneControl pane, string name)
    {
        return (T)typeof(TranslatorPaneControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pane);
    }

    private static TranslatorPaneControl CreatePane(WordTranslateAdapter adapter)
    {
        var pane = new TranslatorPaneControl { Size = new System.Drawing.Size(490, 760) };
        pane.CreateControl();
        pane.AttachAdapter(adapter);
        Field<CheckBox>(pane, "_chkAutoCopy").Checked = false;
        return pane;
    }

    private static TaskCompletionSource<Payload> NextRequest()
    {
        TaskCompletionSource<Payload> reply = null;
        Wait(() => NativeHttpProxy.Pending.TryDequeue(out reply), "Expected a translation request");
        return reply;
    }

    private static void Reply(TaskCompletionSource<Payload> reply, string text)
    {
        reply.SetResult(new Payload { { "status", 200 }, { "body", "[{\"translations\":[{\"text\":\"" + text + "\"}]}]" } });
    }

    private static void CheckDocument(dynamic doc, string expected)
    {
        Check(doc.Range().Text == expected, "Unexpected text or paragraph/cell boundary");
        Check(doc.Tables.Count == 1 && doc.Tables.Item(1).Range.Cells.Count == 2, "Table changed");
        Check(doc.TrackRevisions && doc.Revisions.Count == 0, "Track changes was not restored cleanly");
    }

    private static void CheckTabOrder(TranslatorPaneControl pane)
    {
        var focus = new List<Control>();
        Control current = null;
        while (pane.SelectNextControl(current, true, true, true, false))
        {
            current = pane.ActiveControl;
            Check(current != null && !focus.Contains(current), "Tab traversal loop");
            focus.Add(current);
        }
        int previous = -1;
        foreach (string id in new[] { "_btnLang", "_cboActiveProfile", "_cboSrcLang", "_btnSwapLang", "_cboTgtLang",
            "_btnTransAll", "_btnTransSel", "_btnViewBi", "_btnViewSrc", "_btnViewTgt", "_btnExpTgt", "_btnExpBi", "_btnRest" })
        {
            int index = focus.IndexOf(Field<Control>(pane, id));
            Check(index > previous, "Missing or misordered Tab target: " + id);
            previous = index;
        }
    }

    private static void CheckOtherPlacements(WordTranslateAdapter adapter, dynamic a, dynamic b, string originalA, string originalB)
    {
        foreach (string placement in new[] { "above", "below", "replace", "selection" })
        {
            a.Tables.Item(1).Cell(1, 2).Range.Select();
            Payload result;
            if (placement == "selection")
                result = (Payload)adapter.HandleSyncRpc("doc.replaceSelection", new Payload { { "text", "Target" } });
            else
            {
                var scan = (Payload)adapter.HandleSyncRpc("doc.scanUnits", new Payload { { "body", false }, { "includeRuns", false } });
                var table = (List<Payload>)scan["units"];
                Check(table.Count == 2 && (string)table[1]["text"] == "Right A", "Unexpected table scope");
                result = (Payload)adapter.HandleSyncRpc("doc.applyTranslation", new Payload {
                    { "unitId", table[1]["id"] }, { "payload", new Payload { { "placement", placement }, { "translatedText", "Target" } } }
                });
            }
            Check((bool)result["ok"], "Write refused for " + placement);
            string expected = placement == "above" ? "Target\rRight A" : placement == "below" ? "Right A\rTarget" : "Target";
            CheckDocument(a, originalA.Replace("Right A", expected));
            CheckDocument(b, originalB);
            a.Undo(1);
            CheckDocument(a, originalA);
            Console.WriteLine("[PASS] {0}, active=A, writes=1, cells=2, revisions=0, one undo", placement);
        }
    }

    private void CheckBatchCases(WordTranslateAdapter adapter, dynamic a, dynamic b, string originalA, string originalB)
    {
        using (var pane = CreatePane(adapter))
            CheckQueuedSwitch(pane, a, b, originalA, originalB);
        CheckOverlappingPanes(adapter, a, b, originalA, originalB, true);
        CheckOverlappingPanes(adapter, a, b, originalA, originalB, false);
        using (var pane = CreatePane(adapter))
            CheckPartialBatch(pane, a, b, originalA, originalB);
        CheckBookmarkRestore(adapter, a, b, originalA, originalB);
    }

    private static int TranslationBookmarks(dynamic doc)
    {
        int count = 0;
        bool show = Convert.ToBoolean(doc.Bookmarks.ShowHidden);
        try
        {
            doc.Bookmarks.ShowHidden = true;
            for (int i = 1; i <= doc.Bookmarks.Count; i++)
            {
                string name = doc.Bookmarks.Item(i).Name;
                if (name.StartsWith("_DT_ORIG_") || name.StartsWith("_DT_TR_")) count++;
            }
        }
        finally { doc.Bookmarks.ShowHidden = show; }
        return count;
    }

    private void CheckBookmarkRestore(WordTranslateAdapter adapter, dynamic a, dynamic b, string originalA, string originalB)
    {
        // Create the real bookmark pairs in the body and both cells. Keep
        // translation and restoration as two independently undoable actions.
        a.Activate();
        var scan = (Payload)adapter.HandleSyncRpc("doc.scanUnits", new Payload { { "includeRuns", false } });
        var units = (List<Payload>)scan["units"];
        Check(units.Count == 3 && TranslationBookmarks(a) == 0, "Expected three untranslated paragraphs");
        adapter.HandleSyncRpc("doc.beginUndoGroup", null);
        try
        {
            for (int i = units.Count - 1; i >= 0; i--)
            {
                var result = (Payload)adapter.HandleSyncRpc("doc.applyTranslation", new Payload {
                    { "unitId", units[i]["id"] },
                    { "payload", new Payload { { "placement", "below" }, { "translatedText", "Fresh" } } }
                });
                Check((bool)result["ok"], "Could not insert the translation for restoration");
            }
        }
        finally { adapter.HandleSyncRpc("doc.endUndoGroup", null); }
        string bilingual = originalA.Replace("Heading A", "Heading A\rFresh")
            .Replace("Left A", "Left A\rFresh").Replace("Right A", "Right A\rFresh");
        CheckDocument(a, bilingual);
        Check(TranslationBookmarks(a) == 6, "Missing original or translation bookmark");
        bool refused = false;
        try { adapter.RestoreOriginal(() => { b.Activate(); return true; }); }
        catch (InvalidOperationException ex) { refused = ex.Message.Contains("Active document changed"); }
        Check(refused && app.ActiveDocument.FullName == b.FullName, "Restore continued after switching to B");
        CheckDocument(b, originalB);
        a.Activate();
        Check(adapter.RestoreOriginal(() => false) == null, "Restore continued after cancellation");
        CheckDocument(a, bilingual);
        Check(TranslationBookmarks(a) == 6, "Bookmarks lost on cancelled or blocked restore");
        Console.WriteLine("[PASS] Switch and cancel during restore confirmation: all 3 pairs intact");

        var restored = adapter.RestoreOriginal(() => true);
        Check((int)restored["removed"] == 3 && TranslationBookmarks(a) == 0, "Incomplete restore");
        CheckDocument(a, originalA);
        Check(app.UndoRecord.CustomRecordLevel == 0 && NativeHttpProxy.Pending.IsEmpty, "Restore left pending work");
        a.Undo(1);
        CheckDocument(a, bilingual);
        Check(TranslationBookmarks(a) == 6, "Undo did not recover all bookmark pairs");
        a.Undo(1);
        CheckDocument(a, originalA);
        CheckDocument(b, originalB);
        Check(TranslationBookmarks(a) == 0, "Undo left translation bookmarks");
        Console.WriteLine("[PASS] Restore body and both cells: one undo for restore, one for translation");
    }

    private static void CheckQueuedSwitch(TranslatorPaneControl pane, dynamic a, dynamic b, string originalA, string originalB)
    {
        // Two outstanding requests leave one paragraph waiting for a slot.
        Field<NumericUpDown>(pane, "_numConcurrency").Value = 2;
        pane.TriggerTranslate(false);
        var first = NextRequest();
        var second = NextRequest();
        var failed = Field<ListBox>(pane, "_lstFailed");
        b.Activate();
        Reply(first, "Late");
        Wait(() => failed.Items.Count > 0 || !NativeHttpProxy.Pending.IsEmpty, "Reject first response in B");
        Check(NativeHttpProxy.Pending.IsEmpty, "Queued paragraph sent after switching to B");
        a.Activate();
        Reply(second, "Later");
        Wait(() => !pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, "Finish old batch after returning to A");
        Check(!pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty && failed.Items.Count == 3,
            "Old batch resumed after returning to A");
        CheckDocument(a, originalA);
        CheckDocument(b, originalB);

        Field<Button>(pane, "_btnRetryFailed").PerformClick();
        for (int i = 0; i < 3; i++) Reply(NextRequest(), "Fresh");
        Wait(() => !pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, "Retry all three paragraphs");
        Check(!pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty && failed.Items.Count == 0, "Unexpected retry count");
        string expected = originalA.Replace("Heading A", "Heading A\rFresh")
            .Replace("Left A", "Left A\rFresh").Replace("Right A", "Right A\rFresh");
        CheckDocument(a, expected);
        CheckDocument(b, originalB);
        a.Undo(1);
        CheckDocument(a, originalA);
        Console.WriteLine("[PASS] A-B-A: 2 initial requests, 0 late writes, 3 fresh retry requests and writes, one undo");
    }

    private void CheckOverlappingPanes(WordTranslateAdapter adapter, dynamic a, dynamic b,
        string originalA, string originalB, bool oldFirst)
    {
        using (var old = CreatePane(adapter))
        using (var current = CreatePane(adapter))
        {
            a.Activate();
            a.Tables.Item(1).Cell(1, 2).Range.Select();
            old.TriggerTranslate(true);
            var late = NextRequest();

            b.Activate();
            Field<CheckBox>(current, "_chkBody").Checked = false;
            Field<CheckBox>(current, "_chkTables").Checked = true;
            current.TriggerTranslate(false);
            var first = NextRequest();
            var second = NextRequest();
            Reply(first, "Fresh");
            Wait(() => b.Range().Text.Contains("\rFresh"), "First B write");
            string partial = b.Range().Text;
            Check(partial == originalB.Replace("Left B", "Left B\rFresh") ||
                partial == originalB.Replace("Right B", "Right B\rFresh"), "Expected exactly one translated B cell");

            // Make a premature EndCustomRecord observable by completing the
            // old pane between two real writes, then checking a single Undo.
            if (oldFirst)
            {
                Reply(late, "Late");
                Wait(() => !old.IsTranslating, "Finish A between B writes");
                CheckDocument(a, originalA);
                CheckDocument(b, partial);
                Check(app.ActiveDocument.FullName == b.FullName, "A took focus from B");
            }
            Reply(second, "Fresh");
            Wait(() => !current.IsTranslating, "Finish B");
            if (!oldFirst)
            {
                a.Activate();
                Reply(late, "Late");
                Wait(() => !old.IsTranslating, "Reject obsolete A response after B");
                Check(app.ActiveDocument.FullName == a.FullName, "Unexpected window after returning to A");
                b.Activate();
            }
            Check(NativeHttpProxy.Pending.IsEmpty && Field<ListBox>(old, "_lstFailed").Items.Count == 1 &&
                Field<ListBox>(current, "_lstFailed").Items.Count == 0, "Unexpected request or failure count");
            Check(app.UndoRecord.CustomRecordLevel == 0, "Leaked undo record after overlapping panes");
            CheckDocument(a, originalA);
            CheckDocument(b, originalB.Replace("Left B", "Left B\rFresh").Replace("Right B", "Right B\rFresh"));
            b.Undo(1);
            CheckDocument(b, originalB);
            CheckDocument(a, originalA);
            a.Activate();
            Console.WriteLine("[PASS] Overlapping panes, {0} finishes first: A writes=0, B writes=2, one B undo",
                oldFirst ? "A" : "B");
        }
    }

    private static void CheckPartialBatch(TranslatorPaneControl pane, dynamic a, dynamic b, string originalA, string originalB)
    {
        pane.TriggerTranslate(false);
        var first = NextRequest();
        var second = NextRequest();
        var third = NextRequest();
        Reply(first, "First");
        Wait(() => a.Range().Text.Contains("\rFirst"), "First write");
        pane.TriggerAbort();
        Reply(second, "Late");
        Reply(third, "Late");
        Wait(() => !pane.IsTranslating, "Abort with two requests pending");
        string actual = a.Range().Text;
        Check(actual.Length == originalA.Length + "\rFirst".Length && actual.Replace("\rFirst", "") == originalA,
            "Abort lost a committed paragraph or allowed a late write");
        CheckDocument(b, originalB);
        a.Undo(1);
        CheckDocument(a, originalA);
        Console.WriteLine("[PASS] Abort after first write, active=A, writes=1, two late replies ignored, one undo");
    }

    private static void CheckExistingRevision(WordTranslateAdapter adapter, dynamic doc)
    {
        doc.Range(0, 0).InsertBefore("Review ");
        int count = doc.Revisions.Count;
        string reviewed = doc.Range().Text;
        Check(count > 0, "Could not create a tracked edit");
        doc.Tables.Item(1).Cell(1, 2).Range.Select();
        adapter.HandleSyncRpc("doc.replaceSelection", new Payload { { "text", "Target" } });
        Check(doc.Range().Text == reviewed.Replace("Right A", "Target") && doc.Revisions.Count == count,
            "Replacing a table cell changed a revision outside it");
        doc.Undo(1);
        Check(doc.TrackRevisions && doc.Revisions.Count == count && doc.Range().Text == reviewed, "Existing revision lost on undo");
        Console.WriteLine("[PASS] Existing revision preserved across table edit and undo");
    }

    private void CheckBlockedRetry(TranslatorPaneControl pane, int expectedFailures)
    {
        var failed = Field<ListBox>(pane, "_lstFailed");
        Check(failed.Items.Count == expectedFailures, "Unexpected failed paragraph count");
        int start = app.Selection.Start, end = app.Selection.End;
        failed.SelectedIndex = 0;
        Check(app.Selection.Start == start && app.Selection.End == end, "Located a paragraph in the wrong document");
        Check(failed.SelectedIndex == -1, "Blocked location cannot be selected again");
        Check(Field<Label>(pane, "_lblStatus").Text.Contains("原文档"), "Expected location error");
        var retry = Field<Button>(pane, "_btnRetryFailed");
        Check(retry.CanSelect, "Missing retry button");
        retry.PerformClick();
        Check(!pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty, "Retried from the wrong document");
    }

    private void CheckReopen(dynamic a, dynamic b, Func<object> reopen)
    {
        string originalA = a.Range().Text, originalB = b.Range().Text, path = b.FullName;
        int revisions = a.Revisions.Count;
        bool updating = app.ScreenUpdating;
        using (var adapter = new WordTranslateAdapter(this))
        using (var pane = CreatePane(adapter))
        {
            b.Activate();
            Field<NumericUpDown>(pane, "_numConcurrency").Value = 1;
            pane.TriggerTranslate(false);
            var late = NextRequest();
            dynamic current = reopen();
            Check(current.FullName == path && app.ActiveDocument.FullName == path, "Reopened B is not active at the same path");
            current.TrackRevisions = true;
            CheckDocument(current, originalB);
            Reply(late, "Late");
            Wait(() => !pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, "Reject old batch in reopened B");
            Check(!pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty, "Another request sent after reopening B");
            CheckBlockedRetry(pane, 3);
            CheckDocument(current, originalB);

            current.Tables.Item(1).Cell(1, 2).Range.Select();
            pane.TriggerTranslate(true);
            Reply(NextRequest(), "Fresh");
            Wait(() => !pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, "Translate new selection in reopened B");
            Check(!pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty && Field<ListBox>(pane, "_lstFailed").Items.Count == 0,
                "Unexpected request or failure after rescanning B");
            CheckDocument(current, originalB.Replace("Right B", "Right B\rFresh"));
            current.Undo(1);
            CheckDocument(current, originalB);
            Check(a.Range().Text == originalA && a.TrackRevisions && a.Revisions.Count == revisions, "A changed when reopening B");
            Check(app.ScreenUpdating == updating && app.UndoRecord.CustomRecordLevel == 0, "Leaked host state after reopening B");
            Console.WriteLine("[PASS] Same-path reopen: 1 old request, 0 writes, locate and retry blocked, 1 fresh write, one undo");
        }
    }

    private void Exercise(dynamic a, dynamic b)
    {
        string originalA = a.Range().Text, originalB = b.Range().Text;
        bool updating = app.ScreenUpdating;
        using (var adapter = new WordTranslateAdapter(this))
        {
            foreach (string phase in new[] { "scan", "response", "write" })
            foreach (bool cancel in new[] { true, false })
            using (var pane = CreatePane(adapter))
            {
                a.Activate();
                a.Tables.Item(1).Cell(1, 2).Range.Select();
                bool fired = false;
                Action interrupt = () => { fired = true; if (cancel) pane.TriggerAbort(); else b.Activate(); };
                if (phase == "scan") onScan = interrupt;
                if (phase == "write") beforeWrite = interrupt;
                pane.TriggerTranslate(true);
                if (phase != "scan")
                {
                    var reply = NextRequest();
                    if (phase == "response") interrupt();
                    Reply(reply, "Late");
                }
                Wait(() => !pane.IsTranslating || !NativeHttpProxy.Pending.IsEmpty, phase);
                Check(fired && !pane.IsTranslating && NativeHttpProxy.Pending.IsEmpty, "Unexpected request during " + phase);
                CheckDocument(a, originalA);
                CheckDocument(b, originalB);
                Check(app.ScreenUpdating == updating, "ScreenUpdating was not restored");
                Check(app.UndoRecord.CustomRecordLevel == 0, "Leaked undo record");
                if (!cancel && phase != "scan")
                    CheckBlockedRetry(pane, 1);
                Check(app.ActiveDocument.FullName == (cancel ? a.FullName : b.FullName), "Unexpected active document");
                Console.WriteLine("[PASS] {0} during {1}, active={2}, writes=0", cancel ? "abort" : "switch", phase, cancel ? "A" : "B");
                if (!cancel && phase != "scan")
                {
                    a.Activate();
                    a.Range(0, 0).Select();
                    Field<ListBox>(pane, "_lstFailed").SelectedIndex = 0;
                    Check(app.Selection.Start == a.Tables.Item(1).Cell(1, 2).Range.Start, "Cannot locate after switching back");
                }
            }

            a.Activate();
            var scan = (Payload)adapter.HandleSyncRpc("doc.scanUnits", new Payload { { "tables", false }, { "includeRuns", false } });
            var body = (List<Payload>)scan["units"];
            Check(body.Count == 1 && (string)body[0]["text"] == "Heading A", "Body scope included table cells");
            CheckBatchCases(adapter, a, b, originalA, originalB);
            using (var pane = CreatePane(adapter))
            {
                CheckTabOrder(pane);
                Field<Button>(pane, "_btnLang").PerformClick();
                CheckTabOrder(pane);
                Console.WriteLine("[PASS] WinForms Tab traversal in Chinese and English");
                pane.SwitchToTab(1);
                var src = Field<TextBox>(pane, "_txtHelperSrc");
                var dst = Field<TextBox>(pane, "_txtHelperDst");
                var quick = Field<Button>(pane, "_btnQuickTr");
                src.Text = "Old helper input";
                quick.PerformClick();
                var stale = NextRequest();
                var staleSource = Field<CancellationTokenSource>(pane, "_quickCts");
                src.Clear();
                Check(staleSource.IsCancellationRequested && quick.Enabled && dst.Text == "", "Clear did not reset the helper");
                src.Text = "New helper input";
                quick.PerformClick();
                var current = NextRequest();
                a.Tables.Item(1).Cell(1, 2).Range.Select();
                pane.TriggerTranslate(true);
                var batch = NextRequest();
                Reply(stale, "Stale");
                Wait(() =>
                {
                    try { var token = staleSource.Token; return false; }
                    catch (ObjectDisposedException) { return true; }
                }, "Old helper completion");
                Check(dst.Text == "" && !quick.Enabled && pane.IsTranslating, "Stale result affected another request");
                Reply(current, "Fresh");
                Wait(() => quick.Enabled, "New helper result");
                Reply(batch, "Target");
                Wait(() => !pane.IsTranslating, "Normal write");
                Check(dst.Text == "Fresh" && NativeHttpProxy.Pending.IsEmpty, "New helper/batch interfered");
                CheckDocument(a, originalA.Replace("Right A", "Right A\rTarget"));
                CheckDocument(b, originalB);
                a.Undo(1);
                CheckDocument(a, originalA);
                Console.WriteLine("[PASS] Clear and restart helper, active=A, writes=1, cells=2, revisions=0, one undo");
            }
            CheckOtherPlacements(adapter, a, b, originalA, originalB);
            CheckExistingRevision(adapter, a);
            CheckDocument(b, originalB);
        }
    }
}
