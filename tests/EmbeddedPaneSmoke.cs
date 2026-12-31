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
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Bounds rect);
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

    private void Wait(Func<bool> ready, string phase, bool includePane = true, int timeoutMs = 10000)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (ready()) return;
            Thread.Sleep(40);
        } while (timer.ElapsedMilliseconds < timeoutMs);
        throw new TimeoutException(includePane ? phase + " (" + Step("state") + ")" : phase);
    }

    private bool OnTestDesktop(IntPtr root)
    {
        bool found = false;
        EnumDesktopWindows(desktop, (w, _) => { if (w == root) found = true; return true; }, IntPtr.Zero);
        return root != IntPtr.Zero && found;
    }

    private void ClickWordButton(IntPtr root, AutomationElement button)
    {
        // UIA Invoke can put Word in keyboard navigation mode and keep focus
        // on the ribbon. Locate the actual button via UIA, then click its center.
        var bounds = button.Current.BoundingRectangle;
        Check(!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0, "Word button has no bounds");
        IntPtr surface = IntPtr.Zero;
        for (var element = button; element != null; element = TreeWalker.RawViewWalker.GetParent(element))
        {
            surface = (IntPtr)element.Current.NativeWindowHandle;
            if (surface != IntPtr.Zero) break;
        }
        int owner;
        GetWindowThreadProcessId(surface, out owner);
        Check(owner == pid && IsChild(root, surface) && IsWindowVisible(surface) && OnTestDesktop(root),
            "Word button outside the test window");
        var p = new Point { X = (int)(bounds.X + bounds.Width / 2), Y = (int)(bounds.Y + bounds.Height / 2) };
        Bounds client;
        Check(GetClientRect(surface, out client) && ScreenToClient(surface, ref p) &&
            p.X > 0 && p.X < client.Right && p.Y > 0 && p.Y < client.Bottom && p.X <= short.MaxValue && p.Y <= short.MaxValue,
            "Word button outside its ribbon");
        var point = (IntPtr)(p.X | (p.Y << 16));
        Check(PostMessage(surface, 0x200, IntPtr.Zero, point) && PostMessage(surface, 0x201, (IntPtr)1, point) &&
            PostMessage(surface, 0x202, IntPtr.Zero, point), "Could not deliver Word ribbon mouse messages");
    }

    private Action RibbonToggle(IntPtr root, bool word, bool clickWps)
    {
        if (!word && !clickWps) return () => Step("toggle");
        Action click;
        if (word)
        {
            var frame = AutomationElement.FromHandle(root);
            var condition = new PropertyCondition(AutomationElement.NameProperty, "文档翻译");
            AutomationElementCollection tabs = null;
            Wait(() => (tabs = frame.FindAll(TreeScope.Descendants, condition)).Count > 0, "Word ribbon tab", false);
            Check(tabs.Count == 1, "Ambiguous ribbon. Use a profile without another translator add-in.");
            ((SelectionItemPattern)tabs[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            var button = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "翻译面板"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            click = () =>
            {
                AutomationElementCollection buttons = null;
                Wait(() => (buttons = frame.FindAll(TreeScope.Descendants, button)).Count > 0, "Word ribbon button", false);
                Check(buttons.Count == 1, "Ambiguous Word ribbon button");
                ClickWordButton(root, buttons[0]);
            };
        }
        else
        {
            Wait(() => OnTestDesktop(root) && api.TestClickRibbon(root.ToInt64(), true), "WPS ribbon tab", false);
            click = () => Wait(() => OnTestDesktop(root) && api.TestClickRibbon(root.ToInt64(), false), "WPS ribbon button", false);
        }
        int expected = 0;
        return () =>
        {
            click();
            expected++;
            Wait(() => api.TestRibbonToggles() == expected, "Missing BtnDtToggle #" + expected, false);
        };
    }

    private void CheckEditor(IntPtr root, IntPtr before, dynamic a, int start, int end)
    {
        dynamic app = a.Application;
        var document = new IntPtr((int)app.ActiveWindow.Hwnd);
        IntPtr target = IntPtr.Zero;
        Wait(() => (target = new IntPtr(long.Parse(Step("focusHandle")))) == before, "Editor focus after hiding");
        int owner;
        GetWindowThreadProcessId(target, out owner);
        Check(owner == pid && OnTestDesktop(root) && GetAncestor(target, 2) == root &&
            IsChild(document, target) && IsWindowVisible(target), "Focus did not return to the original document editor");
        // Verify the editor actually processes a Right key. A frame can accept
        // SetFocus without forwarding keyboard input to the document.
        Check(PostMessage(target, 0x100, (IntPtr)39, (IntPtr)0x014D0001) &&
            PostMessage(target, 0x101, (IntPtr)39, (IntPtr)unchecked((int)0xC14D0001)), "Cannot send Right");
        Wait(() => app.Selection.Start == app.Selection.End, "Right did not collapse selection");
        Check(app.ActiveDocument.FullName == a.FullName && app.Selection.Start >= start && app.Selection.End <= end,
            "Right moved outside the original selection");
        a.Range(start, end).Select();
        Console.WriteLine("[PASS] Original editor regained focus and processed Right");
    }

    private void CheckRibbon(IntPtr root, bool word, bool clickWps, dynamic a)
    {
        dynamic app = a.Application;
        int start = app.Selection.Start, end = app.Selection.End;
        Check(end > start, "Expected a non-empty selection");
        // Selecting the Word ribbon tab can itself temporarily take focus.
        var document = new IntPtr((int)app.ActiveWindow.Hwnd);
        var editor = IntPtr.Zero;
        Wait(() => IsChild(document, editor = new IntPtr(long.Parse(Step("focusHandle")))) && IsWindowVisible(editor),
            "Expected initial document focus", false);
        var toggle = RibbonToggle(root, word, clickWps);
        toggle();
        // The first UI-thread query can block while Office creates the COM
        // control. Allow time for the subsequent focus timer on a cold host.
        Wait(() => Step("focus") == "_btnLang", "Ribbon did not transfer focus to the pane", timeoutMs: 30000);
        IntPtr child = new IntPtr(long.Parse(Step("handle")));
        int owner;
        GetWindowThreadProcessId(child, out owner);
        Check(owner == pid && GetAncestor(child, 2) == root && IsWindowVisible(child), "Not embedded in the test document window");
        // Leave focus away from the entry control to detect stale focus on reopen.
        for (int i = 0; i < 24 && Step("focus") != "_btnTransSel"; i++) Move("tab");
        Check(Step("focus") == "_btnTransSel", "Cannot focus selection translation");
        toggle();
        Wait(() => !IsWindowVisible(child) && Step("focus") == "", "Hidden pane retained keyboard focus");
        Check(app.ActiveDocument.FullName == a.FullName && app.Selection.Start == start && app.Selection.End == end,
            "Hiding the pane changed the selection");
        CheckEditor(root, editor, a, start, end);
        toggle();
        Wait(() => IsWindowVisible(child) && Step("focus") == "_btnLang", "Reopening did not focus the language button");
        Check(Step("handle") == child.ToString() && app.ActiveDocument.FullName == a.FullName &&
            app.Selection.Start == start && app.Selection.End == end,
            "Reopening changed the pane or selection");
        if (word || clickWps) Check(api.TestRibbonToggles() == 3, "Unexpected extra BtnDtToggle callback");
        Console.WriteLine("[PASS] Open, hide and reopen the same pane, selection preserved, language button focused{0}",
            word || clickWps ? ", 3 BtnDtToggle callbacks" : "");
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

    private void Run(bool word, string name, bool clickWps)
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
            Console.WriteLine("[{0} {1}] {2}", image, app.Version,
                word ? "Word ribbon button" : clickWps ? "WPS ribbon mouse messages" : "WPS ribbon callback");
            CheckRibbon(root, word, clickWps, a);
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
            trial.Run(args[0].Equals("Word", StringComparison.OrdinalIgnoreCase), args[1], args.Length == 3 && args[2] == "click");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
