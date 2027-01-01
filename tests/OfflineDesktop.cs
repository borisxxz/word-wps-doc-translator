using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// STA initialization can create an OLE window before Main, when it is already
// too late for SetThreadDesktop. Give a new process its own desktop at birth.
// Never switch the interactive desktop or send input to another application.
internal static class OfflineDesktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Size;
        public IntPtr Descriptor;
        public bool Inherit;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, ref SecurityAttributes attributes);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int info, StringBuilder buffer, int capacity, out int required);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("kernel32.dll")] private static extern bool IsWow64Process(IntPtr process, out bool wow);

    internal static int Launch(string mode)
    {
        string name = "DtComTest" + Guid.NewGuid().ToString("N");
        var attributes = new SecurityAttributes { Size = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = true };
        IntPtr desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, ref attributes);
        if (desk == IntPtr.Zero) throw new InvalidOperationException("Cannot create a private desktop.");
        try
        {
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, mode + " " + name) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using (var process = Process.Start(start))
            {
                string line;
                while ((line = process.StandardOutput.ReadLine()) != null) Console.WriteLine(line);
                process.WaitForExit();
                return process.ExitCode;
            }
        }
        finally { CloseDesktop(desk); }
    }

    internal static IntPtr InitializeChild(string expected)
    {
        IntPtr desk = GetThreadDesktop(GetCurrentThreadId());
        var name = new StringBuilder(128);
        int required;
        Guid id;
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA ||
            !expected.StartsWith("DtComTest", StringComparison.Ordinal) ||
            !Guid.TryParseExact(expected.Substring("DtComTest".Length), "N", out id) ||
            !GetUserObjectInformation(desk, 2, name, name.Capacity * 2, out required) || name.ToString() != expected)
            throw new InvalidOperationException("Unverified desktop. No Office host was started.");
        // A child without a console can default to a different code page than
        // its parent. Use UTF-8 only for this pipe, leaving the terminal alone.
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        Console.SetError(Console.Out);
        return desk;
    }

    internal static int Owner(IntPtr desk, IntPtr hwnd)
    {
        IntPtr root = GetAncestor(hwnd, 2);
        bool found = false;
        int pid;
        if (root == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out pid) == 0 ||
            !EnumDesktopWindows(desk, (window, _) => { if (window == root) found = true; return true; }, IntPtr.Zero) || !found)
            throw new InvalidOperationException("Window is outside the private desktop.");
        return pid;
    }

    internal static string CheckHost(int pid)
    {
        using (var process = Process.GetProcessById(pid))
        {
            bool wow = false;
            if (Environment.Is64BitOperatingSystem && !IsWow64Process(process.Handle, out wow))
                throw new InvalidOperationException("Cannot determine Office host architecture.");
            bool is64 = Environment.Is64BitOperatingSystem && !wow;
            if (is64 != Environment.Is64BitProcess)
                throw new InvalidOperationException("Test process and actual Office host have different architectures.");
            var v = process.MainModule.FileVersionInfo;
            return string.Format("{0}.{1}.{2}.{3} {4}", v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart,
                is64 ? "x64" : "x86");
        }
    }
}
