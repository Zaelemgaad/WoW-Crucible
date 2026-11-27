public static partial class CrucibleCommandLine
{
    /// <summary>
    /// Whether "WoW Crucible.exe" was started to run a command rather than to open the desktop app. No arguments,
    /// a desktop switch (<c>--command-palette=...</c>, <c>--explorer-...</c>) or a file or folder to open is the app;
    /// anything else (<c>dbc info ...</c>, <c>--help</c>) is the command line, exactly as <c>wowcrucible.exe</c> was.
    /// <c>--devbug</c> belongs to both and decides nothing.
    /// </summary>
    public static bool IsCommand(string[] args)
    {
        var first = args.FirstOrDefault(argument => !argument.Equals("--devbug", StringComparison.OrdinalIgnoreCase));
        if (first is null) return false;
        if (first.StartsWith('-')) return first is "--help" or "-h" or "-?";
        return !File.Exists(first) && !Directory.Exists(first);
    }
}
