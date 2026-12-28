// Loaded by Verify.ps1 on Windows only. This file stays outside Unity's Assets.
// SW_HIDE alone cannot prevent a native window from becoming active later.
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using USceneGraph.Fixtures;

namespace USceneGraph.Verification
{
    public static class WindowsTestDesktop
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int size;
            public string reserved, desktop, title;
            public int x, y, width, height, columns, rows, fill, flags;
            public short show, reservedSize;
            public IntPtr reservedData, stdin, stdout, stderr;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr process, thread;
            public int pid, tid;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags,
            int access, IntPtr security);

        [DllImport("user32.dll")]
        private static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string path, StringBuilder command, IntPtr processAttributes,
            IntPtr threadAttributes, bool inherit, int flags, IntPtr environment, string directory,
            ref StartupInfo startup, out ProcessInfo process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out int code);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static string Quote(string value)
        {
            // Verify passes switches and file paths only, never shell syntax.
            if (value.Contains("\"") || value.EndsWith("\\", StringComparison.Ordinal))
                throw new ArgumentException("Unexpected test argument: " + value);
            return "\"" + value + "\"";
        }

        public static int Run(string name, string executable, string[] arguments, string directory, int seconds)
        {
            const int ReadObjects = 1, CreateWindow = 2, UseShowWindow = 1, ForceOffFeedback = 0x80;
            const int CreateNoWindow = 0x08000000;
            var command = new StringBuilder(Quote(executable));
            foreach (string argument in arguments) command.Append(' ').Append(Quote(argument));
            var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, ReadObjects | CreateWindow, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!TestDesktop.Matches(desktop, name))
                    throw new InvalidOperationException("No separate non-input desktop. Refusing to start verification.");

                var startup = new StartupInfo {
                    size = Marshal.SizeOf(typeof(StartupInfo)), desktop = name,
                    flags = UseShowWindow | ForceOffFeedback, show = 0
                };
                ProcessInfo child;
                if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow,
                    IntPtr.Zero, directory, ref startup, out child))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(child.thread);
                try
                {
                    uint result = WaitForSingleObject(child.process, checked((uint)seconds * 1000));
                    if (result == 258) throw new TimeoutException("Timed out waiting for " + executable);
                    int code;
                    if (result != 0 || !GetExitCodeProcess(child.process, out code))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return code;
                }
                finally { CloseHandle(child.process); }
            }
            finally { CloseDesktop(desktop); }
        }
    }
}
