using System.Diagnostics;

namespace WoWCrucible.Core;

/// <summary>Observe an existing local pair. The session never owns or terminates either process.</summary>
public sealed class PlaytestSession : IDisposable
{
    private readonly List<Process> _watched = [];

    public PlaytestSession(string serverRoot, string clientExe, Action<string> report)
    {
        try
        {
            Attach("World", Path.Combine(ServerWorkspaceDetector.DetectLocal(serverRoot).RootPath, "worldserver.exe"));
            Attach("Client", clientExe);
            foreach (var process in _watched) process.EnableRaisingEvents = true;
        }
        catch { Dispose(); throw; }

        void Attach(string role, string path)
        {
            var ids = PlaytestPreflight.MatchingProcesses(path);
            if (ids.Count != 1) throw new InvalidOperationException($"{role}: expected one running process at {path}, found {ids.Count}.");
            var process = Process.GetProcessById(ids[0]);
            _watched.Add(process);
            if (!string.Equals(process.MainModule?.FileName, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{role} changed during attachment. Check the session again.");
            var label = $"{role} PID {process.Id}";
            report($"{label} started {process.StartTime:yyyy-MM-dd HH:mm:ss}");
            process.Exited += (_, _) =>
            {
                string message;
                try { message = $"{label} exited at {process.ExitTime:HH:mm:ss} with code 0x{process.ExitCode:X8}"; }
                catch (InvalidOperationException ex) { message = $"{label} exit details unavailable: {ex.Message}"; }
                report(message);
            };
        }
    }

    public void Dispose()
    {
        foreach (var process in _watched) process.Dispose();
        _watched.Clear();
    }
}
