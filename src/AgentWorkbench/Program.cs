using System;
using System.IO;
using System.Threading;

namespace AgentWorkbench;

// Program is the client: `AgentWorkbench` (or `serve`) hosts the API and shows
// the window; the other commands are the ones a person and a script use, and
// they are the same program (main.go's usage).
//
// The Go workbench is a server first, with the page in a browser; here the
// window is the page and the server is its backend, so `serve` runs the API
// alone and `start` also shows the window.
internal static class Program
{
    private const string Usage = """
usage: AgentWorkbench <command> [flags]

Commands:
  (none)      start the client: the API and the window
  serve       run the API alone, in the foreground
  status      show whether it runs, where, and its data directory
  doctor      check the agents and the platform
  version     print the version
  install     start the client at login, and now
  install --urlacl   also register the URL ACL so previews get their own origins (asks for administrator once)
  uninstall   remove the login start (--purge also deletes data)

Flags:
  --data-dir PATH      private state directory
  --listen HOST:PORT   listen address (default 127.0.0.1:17890)
  --port PORT          the port the window opens (default 17890)
""";

    // Single instance: the one client that is running, so a second start
    // shows the window instead of a second server on the same port.


    [STAThread]
    private static int Main(string[] args)
    {
        var action = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : "start";
        // The first argument is the command only when it is not a flag; with no
        // arguments (a double-click) there is nothing to skip.
        var rest = args.Length > 0 && !args[0].StartsWith('-') ? args[1..] : args;
        var urlAcl = args.Contains("--urlacl");

        // The agents' own commands (local_agent.go): an agent in a session
        // runs `agent-workbench routine add …`, `assistant send …`, etc.
        if (action is "routine" or "assistant" or "session" or "targets" or "memory" or "ask" or "reply" or "sessions")
        {
            return AgentCli.Run(args);
        }

        string? dataDir = null;
        var listen = "127.0.0.1:17890";
        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "--data-dir" when i + 1 < rest.Length:
                    dataDir = rest[++i];
                    break;
                case "--listen" when i + 1 < rest.Length:
                    listen = rest[++i];
                    break;
                case "--port" when i + 1 < rest.Length:
                    listen = "127.0.0.1:" + rest[++i];
                    break;
                case "--urlacl":
                    break;
                case "help" or "-h" or "--help":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    if (action != "start")
                    {
                        Console.Error.WriteLine($"unexpected argument {rest[i]}\n{Usage}");
                        return 2;
                    }
                    break;
            }
        }
        Paths.Use(dataDir);

        switch (action)
        {
            case "start" or "serve":
                return Run(listen, action == "start" && Environment.UserInteractive);
            case "status":
                return Status();
            case "doctor":
                return Doctor();
            case "version":
                Console.WriteLine("AgentWorkbench " + About.Version + " (windows/" + (Environment.Is64BitProcess ? "amd64" : "arm64") + ")");
                return 0;
            case "install":
                return Install(false, urlAcl, listen);
            case "uninstall":
                return Install(true, urlAcl, listen);
            default:
                Console.Error.WriteLine($"unknown command {action}\n{Usage}");
                return 2;
        }
    }

    // Run hosts the API and, for `start`, opens the window on it. It is the
    // only place the two meet: the window never reaches inside the server,
    // and the server does not know the window exists.
    private static int Run(string listen, bool window)
    {
        Paths.EnsureDataDir();
        using var single = new Mutex(true, "AgentWorkbench.Single", out var first);
        if (!first)
        {
            if (window)
            {
                // Another client runs: ask it to show itself and go.
                Log.Info("another client runs; showing its window");
                return 0;
            }
            Log.Info("another client runs; not starting a second server");
            Console.Error.WriteLine("Agent Workbench 已在运行（同一数据目录只能有一个实例）。");
            return 1;
        }
        using var store = new Store(Paths.Database);
        using var manager = new Manager(store);
        var catalog = new NativeCatalog();
        var port = int.TryParse(listen[(listen.LastIndexOf(':') + 1)..], out var p) ? p : 17890;
        var host = listen[..listen.LastIndexOf(':')];
        using var server = new Server(manager, catalog, host, port);
        try
        {
            server.Start();
        }
        catch (InvalidOperationException ex)
        {
            Log.Info("cannot listen: " + ex.Message);
            Console.Error.WriteLine(ex.Message);
            if (window)
            {
                // A double-click has no console: say why the window did not open.
                System.Windows.MessageBox.Show(
                    ex.Message,
                    "Agent Workbench",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
            return 1;
        }
        store.Prune();
        Log.Info($"listening on {server.Url}, data in {Paths.DataDir}");
        if (!window)
        {
            // No window: the process lives until it is stopped.
            using var stop = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stop.Set();
            };
            stop.Wait();
            return 0;
        }
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        var w = new MainWindow(server.Url, host, port);
        // Shown after its first frame is ready: a window shown earlier is
        // filled with the system window colour until WPF paints, which reads as
        // a white flash before the splash.
        app.Startup += (_, _) => w.ShowPainted();
        app.Run();
        Log.Info("window closed; stopping");
        return 0;
    }

    private static int Status()
    {
        Console.WriteLine($"AgentWorkbench {About.Version}");
        Console.WriteLine("data dir: " + Paths.DataDir);
        Console.WriteLine("database: " + (File.Exists(Paths.Database) ? $"{new FileInfo(Paths.Database).Length / 1024} KiB" : "none yet"));
        Console.WriteLine("autostart: " + (Autostart.Installed() ? "at login" : "not installed"));
        return 0;
    }

    // Doctor checks what the client needs: the three CLIs, where they are, and
    // whether the window can host a WebView2 (main.go doctor).
    private static int Doctor()
    {
        Console.WriteLine($"AgentWorkbench {About.Version} (windows/{Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")})");
        Console.WriteLine("data dir: " + Paths.DataDir);
        foreach (var spec in Registry.All)
        {
            var path = Proc.LookPath(spec.Binary);
            Console.WriteLine(path == null
                ? $"{spec.Id}: not on PATH"
                : $"{spec.Id}: {path} ({Proc.Version(path)})");
        }
        Console.WriteLine("webview2: " + (WebViewRuntime.HasRuntime() ? "installed" : "missing: Windows 11 ships it; else install the Evergreen runtime"));
        Console.WriteLine("autostart: " + (Autostart.Installed() ? "at login" : "not installed"));
        return 0;
    }

    // Install registers the client at login and starts it now; uninstall
    // removes the registration, and --purge the data too (main.go install).
    private static int Install(bool remove, bool urlAcl, string listen)
    {
        if (urlAcl)
        {
            // Previews get origins of their own (p-<id>.<page host>:port) only
            // when the listener can take the wildcard prefix, which http.sys
            // allows once a URL ACL for the port is registered. One elevation.
            var port = listen.Contains(':') ? listen[(listen.LastIndexOf(':') + 1)..] : listen;
            if (!int.TryParse(port, out var n)) n = 17890;
            var code = UrlAcl(remove, n);
            if (code != 0) return code;
        }
        if (remove)
        {
            Autostart.Remove();
            Console.WriteLine("removed the login start");
            return 0;
        }
        Autostart.Install();
        Console.WriteLine($"starts at login; open {Autostart.Command}");
        if (!urlAcl)
        {
            Console.WriteLine("run `AgentWorkbench.exe install --urlacl` once as administrator to give previews their own origins (p-<id>.localhost:PORT)");
        }
        return 0;
    }

    // UrlAcl registers (or removes) the URL ACL for the wildcard prefix,
    // asking for administrator rights once.
    private static int UrlAcl(bool remove, int port)
    {
        var url = $"http://+:{port}/";
        var acl = remove ? $"http delete urlacl url={url}" : $"http add urlacl url={url} user=Everyone";
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("netsh", acl)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null)
            {
                Console.Error.WriteLine("could not start netsh");
                return 1;
            }
            p.WaitForExit();
            if (p.ExitCode != 0)
            {
                Console.Error.WriteLine($"netsh exited with {p.ExitCode}");
                return p.ExitCode;
            }
            Console.WriteLine(remove ? $"removed the URL ACL for {url}" : $"registered {url}; restart the client to use preview origins");
            return 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("administrator rights are needed to change the URL ACL (cancelled)");
            return 1;
        }
    }
}

// Log is the client's own log: one file a day under the data directory. It
// never carries a credential, and an engine's output only by its first line
// (main.go's workbench.log).
internal static class Log
{
    private static readonly object Mu = new();

    public static void Info(string message) => Write("info", message);

    public static void Error(string message) => Write("error", message);

    private static void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(Paths.LogsDir);
            var path = Path.Combine(Paths.LogsDir, $"workbench-{DateTime.UtcNow:yyyy-MM-dd}.log");
            lock (Mu)
            {
                File.AppendAllText(path, $"{DateTime.UtcNow:O} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
            // A log that cannot be written is not worth failing the client for.
        }
    }
}

// Autostart is the login start: a Run value in the user's own hive, which
// needs no administrator and ends with the user (service_windows.go's
// equivalent registers a Run value for the logon).
internal static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "AgentWorkbench";

    public static string Command => $"\"{Environment.ProcessPath}\" start";

    public static bool Installed()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Name) is string v && v.StartsWith(Environment.ProcessPath ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public static void Install()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        k.SetValue(Name, Command);
    }

    public static void Remove()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, writable: true);
        k?.DeleteValue(Name, throwOnMissingValue: false);
    }
}

// WebViewRuntime is the only runtime the client needs beyond .NET, and the only
// thing that can be missing on a machine (Windows 11 ships it).
internal static class WebViewRuntime
{
    public static bool HasRuntime()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
        var version = key?.GetValue("pv") as string;
        return !string.IsNullOrEmpty(version);
    }
}
