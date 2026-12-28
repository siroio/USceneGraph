using System;
using System.Runtime.InteropServices;
using System.Text;

namespace USceneGraph.Fixtures
{
    // Shared by the Windows test launcher, the test Editor and the smoke Player.
    // Only a newly created, non-input desktop qualifies for native window tests.
    public static class TestDesktop
    {
        public const string Prefix = "USceneGraph.Tests.";

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint thread);

        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode)]
        private static extern bool ReadName(IntPtr desktop, int index, StringBuilder value, int bytes, out int needed);

        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW")]
        private static extern bool ReadInput(IntPtr desktop, int index, out int value, int bytes, out int needed);

        public static bool Matches(IntPtr desktop, string expected)
        {
            const int Name = 2, ReceivingInput = 6;
            Guid id;
            int needed, input;
            if (desktop == IntPtr.Zero || string.IsNullOrEmpty(expected) ||
                !expected.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(expected.Substring(Prefix.Length), "N", out id)) return false;

            var name = new StringBuilder(128);
            return ReadName(desktop, Name, name, name.Capacity * sizeof(char), out needed) &&
                name.ToString() == expected &&
                ReadInput(desktop, ReceivingInput, out input, sizeof(int), out needed) && input == 0;
        }

        public static bool IsCurrent(string expected)
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT &&
                Matches(GetThreadDesktop(GetCurrentThreadId()), expected);
        }

        public static bool IsolatedRun()
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-usgTestDesktop");
            return index >= 0 && index + 1 < args.Length && IsCurrent(args[index + 1]);
        }
    }
}
