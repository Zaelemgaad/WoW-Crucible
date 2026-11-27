using Avalonia;
using Avalonia.Controls;

namespace WoWCrucible.Desktop.Controls;

/// <summary>
/// Settings above a canvas or preview: the settings take the height they need, up to a share of the pane, and the
/// content below always gets the rest. Put the settings in a ScrollViewer and it scrolls only when it reaches its
/// share, so the canvas is never pushed out of the window and nothing scrolls inside anything else.
/// </summary>
internal sealed class ControlsAboveContent : Panel
{
    private readonly Control _controls, _content;
    public double MaxControlsShare { get; init; } = 0.45;

    public ControlsAboveContent(Control controls, Control content)
    {
        _controls = controls; _content = content;
        Children.Add(controls); Children.Add(content);
    }

    protected override Size MeasureOverride(Size available)
    {
        var cap = double.IsInfinity(available.Height) ? double.PositiveInfinity : available.Height * MaxControlsShare;
        _controls.Measure(new Size(available.Width, cap));
        var rest = double.IsInfinity(available.Height) ? double.PositiveInfinity : Math.Max(0, available.Height - _controls.DesiredSize.Height);
        _content.Measure(new Size(available.Width, rest));
        return new Size(Math.Max(_controls.DesiredSize.Width, _content.DesiredSize.Width), _controls.DesiredSize.Height + _content.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var top = Math.Min(_controls.DesiredSize.Height, final.Height * MaxControlsShare);
        _controls.Arrange(new Rect(0, 0, final.Width, top));
        _content.Arrange(new Rect(0, top, final.Width, Math.Max(0, final.Height - top)));
        return final;
    }
}
