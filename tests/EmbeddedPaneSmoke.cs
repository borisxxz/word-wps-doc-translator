using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

// Runs on a new, non-interactive desktop. No global SendKeys or foreground changes.
internal sealed class EmbeddedPaneSmoke
{
    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr key, IntPtr data);

    private IntPtr desktop;
    private int pid;
    private dynamic api;
    private string Step(string command) { return api.TestPane(command); }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private void Wait(Func<bool> ready, string phase, bool includePane = true)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (ready()) return;
            Thread.Sleep(40);
        } while (timer.ElapsedMilliseconds < 10000);
        throw new TimeoutException(includePane ? phase + " (" + Step("state") + ")" : phase);
    }

    private bool OnTestDesktop(IntPtr root)
    {
        bool found = false;
        EnumDesktopWindows(desktop, (w, _) => { if (w == root) found = true; return true; }, IntPtr.Zero);
        return root != IntPtr.Zero && found;
    }

    private void OpenPane(IntPtr root, bool word)
    {
        if (word)
        {
            var frame = AutomationElement.FromHandle(root);
            var condition = new PropertyCondition(AutomationElement.NameProperty, "文档翻译");
            AutomationElementCollection tabs = null;
            Wait(() => (tabs = frame.FindAll(TreeScope.Descendants, condition)).Count > 0, "Word ribbon tab", false);
            Check(tabs.Count == 1, "Ambiguous ribbon. Use a profile without another translator add-in.");
            ((SelectionItemPattern)tabs[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            AutomationElement toggle = null;
            Wait(() => (toggle = frame.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, "翻译面板"))) != null, "Word ribbon button", false);
            ((InvokePattern)toggle.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
        else
        {
            // WPS's Qt ribbon does not expose individual UI Automation controls.
            Step("open");
        }
        Wait(() => Step("focus") == "_btnLang", "Ribbon did not transfer focus to the pane");
        IntPtr child = new IntPtr(long.Parse(Step("handle")));
        int owner;
        GetWindowThreadProcessId(child, out owner);
        Check(owner == pid && GetAncestor(child, 2) == root, "Not embedded in the test document window");
    }

    private string Move(string key)
    {
        string old = Step("focus");
        Step(key);
        string current = "";
        Wait(() => (current = Step("focus")) != "" && current != old, key + " from " + old);
        return current;
    }

    private void CancelDialog(string title)
    {
        Step("space");
        IntPtr dialog = IntPtr.Zero;
        Wait(() =>
        {
            EnumDesktopWindows(desktop, (w, _) =>
            {
                int owner;
                GetWindowThreadProcessId(w, out owner);
                if (owner != pid || !IsWindowVisible(w)) return true;
                var caption = new StringBuilder(128);
                GetWindowText(w, caption, caption.Capacity);
                if (caption.ToString() == title) dialog = w;
                return true;
            }, IntPtr.Zero);
            return dialog != IntPtr.Zero;
        }, title, false);
        var cancel = GetDlgItem(dialog, 2);
        // GWL_STYLE, BS_TYPEMASK, BS_DEFPUSHBUTTON. Check before sending Esc.
        bool defaultCancel = cancel != IntPtr.Zero && (GetWindowLong(cancel, -16) & 15) == 1;
        try
        {
            Check(cancel != IntPtr.Zero && PostMessage(cancel, 0x100, (IntPtr)27, (IntPtr)1), "Cannot press Esc in " + title);
            Wait(() => !IsWindowVisible(dialog), "Esc did not close " + title, false);
        }
        finally
        {
            // Do not leave our private host blocked on a modal dialog if a check fails.
            if (IsWindowVisible(dialog) && OnTestDesktop(dialog))
                PostMessage(dialog, 0x111, (IntPtr)2, IntPtr.Zero); // WM_COMMAND, IDCANCEL
        }
        Check(defaultCancel, "Cancel is not the default in " + title);
    }

    private void Exercise(dynamic a, dynamic b, string originalA, string originalB)
    {
        var order = new List<string> { Step("focus") };
        while (order.Last() != "_btnRest" && order.Count < 40) order.Add(Move("tab"));
        var expected = new[] { "_btnLang", "_cboActiveProfile", "_cboSrcLang", "_btnSwapLang", "_cboTgtLang",
            "_btnTransAll", "_btnTransSel", "_btnViewBi", "_btnViewSrc", "_btnViewTgt", "_btnExpTgt", "_btnExpBi", "_btnRest" };
        Check(order.Where(expected.Contains).SequenceEqual(expected), "Tab order: " + string.Join(", ", order));
        CancelDialog("确认文档还原");
        Wait(() => Step("focus") == "_btnRest", "Restore cancellation lost focus");
        for (int i = order.Count - 2; i >= 0; i--)
            Check(Move("back") == order[i], "Shift+Tab did not reach " + order[i]);
        foreach (string id in order.Skip(1))
        {
            Check(Move("tab") == id, "Cannot return to " + id);
            if (id == "_btnTransSel") break;
        }
        Console.WriteLine("[PASS] Embedded pane, forward/reverse keyboard order, cancel restore");

        foreach (bool move in new[] { false, true })
        {
            Step("space");
            Wait(() => Step("pending") == "1" && Step("focus") == "_btnAbort", "Abort not focused");
            string afterAbort = move ? Move("tab") : "_btnTransSel";
            Step("escape");
            Wait(() => Step("cancelled") == "True", "Esc cancellation");
            Step("reply");
            Wait(() => Step("running") == "False" && Step("focus") == afterAbort, "Focus after abort");
            Check(a.Content.Text == originalA && b.Content.Text == originalB, "Write after abort");
            if (move) Check(Move("back") == "_btnTransSel", "Cannot return to selection translation");
        }
        Console.WriteLine("[PASS] Esc, ignored late response, focus restored unless the user moved");

        Step("space");
        Wait(() => Step("pending") == "1", "New batch");
        b.Activate();
        Step("reply");
        Wait(() => Step("running") == "False" && Step("failed") == "1", "Expected one blocked paragraph");
        Step("locate");
        Check(b.Application.ActiveDocument.FullName == b.FullName, "Cross-document location");
        a.Activate();
        a.Range(0, 0).Select();
        Step("locate");
        Check(a.Application.Selection.Start == a.Paragraphs.Item(2).Range.Start, "Cannot locate after returning");
        Step("replace");
        Wait(() => Step("focus") == "_btnRetryFailed", "Retry focus");
        CancelDialog("确认替换原文");
        Wait(() => Step("running") == "False" && Step("focus") == "_btnRetryFailed", "Retry cancellation lost focus");
        Check(Step("pending") == "0" && Step("failed") == "1", "Unexpected retry request or lost failure");
        Check(a.Content.Text == originalA && b.Content.Text == originalB, "Write after cancellation");
        Console.WriteLine("[PASS] Locate after switching back, cancel replacement retry, no new request or write");
    }

    private void Run(bool word, string name)
    {
        var image = word ? "WINWORD" : "wps";
        var prior = Process.GetProcessesByName(image).Select(p => p.Id).ToArray();
        var docs = new List<object>();
        dynamic app = null, addin = null;
        bool owned = false;
        int? originalState = null;
        try
        {
            app = Activator.CreateInstance(Type.GetTypeFromProgID(word ? "Word.Application" : "KWPS.Application", true));
            var fresh = new HashSet<int>();
            using (var query = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='" + image + ".exe'"))
            foreach (var p in query.Get())
            {
                int id = Convert.ToInt32(p["ProcessId"]);
                if (!prior.Contains(id) && Convert.ToString(p["CommandLine"]).IndexOf("/Automation", StringComparison.OrdinalIgnoreCase) >= 0)
                    fresh.Add(id);
            }
            Check(fresh.Count > 0 && !app.Visible && app.Windows.Count == 0 && app.Documents.Count == 0, "No new empty host");
            foreach (string side in new[] { "B", "A" })
            {
                var folder = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, image, side));
                string path = Path.Combine(folder.FullName, "fixture.docx");
                Check(!File.Exists(path), "Fixture already exists");
                dynamic doc = app.Documents.Add();
                docs.Add(doc);
                var hwnd = new IntPtr((int)app.ActiveWindow.Hwnd);
                GetWindowThreadProcessId(hwnd, out pid);
                Check(fresh.Contains(pid) && OnTestDesktop(GetAncestor(hwnd, 2)) && !app.Visible &&
                    app.Documents.Count == docs.Count, "Window is outside the private desktop");
                owned = true;
                app.DisplayAlerts = 0;
                doc.Range().Text = "Heading " + side + "\rSynthetic source paragraph " + side;
                doc.SaveAs2(path, 16, false, Type.Missing, false);
                Check(doc.FullName == path, "Unexpected document path");
            }

            dynamic a = docs[1], b = docs[0];
            string originalA = a.Content.Text, originalB = b.Content.Text;
            a.Activate();
            a.Paragraphs.Item(2).Range.Select();
            app.Visible = true;
            originalState = (int)app.WindowState;
            app.WindowState = 1;
            IntPtr root = GetAncestor(new IntPtr((int)app.ActiveWindow.Hwnd), 2);
            int rootOwner;
            GetWindowThreadProcessId(root, out rootOwner);
            Check(OnTestDesktop(root), "Host changed desktop");
            Check(fresh.Contains(rootOwner), "Unknown host frame process");
            Check(app.ActiveDocument.FullName == a.FullName, "Unexpected test document");
            app.COMAddIns.Update();
            addin = app.COMAddIns.Item(name + ".Connect");
            addin.Connect = true;
            api = addin.Object;
            Check(api != null, "The host did not load the temporary add-in");
            Console.WriteLine("[{0} {1}] {2}", image, app.Version, word ? "Word ribbon button" : "WPS ribbon callback");
            OpenPane(root, word);
            Exercise(a, b, originalA, originalB);
        }
        finally
        {
            try
            {
                if (addin != null && addin.Connect) addin.Connect = false;
            }
            finally
            {
                if (originalState.HasValue) app.WindowState = originalState.Value;
                foreach (dynamic doc in docs) doc.Close(0);
                if (owned && app.Documents.Count == 0) app.Quit(0);
            }
        }
    }

    // A new desktop must be selected before any STA/OLE window is created.
    [MTAThread]
    public static int Main(string[] args)
    {
        try
        {
            var trial = new EmbeddedPaneSmoke();
            trial.desktop = CreateDesktop("DtPane" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            Check(trial.desktop != IntPtr.Zero && SetThreadDesktop(trial.desktop), "Cannot create private desktop");
            trial.Run(args[0] == "Word", args[1]);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
