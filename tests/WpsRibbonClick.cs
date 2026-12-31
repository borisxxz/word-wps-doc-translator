using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DocTranslatorAddIn
{
    // Optional test build only. This WPS ribbon exposes one native surface to
    // UI Automation. Use the host's own Qt widgets for hit testing, never for
    // activation. Only the resulting mouse messages may trigger OnTogglePane.
    public partial class Connect
    {
        private const string Widgets = "Qt5WidgetsKso.dll", Core = "Qt5CoreKso.dll";
        private bool _checkedQt;
        private IntPtr _lastSurface, _lastPoint;

        private static void CheckQtVersion(Process process)
        {
            var exe = process.MainModule;
            const string error = "Ribbon click requires x64 WPS 12.1.0.29670 with Qt 5.12.12.0. " +
                "For callback coverage omit -ClickWpsRibbon.";
            if (IntPtr.Size != 8 || !exe.ModuleName.Equals("wps.exe", StringComparison.OrdinalIgnoreCase) ||
                exe.FileVersionInfo.FileVersion.Replace(',', '.') != "12.1.0.29670")
                throw new NotSupportedException(error);
            foreach (var name in new[] { Widgets, Core })
            {
                var module = process.Modules.Cast<ProcessModule>().SingleOrDefault(
                    m => m.ModuleName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (module == null || module.FileVersionInfo.FileVersion != "5.12.12.0" ||
                    !module.FileName.Equals(Path.Combine(Path.GetDirectoryName(exe.FileName), name), StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException(error);
            }
        }

        // The C++ names and QString return convention are specific to this
        // x64 build. Never call these methods before checking both loaded DLLs.
        [DllImport(Widgets, EntryPoint = "?find@QWidget@kso_qt@@SAPEAV12@_K@Z", ExactSpelling = true)]
        private static extern IntPtr FindWidget(IntPtr hwnd);
        [DllImport(Widgets, EntryPoint = "?childAt@QWidget@kso_qt@@QEBAPEAV12@HH@Z", ExactSpelling = true)]
        private static extern IntPtr ChildAt(IntPtr widget, int x, int y);
        [DllImport(Widgets, EntryPoint = "?parentWidget@QWidget@kso_qt@@QEBAPEAV12@XZ", ExactSpelling = true)]
        private static extern IntPtr ParentWidget(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?width@QWidget@kso_qt@@QEBAHXZ", ExactSpelling = true)]
        private static extern int WidgetWidth(IntPtr widget);
        [DllImport(Widgets, EntryPoint = "?height@QWidget@kso_qt@@QEBAHXZ", ExactSpelling = true)]
        private static extern int WidgetHeight(IntPtr widget);
        [DllImport(Core, EntryPoint = "?inherits@QObject@kso_qt@@QEBA_NPEBD@Z", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool Inherits(IntPtr widget, [MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport(Widgets, EntryPoint = "?text@QAbstractButton@kso_qt@@QEBA?AVQString@2@XZ", ExactSpelling = true)]
        private static extern void ButtonText(IntPtr widget, out IntPtr text);
        [DllImport(Widgets, EntryPoint = "?toolTip@QWidget@kso_qt@@QEBA?AVQString@2@XZ", ExactSpelling = true)]
        private static extern void ToolTipText(IntPtr widget, out IntPtr text);
        [DllImport(Core, EntryPoint = "?utf16@QString@kso_qt@@QEBAPEBGXZ", ExactSpelling = true)]
        private static extern IntPtr StringUtf16(ref IntPtr text);
        [DllImport(Core, EntryPoint = "?size@QString@kso_qt@@QEBAHXZ", ExactSpelling = true)]
        private static extern int StringSize(ref IntPtr text);
        [DllImport(Core, EntryPoint = "??1QString@kso_qt@@QEAA@XZ", ExactSpelling = true)]
        private static extern void FreeString(ref IntPtr text);

        private delegate void ReadCaption(IntPtr widget, out IntPtr text);
        private static string Caption(IntPtr widget, ReadCaption read)
        {
            IntPtr text;
            read(widget, out text);
            try
            {
                int n = StringSize(ref text);
                return n > 0 && n <= 128 ? Marshal.PtrToStringUni(StringUtf16(ref text), n) : "";
            }
            finally { FreeString(ref text); }
        }

        private delegate bool WindowCallback(IntPtr window, IntPtr data);
        [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr root, WindowCallback callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Bounds rect);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder text, int size);

        private static IntPtr FindRibbon(IntPtr root, int pid)
        {
            var matches = new List<IntPtr>();
            EnumChildWindows(root, (w, _) =>
            {
                int owner;
                if (GetWindowThreadProcessId(w, out owner) != GetCurrentThreadId() || owner != pid || !IsWindowVisible(w))
                    return true;
                var name = new StringBuilder(128);
                GetClassName(w, name, name.Capacity);
                if (name.ToString().StartsWith("bosa_sdm_", StringComparison.Ordinal)) matches.Add(w);
                return true;
            }, IntPtr.Zero);
            if (matches.Count > 1) throw new InvalidOperationException("Ambiguous WPS ribbon surface");
            return matches.SingleOrDefault();
        }

        private static IntPtr HitTest(IntPtr surface, bool tab)
        {
            IntPtr widget = FindWidget(surface);
            if (widget == IntPtr.Zero) return IntPtr.Zero;
            int width = WidgetWidth(widget), height = WidgetHeight(widget);
            int left = width, top = height, right = -1, bottom = -1;
            var seen = new Dictionary<IntPtr, bool>();
            IntPtr target = IntPtr.Zero;
            // Sample the visible area and inspect each widget's label just once.
            // A child such as the icon may be in front of the button itself.
            for (int y = 3; y < height; y += 7)
            for (int x = 3; x < width; x += 7)
            {
                for (var c = ChildAt(widget, x, y); c != IntPtr.Zero && c != widget; c = ParentWidget(c))
                {
                    bool hit;
                    if (!seen.TryGetValue(c, out hit))
                    {
                        hit = tab ? Inherits(c, "QAbstractButton") && Caption(c, ButtonText).Replace("&", "") == "文档翻译"
                                  : Caption(c, ToolTipText) == "翻译面板";
                        seen.Add(c, hit);
                    }
                    if (!hit) continue;
                    if (target != IntPtr.Zero && target != c) throw new InvalidOperationException("Ambiguous WPS ribbon control");
                    target = c;
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    break;
                }
            }
            if (target == IntPtr.Zero) return IntPtr.Zero;
            int cx = (left + right) / 2, cy = (top + bottom) / 2;
            var center = ChildAt(widget, cx, cy);
            while (center != IntPtr.Zero && center != widget && center != target) center = ParentWidget(center);
            Bounds rect;
            if (center != target || !GetClientRect(surface, out rect)) return IntPtr.Zero;
            int px = cx * rect.Right / width, py = cy * rect.Bottom / height;
            if (px <= 0 || py <= 0 || px >= rect.Right || py >= rect.Bottom || px > short.MaxValue || py > short.MaxValue)
                throw new InvalidOperationException("Outside WPS ribbon");
            return (IntPtr)(px | (py << 16));
        }

        public bool TestClickRibbon(long frame, bool tab)
        {
            if (_testThread.InvokeRequired)
                return (bool)_testThread.Invoke(new Func<long, bool, bool>(TestClickRibbon), frame, tab);
            var root = new IntPtr(frame);
            var document = new IntPtr((int)((dynamic)_application).ActiveWindow.Hwnd);
            if (GetAncestor(document, 2) != root) throw new InvalidOperationException("Test document changed frame");
            IntPtr surface;
            using (var process = Process.GetCurrentProcess())
            {
                if (!_checkedQt) { CheckQtVersion(process); _checkedQt = true; }
                surface = FindRibbon(root, process.Id);
            }
            var point = surface == IntPtr.Zero ? IntPtr.Zero : HitTest(surface, tab);
            // Wait for two stable samples across UI turns, e.g. after changing tabs.
            if (point == IntPtr.Zero || point != _lastPoint || surface != _lastSurface)
            {
                _lastSurface = surface;
                _lastPoint = point;
                return false;
            }
            _lastPoint = IntPtr.Zero;
            if (!PostMessage(surface, 0x200, IntPtr.Zero, point) || !PostMessage(surface, 0x201, (IntPtr)1, point) ||
                !PostMessage(surface, 0x202, IntPtr.Zero, point))
                throw new InvalidOperationException("Could not deliver WPS ribbon mouse messages");
            return true;
        }
    }
}
