using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// STA initialization can create an OLE window before Main, when it is already
// too late for SetThreadDesktop. Give a new process its own desktop at birth.
// Never switch the interactive desktop or send input to another application.
internal static class OfflineDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string exe, StringBuilder args, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo child);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr attributes);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int info, StringBuilder buffer, int capacity, out int required);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("kernel32.dll")] private static extern bool IsWow64Process(IntPtr process, out bool wow);

    private static string ObjectName(IntPtr handle)
    {
        var name = new StringBuilder(256);
        int required;
        if (!GetUserObjectInformation(handle, 2, name, name.Capacity * 2, out required) || name.Length == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot verify the window station or desktop name.");
        return name.ToString();
    }

    internal static int Launch(string mode)
    {
        string name = "DtComTest" + Guid.NewGuid().ToString("N");
        IntPtr desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
        if (desk == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create a private desktop.");
        try
        {
            // Inherited desktop handles can override STARTUPINFO.lpDesktop.
            // Specify the target explicitly and pass no handles, even for logs.
            var start = new StartupInfo {
                Size = Marshal.SizeOf(typeof(StartupInfo)),
                Desktop = ObjectName(GetProcessWindowStation()) + "\\" + name
            };
            string exe = Assembly.GetExecutingAssembly().Location;
            var args = new StringBuilder("\"" + exe + "\" " + mode + " " + name);
            const uint CreateNoWindow = 0x08000000;
            using (var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                ProcessInfo child;
                if (!CreateProcess(exe, args, IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow, IntPtr.Zero, null, ref start, out child))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot start private desktop process.");
                CloseHandle(child.Thread);
                try
                {
                    var connect = pipe.BeginWaitForConnection(null, null);
                    using (var ready = connect.AsyncWaitHandle)
                    {
                        if (!ready.WaitOne(15000)) throw new TimeoutException("Private desktop child did not connect.");
                        pipe.EndWaitForConnection(connect);
                    }
                    uint pid;
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) || pid != child.ProcessId)
                        throw new InvalidOperationException("Unexpected private desktop log sender.");
                    using (var reader = new StreamReader(pipe, Encoding.UTF8))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null) Console.WriteLine(line);
                    }
                    int code;
                    if (WaitForSingleObject(child.Process, uint.MaxValue) != 0 || !GetExitCodeProcess(child.Process, out code))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot verify private desktop exit status.");
                    return code;
                }
                finally { CloseHandle(child.Process); }
            }
        }
        finally { CloseDesktop(desk); }
    }

    internal static IntPtr InitializeChild(string expected)
    {
        Guid id;
        if (!expected.StartsWith("DtComTest", StringComparison.Ordinal) ||
            !Guid.TryParseExact(expected.Substring("DtComTest".Length), "N", out id) || expected != "DtComTest" + id.ToString("N"))
            throw new InvalidOperationException("Invalid private desktop name.");
        var pipe = new NamedPipeClientStream(".", expected, PipeDirection.Out);
        pipe.Connect(10000);
        Console.SetOut(new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true });
        Console.SetError(Console.Out);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Missing STA. No Office host was started.");
        IntPtr desk = GetThreadDesktop(GetCurrentThreadId());
        if (ObjectName(desk) != expected)
            throw new InvalidOperationException("Wrong desktop. No Office host was started.");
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
