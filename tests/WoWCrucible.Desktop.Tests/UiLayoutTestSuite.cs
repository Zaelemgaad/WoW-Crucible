using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WoWCrucible.Desktop;
using WoWCrucible.Desktop.Controls;

/// <summary>
/// Opens every tool page in a never-shown window and fails on the layout faults that make pages hard to use:
/// a scroll region inside another scroll region on the same axis, content pushed outside the window, and
/// unreadably small text. Optionally renders each page to PNG.
/// </summary>
internal static class UiLayoutTestSuite
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> AllProblems = [];
    private static string _theme = "Dark";
    private const double MinimumFontSize = 12;

    public static void Run(string? screenshots, bool reportOnly, bool light = false)
    {
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().SetupWithoutStarting();
        _theme = light ? "Light" : "Dark";
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Exception? failure = null;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await WalkAsync(screenshots); }
            catch (Exception error) { failure = error; }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (failure is not null) throw new InvalidOperationException("Layout walk failed.", failure);
        foreach (var problem in AllProblems) Console.WriteLine("LAYOUT " + problem);
        Console.WriteLine($"Layout: {AllProblems.Count} problem(s).");
        if (!reportOnly && AllProblems.Count > 0) throw new InvalidOperationException($"{AllProblems.Count} layout problem(s); see the LAYOUT lines above.");
        Console.WriteLine("PASS layout: every tool page has one scroll region per axis, fits its window and uses readable text.");
    }

    private static async Task WalkAsync(string? screenshots)
    {
        if (screenshots is not null) Directory.CreateDirectory(screenshots);
        var window = new MainWindow(new DesktopSettings { BackupChoiceRemembered = true, Theme = _theme });
        typeof(TopLevel).GetField("_storageProvider", Private)!.SetValue(window, CoverageStorageProvider.Create());
        var host = window.FindControl<Border>("FeatureWorkspaceHost")!;
        var routes = (IReadOnlyDictionary<string, Func<Task>>)typeof(MainWindow).GetMethod("BuildCommandRoutes", Private)!.Invoke(window, null)!;
        try
        {
            foreach (var (width, height) in new[] { (1440, 900), (1100, 720) })
            {
                ArrangeWindow(window, width, height);
                typeof(MainWindow).GetMethod("SelectWorkspaceTab", Private)!.Invoke(window, ["home"]);
                ArrangeWindow(window, width, height);
                Check(window, $"home@{width}", window.FindControl<Control>("RootLayout")!);
                if (width == 1440) Capture(window, screenshots, "home");
                foreach (var (id, open) in routes.Where(route => route.Key.StartsWith("workspace.", StringComparison.Ordinal)))
                {
                    if (id is "workspace.cli-guide" or "workspace.lighting" or "workspace.item-acquisition" or "workspace.sql-favorites") continue;
                    await open().WaitAsync(TimeSpan.FromSeconds(45));
                    ArrangeWindow(window, width, height);
                    var page = host.IsVisible ? host.Child : window.FindControl<Control>("EditorWorkspace");
                    if (page is null) continue;
                    var name = id["workspace.".Length..];
                    await CheckWithTabsAsync(window, $"{name}@{width}", page, width, height);
                    if (width == 1440) Capture(window, screenshots, name);
                }
            }
        }
        finally { window.Close(); }
    }

    private static async Task CheckWithTabsAsync(MainWindow window, string scope, Control page, int width, int height)
    {
        Check(window, scope, page);
        var seen = new HashSet<TabControl>();
        foreach (var tabs in page.GetVisualDescendants().OfType<TabControl>().Where(t => Shown(t, page) && seen.Add(t)).ToArray())
        {
            var initial = tabs.SelectedIndex;
            for (var index = 0; index < tabs.ItemCount; index++)
            {
                if (index == initial) continue;
                tabs.SelectedIndex = index;
                await Task.Yield();
                ArrangeWindow(window, width, height);
                Check(window, $"{scope}/tab {index}", page);
            }
            tabs.SelectedIndex = initial;
            ArrangeWindow(window, width, height);
        }
    }

    private static void Check(MainWindow window, string scope, Control page) => AllProblems.AddRange(Find(page, scope));

    /// <summary>The layout problems of one laid-out page; also used by other suites.</summary>
    internal static List<string> Find(Control page, string scope)
    {
        var found = new List<string>();
        var pageBounds = page.Bounds;
        var reported = new HashSet<string>();
        foreach (var control in page.GetVisualDescendants().OfType<Control>())
        {
            if (!Shown(control, page)) continue;
            if (control is ScrollViewer scroller && Scrolls(scroller, out var vertical, out var horizontal))
            {
                foreach (var outer in scroller.GetVisualAncestors().OfType<ScrollViewer>())
                {
                    if (!Scrolls(outer, out var outerVertical, out var outerHorizontal)) continue;
                    var axis = vertical && outerVertical ? "vertical" : horizontal && outerHorizontal ? "horizontal" : null;
                    if (axis is null) continue;
                    var message = $"{scope}: nested {axis} scrolling, {Describe(scroller)} inside {Describe(outer)}";
                    if (reported.Add(message)) found.Add(message);
                    break;
                }
            }
            if (control is TextBlock { Text.Length: > 0 } text && text.FontSize < MinimumFontSize && !InsideScrolledContent(text))
            {
                var message = $"{scope}: {text.FontSize:0.#}px text \"{Trim(text.Text)}\" in {Describe(text.GetVisualParent() as Control)}";
                if (reported.Add(message)) found.Add(message);
            }
            if (control.Bounds.Width > 0 && control.Bounds.Height > 0 && !InsideScrolledContent(control) && control.TransformToVisual(page) is { } transform)
            {
                var rect = new Rect(control.Bounds.Size).TransformToAABB(transform);
                if (rect.Right > pageBounds.Width + 2 || rect.Bottom > pageBounds.Height + 2)
                {
                    // Report the outermost overflowing control only.
                    if (control.GetVisualAncestors().OfType<Control>().TakeWhile(a => a != page).Any(a => reported.Contains("overflow:" + a.GetHashCode()))) continue;
                    reported.Add("overflow:" + control.GetHashCode());
                    found.Add($"{scope}: {Describe(control)} extends to {rect.Right:0}×{rect.Bottom:0}, outside the {pageBounds.Width:0}×{pageBounds.Height:0} page");
                }
            }
        }
        return found;
    }

    // A single-line text box, number box or combo box keeps a scroller in its template that never scrolls a page.
    private static bool Scrolls(ScrollViewer scroller, out bool vertical, out bool horizontal)
    {
        vertical = scroller.VerticalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible;
        horizontal = scroller.HorizontalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible;
        if (scroller.TemplatedParent is TextBox { AcceptsReturn: false }) return false;
        if (scroller.TemplatedParent is ComboBox or NumericUpDown or AutoCompleteBox) return false;
        // A strip of tabs or buttons that only scrolls sideways when it is too narrow is not a page region.
        if (scroller.TemplatedParent is TabControl or TabStrip or Menu) return false;
        return vertical || horizontal;
    }

    // A never-shown window is not effectively visible, so visibility is read up to the page.
    private static bool Shown(Control control, Control page) =>
        control.IsVisible && control.GetVisualAncestors().OfType<Control>().TakeWhile(a => a != page).All(a => a.IsVisible);

    private static bool InsideScrolledContent(Control control) =>
        control.GetVisualAncestors().Any(a => a is ScrollContentPresenter or VirtualizingStackPanel or Popup);

    private static string Describe(Control? control)
    {
        if (control is null) return "(none)";
        var owner = control.TemplatedParent as Control ?? control;
        var name = string.IsNullOrEmpty(owner.Name) ? "" : "#" + owner.Name;
        var label = owner switch
        {
            HeaderedContentControl { Header: string header } => $" \"{Trim(header)}\"",
            ContentControl { Content: string content } => $" \"{Trim(content)}\"",
            TextBox { PlaceholderText: { Length: > 0 } placeholder } => $" \"{Trim(placeholder)}\"",
            _ => ""
        };
        var path = string.Join("/", owner.GetVisualAncestors().OfType<Control>()
            .Where(a => a is UserControl || !string.IsNullOrEmpty(a.Name)).Take(2).Reverse().Select(a => a.GetType().Name + (string.IsNullOrEmpty(a.Name) ? "" : "#" + a.Name)));
        return $"{owner.GetType().Name}{name}{label} [{path}]";
    }

    private static string Trim(string? text)
    {
        text = (text ?? "").ReplaceLineEndings(" ");
        return text.Length > 40 ? text[..40] + "…" : text;
    }

    private static void ArrangeWindow(Window window, int width, int height)
    {
        window.Width = width; window.Height = height; window.ApplyTemplate();
        var size = new Size(width, height);
        window.Measure(size); window.Arrange(new Rect(size));
        var root = (Control)window.Content!;
        root.Width = width; root.Height = height;
        for (var pass = 0; pass < 3; pass++)
        {
            foreach (var child in root.GetVisualDescendants().OfType<Control>().Reverse()) child.InvalidateMeasure();
            root.InvalidateMeasure();
            root.Measure(size); root.Arrange(new Rect(size));
            root.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Capture(Window window, string? directory, string name)
    {
        if (directory is null) return;
        var root = (Control)window.Content!;
        var size = new PixelSize((int)root.Bounds.Width, (int)root.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext()) context.FillRectangle(window.Background ?? Brushes.Black, new Rect(root.Bounds.Size));
        bitmap.Render(root);
        bitmap.Save(Path.Combine(directory, name + ".png"), new PngBitmapEncoderOptions());
    }
}
