using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace WoWCrucible.Desktop.Controls;

internal sealed class WorkspaceStartPage : UserControl
{
    private readonly UniformGrid _groups = new() { Columns = 2 };
    public event EventHandler<string>? CommandRequested;

    public WorkspaceStartPage()
    {
        var setup = new Button { Content = "Choose client & server folders", HorizontalAlignment = HorizontalAlignment.Left };
        setup.Click += (_, _) => CommandRequested?.Invoke(this, "workspace.setup");
        var header = new StackPanel { Spacing = 10, Margin = new Thickness(10, 8, 10, 18), Children =
        {
            new TextBlock { Text = "What do you want to work on?", FontSize = UiTheme.FontHero, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Pick a tool. Everything you open stays in a tab above, and the tool list stays on the left.", Foreground = UiTheme.TextMuted, TextWrapping = TextWrapping.Wrap },
            setup
        } };
        foreach (var group in WorkspaceNavigation.Groups)
        {
            var list = new StackPanel { Spacing = 2, Margin = new Thickness(12) };
            list.Children.Add(new TextBlock { Text = group.Title, Classes = { "h2" }, Margin = new Thickness(8, 0, 8, 8) });
            foreach (var id in group.Commands)
            {
                var command = WorkspaceNavigation.Command(id);
                var summary = command.Description.Split(". ", 2)[0].TrimEnd('.');
                var button = new Button
                {
                    Content = new StackPanel { Spacing = 2, Children =
                    {
                        new TextBlock { Text = WorkspaceNavigation.Label(id), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = summary, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }
                    } },
                    Classes = { "subtle" }, Padding = new Thickness(8, 6), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
                };
                ToolTip.SetTip(button, command.Description);
                button.Click += (_, _) => CommandRequested?.Invoke(this, id);
                list.Children.Add(button);
            }
            _groups.Children.Add(new Border { Margin = new Thickness(8), Child = list, Background = UiTheme.Surface,
                BorderBrush = UiTheme.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) });
        }
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Margin = new Thickness(14), Children = { header, _groups } } };
        SizeChanged += (_, args) => _groups.Columns = args.NewSize.Width >= 1250 ? 3 : args.NewSize.Width >= 750 ? 2 : 1;
    }
}
