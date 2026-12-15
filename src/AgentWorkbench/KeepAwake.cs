using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace AgentWorkbench;

// Keeps the computer awake while a switch is on (server keepawake.go).
// SetThreadExecutionState applies to the calling thread, so a dedicated
// background thread holds the state for the life of the client.
internal static class KeepAwake
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private static readonly object Mu = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static Thread? worker;
    private static bool sleep, display;
    private static string? error;

    public static string? Error
    {
        get { lock (Mu) return error; }
    }

    public static void Apply(bool preventSleep, bool preventLock)
    {
        lock (Mu)
        {
            sleep = preventSleep;
            display = preventLock;
            if (worker == null)
            {
                worker = new Thread(Loop) { IsBackground = true, Name = "keep-awake" };
                worker.Start();
            }
        }
        Wake.Set();
    }

    private static void Loop()
    {
        while (true)
        {
            Wake.WaitOne();
            uint flags = ES_CONTINUOUS;
            lock (Mu)
            {
                if (sleep) flags |= ES_SYSTEM_REQUIRED;
                if (display) flags |= ES_DISPLAY_REQUIRED;
            }
            var ok = SetThreadExecutionState(flags);
            lock (Mu)
            {
                error = ok == 0 ? "SetThreadExecutionState failed" : null;
            }
        }
    }
}
