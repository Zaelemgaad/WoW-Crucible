using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop.Controls;

/// <summary>
/// One talent tree drawn like the in-game talent frame: four columns by eleven rows of icons on the tree's
/// background, with rank counters and requirement arrows. In edit mode a click selects a talent or an empty cell and
/// a drag moves a talent; in preview mode left click spends a point and right click takes one back.
/// </summary>
internal sealed class TalentTreeView : Control
{
    public const double Cell = 58, Icon = 44, Header = 44, Side = 14, Bottom = 14;
    public static readonly double TreeWidth = Side * 2 + Cell * TalentDesign.Columns;
    public static readonly double TreeHeight = Header + Cell * TalentDesign.Rows + Bottom;
    private static readonly Typeface Regular = new("avares://Avalonia.Fonts.Inter/Assets#Inter");
    private static readonly Typeface Bold = new("avares://Avalonia.Fonts.Inter/Assets#Inter", FontStyle.Normal, FontWeight.Bold);

    private readonly ClassStudioSession _session;
    private Bitmap? _background;
    private Point? _pressed;
    private TalentDesign? _dragging;
    private Point _dragAt;

    public ClassDesign Design { get; private set; }
    public TalentTreeDesign Tree { get; private set; }
    public int TreeIndex { get; private set; }
    public string? SelectedTalent { get; set; }
    public (int Row, int Column)? SelectedCell { get; set; }
    public bool TreeSelected { get; set; }
    public bool PreviewMode { get; set; }
    /// <summary>Points spent per talent key in preview mode.</summary>
    public Dictionary<string, int> Points { get; set; } = [];

    public event EventHandler<TalentDesign>? TalentSelected;
    public event EventHandler<(int Row, int Column)>? CellSelected;
    public event EventHandler<(int Row, int Column)>? CellActivated;
    public event EventHandler<(TalentDesign Talent, int Row, int Column)>? TalentMoved;
    public event EventHandler? HeaderSelected;
    public event EventHandler<(TalentDesign Talent, int Delta)>? PointRequested;

    public TalentTreeView(ClassStudioSession session, ClassDesign design, TalentTreeDesign tree, int index)
    {
        _session = session; Design = design; Tree = tree; TreeIndex = index;
        Width = TreeWidth; Height = TreeHeight;
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        _background = ClassStudioSession.Background(design.Token, index);
    }

    public void Update(ClassDesign design, TalentTreeDesign tree, int index)
    {
        if (!ReferenceEquals(Design, design) && !design.Token.Equals(Design.Token, StringComparison.OrdinalIgnoreCase) || index != TreeIndex)
            _background = ClassStudioSession.Background(design.Token, index);
        Design = design; Tree = tree; TreeIndex = index;
        InvalidateVisual();
    }

    public static Rect CellRect(int row, int column) => new(Side + column * Cell, Header + row * Cell, Cell, Cell);
    private static Rect IconRect(int row, int column) => CellRect(row, column).Deflate((Cell - Icon) / 2);

    private (int Row, int Column)? CellAt(Point point)
    {
        var column = (int)Math.Floor((point.X - Side) / Cell);
        var row = (int)Math.Floor((point.Y - Header) / Cell);
        return row is >= 0 and < TalentDesign.Rows && column is >= 0 and < TalentDesign.Columns ? (row, column) : null;
    }

    public int SpentInTree => Tree.Talents.Sum(t => Points.GetValueOrDefault(t.Key));

    /// <summary>Whether one more point can go into a talent: enough points above its row and its requirement met.</summary>
    public bool CanLearn(TalentDesign talent)
    {
        if (Points.GetValueOrDefault(talent.Key) >= talent.MaxRank) return false;
        var above = Tree.Talents.Where(t => t.Row < talent.Row).Sum(t => Points.GetValueOrDefault(t.Key));
        if (above < talent.Row * ClassDesignValidator.PointsPerRow) return false;
        return talent.Requires is not { } requirement || Points.GetValueOrDefault(requirement.TalentKey) >= requirement.Rank;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(UiTheme.Sunken, bounds);
        if (_background is not null)
        {
            context.DrawImage(_background, new Rect(_background.Size), bounds);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(UiTheme.IsDark ? (byte)110 : (byte)70, 0, 0, 0)), bounds);
        }
        var headerBrush = TreeSelected ? UiTheme.Selected : UiTheme.Surface;
        context.FillRectangle(headerBrush, new Rect(0, 0, bounds.Width, Header - 6));
        if (TreeSelected) context.FillRectangle(UiTheme.Accent, new Rect(0, Header - 8, bounds.Width, 2));
        var treeIcon = _session.Icon(Tree.IconName);
        var nameX = 10.0;
        if (treeIcon is not null) { context.DrawImage(treeIcon, new Rect(treeIcon.Size), new Rect(8, 6, 26, 26)); nameX = 40; }
        var points = PreviewMode ? $"{SpentInTree}" : $"{Tree.Talents.Count}";
        var pointsText = Text(points, 13, UiTheme.TextMuted, Regular);
        context.DrawText(pointsText, new Point(bounds.Width - pointsText.Width - 10, 11));
        var title = Text(Tree.Name, 15, UiTheme.Text, Bold, bounds.Width - nameX - pointsText.Width - 20);
        context.DrawText(title, new Point(nameX, 10));
        context.DrawRectangle(null, new Pen(UiTheme.Border, 1), bounds.Deflate(0.5));

        if (!PreviewMode)
            for (var row = 0; row < TalentDesign.Rows; row++)
                for (var column = 0; column < TalentDesign.Columns; column++)
                {
                    if (Tree.At(row, column) is not null) continue;
                    var rect = IconRect(row, column);
                    var selected = SelectedCell == (row, column);
                    context.DrawRectangle(selected ? UiTheme.AccentSoft : null, new Pen(selected ? UiTheme.Accent : UiTheme.Border, selected ? 2 : 1, selected ? null : new DashStyle([3, 3], 0)), rect, 5, 5);
                }

        foreach (var talent in Tree.Talents)
            if (talent.Requires is { } requirement && Design.FindTalent(requirement.TalentKey) is { } required && Tree.Talents.Contains(required))
                DrawArrow(context, required, talent, PreviewMode && Points.GetValueOrDefault(required.Key) >= requirement.Rank);

        foreach (var talent in Tree.Talents)
        {
            if (talent == _dragging) continue;
            DrawTalent(context, talent, IconRect(talent.Row, talent.Column));
        }
        if (_dragging is not null)
        {
            if (CellAt(_dragAt) is { } target) context.DrawRectangle(null, new Pen(UiTheme.Accent, 2), IconRect(target.Row, target.Column), 5, 5);
            DrawTalent(context, _dragging, new Rect(_dragAt.X - Icon / 2, _dragAt.Y - Icon / 2, Icon, Icon));
        }
    }

    private void DrawTalent(DrawingContext context, TalentDesign talent, Rect rect)
    {
        var points = Points.GetValueOrDefault(talent.Key);
        var available = !PreviewMode || points > 0 || CanLearn(talent);
        var icon = _session.Icon(talent.IconName, PreviewMode && !available) ?? _session.Icon(talent.IconName) ?? _session.Icon("inv_misc_questionmark");
        context.FillRectangle(UiTheme.Sunken, rect);
        if (icon is not null)
        {
            using (context.PushOpacity(PreviewMode && !available ? 0.55 : 1)) context.DrawImage(icon, new Rect(icon.Size), rect);
        }
        else
        {
            var letter = Text(talent.Name.Length > 0 ? talent.Name[..1].ToUpperInvariant() : "?", 20, UiTheme.TextMuted, Bold);
            context.DrawText(letter, rect.Center - new Point(letter.Width / 2, letter.Height / 2));
        }
        IBrush border = PreviewMode
            ? points >= talent.MaxRank ? UiTheme.Accent : available ? UiTheme.Success : UiTheme.BorderStrong
            : UiTheme.BorderStrong;
        var selected = talent.Key == SelectedTalent;
        context.DrawRectangle(null, new Pen(selected ? UiTheme.Accent : border, selected ? 3 : 2), rect.Inflate(selected ? 1.5 : 1), 4, 4);
        var rank = Text(PreviewMode ? $"{points}/{talent.MaxRank}" : $"{talent.MaxRank}", 12, PreviewMode ? (points >= talent.MaxRank ? UiTheme.Accent : available ? UiTheme.Success : UiTheme.TextMuted) : UiTheme.Text, Bold);
        var badge = new Rect(rect.Right - rank.Width - 6, rect.Bottom - rank.Height + 4, rank.Width + 8, rank.Height);
        context.DrawRectangle(UiTheme.Sunken, new Pen(UiTheme.Border, 1), badge, 3, 3);
        context.DrawText(rank, new Point(badge.X + 4, badge.Y));
    }

    private static void DrawArrow(DrawingContext context, TalentDesign from, TalentDesign to, bool met)
    {
        var pen = new Pen(met ? UiTheme.Accent : UiTheme.TextMuted, 3);
        var source = IconRect(from.Row, from.Column); var target = IconRect(to.Row, to.Column);
        Point start, end; Vector direction;
        if (from.Row == to.Row)
        {
            var right = to.Column > from.Column;
            start = new Point(right ? source.Right : source.Left, source.Center.Y);
            end = new Point(right ? target.Left - 2 : target.Right + 2, target.Center.Y);
            direction = new Vector(right ? 1 : -1, 0);
            context.DrawLine(pen, start, end);
        }
        else
        {
            start = new Point(source.Center.X, source.Bottom);
            end = new Point(target.Center.X, target.Top - 2);
            direction = new Vector(0, 1);
            if (from.Column != to.Column)
            {
                // Down to the target's row, then across, as the in-game frame does.
                var corner = new Point(source.Center.X, target.Center.Y);
                context.DrawLine(pen, start, corner);
                var right = to.Column > from.Column;
                end = new Point(right ? target.Left - 2 : target.Right + 2, target.Center.Y);
                direction = new Vector(right ? 1 : -1, 0);
                context.DrawLine(pen, corner, end);
            }
            else context.DrawLine(pen, start, end);
        }
        var normal = new Vector(-direction.Y, direction.X);
        var head = new StreamGeometry();
        using (var geometry = head.Open())
        {
            geometry.BeginFigure(end, true);
            geometry.LineTo(end - direction * 8 + normal * 6);
            geometry.LineTo(end - direction * 8 - normal * 6);
            geometry.EndFigure(true);
        }
        context.DrawGeometry(met ? UiTheme.Accent : UiTheme.TextMuted, null, head);
    }

    private static FormattedText Text(string text, double size, IBrush brush, Typeface typeface, double maxWidth = double.PositiveInfinity)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
        if (double.IsFinite(maxWidth) && maxWidth > 20) { formatted.MaxTextWidth = maxWidth; formatted.MaxLineCount = 1; formatted.Trimming = TextTrimming.CharacterEllipsis; }
        return formatted;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetPosition(this);
        var properties = e.GetCurrentPoint(this).Properties;
        if (point.Y < Header) { HeaderSelected?.Invoke(this, EventArgs.Empty); e.Handled = true; return; }
        if (CellAt(point) is not { } cell) return;
        var talent = Tree.At(cell.Row, cell.Column);
        if (PreviewMode)
        {
            if (talent is not null) PointRequested?.Invoke(this, (talent, properties.IsRightButtonPressed ? -1 : 1));
            e.Handled = true;
            return;
        }
        if (talent is null)
        {
            if (e.ClickCount >= 2) CellActivated?.Invoke(this, cell); else CellSelected?.Invoke(this, cell);
        }
        else
        {
            TalentSelected?.Invoke(this, talent);
            if (properties.IsLeftButtonPressed) { _pressed = point; e.Pointer.Capture(this); }
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } pressed) return;
        var point = e.GetPosition(this);
        if (_dragging is null && Point.Distance(point, pressed) > 5 && CellAt(pressed) is { } cell) _dragging = Tree.At(cell.Row, cell.Column);
        if (_dragging is null) return;
        _dragAt = point;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var dragging = _dragging;
        _pressed = null; _dragging = null;
        e.Pointer.Capture(null);
        if (dragging is not null && CellAt(e.GetPosition(this)) is { } target && target != (dragging.Row, dragging.Column))
            TalentMoved?.Invoke(this, (dragging, target.Row, target.Column));
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _pressed = null; _dragging = null;
        InvalidateVisual();
    }
}
