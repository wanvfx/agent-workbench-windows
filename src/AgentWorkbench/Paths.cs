using System;
using System.IO;

namespace AgentWorkbench;

// paths is where the client keeps its own files (paths.cs):
//
//	%LOCALAPPDATA%\AgentWorkbench\                  the data directory
//	  workbench.db                                  index, settings, event cache
//	  server.json                                   pid, address, version, stop token
//	  agent-token                                   the agents' commands
//	  logs\workbench-<date>.log                      the client's own log
//
// Nothing else is written: the CLIs' records (~/.claude, ~/.codex, ~/.gemini)
// are read, never written (docs/architecture.md#records).
internal static class Paths
{
    public static string DataDir { get; private set; } = DefaultDataDir();

    // RepoRoot is where the client's own checkout lives, when running from
    // one: the assistants' definition files come from there.
    public static string RepoRoot { get; private set; } = FindRepoRoot();

    public static string Database => Path.Combine(DataDir, "workbench.db");
    public static string ServerJson => Path.Combine(DataDir, "server.json");
    public static string AgentTokenFile => Path.Combine(DataDir, "agent-token");
    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string UploadsDir => Path.Combine(DataDir, "uploads");
    public static string AssistantsDir => Path.Combine(DataDir, "assistants");

    public static string DefaultDataDir()
    {
        var over = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_DATA");
        if (!string.IsNullOrWhiteSpace(over))
        {
            return over!;
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgentWorkbench");
    }

    // Use makes dir the data directory: --data-dir, or a second client on the
    // same computer (docs/usage.md#more-than-one-client).
    public static void Use(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }
        DataDir = Path.GetFullPath(dir!);
    }

    public static void EnsureDataDir()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(UploadsDir);
    }

    // FindRepoRoot walks up from the executable looking for the marker files
    // the checkout has (docs/architecture.md#layout); a published client has
    // none and uses the copy embedded beside it.
    private static string FindRepoRoot()
    {
        var staged = Path.Combine(AppContext.BaseDirectory, "assistant");
        if (Directory.Exists(staged))
        {
            return AppContext.BaseDirectory;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; dir != null && i < 8; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            {
                return dir.FullName;
            }
        }
        return AppContext.BaseDirectory;
    }
}

