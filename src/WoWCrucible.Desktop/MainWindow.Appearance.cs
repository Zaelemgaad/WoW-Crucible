using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace WoWCrucible.Desktop;

/// <summary>Theme, UI scale, the remembered window size, the View menu and the one status line.</summary>
public partial class MainWindow
{
    private TextBlock? _pageStatus;

    private void ApplyAppearance()
    {
        var settings = _workspaceSession.Settings;
        settings.UiScale = UiTheme.ValidScale(settings.UiScale);
        App.ApplyAppearance(settings.Theme, settings.UiScale);
        ScaleHost.LayoutTransform = new ScaleTransform(settings.UiScale, settings.UiScale);
        RefreshViewMenu();
    }

    private void SetAppearance(string? theme = null, double? scale = null)
    {
        var settings = _workspaceSession.Settings;
        if (theme is not null) settings.Theme = theme;
        if (scale is not null) settings.UiScale = scale.Value;
        ApplyAppearance();
        ApplyShellPaneState();
        // Custom-drawn views (talent trees, graphs) paint with the theme brushes directly.
        foreach (var visual in this.GetVisualDescendants()) visual.InvalidateVisual();
        settings.Save();
        StatusText.Text = $"Appearance: {settings.Theme} theme, {settings.UiScale:P0} size.";
    }

    private void RefreshViewMenu()
    {
        var menu = RuntimeStrip.ViewMenu;
        menu.Items.Clear();
        var settings = _workspaceSession.Settings;
        var theme = new MenuItem { Header = "Theme" };
        foreach (var choice in new[] { "Dark", "Light", "System" })
        {
            var item = new MenuItem { Header = (settings.Theme == choice ? "● " : "    ") + (choice == "System" ? "Follow Windows" : choice) };
            item.Click += (_, _) => SetAppearance(theme: choice);
            theme.Items.Add(item);
        }
        menu.Items.Add(theme);
        var size = new MenuItem { Header = "Text and control size" };
        foreach (var scale in UiTheme.Scales)
        {
            var item = new MenuItem { Header = (Math.Abs(settings.UiScale - scale) < 0.001 ? "● " : "    ") + $"{scale:P0}" + (Math.Abs(scale - UiTheme.DefaultScale) < 0.001 ? " (default)" : "") };
            item.Click += (_, _) => SetAppearance(scale: scale);
            size.Items.Add(item);
        }
        menu.Items.Add(size);
        menu.Items.Add(new Separator());
        foreach (var (title, action) in new (string, Action)[]
                 {
                     ("Show / hide the tool list", () => ToggleNavigationPaneClick(null, new())),
                     ("Editor only / restore panels (F6)", ToggleEditorFocus),
                     ("Restore the default layout", ResetEditorLayout),
                     ("Find a command… (Ctrl+K)", () => OpenCommandPalette())
                 })
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private void RestorePlacement()
    {
        if (_workspaceSession.Settings.Window is not { } placement) { Width = 1440; Height = 900; return; }
        Width = Math.Max(640, placement.Width);
        Height = Math.Max(480, placement.Height);
        Opened += (_, _) =>
        {
            // Only reuse the position when it is still on a connected screen.
            var position = new PixelPoint(placement.X, placement.Y);
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(position + new PixelPoint(40, 40))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
            if (placement.Maximized) WindowState = WindowState.Maximized;
        };
    }

    private void SavePlacement()
    {
        if (!IsVisible) return;
        var previous = _workspaceSession.Settings.Window;
        var maximized = WindowState == WindowState.Maximized;
        // A maximized window keeps the size it returns to.
        _workspaceSession.Settings.Window = maximized && previous is not null
            ? previous with { Maximized = true }
            : new(Position.X, Position.Y, Width, Height, maximized);
        try { _workspaceSession.Settings.Save(); }
        catch (IOException error) { DesktopCrashLogger.Log("Saving the window size", error); }
    }

    /// <summary>
    /// Editors report progress in their own status text. It is shown once, in the window's status line, so messages
    /// and errors are always in the same place.
    /// </summary>
    private void AttachPageStatus(Control view)
    {
        DetachPageStatus();
        _pageStatus = view.GetType().GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(view) as TextBlock;
        if (_pageStatus is null) { ShowStatus("Ready"); return; }
        _pageStatus.IsVisible = false;
        _pageStatus.PropertyChanged += PageStatusChanged;
        ShowStatus(_pageStatus.Text);
    }

    private void DetachPageStatus()
    {
        if (_pageStatus is not null) _pageStatus.PropertyChanged -= PageStatusChanged;
        _pageStatus = null;
    }

    private void PageStatusChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBlock.TextProperty) ShowStatus(_pageStatus?.Text);
        else if (e.Property == Visual.IsVisibleProperty && _pageStatus?.IsVisible == true) _pageStatus.IsVisible = false;
    }

    private void ShowStatus(string? text)
    {
        text = string.IsNullOrWhiteSpace(text) ? "Ready" : text.Trim();
        var firstLine = text.Split('\n', 2)[0].TrimEnd('\r');
        StatusText.Text = firstLine;
        ToolTip.SetTip(StatusText, text.Length > firstLine.Length ? text : null);
        var failed = firstLine.Contains("fail", StringComparison.OrdinalIgnoreCase) || firstLine.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
            || firstLine.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) || firstLine.Contains("blocked", StringComparison.OrdinalIgnoreCase);
        StatusText.Foreground = failed ? UiTheme.Danger : UiTheme.TextMuted;
    }
}
