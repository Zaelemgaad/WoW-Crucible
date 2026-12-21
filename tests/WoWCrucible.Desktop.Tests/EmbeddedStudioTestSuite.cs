using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WoWCrucible.Core;
using WoWCrucible.Desktop;
using WoWCrucible.Desktop.Controls;
using static Program;

/// <summary>
/// Class Studio inside the editor, driven headlessly: drafts of the earlier web editor come along, a class starts from
/// local class designs, talents are added, moved, previewed and merged, undo works, every change is on disk at once,
/// and every page keeps one scroll region and fits the window.
/// </summary>
internal static class EmbeddedStudioTestSuite
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(string? screenshots)
    {
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().SetupWithoutStarting();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        Exception? failure = null;
        var completed = false;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await CheckAsync(screenshots); completed = true; }
            catch (Exception error) { failure = error; }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (failure is not null) throw new InvalidOperationException("Class Studio test failed.", failure);
        Require(completed, "Class Studio test timed out.");
    }

    private static async Task CheckAsync(string? screenshots)
    {
        var root = Path.Combine(Path.GetTempPath(), "Crucible-StudioUi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            var web = Path.Combine(root, "class-studio.json");
            var legacy = """{"name":"Web draft","trees":[{"n":"Only tree","t":[{"i":1,"n":"Old talent","m":2,"d":["a","b"],"s":[null,null],"x":0,"y":0,"iconname":"spell_holy_power"}]}]}""";
            File.WriteAllText(web, JsonSerializer.Serialize(new Dictionary<string, string> { ["twc.class.12"] = legacy }));
            var store = new ClassDesignStore(Path.Combine(root, "drafts"));
            var session = new ClassStudioSession(store, web);
            Require(session.Designs.Single().Name == "Web draft" && store.LoadAll().Count == 1, "Drafts of the web Class Studio were not brought along.");
            Require(session.Icon("spell_holy_power") is null && !ClassStudioArtwork.Valid("../escape"),
                "A clean installation supplied an icon or accepted an invalid name.");
            var client = Path.Combine(root, "offline");
            var icon = session.Artwork.FileOf(client, "spell_holy_power");
            BlpTextureService.WritePng(icon, new RgbaTexture(2, 2, Enumerable.Repeat((byte)255, 16).ToArray()));
            Require(session.Artwork.Import(client, ["spell_holy_power"], false, []) == 1, "A saved icon required client access.");
            session = new ClassStudioSession(store);
            Require((await session.AvailableIconsAsync()).Contains("spell_holy_power"), "The offline picker lost saved artwork.");
            var wide = new TalentTreeDesign { Talents = [new TalentDesign { Column = 10 }] };
            var board = new TalentTreeView(session, new ClassDesign(), wide, 0);
            Require(board.Width >= TalentTreeView.CellRect(0, 10).Right, "CoA advancement columns were clipped.");
            board.Update(new ClassDesign(), new TalentTreeDesign(), 0);
            Require(board.Width == TalentTreeView.TreeWidth, "A stock tree retained a CoA grid.");
            Require(session.Icon("SPELL_HOLY_POWER") is { PixelSize.Width: 2 }, "Artwork was lost across sessions.");
            Require(icon != session.Artwork.FileOf(client + "2", "spell_holy_power"), "Clients share an icon namespace.");

            using var workspace = new DesktopWorkspaceSession(new DesktopSettings());
            var view = new ClassStudioView(session, workspace, _ => Task.FromResult<string?>(null), _ => Task.FromResult<string?>(null), (_, _) => Task.FromResult<string?>(null));
            var window = new Window { Width = 1440, Height = 900, Content = new Border { Background = UiTheme.Window, Child = view }, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark };
            try
            {
                Arrange(window);
                var paladin = new ClassDesign { Name = "Paladin", Token = "PALADIN", ClassId = 2,
                    Trees = [new() { Name = "Test tree", Talents = [
                        new() { Name = "First", Ranks = [new(), new(), new(), new(), new()] },
                        new() { Name = "Second", Row = 1 }] }, new() { Name = "Middle" }, new() { Name = "Last" }] };
                Invoke(view, "Create", paladin);
                var history = Field<ClassDesignHistory>(view, "_history");
                Require(history.Design.Name == "Paladin" && store.LoadAll().Count == 2, "Starting from a local class did not create a saved draft.");
                var tabs = Field<TabControl>(view, "_tabs");
                tabs.SelectedIndex = 1; Arrange(window);
                var trees = view.GetVisualDescendants().OfType<TalentTreeView>().ToArray();
                Require(trees.Length == 3 && trees[0].Bounds.Width >= TalentTreeView.TreeWidth - 1, "The three trees were not drawn.");
                // Add, move, rename, undo; every change is on disk at once.
                var holy = history.Design.Trees[0];
                SetField(view, "_selectedCell", ((string, int, int)?)(holy.Key, 10, 3));
                Invoke(view, "AddTalentAtSelection");
                var added = history.Design.Trees[0].At(10, 3) ?? throw new InvalidOperationException("No talent was added in the selected cell.");
                Invoke(view, "MoveTalent", holy.Key, added.Key, 9, 3);
                Require(history.Design.FindTalent(added.Key) is { Row: 9, Column: 3 }, "Moving a talent failed.");
                var saved = ClassDesign.FromJson(File.ReadAllText(store.PathOf(history.Design)));
                Require(saved.FindTalent(added.Key) is { Row: 9 }, "A change was not saved at once.");
                var blessed = history.Design.Trees[0].Talents.First(t => t.Row == 0);
                Invoke(view, "MoveTalent", holy.Key, added.Key, blessed.Row, blessed.Column);
                Require(history.Design.FindTalent(blessed.Key)!.Row == 9 && history.Design.FindTalent(added.Key)!.Row == 0, "Dropping on a talent did not swap the two.");
                history.Undo();
                Require(history.Design.FindTalent(added.Key)!.Row == 9 && ClassDesign.FromJson(File.ReadAllText(store.PathOf(history.Design))).FindTalent(added.Key)!.Row == 9, "Undo was not applied and saved.");
                Invoke(view, "DeleteTalent", added.Key);
                Require(history.Design.FindTalent(added.Key) is null, "Deleting a talent failed.");

                // Preview: points unlock rows five at a time and requirements hold.
                Field<ToggleButton>(view, "_preview").IsChecked = true; Arrange(window);
                var tree = view.GetVisualDescendants().OfType<TalentTreeView>().First();
                var deep = tree.Tree.Talents.First(t => t.Row == 1);
                Invoke(view, "SpendPoint", tree, deep, 1);
                Require(Field<Dictionary<string, int>>(view, "_points").GetValueOrDefault(deep.Key) == 0, "A row-two talent took a point with nothing spent above it.");
                foreach (var talent in tree.Tree.Talents.Where(t => t.Row == 0)) for (var i = 0; i < talent.MaxRank; i++) Invoke(view, "SpendPoint", tree, talent, 1);
                Invoke(view, "SpendPoint", tree, deep, 1);
                Require(Field<Dictionary<string, int>>(view, "_points").GetValueOrDefault(deep.Key) == 1, "Five points above did not unlock row two.");
                Capture((Control)window.Content!, screenshots, "class-studio-preview");
                Field<ToggleButton>(view, "_preview").IsChecked = false;

                session.Add(new ClassDesign { Name = "Priest", Token = "PRIEST", ClassId = 5,
                    Trees = [new() { Name = "Source", Talents = Enumerable.Range(0, 4)
                        .Select(i => new TalentDesign { Column = i, Name = "Source " + i }).ToList() }] });
                tabs.SelectedIndex = 3; Arrange(window);
                var sources = Field<ComboBox>(view, "_mergeSource");
                sources.SelectedIndex = ((string[])sources.ItemsSource!).ToList().IndexOf("Your class: Priest");
                var list = Field<ListBox>(view, "_mergeTalents");
                var before = history.Design.AllTalents.Count();
                for (var i = 0; i < 4; i++) list.Selection.Select(i);
                Field<ComboBox>(view, "_mergeTarget").SelectedIndex = 2;
                Invoke(view, "Merge", true);
                Require(history.Design.AllTalents.Count() > before && history.Design.Trees[2].Talents.Any(t => t.Origin.StartsWith("Priest")), "Merging talents did nothing.");
                Require(ClassDesignValidator.Validate(history.Design).All(i => !i.Message.Contains("share row")), "Merged talents overlap.");
                Require(Field<TextBlock>(view, "_mergeReport").Text!.Contains("added"), "The merge report is missing.");

                // Every page: one scroll region per axis, inside the window, and a screenshot.
                foreach (var (index, name) in new[] { (0, "class"), (1, "talents"), (2, "spells"), (3, "merge"), (4, "check"), (5, "export") })
                {
                    tabs.SelectedIndex = index; Arrange(window);
                    var problems = UiLayoutTestSuite.Find((Control)window.Content!, "class-studio/" + name);
                    Require(problems.Count == 0, string.Join("\n", problems));
                    Capture((Control)window.Content!, screenshots, "class-studio-" + name);
                }
                Require(Field<ListBox>(view, "_issueList").ItemCount > 0 || ((TabItem)tabs.Items[4]!).Header!.ToString()!.Contains('✓'), "The Check page shows nothing.");
                Console.WriteLine("PASS Class Studio: web drafts migrated, local artwork, add/move/swap/delete, undo, autosave, row-unlock preview, merge with report, all six pages laid out.");
            }
            finally { window.Close(); }
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Arrange(Window window)
    {
        var size = new Size(1440, 900);
        window.ApplyTemplate(); window.Measure(size); window.Arrange(new Rect(size));
        var root = (Control)window.Content!;
        for (var pass = 0; pass < 3; pass++)
        {
            foreach (var child in root.GetVisualDescendants().OfType<Control>().Reverse()) child.InvalidateMeasure();
            root.InvalidateMeasure();
            root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Capture(Control view, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)view.Bounds.Width, (int)view.Bounds.Height), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext()) context.FillRectangle(UiTheme.Window, new Rect(view.Bounds.Size));
        bitmap.Render(view);
        bitmap.Save(Path.Combine(directory, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;
    private static void SetField(object owner, string name, object? value) => owner.GetType().GetField(name, Private)!.SetValue(owner, value);
    private static void Invoke(object owner, string name, params object?[] arguments) => owner.GetType().GetMethod(name, Private)!.Invoke(owner, arguments);
}
