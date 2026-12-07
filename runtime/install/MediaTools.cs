using System;
using System.Diagnostics;
using System.IO;
using Godot;

namespace Wol.Engine.Install;

/// <summary>The Godot host's media executables and process lifetime. Exported players require bundled tools and
/// clear PATH for child processes; editor sessions may use their development tools. No game format rules live here.</summary>
public sealed class MediaTools : IMediaTools
{
    private readonly string _packageTitle;

    public MediaTools(string packageTitle) => _packageTitle = packageTitle;

    public string Executable(string name)
    {
        string bundled = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "media", name + (OperatingSystem.IsWindows() ? ".exe" : ""));
        if (File.Exists(bundled)) return bundled;
        if (!OS.HasFeature("editor"))
            throw new FileNotFoundException($"The player package is missing its bundled {name}. Extract the complete {_packageTitle} archive again.");
        foreach (string directory in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            foreach (string candidate in new[] { name, name + ".exe" })
            {
                string path = Path.Combine(directory, candidate);
                if (File.Exists(path)) return path;
            }
        }
        throw new FileNotFoundException($"Media conversion requires {name} (FFmpeg) on PATH.");
    }

    public string Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (!OS.HasFeature("editor")) start.Environment["PATH"] = "";
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {executable}.");
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException($"{Path.GetFileName(executable)} failed: {error.Result.Trim()}");
        return output;
    }
}
