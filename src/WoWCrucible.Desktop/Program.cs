using Avalonia;

using System.Runtime.InteropServices;
using System.Text.Json;
using WoWCrucible.Desktop.WindowsIntegration;

namespace WoWCrucible.Desktop;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // One exe: a command runs the command line in the console it was started from, exactly as wowcrucible.exe did.
        if (CrucibleCommandLine.IsCommand(args))
        {
            Environment.ExitCode = CrucibleCommandLine.Run(args);
            return;
        }
        // The manifest asks Windows not to give the app a console when it is not started from one. Where Windows
        // predates that, the console it made for this process alone is closed again.
        if (OperatingSystem.IsWindows() && GetConsoleProcessList(new uint[2], 2) == 1) FreeConsole();
        if (OperatingSystem.IsWindows())
        {
            // Explorer conversions never initialize Avalonia, open the editor, or allocate a debug console.
            if (args.Contains("--explorer-server") || args.Contains("--install-explorer-menu") || args.Contains("--remove-explorer-menu"))
            {
                try
                {
                    if (args.Contains("--install-explorer-menu")) ExplorerMenuRegistration.Install();
                    else if (args.Contains("--remove-explorer-menu")) ExplorerMenuRegistration.Remove();
                    else new ExplorerServer().Run();
                }
                catch (Exception exception)
                {
                    ExplorerReports.Error(exception, !args.Contains("--quiet"));
                    Environment.ExitCode = 1;
                }
                return;
            }
            if (args is ["--explorer-open-stdin"])
            {
                try
                {
                    args = JsonSerializer.Deserialize<string[]>(Console.OpenStandardInput()) ?? throw new InvalidDataException("The Explorer selection is empty.");
                    if (args.Length == 0 || args.Any(path => !Path.IsPathFullyQualified(path)))
                        throw new InvalidDataException("Explorer selections must contain absolute file paths.");
                }
                catch (Exception exception) { ExplorerReports.Error(exception, true); Environment.ExitCode = 1; return; }
            }
        }
        DesktopCrashLogger.Initialize(args);
        Task.Run(RemoveStaleExtractions);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// The one exe unpacks only its native libraries, to %TEMP%\.net\WoW Crucible\&lt;build hash&gt;. Each new build has a
    /// new hash, so the folders of older builds are removed here; one in use by a running older copy stays.
    /// Images and documents are embedded resources, so only these few native libraries are ever unpacked.
    /// </summary>
    private static void RemoveStaleExtractions()
    {
        if (!string.IsNullOrEmpty(typeof(Program).Assembly.Location)) return;
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is not string directories) return;
        var current = directories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .FirstOrDefault(directory => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(directory))) == ".net");
        if (current is null || Path.GetDirectoryName(current) is not { } parent) return;
        foreach (var stale in Directory.EnumerateDirectories(parent).Where(directory => !directory.Equals(current, StringComparison.OrdinalIgnoreCase)))
        {
            // Windows refuses to rename a folder while a running copy has files in it open, so a folder that can be
            // renamed is not in use and can go entirely; one that cannot stays untouched.
            try
            {
                var removing = stale + ".removing";
                Directory.Move(stale, removing);
                Directory.Delete(removing, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace(DesktopCrashLogger.IsDevbugEnabled ? Avalonia.Logging.LogEventLevel.Verbose : Avalonia.Logging.LogEventLevel.Warning);

    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList(uint[] processes, uint count);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
}
