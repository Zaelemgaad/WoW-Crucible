using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop.Controls;

internal sealed record WorkspaceGroup(string Title, string[] Commands);

/// <summary>Presentation groups over the shared command catalog; never a second route registry.</summary>
internal static class WorkspaceNavigation
{
    public static IReadOnlyList<WorkspaceGroup> Groups { get; } =
    [
        new("Game content", ["workspace.class-studio", "workspace.items", "workspace.creatures", "workspace.quests", "workspace.gameobjects", "workspace.behaviors", "workspace.pets"]),
        new("World & art", ["workspace.maps", "workspace.models", "workspace.textures", "workspace.assets", "workspace.conversion"]),
        new("Data & files", ["workspace.dbc", "workspace.sql", "workspace.dbc-layers", "workspace.mpq", "workspace.cache", "workspace.dbd"]),
        new("Setup & delivery", ["workspace.setup", "workspace.server", "workspace.client", "workspace.projects", "workspace.compatibility-lab", "workspace.addons"]),
        new("Help", ["workspace.knowledge", "workspace.tools", "workspace.cli-guide"])
    ];

    /// <summary>Tools that open a page of another tool. They stay in Find a command and the menus, not twice in the list.</summary>
    public static IReadOnlyDictionary<string, string> Shortcuts { get; } = new Dictionary<string, string>
    {
        ["workspace.item-acquisition"] = "workspace.items",
        ["workspace.sql-favorites"] = "workspace.sql",
        ["workspace.mpq-merge"] = "workspace.mpq",
        ["workspace.lighting"] = "workspace.maps"
    };

    public static CrucibleCommandDescriptor Command(string id) => CrucibleCommandCatalog.All.Single(command => command.Id == id);

    /// <summary>Names that say what the tool does.</summary>
    public static string Label(string id) => id switch
    {
        "workspace.class-studio" => "Classes & talents",
        "workspace.items" => "Items & item sets",
        "workspace.gameobjects" => "Objects (gameobjects)",
        "workspace.behaviors" => "NPC behavior & dialogue",
        "workspace.maps" => "Maps & terrain",
        "workspace.models" => "Model viewer",
        "workspace.textures" => "Textures (BLP)",
        "workspace.assets" => "Compare asset versions",
        "workspace.conversion" => "Convert modern models",
        "workspace.dbc" => "Client data tables (DBC / DB2)",
        "workspace.sql" => "Database tables & queries",
        "workspace.dbc-layers" => "Compare & merge DBC versions",
        "workspace.mpq" => "Archives & patches (MPQ)",
        "workspace.cache" => "Client cache files (WDB / ADB)",
        "workspace.dbd" => "Table layouts (WoWDBDefs)",
        "workspace.setup" => "Client & server setup",
        "workspace.server" => "Server control & SQL repair",
        "workspace.client" => "Client files & releases",
        "workspace.projects" => "Projects, IDs, new classes & races",
        "workspace.compatibility-lab" => "Client & server file checks",
        "workspace.addons" => "Addon checker",
        "workspace.knowledge" => "Field help & reference",
        "workspace.tools" => "Tool inventory",
        "workspace.cli-guide" => "Command-line guide",
        "workspace.item-acquisition" => "Unobtainable item audit",
        "workspace.sql-favorites" => "Saved database rows",
        "workspace.mpq-merge" => "Merge patch archives",
        "workspace.lighting" => "World lighting & skyboxes",
        _ => Command(id).Title
    };
}

/// <summary>The tool list: a search box and every tool under a few plain headings, in one scroll region.</summary>
internal sealed class WorkspaceNavigator : UserControl
{
    private readonly TextBox _search = new() { PlaceholderText = "Find a tool…" };
    private readonly StackPanel _results = new() { Spacing = 1 };
    private string? _selected;
    public event EventHandler<string>? CommandRequested;

    public WorkspaceNavigator()
    {
        AutomationProperties.SetName(_search, "Search tools");
        _search.TextChanged += (_, _) => Refresh();
        var scroller = new ScrollViewer { Content = _results, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetRow(scroller, 1);
        Content = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 10, Children = { _search, scroller } };
        Refresh();
    }

    public void SelectCommand(string? id)
    {
        _selected = id is not null && WorkspaceNavigation.Shortcuts.TryGetValue(id, out var owner) ? owner : id;
        Refresh();
    }

    private Button Entry(string id)
    {
        var selected = id == _selected;
        var button = new Button
        {
            Content = new TextBlock { Text = WorkspaceNavigation.Label(id), TextWrapping = TextWrapping.Wrap, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal },
            HorizontalContentAlignment = HorizontalAlignment.Left, HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7), BorderThickness = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(4),
            BorderBrush = selected ? UiTheme.Accent : Brushes.Transparent,
            Background = selected ? UiTheme.Selected : Brushes.Transparent
        };
        ToolTip.SetTip(button, WorkspaceNavigation.Command(id).Description);
        AutomationProperties.SetName(button, WorkspaceNavigation.Label(id));
        button.Click += (_, _) => CommandRequested?.Invoke(this, id);
        return button;
    }

    private void Refresh()
    {
        _results.Children.Clear();
        if (!string.IsNullOrWhiteSpace(_search.Text))
        {
            var matches = CrucibleCommandCatalog.Search(_search.Text, CrucibleCommandCatalog.All.Count)
                .Where(match => match.Command.Id.StartsWith("workspace.", StringComparison.Ordinal)).ToArray();
            foreach (var match in matches) _results.Children.Add(Entry(match.Command.Id));
            if (matches.Length == 0)
                _results.Children.Add(new TextBlock { Text = "No tool matches. Try what you want to edit, such as item, spell, map or texture.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), Classes = { "muted" } });
            return;
        }
        foreach (var group in WorkspaceNavigation.Groups)
        {
            _results.Children.Add(new TextBlock { Text = group.Title, Classes = { "section" }, Margin = new Thickness(10, _results.Children.Count == 0 ? 0 : 14, 0, 4) });
            foreach (var id in group.Commands) _results.Children.Add(Entry(id));
        }
    }
}
