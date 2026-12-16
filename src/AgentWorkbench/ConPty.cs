using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AgentWorkbench;

// ConPty is Windows' pseudo console: the shell runs attached to a console the
// program owns, so it draws like a real terminal (cursor moves, colours, full
// screen editors) and resizes when the tab does. CreatePseudoConsole gives two
// pipes — one the shell reads, one it writes — and a process started with the
// console in its startup attributes uses them as its console.
internal static class ConPty
{
    internal const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;

    [StructLayout(LayoutKind.Sequential)]
    internal struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES sa, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern int CreatePseudoConsole(COORD size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern int ResizePseudoConsole(IntPtr console, COORD size);

    [DllImport("kernel32.dll")]
    internal static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateProcessW(
        string? application,
        string commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string? currentDirectory,
        ref STARTUPINFOEX startupInfo,
        out PROCESS_INFORMATION information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    // Available is whether this Windows has the pseudo console API (build
    // 17763 / Windows 10 1809 onward). Older ones fall back to plain pipes.
    public static bool Available()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        try
        {
            var lib = NativeLibrary.Load("kernel32.dll");
            try
            {
                return NativeLibrary.TryGetExport(lib, "CreatePseudoConsole", out _);
            }
            finally
            {
                NativeLibrary.Free(lib);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }
}

// PtySession is one shell on a pseudo console: the handles to close, the
// streams to read and write, and the resize the tab asks for.
internal sealed class PtySession : IDisposable
{
    private IntPtr console;
    private IntPtr attributes;
    private IntPtr process;
    private IntPtr thread;
    private readonly SafeFileHandle inputWrite;
    private readonly SafeFileHandle outputRead;
    private bool disposed;

    public int Pid { get; }
    public FileStream Input { get; }
    public FileStream Output { get; }

    private PtySession(IntPtr console, IntPtr attributes, IntPtr process, IntPtr thread, int pid,
        SafeFileHandle inputWrite, SafeFileHandle outputRead, FileStream input, FileStream output)
    {
        this.console = console;
        this.attributes = attributes;
        this.process = process;
        this.thread = thread;
        this.inputWrite = inputWrite;
        this.outputRead = outputRead;
        Pid = pid;
        Input = input;
        Output = output;
    }

    // Start runs one command line on a new pseudo console of the given size.
    // Null when the console could not be made, so the caller can use pipes.
    public static PtySession? Start(string commandLine, string cwd, int cols, int rows)
    {
        if (!ConPty.Available())
        {
            return null;
        }
        var sa = new ConPty.SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<ConPty.SECURITY_ATTRIBUTES>(),
            bInheritHandle = true,
        };
        if (!ConPty.CreatePipe(out var inRead, out var inWrite, ref sa, 0) ||
            !ConPty.CreatePipe(out var outRead, out var outWrite, ref sa, 0))
        {
            return null;
        }
        IntPtr console = IntPtr.Zero;
        IntPtr attributes = IntPtr.Zero;
        try
        {
            var size = new ConPty.COORD { X = (short)Math.Clamp(cols, 1, 999), Y = (short)Math.Clamp(rows, 1, 999) };
            var hr = ConPty.CreatePseudoConsole(size, inRead, outWrite, 0, out console);
            if (hr != 0)
            {
                return null;
            }
            // The child needs only its own ends; ours must not leak into it.
            inRead.Dispose();
            outWrite.Dispose();

            var attrSize = IntPtr.Zero;
            ConPty.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
            attributes = Marshal.AllocHGlobal(attrSize);
            if (!ConPty.InitializeProcThreadAttributeList(attributes, 1, 0, ref attrSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            if (!ConPty.UpdateProcThreadAttribute(attributes, 0,
                    (IntPtr)ConPty.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, console,
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var si = new ConPty.STARTUPINFOEX
            {
                StartupInfo = new ConPty.STARTUPINFO { cb = Marshal.SizeOf<ConPty.STARTUPINFOEX>() },
                lpAttributeList = attributes,
            };
            const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
            if (!ConPty.CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT, IntPtr.Zero, cwd, ref si, out var pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var input = new FileStream(inWrite, FileAccess.Write, 4096, false);
            var output = new FileStream(outRead, FileAccess.Read, 4096, false);
            return new PtySession(console, attributes, pi.hProcess, pi.hThread, pi.dwProcessId,
                inWrite, outRead, input, output);
        }
        catch (Exception)
        {
            if (attributes != IntPtr.Zero)
            {
                ConPty.DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            if (console != IntPtr.Zero)
            {
                ConPty.ClosePseudoConsole(console);
            }
            inWrite.Dispose();
            outRead.Dispose();
            return null;
        }
    }

    public bool Resize(int cols, int rows)
    {
        if (disposed || console == IntPtr.Zero)
        {
            return false;
        }
        var size = new ConPty.COORD { X = (short)Math.Clamp(cols, 1, 999), Y = (short)Math.Clamp(rows, 1, 999) };
        return ConPty.ResizePseudoConsole(console, size) == 0;
    }

    public bool HasExited =>
        process == IntPtr.Zero || ConPty.WaitForSingleObject(process, 0) == 0;

    public int ExitCode =>
        process != IntPtr.Zero && ConPty.GetExitCodeProcess(process, out var code) ? (int)code : 0;

    public void Kill()
    {
        if (process != IntPtr.Zero)
        {
            ConPty.TerminateProcess(process, 1);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            Input.Dispose();
            Output.Dispose();
        }
        catch (Exception)
        {
            // Streams already closed.
        }
        inputWrite.Dispose();
        outputRead.Dispose();
        if (console != IntPtr.Zero)
        {
            ConPty.ClosePseudoConsole(console);
            console = IntPtr.Zero;
        }
        if (attributes != IntPtr.Zero)
        {
            ConPty.DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            attributes = IntPtr.Zero;
        }
        if (thread != IntPtr.Zero)
        {
            ConPty.CloseHandle(thread);
            thread = IntPtr.Zero;
        }
        if (process != IntPtr.Zero)
        {
            ConPty.CloseHandle(process);
            process = IntPtr.Zero;
        }
    }
}
