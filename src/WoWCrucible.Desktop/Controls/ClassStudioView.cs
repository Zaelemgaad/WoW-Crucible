using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop.Controls;

/// <summary>
/// Class Studio: create classes, edit and preview their talent trees, merge talents from other classes, check the
/// result and export it to the standard 3.3.5 tables and AzerothCore SQL. Drafts save after every change.
/// </summary>
internal sealed class ClassStudioView : UserControl
{
    private readonly ClassStudioSession _session;
    private readonly DesktopWorkspaceSession _workspace;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly Func<string, Task<string?>> _pickFile;
    private readonly Func<string, string, Task<string?>> _pickSave;
    // Shown in the window's status line.
    private readonly TextBlock _status = new() { Text = "Class Studio" };
    private readonly ListBox _classes = new() { SelectionMode = SelectionMode.Single };
    private readonly TabControl _tabs = new();
    private readonly Button _undo = new() { Content = "↶ Undo" }, _redo = new() { Content = "↷ Redo" };
    private readonly TextBlock _dataLabel = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Control _empty;
    private readonly Grid _editor = new();
    private ClassDesignHistory? _history;
    private bool _refreshing;
    private ClassDesign? Design => _history?.Design;

    public ClassStudioView(ClassStudioSession session, DesktopWorkspaceSession workspace, Func<string, Task<string?>> pickFolder,
        Func<string, Task<string?>> pickFile, Func<string, string, Task<string?>> pickSave, Func<Task>? openLibrary = null)
    {
        _session = session; _workspace = workspace; _pickFolder = pickFolder; _pickFile = pickFile; _pickSave = pickSave;
        _classes.ItemTemplate = new FuncDataTemplate<ClassDesign>((design, _) => design is null ? new TextBlock() : ClassRow(design));
        _classes.SelectionChanged += (_, _) => { if (!_refreshing) Open(_classes.SelectedItem as ClassDesign); };
        AutomationProperties.SetName(_classes, "Class designs");

        var newClass = new Button { Content = "New class", Classes = { "accent" } };
        ToolTip.SetTip(newClass, "Start an empty class with three empty talent trees");
        newClass.Click += (_, _) => Create(NewDesign());
        var startFrom = new Button { Content = "Start from a class ▾" };
        ToolTip.SetTip(startFrom, "Copy an existing class from the selected game data folder as a new draft");
        startFrom.Click += (_, _) => { startFrom.Flyout = StartFromMenu(); startFrom.Flyout.ShowAt(startFrom); };
        var import = new Button { Content = "Import file…" };
        ToolTip.SetTip(import, "A Class Studio design or a talent file from the earlier web Class Studio (JSON)");
        import.Click += async (_, _) => await ImportAsync();
        var duplicate = new Button { Content = "Duplicate" };
        duplicate.Click += (_, _) => { if (Design is { } design) { var copy = design.Clone(); copy.Id = ClassDesign.NewKey(); copy.Name += " (copy)"; Create(copy); } };
        var delete = new Button { Content = "Delete…", Classes = { "danger" } };
        delete.Click += (_, _) => ConfirmDelete(delete);
        var save = new Button { Content = "Save a copy…" };
        ToolTip.SetTip(save, "Drafts save themselves after every change. This writes a copy of the design to a JSON file you choose.");
        save.Click += async (_, _) => await SaveCopyAsync();
        var data = new Button { Content = "Game data…" };
        ToolTip.SetTip(data, "The DBC folder Class Studio reads spell names and icons from, offers classes from and checks against");
        data.Click += async (_, _) => await ChooseDataAsync();
        var library = new Button { Content = "Client library", IsVisible = openLibrary is not null };
        library.Click += async (_, _) => { if (openLibrary is not null) await openLibrary(); };
        var icons = new Button { Content = "Import icons…" };
        ToolTip.SetTip(icons, "Choose a client to refresh the icons of your saved classes. Imported icons stay available offline.");
        icons.Click += async (_, _) =>
        {
            if (await _pickFolder("Choose the WoW client or its Data folder") is { } root)
                await ImportIconsAsync(root, true);
        };
        _undo.Click += (_, _) => { if (_history?.Undo() == true) Status("Undone."); };
        _redo.Click += (_, _) => { if (_history?.Redo() == true) Status("Redone."); };
        var toolbar = new Border
        {
            Classes = { "toolbar", "workspace-toolbar" },
            Child = new WrapPanel
            {
                ItemSpacing = 6, LineSpacing = 6,
                Children = { newClass, startFrom, import, duplicate, delete, Gap(), _undo, _redo, Gap(), save, library, data, icons, _dataLabel }
            }
        };

        _tabs.Items.Add(new TabItem { Header = "Class", Content = BuildClassPage() });
        _tabs.Items.Add(new TabItem { Header = "Talents", Content = BuildTalentsPage() });
        _tabs.Items.Add(new TabItem { Header = "Spells", Content = BuildSpellsPage() });
        _tabs.Items.Add(new TabItem { Header = "Merge talents", Content = BuildMergePage() });
        _tabs.Items.Add(new TabItem { Header = "Check", Content = BuildCheckPage() });
        _tabs.Items.Add(new TabItem { Header = "Export", Content = BuildExportPage() });
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, _tabs)) RefreshPage(); };
        _tabs.SelectedIndex = 1;

        _empty = new StackPanel
        {
            Margin = new Thickness(32), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Classes & talents", Classes = { "h1" } },
                new TextBlock { Text = "Create a class, or start from an existing one, then edit its talent trees, preview them like the in-game talent frame, merge in talents from other classes, check everything and export it to Talent.dbc, TalentTab.dbc, Spell.dbc and server SQL.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                new TextBlock { Text = "Use New class, Start from a class or Import file above.", TextWrapping = TextWrapping.Wrap }
            }
        };
        _editor.Children.Add(_tabs);
        _editor.Children.Add(_empty);

        var list = new Grid { RowDefinitions = new("Auto,*"), Margin = new Thickness(10, 10, 6, 10), RowSpacing = 8, Children = { new TextBlock { Text = "Your classes", Classes = { "section" } }, Row(_classes, 1) } };
        var split = new ResponsiveSplitGrid(new Border { Background = UiTheme.Surface, Child = list }, _editor, 1, 4.2, 0.6);
        Content = new DockPanel { Children = { Dock(toolbar, Avalonia.Controls.Dock.Top), Dock(_status, Avalonia.Controls.Dock.Bottom), split } };

        _session.DesignsChanged += async (_, _) =>
        {
            RefreshClassList();
            await ImportIconsAsync();
        };
        _session.DesignSaved += (_, design) => { if (_history?.Design.Id == design.Id) RefreshAll(); };
        foreach (var problem in _session.Problems) Status(problem);
        RefreshClassList();
        Open(_session.Designs.FirstOrDefault());
        Dispatcher.UIThread.Post(async () =>
        {
            await LoadDataAsync(DefaultDataFolder());
            await ImportIconsAsync();
        }, DispatcherPriority.Background);
    }

    // ---------- Class list and drafts ----------

    private Control ClassRow(ClassDesign design)
    {
        var icon = _session.Icon("classicon_" + design.Token);
        var summary = $"{design.Trees.Count} trees · {design.AllTalents.Count()} talents" + (design.ClassId != 0 ? $" · class {design.ClassId}" : "");
        return new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10,
            Children =
            {
                new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = UiTheme.Raised, VerticalAlignment = VerticalAlignment.Center,
                    Child = icon is null ? new TextBlock { Text = design.Name.Length > 0 ? design.Name[..1] : "?", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Bold } : new Image { Source = icon } },
                Column(new StackPanel { Spacing = 1, Children =
                {
                    new TextBlock { Text = design.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = summary, Classes = { "caption" }, TextTrimming = TextTrimming.CharacterEllipsis }
                } }, 1)
            }
        };
    }

    private void RefreshClassList()
    {
        _refreshing = true;
        try
        {
            var designs = _session.Designs.ToList();
            _classes.ItemsSource = designs;
            _classes.SelectedItem = designs.FirstOrDefault(d => d.Id == Design?.Id);
        }
        finally { _refreshing = false; }
    }

    private ClassDesign NewDesign()
    {
        var used = _session.Library?.Classes.Select(c => c.Id).ToHashSet() ?? [];
        var id = (uint)Enumerable.Range(12, 20).FirstOrDefault(candidate => !used.Contains((uint)candidate) && _session.Designs.All(d => d.ClassId != candidate));
        var design = new ClassDesign { Name = "New class", Token = "NEWCLASS", ClassId = id, Origin = "New" };
        foreach (var name in new[] { "First tree", "Second tree", "Third tree" }) design.Trees.Add(new TalentTreeDesign { Name = name });
        return design;
    }

    private void Create(ClassDesign design)
    {
        _session.Add(design);
        Open(design);
        Status($"Created {design.Name}. It saves itself after every change.");
    }

    private void Open(ClassDesign? design)
    {
        if (_history is not null) _history.Changed -= HistoryChanged;
        _history = design is null ? null : _session.History(design.Id);
        if (_history is not null) _history.Changed += HistoryChanged;
        _selectedTalent = null; _selectedTree = Design?.Trees.FirstOrDefault()?.Key; _selectedCell = null; _points.Clear(); _issues = [];
        RefreshClassList();
        RefreshAll();
    }

    private void HistoryChanged(object? sender, EventArgs e) => RefreshAll();

    private MenuFlyout StartFromMenu()
    {
        var menu = new MenuFlyout();
        if (_session.Library is { } library)
        {
            var data = new MenuItem { Header = $"From the game data ({Path.GetFileName(library.Directory)})" };
            foreach (var info in library.Classes)
            {
                var item = new MenuItem { Header = $"{info.Name}  ·  class {info.Id}" };
                item.Click += (_, _) =>
                {
                    try { var design = library.ImportForEditing(info.Id); Create(design); }
                    catch (Exception error) when (error is InvalidDataException or KeyNotFoundException) { Status("Could not read the class: " + error.Message); }
                };
                data.Items.Add(item);
            }
            menu.Items.Add(data);
        }
        if (_session.Library is null)
            menu.Items.Add(new MenuItem { Header = "Choose a game data folder to start from your own classes", IsEnabled = false });
        return menu;
    }

    private async Task ImportAsync()
    {
        if (await _pickFile("Import a class design or talent file") is { } path) ImportFile(path);
    }

    /// <summary>Adds the designs in a Class Studio design, an earlier talent file or the web Class Studio's class-studio.json.</summary>
    internal void ImportFile(string path)
    {
        try
        {
            var designs = Path.GetFileName(path).Equals("class-studio.json", StringComparison.OrdinalIgnoreCase)
                ? ClassDesignImport.FromWebWorkspace(path) : [ClassDesignImport.FromFile(path)];
            foreach (var design in designs)
            {
                if (_session.History(design.Id) is not null) design.Id = ClassDesign.NewKey();
                _session.Add(design);
            }
            Open(designs.LastOrDefault());
            Status($"Imported {designs.Count} class design(s) from {Path.GetFileName(path)}.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException) { Status("Could not import: " + error.Message); }
    }

    private async Task SaveCopyAsync()
    {
        if (Design is not { } design) return;
        var path = await _pickSave("Save a copy of the class design", design.Name + ".class.json");
        if (path is null) return;
        await File.WriteAllTextAsync(path, design.ToJson());
        Status($"Saved a copy to {path}.");
    }

    private void ConfirmDelete(Button anchor)
    {
        if (Design is not { } design) return;
        var confirm = new Button { Content = $"Delete {design.Name}", Classes = { "danger" } };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 10, Width = 340, Children = { new TextBlock { Text = $"Delete the draft {design.Name}? This cannot be undone. Save a copy first to keep it.", TextWrapping = TextWrapping.Wrap }, confirm } } };
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            _session.Delete(design);
            Open(_session.Designs.FirstOrDefault());
            Status($"Deleted {design.Name}.");
        };
        flyout.ShowAt(anchor);
    }

    private readonly SemaphoreSlim _iconImport = new(1, 1);

    private async Task ImportIconsAsync(string? root = null, bool refresh = false)
    {
        await _iconImport.WaitAsync();
        try
        {
            var art = _session.Artwork;
            root ??= string.IsNullOrWhiteSpace(_workspace.Settings.ClientDataPath) ? art.Selected : _workspace.Settings.ClientDataPath;
            var names = ClassStudioArtwork.Names(_session.Designs);
            if (names.Length == 0) return;
            if (string.IsNullOrWhiteSpace(root))
            {
                Status("Choose Import icons… to load artwork from your client.");
                return;
            }
            root = ClassStudioArtwork.RootOf(root);
            if (!refresh && names.All(name => File.Exists(art.FileOf(root, name)))) return;
            if (!Directory.Exists(Path.Combine(root, "Data")))
            {
                Status("Using saved artwork. Choose Import icons… to locate the client for missing icons.");
                return;
            }
            Status("Reading class and talent icons from " + root + "…");
            var notices = new List<string>();
            var count = await Task.Run(() => art.Import(root, names, refresh, notices));
            if (count > 0)
            {
                _session.ReloadIcons(root);
                RefreshClassList();
                RefreshAll();
            }
            Status($"{count}/{names.Length} class and talent icons saved locally." +
                (notices.Count > 0 ? " " + notices[0] : ""));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Status("Could not import icons: " + error.Message);
        }
        finally { _iconImport.Release(); }
    }

    internal async Task UseLibraryAsync(ClientCreationLibrary library)
    {
        _session.ReloadIcons(library.Root);
        RefreshClassList();
        await LoadDataAsync(library.DirectoryPath);
    }

    private string? DefaultDataFolder()
    {
        var settings = _workspace.Settings;
        if (!string.IsNullOrWhiteSpace(settings.ClientDataPath))
            _session.ReloadIcons(ClassStudioArtwork.RootOf(settings.ClientDataPath));
        return new[] { ClientCreationLibrary.LocalTables(settings.ClientDataPath), settings.CoreDbcPath, settings.BaseDbcPath, settings.ServerRootPath, settings.ClientDataPath }
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) && ClassDataLibrary.FindDirectory(path) is not null);
    }

    private async Task ChooseDataAsync()
    {
        var path = await _pickFolder("Choose the DBC folder (or a server or client folder holding one)");
        if (path is not null) await LoadDataAsync(path);
    }

    internal async Task LoadDataAsync(string? path)
    {
        _dataLabel.Text = path is null ? "No game data folder" : "Reading game data…";
        if (path is not null) Status("Reading spells, talents and classes from " + path + "…");
        await _session.LoadLibraryAsync(path);
        _dataLabel.Text = _session.Library is { } library ? $"Game data: {library.Directory}" : "No game data folder · spell names and checks are limited";
        ToolTip.SetTip(_dataLabel, _session.LibraryError);
        if (_session.Library is { } loaded) Status($"Read {loaded.Classes.Count} classes and {loaded.Spells.Count:N0} spells from {loaded.Directory}.");
        else if (path is not null) Status("Could not read game data: " + _session.LibraryError);
        if (_exportSource.Text is null or "" && _session.Library is not null) _exportSource.Text = _session.Library.Directory;
        RefreshAll();
    }

    // ---------- Changes ----------

    private void Change(string label, Action<ClassDesign> change)
    {
        if (_history is null || _refreshing) return;
        try { _history.Apply(label, change); Status(label + "."); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or InvalidDataException) { Status("Could not change the design: " + error.Message); RefreshAll(); }
    }

    private void RefreshAll()
    {
        var design = Design;
        _empty.IsVisible = design is null; _tabs.IsVisible = design is not null;
        _undo.IsEnabled = _history?.CanUndo == true; _redo.IsEnabled = _history?.CanRedo == true;
        ToolTip.SetTip(_undo, _history?.UndoLabel is { } undo ? "Undo: " + undo + " (Ctrl+Z)" : "Nothing to undo");
        ToolTip.SetTip(_redo, _history?.RedoLabel is { } redo ? "Redo: " + redo + " (Ctrl+Y)" : "Nothing to redo");
        if (design is null) return;
        _issues = ClassDesignValidator.Validate(design, _session.Library);
        if (_tabs.Items[4] is TabItem check)
        {
            var errors = _issues.Count(i => i.Severity == ClassDesignSeverity.Error);
            check.Header = errors > 0 ? $"Check ({errors} error{(errors == 1 ? "" : "s")})" : _issues.Count > 0 ? $"Check ({_issues.Count})" : "Check ✓";
        }
        RefreshPage();
        // Keep the list's summary current without rebuilding the selection.
        _refreshing = true;
        try { var selected = _classes.SelectedItem; _classes.ItemsSource = _session.Designs.ToList(); _classes.SelectedItem = (_classes.ItemsSource as List<ClassDesign>)!.FirstOrDefault(d => d.Id == design.Id); }
        finally { _refreshing = false; }
    }

    private void RefreshPage()
    {
        if (Design is null) return;
        _refreshing = true;
        try
        {
            switch (_tabs.SelectedIndex)
            {
                case 0: PopulateClassPage(); break;
                case 1: RefreshTrees(); Inspect(); break;
                case 2: RefreshSpells(); break;
                case 3: RefreshMergeSources(); break;
                case 4: RefreshIssues(); break;
                case 5: RefreshExport(); break;
            }
        }
        finally { _refreshing = false; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _history is null) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) { _history.Undo(); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) { _history.Redo(); e.Handled = true; }
        else if (e.Key == Key.Delete && _tabs.SelectedIndex == 1 && _selectedTalent is { } key && e.Source is TalentTreeView) { DeleteTalent(key); e.Handled = true; }
    }

    // ---------- Class page ----------

    private readonly TextBox _name = new(), _token = new(), _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinLines = 3 };
    private readonly StackPanel _blankFields = new() { Spacing = 8 };
    private readonly List<(NumericUpDown Input, Func<ClassDesign, uint> Read)> _identityInputs = [];

    private void IdentityField(string label, Func<ClassDesign, uint> read, Action<ClassDesign, uint> write)
    {
        var input = new NumericUpDown { Minimum = 0, Maximum = uint.MaxValue, Increment = 1, FormatString = "0", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        input.ValueChanged += (_, _) =>
        {
            if (input.Value is { } value) Change("Change " + label, d => write(d, (uint)value));
        };
        _identityInputs.Add((input, read));
        _blankFields.Children.Add(Field(label, input, null));
    }

    private readonly NumericUpDown _classId = new() { Minimum = 1, Maximum = 31, Increment = 1, FormatString = "0", Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _template = new() { Width = 260 }, _power = new() { Width = 200 };
    private readonly WrapPanel _races = new() { ItemSpacing = 14, LineSpacing = 6 }, _armor = new() { ItemSpacing = 14, LineSpacing = 6 }, _weapons = new() { ItemSpacing = 14, LineSpacing = 6 };
    private readonly TextBlock _classIdHint = new() { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap }, _origin = new() { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap };

    private Control BuildClassPage()
    {
        ScrollViewer.SetVerticalScrollBarVisibility(_notes, ScrollBarVisibility.Disabled);
        _power.ItemsSource = Enum.GetValues<ClassPowerType>().Where(p => p is not (ClassPowerType.Happiness or ClassPowerType.Runes)).ToArray();
        Commit(_name, value => Change("Rename the class", d => d.Name = value.Trim()));
        Commit(_token, value => Change("Change the class token", d => d.Token = value.Trim().ToUpperInvariant()));
        Commit(_notes, value => Change("Edit notes", d => d.Notes = value));
        _classId.ValueChanged += (_, _) => { if (_classId.Value is { } value) Change("Change the class ID", d => d.ClassId = (uint)value); };
        _power.SelectionChanged += (_, _) => { if (_power.SelectedItem is ClassPowerType power) Change("Change the power type", d => d.Power = power); };
        IdentityField("Spell class set", d => d.SpellClassSet, (d, v) => d.SpellClassSet = v);
        IdentityField("Class flags", d => d.ClassFlags, (d, v) => d.ClassFlags = v);
        IdentityField("Cinematic sequence ID", d => d.CinematicSequenceId, (d, v) => d.CinematicSequenceId = v);
        IdentityField("Required expansion", d => d.RequiredExpansion, (d, v) => d.RequiredExpansion = v);
        _template.SelectionChanged += (_, _) => { if (_template.SelectedItem is LibraryClass info) Change("Change the template class", d => d.TemplateClassId = info.Id); };
        foreach (var (id, name) in ClassSkillCatalog.Races) _races.Children.Add(Toggle(name, id, d => d.Races));
        foreach (var (id, name) in ClassSkillCatalog.Armor) _armor.Children.Add(Toggle(name, id, d => d.Skills));
        foreach (var (id, name) in ClassSkillCatalog.Weapons) _weapons.Children.Add(Toggle(name, id, d => d.Skills));
        var form = new StackPanel
        {
            Margin = new Thickness(20, 16), Spacing = 14,
            Children =
            {
                new TextBlock { Text = "Identity", Classes = { "h2" } },
                Field("Name", _name, "Shown on the character screen and in the talent frame."),
                Field("Class token", _token, "ChrClasses file name in capitals, such as PALADIN. The client uses it for class colours, icons and scripts."),
                Field("Class ID", new StackPanel { Spacing = 4, Children = { _classId, _classIdHint } }, null),
                Field("New class source", _template, "Blank starts with no inherited rows. Choose a class only to copy its identity defaults, starting positions, actions and stats."),
                _blankFields,
                Field("Power type", _power, "The resource bar the class uses."),
                new TextBlock { Text = "Who can play it", Classes = { "h2" }, Margin = new Thickness(0, 10, 0, 0) },
                Field("Races", _races, "Race and class pairs for the character screen (CharBaseInfo.dbc) and starting positions."),
                new TextBlock { Text = "Proficiencies", Classes = { "h2" }, Margin = new Thickness(0, 10, 0, 0) },
                Field("Armour", _armor, null),
                Field("Weapons", _weapons, "Written to SkillRaceClassInfo.dbc."),
                new TextBlock { Text = "Notes", Classes = { "h2" }, Margin = new Thickness(0, 10, 0, 0) },
                _notes, _origin
            }
        };
        return new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        CheckBox Toggle(string label, uint id, Func<ClassDesign, List<uint>> list)
        {
            var box = new CheckBox { Content = label, Tag = id };
            box.IsCheckedChanged += (_, _) => Change((box.IsChecked == true ? "Add " : "Remove ") + label, d =>
            {
                var values = list(d);
                if (box.IsChecked == true) { if (!values.Contains(id)) values.Add(id); } else values.Remove(id);
                values.Sort();
            });
            return box;
        }
    }

    private void PopulateClassPage()
    {
        var design = Design!;
        _name.Text = design.Name; _token.Text = design.Token; _notes.Text = design.Notes;
        _classId.Value = design.ClassId is >= 1 and <= 31 ? design.ClassId : null;
        _power.SelectedItem = design.Power;
        _blankFields.IsVisible = design.TemplateClassId == 0;
        foreach (var (input, read) in _identityInputs) input.Value = read(design);
        var classes = _session.Library?.Classes.ToArray() ?? [];
        var choices = classes.Prepend(new LibraryClass(0, "Blank", "", ClassPowerType.Mana)).ToArray();
        _template.ItemsSource = choices;
        _template.ItemTemplate = new FuncDataTemplate<LibraryClass>((info, _) => new TextBlock { Text = info is null ? "" : $"{info.Name} ({info.Id})" });
        _template.SelectedItem = choices.FirstOrDefault(c => c.Id == design.TemplateClassId);
        _template.PlaceholderText = classes.Length == 0 ? $"Class {design.TemplateClassId} (choose game data to pick by name)" : null;
        var existing = classes.FirstOrDefault(c => c.Id == design.ClassId);
        _classIdHint.Text = design.ClassId == 0 ? "Choose 1–31. 3.3.5 class masks have 32 bits."
            : existing is not null && design.TemplateClassId == 0 ? $"ID {design.ClassId} belongs to {existing.Name}. Choose a free ID for a blank class."
            : existing is not null ? $"Class {design.ClassId} is {existing.Name} in the game data; exporting changes that class."
            : _session.Library is null ? "Choose game data to see which IDs are taken." : $"Class {design.ClassId} is free; exporting adds it as a new class.";
        foreach (var panel in new[] { _races, _armor, _weapons })
            foreach (var box in panel.Children.OfType<CheckBox>())
                box.IsChecked = (panel == _races ? design.Races : design.Skills).Contains((uint)box.Tag!);
        _origin.Text = string.IsNullOrEmpty(design.Origin) ? "" : "Started from: " + design.Origin;
    }

    // ---------- Talents page ----------

    private readonly StackPanel _trees = new() { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(16) };
    private readonly StackPanel _inspector = new() { Spacing = 12, Margin = new Thickness(16) };
    private readonly ToggleButton _preview = new() { Content = "Preview points" };
    private readonly TextBlock _pointsLabel = new() { VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
    private readonly Dictionary<string, int> _points = [];
    private string? _selectedTalent, _selectedTree;
    private (string Tree, int Row, int Column)? _selectedCell;

    private Control BuildTalentsPage()
    {
        var addTree = new Button { Content = "+ Tree" };
        addTree.Click += (_, _) => Change("Add a tree", d => { var tree = new TalentTreeDesign { Name = $"Tree {d.Trees.Count + 1}" }; d.Trees.Add(tree); _selectedTree = tree.Key; });
        var addTalent = new Button { Content = "+ Talent" };
        ToolTip.SetTip(addTalent, "Add a talent in the selected empty cell, or the first free cell of the selected tree");
        addTalent.Click += (_, _) => AddTalentAtSelection();
        var reset = new Button { Content = "Reset points" };
        reset.Click += (_, _) => { _points.Clear(); RefreshTrees(); };
        _preview.IsCheckedChanged += (_, _) => { RefreshTrees(); Inspect(); };
        ToolTip.SetTip(_preview, "Spend points like in the game: left click adds a point, right click removes one. 5 points per row unlock the next row.");
        var bar = new Border
        {
            Classes = { "toolbar" },
            Child = new WrapPanel
            {
                ItemSpacing = 8, LineSpacing = 6,
                Children = { addTree, addTalent, Gap(), _preview, reset, _pointsLabel,
                    new TextBlock { Text = "Click a talent to edit it · drag to move · double-click an empty cell to add", Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center } }
            }
        };
        // The trees shrink to fit the pane, like the in-game frame, so every tree is visible without scrolling.
        var trees = new Viewbox { Child = _trees, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        var inspector = new Border
        {
            Background = UiTheme.Surface, BorderBrush = UiTheme.Border, BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = _inspector, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        var split = new ResponsiveSplitGrid(trees, inspector, 2.6, 1, 0.9);
        return new DockPanel { Children = { Dock(bar, Avalonia.Controls.Dock.Top), split } };
    }

    private void RefreshTrees()
    {
        // The preview toggle and the toolbar work with no class open too; then there is nothing to draw.
        if (Design is not { } design) return;
        while (_trees.Children.Count > design.Trees.Count) _trees.Children.RemoveAt(_trees.Children.Count - 1);
        for (var index = 0; index < design.Trees.Count; index++)
        {
            var tree = design.Trees[index];
            if (index < _trees.Children.Count && _trees.Children[index] is TalentTreeView existing) existing.Update(design, tree, index);
            else _trees.Children.Add(CreateTreeView(design, tree, index));
            var view = (TalentTreeView)_trees.Children[index];
            view.PreviewMode = _preview.IsChecked == true;
            view.Points = _points;
            view.SelectedTalent = _selectedTalent;
            view.TreeSelected = _selectedTalent is null && _selectedCell is null && _selectedTree == tree.Key;
            view.SelectedCell = _selectedCell is { } cell && cell.Tree == tree.Key ? (cell.Row, cell.Column) : null;
            view.InvalidateVisual();
        }
        var spent = _points.Values.Sum();
        _pointsLabel.Text = _preview.IsChecked == true ? $"{spent} point{(spent == 1 ? "" : "s")} spent · a level 80 character has 71" : "";
    }

    private TalentTreeView CreateTreeView(ClassDesign design, TalentTreeDesign tree, int index)
    {
        var view = new TalentTreeView(_session, design, tree, index);
        AutomationProperties.SetName(view, "Talent tree " + tree.Name);
        view.TalentSelected += (_, talent) => { _selectedTalent = talent.Key; _selectedTree = view.Tree.Key; _selectedCell = null; RefreshTrees(); Inspect(); };
        view.CellSelected += (_, cell) => { _selectedTalent = null; _selectedTree = view.Tree.Key; _selectedCell = (view.Tree.Key, cell.Row, cell.Column); RefreshTrees(); Inspect(); };
        view.CellActivated += (_, cell) => { _selectedCell = (view.Tree.Key, cell.Row, cell.Column); AddTalentAtSelection(); };
        view.HeaderSelected += (_, _) => { _selectedTalent = null; _selectedCell = null; _selectedTree = view.Tree.Key; RefreshTrees(); Inspect(); };
        view.TalentMoved += (_, move) => MoveTalent(view.Tree.Key, move.Talent.Key, move.Row, move.Column);
        view.PointRequested += (_, request) => SpendPoint(view, request.Talent, request.Delta);
        return view;
    }

    private void SpendPoint(TalentTreeView view, TalentDesign talent, int delta)
    {
        var current = _points.GetValueOrDefault(talent.Key);
        if (delta > 0)
        {
            if (!view.CanLearn(talent)) { Status(current >= talent.MaxRank ? $"{talent.Name} is at its highest rank." : $"{talent.Name} needs more points above it or its requirement first."); return; }
            _points[talent.Key] = current + 1;
        }
        else
        {
            if (current == 0) return;
            // A point cannot come back if a talent below depends on it or would lose its row requirement.
            _points[talent.Key] = current - 1;
            var tree = view.Tree;
            var broken = tree.Talents.FirstOrDefault(t => _points.GetValueOrDefault(t.Key) > 0 &&
                (t.Requires is { } r && r.TalentKey == talent.Key && _points[talent.Key] < r.Rank ||
                 tree.Talents.Where(above => above.Row < t.Row).Sum(above => _points.GetValueOrDefault(above.Key)) < t.Row * ClassDesignValidator.PointsPerRow));
            if (broken is not null) { _points[talent.Key] = current; Status($"{broken.Name} still needs that point."); return; }
            if (_points[talent.Key] == 0) _points.Remove(talent.Key);
        }
        RefreshTrees();
    }

    private void AddTalentAtSelection()
    {
        if (Design is not { } design) return;
        var tree = design.Trees.FirstOrDefault(t => t.Key == (_selectedCell?.Tree ?? _selectedTree)) ?? design.Trees.FirstOrDefault();
        if (tree is null) { Status("Add a tree first."); return; }
        var cell = _selectedCell is { } selected && selected.Tree == tree.Key && tree.At(selected.Row, selected.Column) is null
            ? (selected.Row, selected.Column) : ClassDesignMerger.FreeCell(tree, 0, 0);
        if (cell is null) { Status($"{tree.Name} has no free cell."); return; }
        var talent = new TalentDesign { Name = "New talent", Row = cell.Value.Row, Column = cell.Value.Column, IconName = "inv_misc_questionmark" };
        var key = tree.Key;
        Change("Add a talent", d => d.Trees.First(t => t.Key == key).Talents.Add(talent));
        _selectedTalent = talent.Key; _selectedCell = null; _selectedTree = key;
        RefreshTrees(); Inspect();
    }

    private void MoveTalent(string treeKey, string talentKey, int row, int column)
    {
        Change("Move a talent", d =>
        {
            var tree = d.Trees.First(t => t.Key == treeKey);
            var talent = tree.Talents.First(t => t.Key == talentKey);
            // Dropping on another talent swaps the two.
            if (tree.At(row, column) is { } other) { other.Row = talent.Row; other.Column = talent.Column; }
            talent.Row = row; talent.Column = column;
        });
    }

    private void DeleteTalent(string key)
    {
        var name = Design?.FindTalent(key)?.Name ?? "talent";
        Change("Delete " + name, d =>
        {
            foreach (var tree in d.Trees) tree.Talents.RemoveAll(t => t.Key == key);
            foreach (var talent in d.AllTalents.Where(t => t.Requires?.TalentKey == key)) talent.Requires = null;
        });
        _selectedTalent = null;
        RefreshTrees(); Inspect();
    }

    private void Inspect()
    {
        _inspector.Children.Clear();
        var design = Design;
        if (design is null) return;
        if (_selectedTalent is { } key && design.FindTalent(key) is { } talent) InspectTalent(design, design.TreeOf(talent)!, talent);
        else if (_selectedCell is { } cell && design.Trees.FirstOrDefault(t => t.Key == cell.Tree) is { } cellTree)
        {
            _inspector.Children.Add(new TextBlock { Text = $"{cellTree.Name} · row {cell.Row + 1}, column {cell.Column + 1}", Classes = { "h2" } });
            _inspector.Children.Add(new TextBlock { Text = "This cell is empty.", Classes = { "muted" } });
            var add = new Button { Content = "Add a talent here", Classes = { "accent" } };
            add.Click += (_, _) => AddTalentAtSelection();
            _inspector.Children.Add(add);
        }
        else if (design.Trees.FirstOrDefault(t => t.Key == _selectedTree) is { } tree) InspectTree(design, tree);
        else _inspector.Children.Add(new TextBlock { Text = "Select a talent, an empty cell or a tree name to edit it.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
    }

    private void InspectTree(ClassDesign design, TalentTreeDesign tree)
    {
        var key = tree.Key;
        _inspector.Children.Add(new TextBlock { Text = "Tree", Classes = { "section" } });
        var name = new TextBox { Text = tree.Name };
        Commit(name, value => Change("Rename the tree", d => d.Trees.First(t => t.Key == key).Name = value.Trim()));
        void SetIcon(string value) => Change("Change the tree icon", d => d.Trees.First(t => t.Key == key).IconName = value.Trim().ToLowerInvariant());
        var background = new TextBox { Text = tree.Background, PlaceholderText = "For example PaladinHoly" };
        Commit(background, value => Change("Change the tree background", d => d.Trees.First(t => t.Key == key).Background = value.Trim()));
        var tab = NumberBox(tree.TabId, value => Change("Change the TalentTab ID", d => d.Trees.First(t => t.Key == key).TabId = value));
        var line = NumberBox(tree.SkillLine, value => Change("Change the tree's skill line", d => d.Trees.First(t => t.Key == key).SkillLine = value));
        var index = design.Trees.IndexOf(tree);
        var left = new Button { Content = "◀ Move left", IsEnabled = index > 0 };
        left.Click += (_, _) => Change("Move the tree", d => { var i = d.Trees.FindIndex(t => t.Key == key); (d.Trees[i - 1], d.Trees[i]) = (d.Trees[i], d.Trees[i - 1]); });
        var right = new Button { Content = "Move right ▶", IsEnabled = index < design.Trees.Count - 1 };
        right.Click += (_, _) => Change("Move the tree", d => { var i = d.Trees.FindIndex(t => t.Key == key); (d.Trees[i + 1], d.Trees[i]) = (d.Trees[i], d.Trees[i + 1]); });
        var remove = new Button { Content = "Remove tree", Classes = { "danger" } };
        remove.Click += (_, _) => { Change($"Remove {tree.Name}", d => d.Trees.RemoveAll(t => t.Key == key)); _selectedTree = Design?.Trees.FirstOrDefault()?.Key; Inspect(); };
        _inspector.Children.Add(Field("Name", name, null));
        _inspector.Children.Add(Field("Icon", IconField(tree.IconName, SetIcon), null));
        _inspector.Children.Add(Field("Background", background, "TalentTab.BackgroundFile; empty keeps the current one."));
        _inspector.Children.Add(Field("TalentTab ID", tab, "0 = reuse one of the class's tabs or add a new one on export."));
        _inspector.Children.Add(Field("Spellbook skill line", line, "SkillLine of new spells in this tree; 0 = none."));
        _inspector.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { left, right, remove } });
        _inspector.Children.Add(new TextBlock { Text = $"{tree.Talents.Count} talents · {tree.Talents.Sum(t => t.MaxRank)} points to spend", Classes = { "caption" } });
    }

    private void InspectTalent(ClassDesign design, TalentTreeDesign tree, TalentDesign talent)
    {
        var key = talent.Key;
        void Edit(string label, Action<TalentDesign> edit) => Change(label, d => edit(d.FindTalent(key)!));
        _inspector.Children.Add(new TextBlock { Text = $"Talent · {tree.Name}", Classes = { "section" } });
        var name = new TextBox { Text = talent.Name };
        Commit(name, value => Edit("Rename the talent", t => t.Name = value.Trim()));
        void SetIcon(string value) => Edit("Change the icon", t => t.IconName = value.Trim().ToLowerInvariant());
        var ranks = new NumericUpDown { Minimum = 1, Maximum = TalentDesign.MaxRanks, Value = talent.MaxRank, Increment = 1, FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        ranks.ValueChanged += (_, _) => { if (ranks.Value is { } value) Edit("Change the number of ranks", t => SetRanks(t, (int)value)); };
        var row = new NumericUpDown { Minimum = 1, Maximum = TalentDesign.Rows, Value = talent.Row + 1, Increment = 1, FormatString = "0", Width = 110 };
        var column = new NumericUpDown { Minimum = 1, Maximum = TalentTreeView.ColumnsFor(tree), Value = talent.Column + 1, Increment = 1, FormatString = "0", Width = 110 };
        row.ValueChanged += (_, _) => { if (row.Value is { } value) MoveTalent(tree.Key, key, (int)value - 1, talent.Column); };
        column.ValueChanged += (_, _) => { if (column.Value is { } value) MoveTalent(tree.Key, key, talent.Row, (int)value - 1); };
        var candidates = tree.Talents.Where(t => t != talent && t.Row <= talent.Row).OrderBy(t => t.Row).ThenBy(t => t.Column).ToList();
        var requires = new ComboBox { Width = 240, ItemsSource = new[] { "None" }.Concat(candidates.Select(t => $"{t.Name} (row {t.Row + 1})")).ToArray() };
        requires.SelectedIndex = talent.Requires is { } current ? candidates.FindIndex(t => t.Key == current.TalentKey) + 1 : 0;
        var requiredRank = new NumericUpDown { Minimum = 1, Maximum = TalentDesign.MaxRanks, Value = talent.Requires?.Rank ?? 1, Increment = 1, FormatString = "0", Width = 110, IsEnabled = talent.Requires is not null };
        requires.SelectionChanged += (_, _) => Edit("Change the requirement", t => t.Requires = requires.SelectedIndex <= 0 ? null
            : new TalentRequirement { TalentKey = candidates[requires.SelectedIndex - 1].Key, Rank = Math.Min(t.Requires?.Rank ?? candidates[requires.SelectedIndex - 1].MaxRank, candidates[requires.SelectedIndex - 1].MaxRank) });
        requiredRank.ValueChanged += (_, _) => { if (requiredRank.Value is { } value) Edit("Change the required rank", t => { if (t.Requires is not null) t.Requires.Rank = (int)value; }); };
        var talentId = NumberBox(talent.TalentId, value => Edit("Change the Talent ID", t => t.TalentId = value));

        _inspector.Children.Add(Field("Name", name, null));
        _inspector.Children.Add(Field("Icon", IconField(talent.IconName, SetIcon), "The icon file name from Interface\\Icons, such as spell_holy_power."));
        _inspector.Children.Add(Field("Ranks", ranks, null));
        _inspector.Children.Add(Field("Position", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Row", VerticalAlignment = VerticalAlignment.Center }, row, new TextBlock { Text = "Column", VerticalAlignment = VerticalAlignment.Center }, column } }, null));
        _inspector.Children.Add(Field("Requires", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { requires, new TextBlock { Text = "rank", VerticalAlignment = VerticalAlignment.Center }, requiredRank } }, "A talent above it or beside it in the same tree."));
        _inspector.Children.Add(Field("Talent ID", talentId, "0 = allocate a free Talent.dbc ID on export."));
        if (talent.Origin.Length > 0) _inspector.Children.Add(new TextBlock { Text = "Merged from " + talent.Origin, Classes = { "caption" } });

        _inspector.Children.Add(new TextBlock { Text = "Spells and text per rank", Classes = { "h2" }, Margin = new Thickness(0, 8, 0, 0) });
        for (var index = 0; index < talent.Ranks.Count; index++)
        {
            var rankIndex = index;
            var rank = talent.Ranks[index];
            var spell = NumberBox(rank.SpellId, value => Edit($"Change the rank {rankIndex + 1} spell", t =>
            {
                t.Ranks[rankIndex].SpellId = value;
                // A spell from the game data brings its text and icon along when the talent has none yet.
                if (_session.Library?.Spells.GetValueOrDefault(value) is { } info)
                {
                    if (t.Ranks[rankIndex].Description.Length == 0) t.Ranks[rankIndex].Description = info.Description;
                    if (t.IconName is "" or "inv_misc_questionmark") t.IconName = _session.Library.SpellIconName(value);
                    if (t.Name == "New talent") t.Name = info.Name;
                }
            }));
            spell.Width = 130;
            var spellName = rank.SpellId == 0 ? "New placeholder spell on export" : _session.SpellName(rank.SpellId) is { Length: > 0 } known ? known : _session.Library is null ? "" : "Not in the game data";
            var description = new TextBox { Text = rank.Description, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinLines = 3 };
            ScrollViewer.SetVerticalScrollBarVisibility(description, ScrollBarVisibility.Disabled);
            Commit(description, value => Edit($"Edit the rank {rankIndex + 1} text", t => t.Ranks[rankIndex].Description = value));
            var shown = _session.Library is { } library && rank.SpellId != 0 && SpellDescriptionRenderer.HasInstructions(rank.Description) ? library.RenderDescription(rank.SpellId, rank.Description) : null;
            var block = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = $"Rank {index + 1}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 60 }, spell,
                        new TextBlock { Text = spellName, Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Width = 220 } } },
                    description
                }
            };
            if (shown is not null) block.Children.Add(new TextBlock { Text = "In game: " + shown, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap });
            _inspector.Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(10), Child = block });
        }
        var duplicate = new Button { Content = "Duplicate" };
        duplicate.Click += (_, _) =>
        {
            if (ClassDesignMerger.FreeCell(tree, talent.Row, talent.Column) is not { } cell) { Status($"{tree.Name} has no free cell."); return; }
            var copy = ClassDesign.FromJson(design.ToJson()).FindTalent(key)!;
            copy.Key = ClassDesign.NewKey(); copy.TalentId = 0; copy.Row = cell.Row; copy.Column = cell.Column; copy.Requires = null; copy.Name += " (copy)";
            foreach (var r in copy.Ranks) r.SpellId = 0;
            Change("Duplicate a talent", d => d.Trees.First(t => t.Key == tree.Key).Talents.Add(copy));
            _selectedTalent = copy.Key; RefreshTrees(); Inspect();
        };
        var delete = new Button { Content = "Delete talent", Classes = { "danger" } };
        delete.Click += (_, _) => DeleteTalent(key);
        _inspector.Children.Add(new WrapPanel { ItemSpacing = 8, Children = { duplicate, delete } });
    }

    private static void SetRanks(TalentDesign talent, int count)
    {
        while (talent.Ranks.Count > count) talent.Ranks.RemoveAt(talent.Ranks.Count - 1);
        while (talent.Ranks.Count < count) talent.Ranks.Add(new TalentRank { Description = talent.Ranks.LastOrDefault()?.Description ?? string.Empty });
    }

    private Control IconField(string current, Action<string> setIcon)
    {
        var box = new TextBox { Text = current };
        Commit(box, setIcon);
        var bitmap = _session.Icon(current);
        var browse = new Button { Width = 38, Height = 38, Padding = new Thickness(2),
            Content = bitmap is null ? new TextBlock { Text = "?" } : new Image { Source = bitmap } };
        ToolTip.SetTip(browse, "Browse imported icons");
        browse.Click += async (_, _) =>
        {
            var search = new TextBox { PlaceholderText = "Search icons by name" };
            var message = new TextBlock { Text = "Reading imported icons..." };
            var list = new ListBox { Height = 320, ItemTemplate = new FuncDataTemplate<string>((name, _) =>
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                {
                    new Image { Source = _session.Icon(name), Width = 32, Height = 32 },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }
                } }) };
            var flyout = new Flyout { Content = new StackPanel { Width = 400, Spacing = 6, Children = { search, message, list } } };
            flyout.ShowAt(browse);
            search.Focus();
            try
            {
                var names = await _session.AvailableIconsAsync();
                void Filter()
                {
                    var query = search.Text?.Trim() ?? "";
                    list.ItemsSource = query.Length == 0 ? names : names.Where(n => n.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                    message.Text = names.Count == 0 ? "Use Client library to import icons." : $"{list.ItemCount:N0} matching icons";
                }
                search.TextChanged += (_, _) => Filter();
                Filter();
                list.SelectionChanged += (_, _) =>
                {
                    if (list.SelectedItem is not string selected) return;
                    flyout.Hide();
                    setIcon(selected);
                };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { message.Text = error.Message; }
        };
        return new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, Children = { browse, Column(box, 1) } };
    }

    // ---------- Spells page ----------

    private readonly ListBox _spells = new();
    private readonly TextBox _spellFilter = new() { PlaceholderText = "Filter by name or ID…", Width = 260 };
    private readonly TextBox _newSpell = new() { PlaceholderText = "Spell ID", Width = 120 };
    private readonly NumericUpDown _newSpellLevel = new() { Minimum = 1, Maximum = 80, Value = 1, Increment = 1, FormatString = "0", Width = 110 };
    private readonly TextBlock _spellSummary = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };

    private Control BuildSpellsPage()
    {
        var add = new Button { Content = "Add spell" };
        add.Click += (_, _) => AddSpell();
        _newSpell.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddSpell(); e.Handled = true; } };
        _spellFilter.TextChanged += (_, _) => RefreshSpells();
        var copyFrom = new Button { Content = "Copy spells from a class ▾" };
        ToolTip.SetTip(copyFrom, "Adds every class spell of a class in the game data that this class does not have yet");
        copyFrom.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            foreach (var info in _session.Library?.Classes ?? [])
            {
                var item = new MenuItem { Header = info.Name };
                item.Click += (_, _) =>
                {
                    var spells = _session.Library!.ImportForEditing(info.Id).Spells;
                    Change($"Copy the spells of {info.Name}", d => d.Spells.AddRange(spells.Where(s => d.Spells.All(existing => existing.SpellId != s.SpellId))));
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Choose a game data folder first", IsEnabled = false });
            copyFrom.Flyout = menu; menu.ShowAt(copyFrom);
        };
        _spells.ItemTemplate = new FuncDataTemplate<ClassSpellEntry>((spell, _) => spell is null ? new TextBlock() : SpellRow(spell));
        var bar = new Border
        {
            Classes = { "toolbar" },
            Child = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { _newSpell, new TextBlock { Text = "level", VerticalAlignment = VerticalAlignment.Center }, _newSpellLevel, add, Gap(), copyFrom, Gap(), _spellFilter, _spellSummary } }
        };
        var header = new Grid { ColumnDefinitions = SpellColumns(), Margin = new Thickness(26, 8, 26, 4), Children =
        {
            new TextBlock { Text = "Spell", Classes = { "section" } }, Column(new TextBlock { Text = "Name", Classes = { "section" } }, 1),
            Column(new TextBlock { Text = "Level", Classes = { "section" } }, 2), Column(new TextBlock { Text = "Starts with it", Classes = { "section" } }, 3)
        } };
        return new DockPanel { Children = { Dock(bar, Avalonia.Controls.Dock.Top), Dock(header, Avalonia.Controls.Dock.Top), _spells } };
    }

    private static ColumnDefinitions SpellColumns() => new("110,*,120,130,Auto");

    private Control SpellRow(ClassSpellEntry spell)
    {
        var id = spell.SpellId;
        var level = new NumericUpDown { Minimum = 1, Maximum = 80, Value = spell.Level, Increment = 1, FormatString = "0", Width = 110 };
        level.ValueChanged += (_, _) => { if (level.Value is { } value) Change("Change a spell level", d => d.Spells.First(s => s.SpellId == id).Level = (uint)value); };
        var starting = new CheckBox { IsChecked = spell.Starting };
        ToolTip.SetTip(starting, "New characters start with this spell (playercreateinfo_spell_custom)");
        starting.IsCheckedChanged += (_, _) => Change("Change a starting spell", d => d.Spells.First(s => s.SpellId == id).Starting = starting.IsChecked == true);
        var remove = new Button { Content = "Remove", Classes = { "subtle" } };
        remove.Click += (_, _) => Change("Remove a spell", d => d.Spells.RemoveAll(s => s.SpellId == id));
        var name = _session.SpellName(id) is { Length: > 0 } known ? known : spell.Name;
        return new Grid
        {
            ColumnDefinitions = SpellColumns(),
            Children = { new TextBlock { Text = id.ToString(), VerticalAlignment = VerticalAlignment.Center }, Column(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 1),
                Column(level, 2), Column(starting, 3), Column(remove, 4) }
        };
    }

    private void AddSpell()
    {
        if (!uint.TryParse(_newSpell.Text?.Trim(), out var id) || id == 0) { Status("Type a spell ID to add."); return; }
        if (Design is null) return;
        if (Design.Spells.Any(s => s.SpellId == id)) { Status($"Spell {id} is already in the list."); return; }
        var level = (uint)(_newSpellLevel.Value ?? 1);
        Change($"Add spell {id}", d => d.Spells.Add(new ClassSpellEntry { SpellId = id, Level = level, Name = _session.SpellName(id) }));
        _newSpell.Text = string.Empty;
    }

    private void RefreshSpells()
    {
        var filter = _spellFilter.Text?.Trim() ?? "";
        if (Design is null) return;
        var spells = Design.Spells.OrderBy(s => s.Level).ThenBy(s => s.SpellId)
            .Where(s => filter.Length == 0 || s.SpellId.ToString().Contains(filter) || (_session.SpellName(s.SpellId) is { Length: > 0 } n ? n : s.Name).Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _spells.ItemsSource = spells;
        _spellSummary.Text = $"{spells.Count} of {Design.Spells.Count} spells";
    }

    // ---------- Merge page ----------

    private readonly ComboBox _mergeSource = new() { Width = 320 };
    private readonly ComboBox _mergeTarget = new() { Width = 260 };
    private readonly ListBox _mergeTalents = new() { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
    private readonly RadioButton _keepExisting = new() { Content = "Keep the talent already in the class", GroupName = "merge", IsChecked = true };
    private readonly RadioButton _useIncoming = new() { Content = "Replace it with the incoming talent", GroupName = "merge" };
    private readonly RadioButton _keepBoth = new() { Content = "Keep both", GroupName = "merge" };
    private readonly TextBlock _mergeReport = new() { TextWrapping = TextWrapping.Wrap };
    private List<(string Label, Lazy<ClassDesign> Design)> _mergeChoices = [];

    private Control BuildMergePage()
    {
        _mergeSource.SelectionChanged += (_, _) => RefreshMergeTalents();
        _mergeTalents.ItemTemplate = new FuncDataTemplate<(TalentTreeDesign Tree, TalentDesign Talent)>((entry, _) => new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 10,
            Children =
            {
                new Border { Width = 28, Height = 28, ClipToBounds = true, CornerRadius = new CornerRadius(3), Child = _session.Icon(entry.Talent?.IconName) is { } bitmap ? new Image { Source = bitmap } : new TextBlock() },
                Column(new TextBlock { Text = entry.Talent?.Name ?? "", VerticalAlignment = VerticalAlignment.Center }, 1),
                Column(new TextBlock { Text = entry.Tree is null ? "" : $"{entry.Tree.Name} · row {entry.Talent!.Row + 1} · {entry.Talent.MaxRank} rank(s)", Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center }, 2)
            }
        });
        var all = new Button { Content = "Select all" };
        all.Click += (_, _) => _mergeTalents.SelectAll();
        var none = new Button { Content = "Select none" };
        none.Click += (_, _) => _mergeTalents.UnselectAll();
        var preview = new Button { Content = "Preview" };
        preview.Click += (_, _) => Merge(apply: false);
        var merge = new Button { Content = "Merge selected talents", Classes = { "accent" } };
        merge.Click += (_, _) => Merge(apply: true);
        var left = new DockPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                Dock(new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10), Children =
                {
                    new TextBlock { Text = "1. Take talents from", Classes = { "h2" } }, _mergeSource,
                    new WrapPanel { ItemSpacing = 8, Children = { all, none, new TextBlock { Text = "Click talents to select them; a whole tree is one Select all away.", Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center } } }
                } }, Avalonia.Controls.Dock.Top),
                _mergeTalents
            }
        };
        var right = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "2. Put them into", Classes = { "h2" } }, _mergeTarget,
                    new TextBlock { Text = "3. When the class already has the same talent", Classes = { "h2" } },
                    new TextBlock { Text = "The same talent means the same spell, the same spell under another ID or rank, or the same name.", Classes = { "caption" }, TextWrapping = TextWrapping.Wrap },
                    _keepExisting, _useIncoming, _keepBoth,
                    new WrapPanel { ItemSpacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { preview, merge } },
                    _mergeReport
                }
            }
        };
        return new ResponsiveSplitGrid(left, new Border { Background = UiTheme.Surface, BorderBrush = UiTheme.Border, BorderThickness = new Thickness(1, 0, 0, 0), Child = right }, 1.3, 1, 0.9);
    }

    private void RefreshMergeSources()
    {
        var design = Design!;
        var previous = _mergeSource.SelectedIndex >= 0 && _mergeSource.SelectedIndex < _mergeChoices.Count ? _mergeChoices[_mergeSource.SelectedIndex].Label : null;
        _mergeChoices = [];
        foreach (var other in _session.Designs.Where(d => d.Id != design.Id)) _mergeChoices.Add(($"Your class: {other.Name}", new(() => other)));
        if (_session.Library is { } library)
            foreach (var info in library.Classes) _mergeChoices.Add(($"Game data: {info.Name}", new(() => library.ImportForEditing(info.Id))));

        _mergeSource.ItemsSource = _mergeChoices.Select(c => c.Label).ToArray();
        _mergeSource.SelectedIndex = Math.Max(0, _mergeChoices.FindIndex(c => c.Label == previous));
        var targets = design.Trees.Select(t => t.Name).Append("A new tree").ToArray();
        var target = _mergeTarget.SelectedIndex;
        _mergeTarget.ItemsSource = targets;
        _mergeTarget.SelectedIndex = target >= 0 && target < targets.Length ? target : 0;
        RefreshMergeTalents();
    }

    private void RefreshMergeTalents()
    {
        if (_mergeSource.SelectedIndex < 0 || _mergeSource.SelectedIndex >= _mergeChoices.Count) { _mergeTalents.ItemsSource = null; return; }
        ClassDesign source;
        try { source = _mergeChoices[_mergeSource.SelectedIndex].Design.Value; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _mergeTalents.ItemsSource = null;
            _mergeReport.Text = error.Message;
            return;
        }
        _mergeTalents.ItemsSource = source.Trees.SelectMany(tree => tree.Talents.OrderBy(t => t.Row).ThenBy(t => t.Column).Select(talent => (tree, talent))).ToList();
    }

    private void Merge(bool apply)
    {
        if (Design is null || _mergeSource.SelectedIndex < 0) return;
        var label = _mergeChoices[_mergeSource.SelectedIndex].Label;
        var selected = _mergeTalents.SelectedItems?.Cast<(TalentTreeDesign Tree, TalentDesign Talent)>().ToList() ?? [];
        if (selected.Count == 0) { _mergeReport.Text = "Select the talents to merge first."; return; }
        var action = _useIncoming.IsChecked == true ? MergeDuplicateAction.UseIncoming : _keepBoth.IsChecked == true ? MergeDuplicateAction.KeepBoth : MergeDuplicateAction.KeepExisting;
        var targetIndex = _mergeTarget.SelectedIndex;
        var origin = label[(label.IndexOf(':') + 2)..];
        MergeReport? report = null;
        void Run(ClassDesign design)
        {
            // Talents keep their requirement only when what they require comes along from the same tree.
            foreach (var group in selected.GroupBy(entry => entry.Tree))
            {
                if (targetIndex >= design.Trees.Count)
                {
                    var tree = new TalentTreeDesign { Name = group.Key.Name, IconName = group.Key.IconName, Background = group.Key.Background };
                    design.Trees.Add(tree);
                    targetIndex = design.Trees.Count - 1;
                }
                var result = ClassDesignMerger.Merge(design, design.Trees[targetIndex], group.Select(entry => entry.Talent).ToList(), action, _session.Library, $"{origin} / {group.Key.Name}");
                report = report is null ? result : new MergeReport(report.Added + result.Added, report.Replaced + result.Replaced, report.Skipped + result.Skipped,
                    report.Moved + result.Moved, [.. report.Duplicates, .. result.Duplicates], [.. report.Notes, .. result.Notes]);
            }
        }
        if (apply) Change($"Merge {selected.Count} talent(s) from {origin}", Run);
        else Run(Design.Clone());
        if (report is null) return;
        var lines = new List<string> { $"{(apply ? "Merged" : "Preview")}: {report.Added} added, {report.Replaced} replaced, {report.Skipped} left out, {report.Moved} moved to a free cell." };
        lines.AddRange(report.Duplicates.Select(d => $"• {d.Incoming} matches {d.Existing} ({d.Reason})."));
        lines.AddRange(report.Notes.Select(n => "• " + n));
        _mergeReport.Text = string.Join("\n", lines);
        if (apply) RefreshMergeSources();
    }

    // ---------- Check page ----------

    private readonly ListBox _issueList = new();
    private readonly TextBlock _issueSummary = new() { TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<ClassDesignIssue> _issues = [];

    private Control BuildCheckPage()
    {
        _issueList.ItemTemplate = new FuncDataTemplate<ClassDesignIssue>((issue, _) => issue is null ? new TextBlock() : new Grid
        {
            ColumnDefinitions = new("90,*"),
            Children =
            {
                new TextBlock { Text = issue.Severity == ClassDesignSeverity.Error ? "Error" : "Warning", FontWeight = FontWeight.SemiBold,
                    Foreground = issue.Severity == ClassDesignSeverity.Error ? UiTheme.Danger : UiTheme.Warning },
                Column(new TextBlock { Text = issue.Message, TextWrapping = TextWrapping.Wrap }, 1)
            }
        });
        _issueList.DoubleTapped += (_, _) => GoToIssue();
        var go = new Button { Content = "Show in the tree" };
        go.Click += (_, _) => GoToIssue();
        var bar = new Border { Classes = { "toolbar" }, Child = new WrapPanel { ItemSpacing = 10, Children = { go, _issueSummary } } };
        return new DockPanel { Children = { Dock(bar, Avalonia.Controls.Dock.Top), _issueList } };
    }

    private void RefreshIssues()
    {
        _issueList.ItemsSource = _issues.OrderBy(i => i.Severity).ToList();
        var errors = _issues.Count(i => i.Severity == ClassDesignSeverity.Error);
        _issueSummary.Text = _issues.Count == 0 ? "No problems found. The class is ready to export."
            : $"{errors} error(s) stop the export; {_issues.Count - errors} warning(s) are worth reading. Double-click one to see it in the tree."
              + (_session.Library is null ? " Choose game data to also check spells and icons." : "");
        _issueSummary.VerticalAlignment = VerticalAlignment.Center;
    }

    private void GoToIssue()
    {
        if (_issueList.SelectedItem is not ClassDesignIssue issue) return;
        _selectedTalent = issue.TalentKey; _selectedTree = issue.TreeKey ?? _selectedTree; _selectedCell = null;
        _tabs.SelectedIndex = issue.TreeKey is null && issue.TalentKey is null ? 0 : 1;
    }

    // ---------- Export page ----------

    private readonly TextBox _exportSource = new() { PlaceholderText = "The DBC folder to start from" };
    private readonly TextBox _exportOutput = new() { PlaceholderText = "A new or empty folder for the changed files" };
    private readonly TextBox _trainer = new() { PlaceholderText = "0 = no trainer rows", Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _firstSpell = new() { PlaceholderText = "0 = after the highest spell ID", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _writeSql = new() { Content = "Write the server SQL script", IsChecked = true };
    private readonly CheckBox _spellText = new() { Content = "Write edited talent names, text and icons into Spell.dbc", IsChecked = true };
    private readonly CheckBox _keepIds = new() { Content = "Keep the IDs this export allocates in the design, so the next export writes the same rows", IsChecked = true };
    private readonly SelectableTextBlock _exportResult = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _exportReady = new() { TextWrapping = TextWrapping.Wrap };

    private Control BuildExportPage()
    {
        var source = new Button { Content = "Choose…" };
        source.Click += async (_, _) => { if (await _pickFolder("The DBC folder to start from") is { } path) _exportSource.Text = path; };
        var output = new Button { Content = "Choose…" };
        output.Click += async (_, _) => { if (await _pickFolder("The folder for the exported files") is { } path) _exportOutput.Text = path; };
        var export = new Button { Content = "Export", Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Left };
        export.Click += async (_, _) => await ExportAsync();
        var form = new StackPanel
        {
            Margin = new Thickness(20, 16), Spacing = 14,
            Children =
            {
                new TextBlock { Text = "Export to the game's tables", Classes = { "h2" } },
                new TextBlock { Text = "Writes Talent.dbc, TalentTab.dbc, and where needed Spell.dbc, SpellIcon.dbc, ChrClasses.dbc, SkillLineAbility.dbc, SkillRaceClassInfo.dbc and CharBaseInfo.dbc, plus an SQL script for an AzerothCore world database. Only tables that change are written. The source folder is never changed. The same DBC files go to the server's data\\dbc folder and into a client patch.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                _exportReady,
                Field("Start from", PathRow(_exportSource, source), null),
                Field("Write to", PathRow(_exportOutput, output), null),
                Field("Class trainer ID", _trainer, "trainer_spell.TrainerId of the class trainer. Every non-starting spell is added with its level."),
                Field("First new spell ID", _firstSpell, "Ranks without a spell get a new passive placeholder spell, numbered from here."),
                _writeSql, _spellText, _keepIds,
                export,
                _exportResult
            }
        };
        return new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private void RefreshExport()
    {
        if (string.IsNullOrWhiteSpace(_exportSource.Text) && _session.Library is not null) _exportSource.Text = _session.Library.Directory;
        var errors = _issues.Count(i => i.Severity == ClassDesignSeverity.Error);
        _exportReady.Text = errors > 0 ? $"The Check page lists {errors} error(s) to fix before exporting." : $"{Design!.Name}: {Design.Trees.Count} trees, {Design.AllTalents.Count()} talents, {Design.Spells.Count} spells. Ready to export.";
        _exportReady.Foreground = errors > 0 ? UiTheme.Danger : UiTheme.Success;
    }

    private async Task ExportAsync()
    {
        if (Design is not { } design) return;
        if (string.IsNullOrWhiteSpace(_exportSource.Text) || string.IsNullOrWhiteSpace(_exportOutput.Text)) { _exportResult.Text = "Choose both folders first."; return; }
        var options = new ClassExportOptions
        {
            ClientArchiveList = PlaytestPreflight.FindManifest(_workspace.Settings.WorkspaceRootPath, _workspace.Settings.CoreDbcPath),
            ClientDataPath = _workspace.Settings.ClientDataPath,
            SourceDbcDirectory = _exportSource.Text, OutputDirectory = _exportOutput.Text, WriteSql = _writeSql.IsChecked == true, UpdateSpellText = _spellText.IsChecked == true,
            TrainerId = uint.TryParse(_trainer.Text, out var trainer) ? trainer : 0, FirstNewSpellId = uint.TryParse(_firstSpell.Text, out var first) ? first : 0
        };
        Status($"Exporting {design.Name}…");
        _exportResult.Text = "Exporting…";
        try
        {
            var snapshot = design.Clone();
            var result = await Task.Run(() => ClassDesignExporter.Export(snapshot, options));
            if (_keepIds.IsChecked == true) Change("Keep the exported IDs", d => ClassDesignExporter.KeepAllocatedIds(d, result));
            var lines = new List<string> { $"Exported {design.Name} as class {result.ClassId}: {result.TabIds.Count} trees, {result.TalentIds.Count} talents, {result.NewSpells} new spell(s).", "" };
            lines.AddRange(result.Files.Count == 0 ? ["No table needed a change."] : result.Files.Select(file => "Wrote " + file));
            if (result.Notes.Count > 0) { lines.Add(""); lines.AddRange(result.Notes.Select(n => "• " + n)); }
            _exportResult.Text = string.Join("\n", lines);
            Status($"Exported {design.Name} to {result.OutputDirectory}.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            _exportResult.Text = "Export failed:\n" + error.Message;
            Status("Export failed: " + error.Message.Split('\n')[0]);
        }
    }

    // ---------- Small helpers ----------

    private void Status(string text) => _status.Text = text;

    private static void Commit(TextBox box, Action<string> commit)
    {
        string? committed = null;
        box.GotFocus += (_, _) => committed = box.Text;
        void Apply() { if (box.Text is { } text && text != committed) { committed = text; commit(text); } }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && !box.AcceptsReturn) { Apply(); e.Handled = true; } };
    }

    private static TextBox NumberBox(uint value, Action<uint> commit)
    {
        var box = new TextBox { Text = value.ToString(), Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        Commit(box, text => { if (uint.TryParse(text.Trim(), out var number)) commit(number); else box.Text = value.ToString(); });
        return box;
    }

    private static Control Field(string label, Control control, string? hint)
    {
        var panel = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, control } };
        if (hint is not null) panel.Children.Add(new TextBlock { Text = hint, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    private static Control PathRow(TextBox box, Button button) => new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { box, Column(button, 1) } };
    private static Control Gap() => new Border { Width = 1, Height = 24, Background = UiTheme.Border, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
    private static T Column<T>(T control, int column) where T : Control { Grid.SetColumn(control, column); return control; }
    private static T Row<T>(T control, int row) where T : Control { Grid.SetRow(control, row); return control; }
    private static T Dock<T>(T control, Avalonia.Controls.Dock dock) where T : Control { DockPanel.SetDock(control, dock); return control; }
}
