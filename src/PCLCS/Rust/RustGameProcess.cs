#nullable disable
using Microsoft.Win32.SafeHandles;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCLCS.Rust;

internal static class RustGameProcess {
    // Give the game its own file handles. It keeps logging even if the launcher exits.
    internal static Process Start(ProcessStartInfo info, string logFile) {
        var security = new SecurityAttributes {
            Size = Marshal.SizeOf<SecurityAttributes>(),
            Inherit = true,
        };
        using var output = CreateFileW(logFile, 0x40000000, 5, ref security, 2, 0x80, IntPtr.Zero);
        if (output.IsInvalid) throw new Win32Exception();
        using var input = CreateFileW("NUL", 0x80000000, 3, ref security, 3, 0x80, IntPtr.Zero);
        if (input.IsInvalid) throw new Win32Exception();

        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        if (size == IntPtr.Zero) throw new Win32Exception();
        var attributes = Marshal.AllocHGlobal(size);
        var handles = IntPtr.Zero;
        var environment = IntPtr.Zero;
        bool initialized = false;
        try {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
            initialized = true;
            int handleListSize = 2 * IntPtr.Size;
            handles = Marshal.AllocHGlobal(handleListSize);
            Marshal.WriteIntPtr(handles, output.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, input.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x00020002), handles,
                    new IntPtr(handleListSize), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

            var block = string.Join("\0", info.EnvironmentVariables.Cast<DictionaryEntry>()
                .OrderBy(entry => (string)entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry.Key + "=" + entry.Value)) + "\0";
            environment = Marshal.StringToHGlobalUni(block);
            var startup = new StartupInfoEx {
                Info = new StartupInfo {
                    Size = Marshal.SizeOf<StartupInfoEx>(),
                    Flags = 0x100, // STARTF_USESTDHANDLES
                    Input = input.DangerousGetHandle(),
                    Output = output.DangerousGetHandle(),
                    Error = output.DangerousGetHandle(),
                },
                Attributes = attributes,
            };
            var command = new StringBuilder(RustProc.Quote(info.FileName) + " " + info.Arguments);
            const uint flags = 0x08000000 | 0x00080000 | 0x00000400 | 0x00000004;
            if (!CreateProcessW(info.FileName, command, IntPtr.Zero, IntPtr.Zero, true, flags,
                    environment, info.WorkingDirectory, ref startup, out var created)) throw new Win32Exception();

            Process process = null;
            try {
                process = Process.GetProcessById(created.ProcessId);
                _ = process.Handle; // Hold a handle before resuming, even if the client exits immediately.
                if (ResumeThread(created.Thread) == uint.MaxValue) throw new Win32Exception();
                return process;
            } catch {
                TerminateProcess(created.Process, 1);
                process?.Dispose();
                throw;
            } finally {
                CloseHandle(created.Thread);
                CloseHandle(created.Process);
            }
        } finally {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(environment);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes {
        public int Size;
        public IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool Inherit;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, FillAttribute, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx {
        public StartupInfo Info;
        public IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, ref SecurityAttributes security,
        uint disposition, uint attributes, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value,
        IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string executable, StringBuilder command, IntPtr processSecurity,
        IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string workingDirectory,
        ref StartupInfoEx startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
