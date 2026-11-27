using System.Text;
using System.Text.Json;
using WoWCrucible.Core;
using WoWCrucible.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The live modes deliberately use saved realm settings. Every other suite gets a throwaway
        // data root, so a Config/desktop.json beside this executable cannot point it at a server.
        if (args.Contains("--item-browser-live") || args.Contains("--item-tooltip-live") || args.Contains("--coa")) { RunSuite(args); return; }
        var dataRoot = Path.Combine(Path.GetTempPath(), "Crucible-TestData-" + Guid.NewGuid().ToString("N"));
        CruciblePaths.UseIsolatedDataRoot(dataRoot);
        Require(string.IsNullOrEmpty(DesktopSettings.Load().ServerRootPath), "Test settings are not isolated from saved realm settings.");
        try { RunSuite(args); }
        finally { DeleteDataRoot(dataRoot); }
    }

    // WebView2 helper processes outlive the view by a moment and keep its profile locked until they exit.
    private static void DeleteDataRoot(string dataRoot)
    {
        for (var attempt = 1; Directory.Exists(dataRoot); attempt++)
        {
            try { Directory.Delete(dataRoot, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 40) { Console.WriteLine("Could not remove " + dataRoot + ": " + error.Message); return; }
                Thread.Sleep(250);
            }
        }
    }

    private static void RunSuite(string[] args)
    {
        if (args.Contains("--mpq-extraction")) { MpqExtractionTestSuite.Run(); return; }
        if (args.Contains("--ui-layout"))
        {
            var shots = Array.IndexOf(args, "--screenshots");
            UiLayoutTestSuite.Run(shots >= 0 && shots + 1 < args.Length ? Path.GetFullPath(args[shots + 1]) : null, args.Contains("--report"), args.Contains("--light"));
            return;
        }
        if (args.Contains("--ui-coverage")) { UiCoverageTestSuite.Run(args.Contains("--activate"), args.Contains("--embedded-only")); return; }
        if (args.Length > 0 && args[0] == "--ui-stress")
        {
            UiStressTestSuite.Run(args.Length > 1 ? int.Parse(args[1]) : 180026, args.Length > 2 ? int.Parse(args[2]) : 2000);
            return;
        }
        if (args.Contains("--item-browser-live")) { GuidedEditorsTestSuite.Run(true); return; }
        if (args.Contains("--guided-editors")) { GuidedEditorsTestSuite.Run(); return; }
        if (args.Length > 1 && args[0] == "--item-tooltip-live") { GuidedEditorsTestSuite.RenderLiveTooltips(args[1], args.Skip(2)); return; }
        if (args.Contains("--workspace-shell")) { WorkspaceShellTestSuite.Run(); return; }
        if (args.Contains("--ported-workflows")) { PortedWorkflowsTestSuite.Run(); return; }
        if (args.Contains("--embedded-studio"))
        {
            var shots = Array.IndexOf(args, "--screenshots");
            EmbeddedStudioTestSuite.Run(shots >= 0 && shots + 1 < args.Length ? Path.GetFullPath(args[shots + 1]) : null);
            return;
        }
        TestAppearance();
    }

    /// <summary>Appearance settings: theme, UI scale and window size persist, and switching theme repaints shared brushes.</summary>
    private static void TestAppearance()
    {
        var settings = new DesktopSettings { Theme = "Light", UiScale = 1.25, Window = new WindowPlacement(10, 20, 1200, 800, true) };
        var restored = JsonSerializer.Deserialize<DesktopSettings>(JsonSerializer.Serialize(settings))!;
        Require(restored.Theme == "Light" && restored.UiScale == 1.25 && restored.Window == settings.Window, "Appearance settings did not round-trip.");
        Require(new DesktopSettings().UiScale > 1 && UiTheme.ValidScale(double.NaN) == UiTheme.DefaultScale && UiTheme.ValidScale(5) == UiTheme.DefaultScale, "The default or invalid UI scale is wrong.");
        var dark = UiTheme.Text.Color;
        UiTheme.Apply(false);
        Require(UiTheme.Text.Color != dark && UiTheme.Window.Color.R > 200, "Switching to the light theme did not repaint the shared brushes.");
        UiTheme.Apply(true);
        Require(UiTheme.Text.Color == dark, "Switching back to dark did not restore the colours.");
        Require(UiTheme.Pick("#9AA5B7") == UiTheme.TextMuted && UiTheme.Pick("#0B0E13") == UiTheme.Window && UiTheme.Pick("#C58A2B") == UiTheme.Accent
            && UiTheme.Pick("#79B58A") == UiTheme.Success && UiTheme.Pick("#D96C68") == UiTheme.Danger, "Runtime colours do not map to the theme.");
        Console.WriteLine("PASS appearance: theme, UI scale and window placement persist; theme switches repaint; state colours follow the theme.");
    }
    internal static void WriteSpellFixture(string root)
    {
        using var writer = new BinaryWriter(File.Create(Path.Combine(root, "Spell.dbc")));
        writer.Write(Encoding.ASCII.GetBytes("WDBC")); writer.Write(1); writer.Write(234); writer.Write(936); writer.Write(1);
        for (var i = 0; i < 234; i++) writer.Write(i == 0 ? 900001 : 0);
        writer.Write((byte)0);
    }

    internal static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
