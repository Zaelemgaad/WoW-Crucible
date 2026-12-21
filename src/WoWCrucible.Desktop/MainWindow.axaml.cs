using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WoWCrucible.Core;
using WoWCrucible.Desktop.Controls;

namespace WoWCrucible.Desktop;

public partial class MainWindow : Window
{
    private sealed record DbcDragPayload(DbcDocumentSession Document, Controls.DbcRangeSelection Selection);
    private static readonly DataFormat<DbcDragPayload> DbcRangeFormat = DataFormat.CreateInProcessFormat<DbcDragPayload>("wowcrucible-dbc-range-v1");
    private readonly List<DbcDocumentSession> _documents = [];
    private int _primaryDocument = -1;
    private int _secondaryDocument = -1;
    private bool _secondaryPaneActive;
    private CancellationTokenSource? _searchCancellation;
    private long _lastRenderReport;
    private bool _closingApproved;
    private bool _closingPromptActive;
    private readonly DesktopTableSchemaSource _tableSchemas;
    private bool _syncingScrollbars;
    private Controls.DbcSelectionEventArgs? _dbcEditingSelection;
    private VirtualDbcView? _dbcEditingView;
    private TextBox? _dbcEditingEditor;
    private DbcDocumentSession? _dbcEditingDocument;
    private bool _dbcEditorClosing;
    private bool _savingDbc;
    private readonly DesktopWorkspaceSession _workspaceSession;
    private AssetComparisonView? _assetComparisonView;
    private NativeConversionWorkspaceView? _nativeConversionWorkspaceView;
    private ModelBrowserView? _modelBrowserView;
    private KnowledgeWorkspaceView? _knowledgeWorkspaceView;
    private ToolInventoryView? _toolInventoryView;
    private AddonAuditView? _addonAuditView;
    private CompatibilityLabView? _compatibilityLabView;
    private ItemWorkbenchView? _itemWorkbenchView;
    private ItemBrowserView? _itemBrowserView;
    private MpqWorkspaceView? _mpqWorkspaceView;
    private ClientWorkspaceView? _clientWorkspaceView;
    private TextureWorkspaceView? _textureWorkspaceView;
    private MapWorkspaceView? _mapWorkspaceView;
    private LayeredDbcWorkspaceView? _layeredDbcWorkspaceView;
    private DbdSchemaAuditView? _dbdSchemaAuditView;
    private CacheTableWorkspaceView? _cacheTableWorkspaceView;
    private ProjectWorkspaceView? _projectWorkspaceView;
    private readonly Dictionary<DbcDocumentSession, DbcExportWorkspaceView> _dbcExportViews = [];
    private readonly Dictionary<DbcDocumentSession, DbcImportWorkspaceView> _dbcImportViews = [];
    private CreatureWorkspaceView? _creatureWorkspaceView;
    private GameObjectWorkspaceView? _gameObjectWorkspaceView;
    private QuestWorkspaceView? _questWorkspaceView;
    private BehaviorWorkspaceView? _behaviorWorkspaceView;
    private PetLevelCurveView? _petLevelCurveView;
    private PetAbilityGraphView? _petAbilityGraphView;
    private ServerSqlWorkspaceView? _serverSqlWorkspaceView;
    private SqlWorkspaceView? _sqlWorkspaceView;
    private WorkspaceSetupView? _workspaceSetupView;
    private string _featureTitle = string.Empty;
    private readonly Dictionary<string, (WdbcFile File, IReadOnlyList<DbcColumn> Columns)> _referenceDbcCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<CrucibleCommandMatch> _commandMatches = [];
    private string _knowledgeContext = string.Empty;
    private readonly IReadOnlyDictionary<string, Func<Task>> _commandRoutes;
    private IReadOnlyList<(Control Control, int CharacterIndex)> _uiFindMatches = [];
    private int _uiFindMatchIndex = -1;
    private bool _backupChoiceMadeThisSession;

    private int ActiveDocumentIndex => _secondaryPaneActive && SecondaryDbcPane.IsVisible ? _secondaryDocument : _primaryDocument;
    private VirtualDbcView ActiveDbcView => _secondaryPaneActive && SecondaryDbcPane.IsVisible ? SecondaryDbcView : DbcView;
    private TextBox ActiveDbcInlineEditor => _secondaryPaneActive && SecondaryDbcPane.IsVisible ? SecondaryDbcInlineEditor : DbcInlineEditor;
    private DbcDocumentSession? Current => ActiveDocumentIndex >= 0 && ActiveDocumentIndex < _documents.Count ? _documents[ActiveDocumentIndex] : null;
    private WdbcFile? CurrentFile => Current?.File;
    private IReadOnlyList<DbcColumn> CurrentColumns => Current?.Schema.Columns ?? [];

    public MainWindow() : this(DesktopSettings.Load()) { }

    internal MainWindow(DesktopSettings settings)
    {
        _workspaceSession = new(settings);
        _workspaceSession.ClientLinked += (_, _) => OfferClientLibrary();
        Opened += (_, _) => OfferClientLibrary();
        Closed += (_, _) => _libraryImport?.Cancel();
        _tableSchemas = new(_workspaceSession.Settings);
        InitializeComponent();
        ApplyAppearance();
        RestorePlacement();
        var buildIdentity = ReadBuildIdentity();
        BuildIdentityText.Text = buildIdentity.Label;
        ToolTip.SetTip(BuildIdentityText, $"{buildIdentity.FullVersion}\nRunning from {AppContext.BaseDirectory}");
        Title = $"WoW Crucible · {buildIdentity.Label}";
        DevbugModeToggle.IsChecked = DesktopCrashLogger.IsDevbugEnabled;
        RuntimeStrip.Attach(_workspaceSession);
        RuntimeStrip.WorkspaceRequested += (_, _) => OpenWorkspaceSetup();
        RuntimeStrip.CommandRequested += async (_, command) => await ExecuteRuntimeCommandAsync(command);
        RefreshShellContext();
        _commandRoutes = BuildCommandRoutes();
        InitializeWorkspaceShell();
        InitializeFileDrop();
        SizeChanged += (_, _) => ApplyShellPaneState();
        var unrouted = CrucibleCommandCatalog.All.Where(command => !_commandRoutes.ContainsKey(command.Id)).Select(command => command.Id).ToArray();
        if (unrouted.Length > 0 || _commandRoutes.Count != CrucibleCommandCatalog.All.Count) throw new InvalidOperationException($"Desktop command routes do not exactly match the shared catalog. Missing: {string.Join(", ", unrouted)}");
        CommandPaletteResults.ItemTemplate = new FuncDataTemplate<CrucibleCommandMatch>((match, _) => match is null ? new Grid() : BuildCommandPaletteRow(match.Command));
        CommandPaletteSearch.TextChanged += (_, _) => RefreshCommandPalette();
        CommandPaletteResults.DoubleTapped += async (_, _) => await ExecuteSelectedCommandAsync();
        DesktopCrashLogger.Debug("UI", "main-window-created", ("devbug", DesktopCrashLogger.IsDevbugEnabled), ("build", buildIdentity.FullVersion), ("base_directory", AppContext.BaseDirectory));
        AttachDbcPane(DbcView, DbcInlineEditor);
        AttachDbcPane(SecondaryDbcView, SecondaryDbcInlineEditor);
        RowEditor.CommitValue = ApplyRowFieldEdit;
        DbcView.RenderMeasured += (_, measurement) =>
        {
            var now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(_lastRenderReport, now).TotalMilliseconds < 500) return;
            _lastRenderReport = now;
            Dispatcher.UIThread.Post(() =>
            {
                RenderText.Text = $"Render {measurement.Milliseconds:0.00} ms · {measurement.VisibleRows} × {measurement.VisibleColumns} visible";
            }, DispatcherPriority.Background);
        };
        Closing += WindowClosing;
        Closed += (_, _) => { _itemBrowserView?.Dispose(); DisposeArchiveDocuments(); RuntimeStrip.Dispose(); _assetComparisonView?.Dispose(); _nativeConversionWorkspaceView?.Dispose(); foreach (var view in _dbcExportViews.Values) view.Dispose(); foreach (var view in _dbcImportViews.Values) view.Dispose(); _projectWorkspaceView?.Dispose(); _itemWorkbenchView?.Dispose(); _mpqWorkspaceView?.Dispose(); _clientWorkspaceView?.Dispose(); _textureWorkspaceView?.Dispose(); _mapWorkspaceView?.Dispose(); _layeredDbcWorkspaceView?.Dispose(); _creatureWorkspaceView?.Dispose(); _gameObjectWorkspaceView?.Dispose(); _questWorkspaceView?.Dispose(); _behaviorWorkspaceView?.Dispose(); _petLevelCurveView?.Dispose(); _serverSqlWorkspaceView?.Dispose(); _sqlWorkspaceView?.Dispose(); _workspaceSession.Dispose(); };
        if (Directory.Exists(_workspaceSession.Settings.WorkspaceRootPath) || Directory.Exists(_workspaceSession.Settings.ServerRootPath)) Dispatcher.UIThread.Post(async () => await RestoreWorkspaceSessionAsync(), DispatcherPriority.Background);
    }

    private void AttachDbcPane(VirtualDbcView view, TextBox editor)
    {
        view.ViewportChanged += (_, _) =>
        {
            if (ReferenceEquals(view, DbcView)) SyncScrollbars();
            else SyncSecondaryScrollbars();
            PositionInlineCellEditor();
        };
        view.ColumnWidthsChanged += (_, _) => SaveDbcColumnWidths(view);
        view.InteractionFailed += (_, exception) =>
        {
            DesktopCrashLogger.Log("DBC column operation failed", exception);
            StatusText.Text = $"Column operation failed: {exception.Message}";
        };
        view.GotFocus += (_, _) => ActivateDbcPane(view);
        view.SelectionChanged += (_, selection) => { if (ActivateDbcPane(view)) ShowSelection(selection); };
        view.CellEditRequested += (_, request) =>
        {
            if (!CommitPendingDbcEdits() || !ActivateDbcPane(view)) return;
            BeginInlineCellEdit(view, editor, request);
        };
        view.RangeDragRequested += async (_, request) => await StartDbcRangeDragAsync(view, request);
        editor.KeyDown += DbcInlineEditorKeyDown;
        editor.LostFocus += (_, _) =>
        {
            if (editor.IsVisible && !_dbcEditorClosing) _ = CommitInlineCellEdit(null, focusOnError: false);
        };
        DragDrop.SetAllowDrop(view, true);
        DragDrop.AddDragOverHandler(view, (_, e) =>
        {
            var payload = e.DataTransfer.TryGetValue(DbcRangeFormat);
            if (payload is null) return; // Dropped files bubble to the window's file routing.
            e.DragEffects = !ReferenceEquals(payload.Document, DocumentForView(view)) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(view, async (_, e) =>
        {
            var payload = e.DataTransfer.TryGetValue(DbcRangeFormat);
            if (payload is null) return;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            await ApplyDbcRangeDropAsync(payload, view, view.SourceRowAt(e.GetPosition(view)));
        });
    }

    private bool ActivateDbcPane(VirtualDbcView view)
    {
        if (!ReferenceEquals(ActiveDbcView, view) && !CommitPendingDbcEdits()) return false;
        var changed = !ReferenceEquals(ActiveDbcView, view);
        _secondaryPaneActive = ReferenceEquals(view, SecondaryDbcView) && SecondaryDbcPane.IsVisible;
        var active = ActiveDocumentIndex;
        if (active < 0 || active >= _documents.Count) return false;
        PrimaryDbcPane.BorderBrush = UiTheme.Pick(_secondaryPaneActive ? "#39455A" : "#C58A2B");
        SecondaryDbcPane.BorderBrush = UiTheme.Pick(_secondaryPaneActive ? "#C58A2B" : "#39455A");
        ShowDocumentSummary(_documents[active]);
        if (changed) RestoreDbcFilter(_documents[active]);
        if (!FeatureWorkspaceHost.IsVisible) _workspaceTabs.Open(_documents[active].TabId, _documents[active].DisplayName);
        RefreshTabs();
        return true;
    }

    private DbcDocumentSession? DocumentForView(VirtualDbcView view)
    {
        var index = ReferenceEquals(view, SecondaryDbcView) ? _secondaryDocument : _primaryDocument;
        return index >= 0 && index < _documents.Count ? _documents[index] : null;
    }

    private async Task StartDbcRangeDragAsync(VirtualDbcView sourceView, Controls.DbcRangeDragRequestEventArgs request)
    {
        var document = DocumentForView(sourceView);
        if (document is null || request.Selection.SourceRows.Count == 0 || request.Selection.ColumnIndices.Count == 0) return;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DbcRangeFormat, new DbcDragPayload(document, request.Selection)));
        var rows = request.Selection.SourceRows.Count;
        var columns = request.Selection.ColumnIndices.Count;
        data.Add(DataTransferItem.CreateText($"{document.File.LogicalTableName}: {rows:N0} row(s) × {columns:N0} column(s)"));
        DesktopCrashLogger.Debug("DBC", "range-drag-start", ("path", document.FullPath), ("rows", rows), ("columns", columns));
        await DragDrop.DoDragDropAsync(request.Trigger, data, DragDropEffects.Copy);
    }

    private async Task ApplyDbcRangeDropAsync(DbcDragPayload payload, VirtualDbcView targetView, int targetRow)
    {
        var target = DocumentForView(targetView);
        if (target is null || ReferenceEquals(target, payload.Document)) return;
        if (!await EnsureBackupChoiceAsync()) return;
        try
        {
            var result = DbcRangeTransferService.Transfer(payload.Document.File, payload.Document.Schema.Columns, payload.Document.Schema.KeyStrategy,
                payload.Selection.SourceRows, payload.Selection.ColumnIndices, target.File, target.Schema.Columns, target.Schema.KeyStrategy, targetRow);
            target.History.Clear();
            targetView.RefreshDocument(Math.Min(Math.Max(0, targetRow), Math.Max(0, target.File.RowCount - 1)));
            RefreshTabs();
            var remaps = result.RemappedIds.Count == 0 ? string.Empty : $" · {result.RemappedIds.Count:N0} conflicting ID(s) allocated new IDs: {string.Join(", ", result.RemappedIds.Take(4).Select(pair => $"{pair.Key}→{pair.Value}"))}";
            var unmapped = result.UnmappedColumns.Count == 0 ? string.Empty : $" · {result.UnmappedColumns.Count:N0} incompatible column(s) skipped";
            StatusText.Text = $"Transferred {result.SourceRows:N0} row(s) × {result.SelectedColumns:N0} column(s): {result.AddedRows:N0} added, {result.UpdatedRows:N0} matched, {result.ChangedCells:N0} cells changed{remaps}{unmapped}";
            DesktopCrashLogger.Debug("DBC", "range-drop-applied", ("source", payload.Document.FullPath), ("target", target.FullPath), ("rows", result.SourceRows), ("columns", result.SelectedColumns), ("added", result.AddedRows), ("updated", result.UpdatedRows), ("changed_cells", result.ChangedCells), ("id_remaps", result.RemappedIds.Count));
        }
        catch (Exception exception)
        {
            DesktopCrashLogger.Log("DBC range transfer failed", exception);
            await ShowErrorAsync("Could not transfer DBC selection", exception.Message);
        }
    }

    private static (string Label, string FullVersion) ReadBuildIdentity()
    {
        var assembly = typeof(MainWindow).Assembly;
        var fullVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                          ?? assembly.GetName().Version?.ToString()
                          ?? "unknown";
        var separator = fullVersion.LastIndexOf('+');
        var revision = separator >= 0 && separator + 1 < fullVersion.Length ? fullVersion[(separator + 1)..] : string.Empty;
        var label = revision.Length >= 7 ? $"BUILD {revision[..7]}" : $"BUILD {fullVersion}";
        return (label, fullVersion);
    }

    private void DevbugModeChanged(object? sender, RoutedEventArgs e)
    {
        var enabled = DevbugModeToggle.IsChecked == true;
        DesktopCrashLogger.SetDevbugMode(enabled);
        StatusText.Text = enabled
            ? $"Devbug Mode enabled · live terminal + {DesktopCrashLogger.DebugLogPath}"
            : "Devbug Mode disabled · normal mode only records failures";
    }

    private void ToggleNavigationPaneClick(object? sender, RoutedEventArgs e)
    {
        _focusEditor = false;
        _workspaceSession.Settings.EditorLayout.BrowserVisible = !_workspaceSession.Settings.EditorLayout.BrowserVisible;
        ApplyShellPaneState();
        _workspaceSession.Settings.Save();
    }

    private void ToggleInspectorPaneClick(object? sender, RoutedEventArgs e)
    {
        _workspaceSession.Settings.DbcRowEditorOpen = !_workspaceSession.Settings.DbcRowEditorOpen;
        ApplyShellPaneState();
        _workspaceSession.Settings.Save();
    }

    private void ApplyShellPaneState()
    {
        var layout = _workspaceSession.Settings.EditorLayout;
        var navigationVisible = !_focusEditor && layout.BrowserVisible;
        var inspectorVisible = !_focusEditor && !FeatureWorkspaceHost.IsVisible && !WelcomePanel.IsVisible && _workspaceSession.Settings.DbcRowEditorOpen;
        var navigationColumn = layout.BrowserOnRight ? 4 : 0;
        var inspectorColumn = layout.BrowserOnRight ? 0 : 4;
        Grid.SetColumn(NavigationPane, navigationColumn);
        Grid.SetColumn(NavigationSplitter, layout.BrowserOnRight ? 3 : 1);
        Grid.SetColumn(InspectorPane, inspectorColumn);
        Grid.SetColumn(InspectorSplitter, layout.BrowserOnRight ? 1 : 3);
        Grid.SetColumn(FeatureWorkspaceHost, layout.BrowserOnRight ? 0 : 2);
        Grid.SetColumn(FeatureToolbarHost, layout.BrowserOnRight ? 0 : 2);
        Grid.SetColumn(MainHeader, layout.BrowserOnRight ? 0 : 2);
        NavigationPane.IsVisible = NavigationSplitter.IsVisible = navigationVisible;
        InspectorPane.IsVisible = InspectorSplitter.IsVisible = inspectorVisible;
        // Cap restored sizes to the current window, keeping the center usable after a monitor change.
        var available = Bounds.Width > 0 ? Bounds.Width : 1440;
        var browserWidth = double.IsFinite(layout.BrowserWidth) ? Math.Clamp(layout.BrowserWidth, 120, Math.Max(120, available * .35)) : 260;
        var inspectorWidth = double.IsFinite(layout.InspectorWidth) ? Math.Clamp(layout.InspectorWidth, 160, Math.Max(160, available * .35)) : 340;
        RootLayout.ColumnDefinitions[navigationColumn].Width = new GridLength(navigationVisible ? browserWidth : 0);
        RootLayout.ColumnDefinitions[inspectorColumn].Width = new GridLength(inspectorVisible ? inspectorWidth : 0);
        RootLayout.ColumnDefinitions[layout.BrowserOnRight ? 3 : 1].Width = navigationVisible ? GridLength.Auto : new GridLength(0);
        RootLayout.ColumnDefinitions[layout.BrowserOnRight ? 1 : 3].Width = inspectorVisible ? GridLength.Auto : new GridLength(0);
        ToolsPaneToggle.IsChecked = navigationVisible;
        DetailsPaneToggle.IsChecked = inspectorVisible;
        DetailsPaneToggle.IsEnabled = !WelcomePanel.IsVisible && !FeatureWorkspaceHost.IsVisible;
        var tables = !FeatureWorkspaceHost.IsVisible && DbcHost.IsVisible && Current is not null;
        var toolbars = !_focusEditor && layout.ToolbarsVisible;
        if (_inspectorMenu is not null) _inspectorMenu.IsVisible = tables;
        // Views explicitly mark their toolbar containers; do not infer chrome from
        // row position or hide editing fields that happen to sit near the top.
        var localToolbars = FeatureWorkspaceHost.Child is { } view
            ? WalkWorkspaceControls(view, includeItems: true).Select(entry => entry.Control).Where(control => control.Classes.Contains("workspace-toolbar")).ToArray()
            : [];
        foreach (var toolbar in localToolbars)
        {
            if (!toolbars && toolbar.IsVisible) { _hiddenWorkspaceToolbars.Add(toolbar); toolbar.IsVisible = false; }
            else if (toolbars && _hiddenWorkspaceToolbars.Remove(toolbar)) toolbar.IsVisible = true;
        }
        if (_toolbarMenu is not null) _toolbarMenu.IsVisible = tables || FeatureToolbarHost.Child is not null || localToolbars.Length > 0;
        if (_statusMenu is not null) _statusMenu.IsVisible = !FeatureWorkspaceHost.IsVisible;
        foreach (var (item, label, visible) in _chromeMenus) item.Header = (visible() ? "Hide " : "Show ") + label;
        RuntimeStrip.SetChromeVisibility(!_focusEditor && layout.MenuVisible, !_focusEditor && layout.RuntimeVisible);
        RuntimeStrip.SetTableContext(tables);
        RuntimeStrip.IsVisible = !_focusEditor && (layout.MenuVisible || layout.RuntimeVisible);
        WorkspaceBar.IsVisible = !_focusEditor && layout.TabsVisible;
        RestoreChromeButton.IsVisible = !WorkspaceBar.IsVisible;
        MainHeader.IsVisible = toolbars && !FeatureWorkspaceHost.IsVisible && (_workspaceTabs.SelectedId == "tables" || _workspaceTabs.SelectedId.StartsWith("dbc-", StringComparison.Ordinal));
        DbcDocumentToolbar.IsVisible = toolbars && tables;
        FeatureToolbarHost.IsVisible = toolbars && FeatureWorkspaceHost.IsVisible && FeatureToolbarHost.Child is not null;
        MainStatusBar.IsVisible = !_focusEditor && layout.StatusVisible;
    }

    private void RefreshShellContext()
    {
        var editingDbc = DbcHost.IsVisible && Current is not null;
        DbcQuickActions.IsVisible = editingDbc;
        DbcDocumentToolbar.IsVisible = editingDbc;
        RowEditorTab.IsVisible = editingDbc;
        if (!editingDbc) InspectorTabs.SelectedIndex = 1;
        else if (InspectorTabs.SelectedIndex < 0) InspectorTabs.SelectedIndex = 0;
        FindReplaceBar.IsVisible = editingDbc;
        GoToIdBox.IsEnabled = GoToIdButton.IsEnabled = editingDbc && Current!.Schema.KeyStrategy.Kind != DbcRecordKeyKind.NoStableKey;
        if (!FeatureWorkspaceHost.IsVisible)
        {
            if (editingDbc) _workspaceTabs.Open(Current!.TabId, Current.DisplayName);
            MainHeader.IsVisible = (_workspaceTabs.SelectedId == "tables" || _workspaceTabs.SelectedId.StartsWith("dbc-", StringComparison.Ordinal));
            WorkspaceTabs.Refresh(_workspaceTabs);
        }
        ApplyShellPaneState();
    }

    private void ShowHome()
    {
        if (!CommitPendingDbcEdits()) return;
        RowEditor.SelectRow(null, -1);
        DbcHost.IsVisible = false;
        _workspaceTabs.Select("home");
        ShowTableWorkspace(selectTables: false);
        StartPage.IsVisible = true;
        TableStartPanel.IsVisible = false;
        ToolBrowser.SelectCommand(null);
        WelcomePanel.IsVisible = true;
        InspectorTitle.Text = "Nothing selected";
        InspectorSummary.Text = "Choose a job from the start page.";
        InspectorDetail.Text = "Specialized tools are grouped in the workspace pane, and staged DBC tabs remain open.";
        RefreshShellContext();
        Title = "WoW Crucible — Home";
        StatusText.Text = _documents.Count == 0 ? "Ready" : $"{_documents.Count:N0} open file(s)";
    }

    public Task LoadPathAsync(string path) => OpenDetectedFileAsync(path);

    private async void OpenDbcClick(object? sender, RoutedEventArgs e) => await OpenGameFilesAsync(tablesOnly: true);

    private async Task OpenGameFilesAsync(bool tablesOnly = false, string? initialDirectory = null)
    {
        if (!CommitPendingDbcEdits()) return;
        var directory = initialDirectory ?? (Directory.Exists(_workspaceSession.Settings.LastDbcDirectory)
            ? _workspaceSession.Settings.LastDbcDirectory : _workspaceSession.Settings.CoreDbcPath);
        var start = Directory.Exists(directory)
            ? await StorageProvider.TryGetFolderFromPathAsync(directory)
            : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open",
            AllowMultiple = true,
            SuggestedStartLocation = start,
            FileTypeFilter = tablesOnly ?
            new FilePickerFileType[] {
                new FilePickerFileType("DBC / DB2 files (*.dbc; *.db2)") { Patterns = ["*.dbc", "*.db2"] },
                new FilePickerFileType("DBC files (*.dbc)") { Patterns = ["*.dbc"] },
                new FilePickerFileType("DB2 files (*.db2)") { Patterns = ["*.db2"] }
            } : new FilePickerFileType[] {
                new("All files") { Patterns = ["*"] }
            }
        });
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path is not null) await LoadPathAsync(path);
        }
    }

    private async Task LoadDbcAsync(string path, MpqDocumentSource? archiveSource = null)
    {
        if (!CommitPendingDbcEdits()) return;
        path = Path.GetFullPath(path);
        var existing = _documents.FindIndex(document => document.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) { DesktopCrashLogger.Debug("DBC", "open-reused-staged-document", ("path", path), ("tab", existing)); ActivateDocument(existing); return; }
        SetBusy($"Loading {Path.GetFileName(path)}…");
        var stopwatch = Stopwatch.StartNew();
        DesktopCrashLogger.Debug("DBC", "open-start", ("path", path), ("bytes", new FileInfo(path).Length));
        try
        {
            var session = await Task.Run(() =>
            {
                var file = WdbcFile.Load(path);
                var resolved = _tableSchemas.Resolve(file);
                return new DbcDocumentSession(file, resolved.Schema, resolved.Source) { ArchiveSource = archiveSource };
            });
            if (_workspaceSession.Settings.DbcColumnWidths.TryGetValue(session.ColumnLayoutKey, out var widths))
                session.ColumnLayout.RestoreWidths(widths);
            _documents.Add(session);
            ActivateDocument(_documents.Count - 1);
            if (archiveSource is null) RememberDbcDirectory(path);
            StatusText.Text = $"{Path.GetFileName(path)} · {session.File.RowCount:N0} records · {session.File.FieldCount:N0} fields · loaded in {stopwatch.Elapsed.TotalMilliseconds:0} ms";
            DesktopCrashLogger.Debug("DBC", "open-success", ("path", path), ("rows", session.File.RowCount), ("fields", session.File.FieldCount), ("schema", session.Schema.MatchKind), ("duration_ms", stopwatch.Elapsed.TotalMilliseconds));
        }
        catch (Exception exception)
        {
            DesktopCrashLogger.Log("DBC open failed", exception);
            StatusText.Text = "Open failed";
            await ShowErrorAsync("Could not open DBC / DB2", exception.Message);
        }
    }

    private void ActivateDocument(int index)
    {
        if (index < 0 || index >= _documents.Count) return;
        if (!CommitPendingDbcEdits()) return;
        ShowTableWorkspace(selectTables: false);
        if (SecondaryDbcPane.IsVisible && _secondaryPaneActive) _secondaryDocument = index;
        else { _primaryDocument = index; _secondaryPaneActive = false; }
        var document = _documents[index];
        DesktopCrashLogger.Debug("DBC", "document-activated", ("path", document.FullPath), ("tab", index), ("dirty", document.File.IsDirty));
        ActiveDbcView.SetDocument(document.File, document.Schema.Columns, document.Schema.KeyStrategy, document.File.LogicalTableName, DecodedToggle.IsChecked == true, document.ColumnLayout);
        UpdateDbcPaneTitles();
        WelcomePanel.IsVisible = false;
        DbcHost.IsVisible = true;
        RowEditor.SelectRow(document, -1);
        InspectorTabs.SelectedIndex = 0;
        RestoreDbcFilter(document);
        ShowDocumentSummary(document);
        RefreshTabs();
        RefreshShellContext();
    }

    private void RefreshTabs()
    {
        foreach (var document in _documents)
            _workspaceTabs.Rename(document.TabId, document.DisplayName);
        WorkspaceTabs.Refresh(_workspaceTabs);
    }

    private void UpdateDbcPaneTitles()
    {
        PrimaryDbcPaneTitle.IsVisible = SecondaryDbcPane.IsVisible;
        PrimaryDbcPaneTitle.Text = _primaryDocument >= 0 && _primaryDocument < _documents.Count ? $"LEFT · {_documents[_primaryDocument].DisplayName}" : "LEFT · choose an open tab";
        SecondaryDbcPaneTitle.Text = _secondaryDocument >= 0 && _secondaryDocument < _documents.Count ? $"RIGHT · {_documents[_secondaryDocument].DisplayName}" : "RIGHT · click here, then choose an open tab";
    }

    private void SplitDbcClick(object? sender, RoutedEventArgs e)
    {
        if (!CommitPendingDbcEdits()) { SplitDbcToggle.IsChecked = SecondaryDbcPane.IsVisible; return; }
        var enabled = SplitDbcToggle.IsChecked == true;
        SecondaryDbcPane.IsVisible = DbcSplitDivider.IsVisible = enabled;
        DbcHost.ColumnDefinitions[2].Width = enabled ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (enabled)
        {
            if (_secondaryDocument < 0 || _secondaryDocument >= _documents.Count || _secondaryDocument == _primaryDocument)
                _secondaryDocument = Enumerable.Range(0, _documents.Count).FirstOrDefault(index => index != _primaryDocument, _primaryDocument);
            if (_secondaryDocument >= 0 && _secondaryDocument < _documents.Count)
            {
                var document = _documents[_secondaryDocument];
                SecondaryDbcView.SetDocument(document.File, document.Schema.Columns, document.Schema.KeyStrategy, document.File.LogicalTableName, DecodedToggle.IsChecked == true, document.ColumnLayout);
            }
            StatusText.Text = "Split DBC view enabled · click either pane to make it active, then click a staged tab · drag selected rows/cells across panes";
        }
        else
        {
            _secondaryPaneActive = false;
            StatusText.Text = "Single DBC view restored · both staged documents remain open";
        }
        UpdateDbcPaneTitles(); RefreshTabs(); ActivateDbcPane(ActiveDbcView); SyncScrollbars(); SyncSecondaryScrollbars();
    }

    private void ShowDocumentSummary(DbcDocumentSession document)
    {
        InspectorTitle.Text = Path.GetFileName(document.File.SourcePath);
        InspectorSummary.Text = $"{document.File.RowCount:N0} records · {document.File.FieldCount:N0} fields";
        var db2 = document.File.Db2Metadata;
        InspectorDetail.Text = $"Container  {document.File.ContainerKind.ToString().ToUpperInvariant()}\nRecord     {document.File.RecordSize:N0} bytes\nStrings    {document.File.StringTableSize:N0} bytes{(db2 is null ? string.Empty : $"\nBuild      {db2.Build:N0}\nTable hash 0x{db2.TableHash:X8}\nID range   {db2.MinId:N0}..{db2.MaxId:N0}\nCopy rows  {db2.CopyRows:N0}\nStructural {(document.File.AllowsStructuralMutation ? "editable" : "locked by side tables")}")}\nSchema     {document.Schema.MatchKind}\nDefinition {document.SchemaSource}\nRow key    {document.Schema.KeyStrategy.DisplayName(document.Schema.Columns)}\nSource     {document.DisplayPath}";
    }

    private async void SaveClick(object? sender, RoutedEventArgs e) => await SaveCurrentAsync(false);
    private async void SaveAsClick(object? sender, RoutedEventArgs e) => await SaveCurrentAsync(true);
    private void OpenDbcExportClick(object? sender, RoutedEventArgs e)
    {
        var document = Current;
        if (document is null) { StatusText.Text = "Open or select a DBC before exporting rows."; return; }
        if (!_dbcExportViews.TryGetValue(document, out var view))
        {
            view = new DbcExportWorkspaceView(document);
            view.BackRequested += (_, _) => CloseFeatureWorkspace();
            _dbcExportViews.Add(document, view);
        }
        OpenFeatureWorkspace(view, $"Export {Path.GetFileName(document.File.SourcePath)}");
    }

    private void OpenDbcImportClick(object? sender, RoutedEventArgs e)
    {
        var document = Current;
        if (document is null) { StatusText.Text = "Open or select a DBC before importing structured rows."; return; }
        if (!_dbcImportViews.TryGetValue(document, out var view))
        {
            view = new DbcImportWorkspaceView(document);
            view.BackRequested += (_, _) => CloseFeatureWorkspace();
            view.Applied += (_, result) =>
            {
                foreach (var pane in new[] { DbcView, SecondaryDbcView })
                    if (ReferenceEquals(DocumentForView(pane), document)) pane.RefreshDocument();
                if (ReferenceEquals(Current, document)) ShowDocumentSummary(document);
                RefreshTabs();
                StatusText.Text = $"Structured import staged · {result.UpdatedRows:N0} updated row(s) · {result.AppendedRows:N0} appended · {result.ChangedCells:N0} cells · save still required";
            };
            _dbcImportViews.Add(document, view);
        }
        OpenFeatureWorkspace(view, $"Import {Path.GetFileName(document.File.SourcePath)}");
    }

    private void CloseDbcTransferWorkspaces(DbcDocumentSession document)
    {
        if (_dbcExportViews.Remove(document, out var export)) { RemoveFeatureWorkspace(export); export.Dispose(); }
        if (_dbcImportViews.Remove(document, out var import)) { RemoveFeatureWorkspace(import); import.Dispose(); }
    }

    private async Task<bool> SaveCurrentAsync(bool saveAs)
    {
        if (_savingDbc || !CommitPendingDbcEdits()) return false;
        var document = Current;
        if (document is null) return false;
        if (!await EnsureBackupChoiceAsync()) return false;
        var path = document.File.SourcePath;
        if (saveAs)
        {
            var extension = document.File.ContainerKind == ClientTableContainerKind.Wdbc ? "dbc" : "db2";
            var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Save {extension.ToUpperInvariant()} As",
                SuggestedFileName = Path.GetFileName(path),
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(document.ArchiveSource?.ArchivePath ?? path)!),
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType($"{extension.ToUpperInvariant()} files (*.{extension})") { Patterns = [$"*.{extension}"] }]
            });
            path = destination?.TryGetLocalPath();
            if (path is null) return false;
            var fullDestination = Path.GetFullPath(path);
            if (_archiveDocuments.Any(source => source.ArchivePath.Equals(fullDestination, StringComparison.OrdinalIgnoreCase)))
            {
                await ShowErrorAsync("Choose a table file", "Save As cannot replace an open MPQ archive with a table. Use Save to update the archive entry.");
                return false;
            }
            if (_archiveDocuments.Any(source => fullDestination.StartsWith(
                Path.GetDirectoryName(source.WorkingPath)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                await ShowErrorAsync("Choose a permanent destination", "Save As must use a folder outside Crucible's temporary archive working copies.");
                return false;
            }
            if (_documents.Any(other => !ReferenceEquals(other, document) && other.FullPath.Equals(fullDestination, StringComparison.OrdinalIgnoreCase)))
            {
                await ShowErrorAsync("File already open", "Another open document already uses that destination. Close it or choose a different path before Save As.");
                return false;
            }
        }
        SetBusy($"Saving {Path.GetFileName(path)}…");
        var stopwatch = Stopwatch.StartNew();
        DesktopCrashLogger.Debug("DBC", "save-start", ("source", document.FullPath), ("destination", path), ("save_as", saveAs), ("dirty", document.File.IsDirty));
        try
        {
            _savingDbc = true;
            RootLayout.IsEnabled = false;
            if (saveAs)
            {
                await Task.Run(() => document.File.SaveAs(path, true));
                ReleaseArchiveSource(document);
            }
            else await Task.Run(document.Save);
            if (document.ArchiveSource is null) RememberDbcDirectory(path);
            UpdateDbcPaneTitles();
            ShowDocumentSummary(document);
            RefreshTabs();
            var backup = document.File.LastBackupPath;
            StatusText.Text = $"Saved {document.DisplayPath}";
            ToolTip.SetTip(StatusText, backup is null ? $"{document.DisplayPath}\n{CrucibleBackupService.LastDecision}" : $"{document.DisplayPath}\nBackup: {backup}");
            DesktopCrashLogger.Debug("DBC", "save-success", ("path", path), ("rows", document.File.RowCount), ("duration_ms", stopwatch.Elapsed.TotalMilliseconds), ("backup", backup));
            return true;
        }
        catch (Exception exception)
        {
            RootLayout.IsEnabled = true;
            DesktopCrashLogger.Log("DBC save failed", exception);
            await ShowErrorAsync("Could not save DBC / DB2", exception.Message);
            return false;
        }
        finally { _savingDbc = false; RootLayout.IsEnabled = true; }
    }

    private async void CloseDocumentClick(object? sender, RoutedEventArgs e) => await CloseCurrentDocumentAsync();

    private async Task CloseCurrentDocumentAsync()
    {
        if (_savingDbc || !CommitPendingDbcEdits()) return;
        var document = Current;
        if (document is null) return;
        if (document.File.IsDirty)
        {
            var choice = await PromptSaveAsync(document.DisplayName.TrimEnd(' ', '*'));
            if (choice == SaveChoice.Cancel) return;
            if (choice == SaveChoice.Save && !await SaveCurrentAsync(false)) return;
        }
        var closedIndex = ActiveDocumentIndex;
        CloseDbcTransferWorkspaces(document);
        _documents.RemoveAt(closedIndex);
        _workspaceTabs.Close(document.TabId);
        ReleaseArchiveSource(document);
        DesktopCrashLogger.Debug("DBC", "document-closed", ("path", document.FullPath), ("remaining", _documents.Count));
        _primaryDocument = ReindexDocumentAfterClose(_primaryDocument, closedIndex);
        _secondaryDocument = ReindexDocumentAfterClose(_secondaryDocument, closedIndex);
        if (_documents.Count > 0)
        {
            if (_primaryDocument < 0) _primaryDocument = Math.Min(closedIndex, _documents.Count - 1);
            if (_secondaryDocument < 0) _secondaryDocument = Enumerable.Range(0, _documents.Count).FirstOrDefault(index => index != _primaryDocument, _primaryDocument);
            ActivateDocument(_secondaryPaneActive ? _secondaryDocument : _primaryDocument);
        }
        else
        {
            _primaryDocument = _secondaryDocument = -1;
            RowEditor.SelectRow(null, -1);
            SplitDbcToggle.IsChecked = false;
            SecondaryDbcPane.IsVisible = DbcSplitDivider.IsVisible = false;
            DbcHost.ColumnDefinitions[2].Width = new GridLength(0);
            DbcHost.IsVisible = false;
            WelcomePanel.IsVisible = true;
            SearchBox.Text = string.Empty;
            RefreshTabs();
            InspectorTitle.Text = "Nothing selected";
            InspectorSummary.Text = "Open a table or model to begin.";
            InspectorDetail.Text = "Table metadata and selection details appear here.";
            RefreshShellContext();
        }
        ShowSelectedWorkspace();
    }

    private int ReindexDocumentAfterClose(int index, int closedIndex) => index == closedIndex ? -1 : index > closedIndex ? index - 1 : index;

    private void ShowSelection(Controls.DbcSelectionEventArgs selection)
    {
        var document = Current;
        if (document is null) return;
        if (!RowEditor.SelectRow(document, selection.Row))
        {
            ActiveDbcView.SelectSourceRow(RowEditor.RowIndex);
            return;
        }
        var semantic = DbcSemanticCatalog.Get(Path.GetFileNameWithoutExtension(document.File.SourcePath), selection.Column.Index, document.File, selection.Row);
        string recordId;
        try { recordId = document.Schema.KeyStrategy.Kind == DbcRecordKeyKind.NoStableKey ? "Unavailable (schema has no stable key)" : DbcRecordIdentity.GetKey(document.File, selection.Row, document.Schema.Columns, document.Schema.KeyStrategy).ToString("N0", CultureInfo.InvariantCulture); }
        catch (Exception exception) { recordId = $"Invalid ({exception.Message})"; }
        InspectorTitle.Text = semantic?.Label ?? selection.Column.Name;
        InspectorSummary.Text = selection.Value.Length == 0 ? "(empty)" : selection.Value;
        var choices = semantic is null ? string.Empty : $"\nKnown     {semantic.Options.Count:N0} {semantic.Kind.ToString().ToLowerInvariant()} option(s)";
        InspectorDetail.Text = $"Row       {selection.Row + 1:N0}\nRecord ID {recordId}\nColumn    {selection.ColumnIndex:N0}\nField     {selection.Column.Name}\nType      {selection.Column.Type}\nOffset    {selection.Column.Offset:N0} bytes\nSize      {selection.Column.Size:N0} bytes{choices}\nEdit      Double-click or Enter/F2 · Tab/Shift+Tab moves across fields";
        _knowledgeContext = $"{Path.GetFileNameWithoutExtension(document.File.SourcePath)} {selection.Column.Name}";
    }

    private void CommitCellEdit(DbcDocumentSession document, VirtualDbcView view, Controls.DbcCellEditCommitEventArgs edit, bool refreshSelection = true)
    {
        try
        {
            var before = document.File.GetRaw64(edit.Row, edit.Column);
            var semantic = edit.Column.EffectiveBitWidth <= 32 ? DbcSemanticCatalog.Get(document.File.LogicalTableName, edit.Column.Index, document.File, edit.Row) : null;
            if (semantic is null) document.File.SetDisplayValue(edit.Row, edit.Column, edit.Value);
            else document.File.SetRaw(edit.Row, edit.Column, semantic.Parse(edit.Value));
            var after = document.File.GetRaw64(edit.Row, edit.Column);
            document.History.Record(edit.Row, edit.Column, before, after);
            edit.Accepted = true;
            view.RefreshDocument();
            var otherView = ReferenceEquals(view, DbcView) ? SecondaryDbcView : DbcView;
            if (ReferenceEquals(DocumentForView(otherView), document)) otherView.RefreshDocument();
            RefreshTabs();
            var display = semantic?.Format(checked((uint)after)) ?? Convert.ToString(document.File.GetDisplayValue(edit.Row, edit.Column), CultureInfo.InvariantCulture) ?? string.Empty;
            if (refreshSelection && ReferenceEquals(document, Current)) { ShowSelection(new(edit.Row, edit.ColumnIndex, edit.Column, display)); RowEditor.RefreshValues(); }
            StatusText.Text = before == after ? "Value unchanged" : $"Modified {edit.Column.Name} · not saved";
            DesktopCrashLogger.Debug("DBC", "inline-cell-edit", ("path", document.FullPath), ("row", edit.Row), ("column", edit.Column.Name), ("before_raw", before), ("after_raw", after), ("changed", before != after));
        }
        catch (Exception exception)
        {
            DesktopCrashLogger.Log("DBC cell edit rejected", exception);
            edit.Error = exception.Message;
            StatusText.Text = $"Invalid {edit.Column.Name}: {exception.Message}";
        }
    }

    private void BeginInlineCellEdit(VirtualDbcView view, TextBox editor, Controls.DbcCellEditRequestEventArgs request)
    {
        _dbcEditingDocument = DocumentForView(view);
        if (_dbcEditingDocument is null) return;
        _dbcEditingSelection = request.Selection;
        _dbcEditingView = view;
        _dbcEditingEditor = editor;
        editor.Text = request.Selection.Value;
        PositionInlineCellEditor();
        editor.IsVisible = true;
        ToolTip.SetTip(editor, "Tab applies and moves right · Shift+Tab moves left · Enter moves down · Esc cancels");
        Dispatcher.UIThread.Post(() =>
        {
            if (!editor.IsVisible) return;
            editor.Focus();
            editor.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void DbcInlineEditorKeyDown(object? sender, KeyEventArgs e)
    {
        Controls.DbcCellMove? move = e.Key switch
        {
            Key.Tab when e.KeyModifiers.HasFlag(KeyModifiers.Shift) => Controls.DbcCellMove.PreviousColumn,
            Key.Tab => Controls.DbcCellMove.NextColumn,
            Key.Enter when e.KeyModifiers.HasFlag(KeyModifiers.Shift) => Controls.DbcCellMove.PreviousRow,
            Key.Enter => Controls.DbcCellMove.NextRow,
            _ => null
        };
        if (e.Key == Key.Escape)
        {
            CancelInlineCellEdit();
            ActiveDbcView.Focus();
            e.Handled = true;
        }
        else if (move is not null)
        {
            _ = CommitInlineCellEdit(move);
            e.Handled = true;
        }
    }

    private bool CommitInlineCellEdit(Controls.DbcCellMove? move, bool focusOnError = true)
    {
        if (_dbcEditorClosing) return true;
        if (_dbcEditingEditor is null || !_dbcEditingEditor.IsVisible || _dbcEditingSelection is null) return true;
        var selection = _dbcEditingSelection;
        var editor = _dbcEditingEditor;
        var view = _dbcEditingView ?? ActiveDbcView;
        var edit = new Controls.DbcCellEditCommitEventArgs(selection.Row, selection.ColumnIndex, selection.Column, editor.Text ?? string.Empty);
        _dbcEditorClosing = true;
        try
        {
            if (_dbcEditingDocument is null) edit.Error = "The edited file is no longer open.";
            else CommitCellEdit(_dbcEditingDocument, view, edit);
            if (!edit.Accepted)
            {
                ToolTip.SetTip(editor, edit.Error ?? "The value was rejected.");
                if (focusOnError)
                {
                    var rejected = editor.Text;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!IsActive || !ReferenceEquals(_dbcEditingEditor, editor) ||
                            !ReferenceEquals(_dbcEditingSelection, selection) || !editor.IsVisible || editor.Text != rejected) return;
                        editor.Focus();
                        editor.SelectAll();
                    }, DispatcherPriority.Input);
                }
                return false;
            }
            editor.IsVisible = false;
            _dbcEditingSelection = null;
            _dbcEditingEditor = null;
            _dbcEditingView = null;
            _dbcEditingDocument = null;
            if (move is not null)
            {
                view.MoveSelection(move.Value);
                view.BeginSelectedEdit();
            }
            else view.Focus();
            return true;
        }
        finally { _dbcEditorClosing = false; }
    }

    private void CancelInlineCellEdit()
    {
        _dbcEditorClosing = true;
        DbcInlineEditor.IsVisible = false;
        SecondaryDbcInlineEditor.IsVisible = false;
        _dbcEditingSelection = null;
        _dbcEditingEditor = null;
        _dbcEditingView = null;
        _dbcEditingDocument = null;
        _dbcEditorClosing = false;
    }

    private void UndoClick(object? sender, RoutedEventArgs e) => Undo();
    private void RedoClick(object? sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (!CommitPendingDbcEdits()) return;
        var document = Current;
        if (document is null) return;
        var edit = document.History.Undo(document.File);
        if (edit is null) { StatusText.Text = "Nothing to undo in this DBC"; return; }
        ActiveDbcView.RefreshDocument(edit.Row); RefreshTabs(); StatusText.Text = $"Undid {edit.Description}";
        RowEditor.SelectRow(document, edit.Row); RowEditor.RefreshValues();
        DesktopCrashLogger.Debug("DBC", "undo", ("path", document.FullPath), ("row", edit.Row), ("description", edit.Description));
    }

    private void Redo()
    {
        if (!CommitPendingDbcEdits()) return;
        var document = Current;
        if (document is null) return;
        var edit = document.History.Redo(document.File);
        if (edit is null) { StatusText.Text = "Nothing to redo in this DBC"; return; }
        ActiveDbcView.RefreshDocument(edit.Row); RefreshTabs(); StatusText.Text = $"Redid {edit.Description}";
        RowEditor.SelectRow(document, edit.Row); RowEditor.RefreshValues();
        DesktopCrashLogger.Debug("DBC", "redo", ("path", document.FullPath), ("row", edit.Row), ("description", edit.Description));
    }

    private async void AddRowClick(object? sender, RoutedEventArgs e) => await AddRowAsync();
    private async void CloneRowClick(object? sender, RoutedEventArgs e) => await CloneRowsAsync(1);
    private async void CloneMultipleClick(object? sender, RoutedEventArgs e)
    {
        var count = await PromptCloneCountAsync();
        if (count is not null) await CloneRowsAsync(count.Value);
    }

    private async Task AddRowAsync()
    {
        if (!CommitPendingDbcEdits()) return;
        var document = Current;
        if (document is null) return;
        if (!await EnsureBackupChoiceAsync()) return;
        try
        {
            RequireStructuralKey(document);
            ClearFilter();
            var row = document.File.AddBlankRow(document.IdColumn);
            document.History.Clear();
            ActiveDbcView.RefreshDocument(row); RefreshTabs();
            RowEditor.SelectRow(document, row);
            StatusText.Text = $"Created row {row + 1:N0} with the next available identity";
            DesktopCrashLogger.Debug("DBC", "row-added", ("path", document.FullPath), ("row", row), ("new_row_count", document.File.RowCount));
        }
        catch (Exception exception) { DesktopCrashLogger.Log("DBC row add failed", exception); _ = ShowErrorAsync("Could not add row", exception.Message); }
    }

    private async Task CloneRowsAsync(int count)
    {
        if (!CommitPendingDbcEdits()) return;
        var document = Current;
        var source = ActiveDbcView.SelectedSourceRow;
        if (document is null || source < 0) { StatusText.Text = "Select a source row first"; return; }
        if (!await EnsureBackupChoiceAsync()) return;
        try
        {
            RequireStructuralKey(document);
            ClearFilter();
            var first = document.File.CloneRows(source, count, document.IdColumn);
            document.History.Clear();
            ActiveDbcView.RefreshDocument(first); RefreshTabs();
            RowEditor.SelectRow(document, first);
            StatusText.Text = $"Created {count:N0} clone(s) in one batch, starting at row {first + 1:N0}";
            DesktopCrashLogger.Debug("DBC", "rows-cloned", ("path", document.FullPath), ("source_row", source), ("count", count), ("first_new_row", first), ("new_row_count", document.File.RowCount));
        }
        catch (Exception exception) { DesktopCrashLogger.Log("DBC row clone failed", exception); _ = ShowErrorAsync("Could not clone row", exception.Message); }
    }

    private async void DeleteRowClick(object? sender, RoutedEventArgs e)
    {
        if (!CommitPendingDbcEdits()) return;
        var document = Current;
        var row = ActiveDbcView.SelectedSourceRow;
        if (document is null || row < 0) { StatusText.Text = "Select a row first"; return; }
        if (!await EnsureBackupChoiceAsync()) return;
        if (document.Schema.KeyStrategy.Kind == DbcRecordKeyKind.VirtualRowIndex && row != document.File.RowCount - 1 &&
            !await ConfirmAsync("Virtual row identities will change", "This table uses row positions as identities. Deleting a non-trailing row renumbers every following record and can break references. Continue anyway?")) return;
        if (!await ConfirmAsync("Delete selected row?", $"Delete row {row + 1:N0} from {Path.GetFileName(document.File.SourcePath)}? This structural operation clears cell undo history.")) return;
        document.File.DeleteRows([row]);
        document.History.Clear();
        ClearFilter();
        ActiveDbcView.RefreshDocument(Math.Min(row, Math.Max(0, document.File.RowCount - 1)));
        RowEditor.SelectRow(document, document.File.RowCount == 0 ? -1 : Math.Min(row, document.File.RowCount - 1));
        RefreshTabs();
        StatusText.Text = $"Deleted row {row + 1:N0}";
        DesktopCrashLogger.Debug("DBC", "row-deleted", ("path", document.FullPath), ("row", row), ("new_row_count", document.File.RowCount));
    }

    private void OpenSpellWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        var document = Current;
        var row = ActiveDbcView.SelectedSourceRow;
        if (document is null || !Path.GetFileNameWithoutExtension(document.File.SourcePath).Equals("Spell", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Open Spell.dbc and select a spell row before opening the guided spell workspace.";
            return;
        }
        if (row < 0) { StatusText.Text = "Select a spell row first."; return; }
        if (document.Schema.Columns.Count <= 233)
        {
            _ = ShowErrorAsync("Spell schema mismatch", "The guided WotLK spell workspace requires the 3.3.5a Spell.dbc layout. Select the matching build-12340 schema first.");
            return;
        }
        ShowSpellWorkspace(document, row);
    }

    private void OpenDbcStagingClick(object? sender, RoutedEventArgs e)
    {
        var document = Current;
        if (document is null) { StatusText.Text = "Open a schema-resolved DBC before opening its staging database."; return; }
        var view = new DbcStagingWorkspaceView(document, _workspaceSession);
        view.BackRequested += (_, _) => CloseFeatureWorkspace();
        view.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace();
        view.AppliedToDocument += (_, result) =>
        {
            document.History.Clear(); ActiveDbcView.RefreshDocument(Math.Max(0, ActiveDbcView.SelectedSourceRow)); RefreshTabs();
            StatusText.Text = $"Applied staging database to the open {Path.GetFileName(document.File.SourcePath)}: {result.UpdatedRows:N0} updated, {result.AppendedRows:N0} appended, {result.ChangedCells:N0} cells. Save when reviewed.";
        };
        OpenFeatureWorkspace(view, $"{Path.GetFileNameWithoutExtension(document.File.SourcePath)} staging database");
    }

    private SpellWorkspaceView ShowSpellWorkspace(DbcDocumentSession document, int row)
    {
        var view = new SpellWorkspaceView(document.File, row, document.Schema.Columns, _workspaceSession, changes => ApplySpellChanges(document, row, changes));
        view.BackRequested += (_, _) => CloseFeatureWorkspace();
        view.FullSqlEditRequested += async (_, request) => await OpenCompleteSqlRowAsync(request);
        view.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        view.ProjectCloneRequested += async (_, request) => await CloneSpellIntoProjectAsync(document, row, view, request.Domain);
        OpenFeatureWorkspace(view, $"Spell {document.File.GetDisplayValue(row, document.Schema.Columns[0])}");
        return view;
    }

    private async Task CloneSpellIntoProjectAsync(DbcDocumentSession document, int sourceRow, SpellWorkspaceView sourceView, ContentIdDomain domain)
    {
        if (string.IsNullOrWhiteSpace(_workspaceSession.Settings.ActiveProjectPath))
        {
            sourceView.ReportProjectClone("Create or open a project first. Opening Projects & shared IDs…", false); OpenProjectWorkspace(); return;
        }
        try
        {
            RequireStructuralKey(document); var idColumn = document.IdColumn ?? throw new InvalidOperationException("Spell.dbc has no physical ID column.");
            if (!document.File.AllowsStructuralMutation) throw new InvalidOperationException("This client table has dependent DB2 side structures and cannot be cloned safely.");
            var stagedIds = DbcRecordIdentity.IndexRows(document.File, document.Schema.Columns, document.Schema.KeyStrategy).Keys.ToArray();
            var name = Convert.ToString(document.File.GetDisplayValue(sourceRow, document.Schema.Columns[136]), CultureInfo.InvariantCulture) ?? "unnamed spell";
            var sourceId = document.File.GetRaw(sourceRow, idColumn); var purpose = domain == ContentIdDomain.Mount ? $"Mount-spell draft cloned from {sourceId}: {name}" : $"Spell clone of {sourceId}: {name}";
            var reserved = await ProjectIdReservationBridge.ReserveNextAsync(_workspaceSession, domain, purpose, stagedDbcIds: new Dictionary<string, IReadOnlyCollection<uint>>(StringComparer.OrdinalIgnoreCase) { ["Spell"] = stagedIds });
            var newRow = document.File.CloneRowWithId(sourceRow, idColumn, reserved.SingleId); document.History.Clear(); ClearFilter(); ActiveDbcView.RefreshDocument(newRow); RefreshTabs();
            var clonedView = ShowSpellWorkspace(document, newRow); var kind = domain == ContentIdDomain.Mount ? "mount-spell draft" : "spell";
            clonedView.ReportProjectClone($"Reserved and cloned {kind} ID {reserved.SingleId:N0} in {reserved.ProjectName}. The new row is staged only; review effects/text/visuals, then save Spell.dbc and build the client patch. No SQL row was created.", true);
            StatusText.Text = $"Cloned Spell.dbc row {sourceId:N0} to project-reserved ID {reserved.SingleId:N0}";
            DesktopCrashLogger.Debug("SPELL", "project-clone", ("source_id", sourceId), ("target_id", reserved.SingleId), ("domain", domain), ("project", reserved.ProjectPath), ("new_row", newRow));
        }
        catch (Exception exception)
        {
            sourceView.ReportProjectClone($"Project spell clone failed: {exception.Message}", false); DesktopCrashLogger.Log("Project spell clone failed", exception);
        }
    }

    private async Task OpenReferencePickerAsync(ReferencePickerRequest request)
    {
        if (request.DbcSource is null)
        {
            var definition = ReferenceDbcDefinition(request.Domain);
            if (request.Domain == ReferenceDomain.Spell)
            {
                var openSpell = _documents.FirstOrDefault(document => Path.GetFileNameWithoutExtension(document.File.SourcePath).Equals("Spell", StringComparison.OrdinalIgnoreCase));
                if (openSpell is not null) request = request with { DbcSource = new(openSpell.File, openSpell.Schema.Columns, 0, 136, [39, 3]) };
            }
            if (request.DbcSource is null && definition is { } dbcDefinition)
            {
                var currentDirectory = Current is { } current ? Path.GetDirectoryName(current.File.SourcePath) : null;
                var path = currentDirectory is not null && File.Exists(Path.Combine(currentDirectory, dbcDefinition.FileName))
                    ? Path.Combine(currentDirectory, dbcDefinition.FileName)
                    : Path.Combine(_workspaceSession.Settings.CoreDbcPath, dbcDefinition.FileName);
                if (File.Exists(path))
                {
                    try
                    {
                        path = Path.GetFullPath(path);
                        if (!_referenceDbcCache.TryGetValue(path, out var cached))
                        {
                            var catalog = _tableSchemas.ResolveCatalog(); var loaded = await Task.Run(() => WdbcFile.Load(path)); var resolution = catalog.ResolveColumns(dbcDefinition.TableName, loaded.FieldCount);
                            if (resolution.MatchKind == DbcSchemaMatchKind.NamedMatch) _referenceDbcCache[path] = cached = (loaded, resolution.Columns);
                            else if (dbcDefinition.WrathFieldCount == loaded.FieldCount && loaded.RecordSize == loaded.FieldCount * 4)
                            {
                                // Read-only reference projection, verified against the 12340 DBC layout.
                                // This is not offered as a full editing schema.
                                var columns = Enumerable.Range(0, loaded.FieldCount).Select(index => new DbcColumn(index, index * 4, 4,
                                    index == 0 ? "ID" : index == dbcDefinition.NameColumn ? "Name" : $"Field{index}",
                                    index == dbcDefinition.NameColumn ? DbcValueType.StringOffset : DbcValueType.UInt32)).ToArray();
                                _referenceDbcCache[path] = cached = (loaded, columns);
                            }
                        }
                        if (cached.File is not null) request = request with { DbcSource = new(cached.File, cached.Columns, 0, dbcDefinition.NameColumn, dbcDefinition.DetailColumns) };
                    }
                    catch (Exception exception) { DesktopCrashLogger.Log($"Reference {dbcDefinition.FileName} load failed", exception); }
                }
            }
        }
        var view = new ReferencePickerView(_workspaceSession, request);
        view.BackRequested += (_, _) => { view.Dispose(); CloseFeatureWorkspace(); };
        view.SelectionApplied += (_, _) => { view.Dispose(); CloseFeatureWorkspace(); };
        OpenFeatureWorkspace(view, $"Select {request.Domain} for {request.FieldLabel}");
    }

    private sealed record ReferenceDbcDefinitionRow(string FileName, string TableName, int NameColumn, int[] DetailColumns, int WrathFieldCount = 0);
    private static ReferenceDbcDefinitionRow? ReferenceDbcDefinition(ReferenceDomain domain) => domain switch
    {
        ReferenceDomain.Faction => new("Faction.dbc", "Faction", 23, [], 57),
        ReferenceDomain.Area => new("AreaTable.dbc", "AreaTable", 11, [1, 2], 36),
        ReferenceDomain.QuestSort => new("QuestSort.dbc", "QuestSort", 1, [], 18),
        ReferenceDomain.QuestInfo => new("QuestInfo.dbc", "QuestInfo", 1, [], 18),
        ReferenceDomain.Map => new("Map.dbc", "Map", 5, [], 66),
        ReferenceDomain.CharacterTitle => new("CharTitles.dbc", "CharTitles", 2, [], 37),
        ReferenceDomain.Spell => new("Spell.dbc", "Spell", 136, [39, 3]),
        ReferenceDomain.SpellCastTime => new("SpellCastTimes.dbc", "SpellCastTimes", -1, [1, 2, 3]),
        ReferenceDomain.SpellDuration => new("SpellDuration.dbc", "SpellDuration", -1, [1, 2, 3]),
        ReferenceDomain.SpellRange => new("SpellRange.dbc", "SpellRange", 6, [1, 2, 3, 4, 5]),
        ReferenceDomain.SpellRuneCost => new("SpellRuneCost.dbc", "SpellRuneCost", -1, [1, 2, 3, 4]),
        ReferenceDomain.SpellVisual => new("SpellVisual.dbc", "SpellVisual", -1, [1, 2, 3, 4, 5, 6, 7, 8]),
        ReferenceDomain.SpellIcon => new("SpellIcon.dbc", "SpellIcon", 1, []),
        ReferenceDomain.SpellDifficulty => new("SpellDifficulty.dbc", "SpellDifficulty", -1, [1, 2, 3, 4]),
        _ => null
    };

    private void ApplySpellChanges(DbcDocumentSession document, int row, IReadOnlyList<SpellFieldChange> changes)
    {
        var applied = new List<(DbcColumn Column, uint Before)>();
        try
        {
            foreach (var change in changes)
            {
                var before = document.File.GetRaw(row, change.Column);
                var semantic = DbcSemanticCatalog.Get("Spell", change.Column.Index, document.File, row);
                if (semantic is null) document.File.SetDisplayValue(row, change.Column, change.Value);
                else document.File.SetRaw(row, change.Column, semantic.Parse(change.Value));
                applied.Add((change.Column, before));
            }
            foreach (var change in applied)
            {
                var after = document.File.GetRaw(row, change.Column);
                document.History.Record(row, change.Column, change.Before, after);
            }
            ActiveDbcView.RefreshDocument(row);
            RefreshTabs();
            StatusText.Text = $"Applied {changes.Count:N0} guided spell field change(s) · Ctrl+Z to undo";
            DesktopCrashLogger.Debug("SPELL", "guided-edit-applied", ("path", document.FullPath), ("row", row), ("fields", changes.Count));
        }
        catch
        {
            foreach (var change in applied.AsEnumerable().Reverse()) document.File.SetRaw(row, change.Column, change.Before);
            throw;
        }
    }

    private static void RequireStructuralKey(DbcDocumentSession document)
    {
        if (document.Schema.KeyStrategy.Kind == DbcRecordKeyKind.NoStableKey)
            throw new InvalidOperationException("This table has no verified row-key strategy. Select a matching schema before adding or cloning records.");
    }

    private void ClearFilter()
    {
        _searchCancellation?.Cancel();
        SearchBox.Text = string.Empty;
        if (Current is { } document) document.FilterText = string.Empty;
        ActiveDbcView.SetFilteredRows(null);
        RowEditor.SelectRow(Current, -1);
    }

    private void DecodedChanged(object? sender, RoutedEventArgs e)
    {
        DbcView.SetDecoded(DecodedToggle.IsChecked == true);
        SecondaryDbcView.SetDecoded(DecodedToggle.IsChecked == true);
        if (CurrentFile is not null) StatusText.Text = DecodedToggle.IsChecked == true ? "Decoded names enabled" : "Raw field values enabled";
    }

    private void OpenFindReplace(bool focusReplacement = false)
    {
        FindReplaceBar.IsVisible = true;
        if (focusReplacement) { ReplaceControls.IsVisible = true; ReplaceToggle.IsChecked = true; }
        Dispatcher.UIThread.Post(() =>
        {
            var target = focusReplacement ? ReplaceBox : SearchBox;
            target.Focus(); target.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CloseFindReplaceClick(object? sender, RoutedEventArgs e) => CloseFindReplace();
    private void CloseFindReplace()
    {
        ReplaceControls.IsVisible = false;
        ReplaceToggle.IsChecked = false;
        FindReplaceBar.IsVisible = DbcHost.IsVisible;
        ActiveDbcView.Focus();
    }

    private async void FindNextClick(object? sender, RoutedEventArgs e) => await NavigateFindAsync(1);
    private async void FindPreviousClick(object? sender, RoutedEventArgs e) => await NavigateFindAsync(-1);

    private async Task NavigateFindAsync(int direction)
    {
        var query = SearchBox.Text ?? string.Empty;
        if (query.Length == 0) { OpenFindReplace(); return; }
        var document = Current;
        if (DbcHost.IsVisible && document is not null)
        {
            if (!CommitPendingDbcEdits()) return;
            SetBusy($"Finding “{query}”…");
            var selectedRow = Math.Max(0, ActiveDbcView.SelectedSourceRow);
            var selectedColumn = Math.Max(0, ActiveDbcView.SelectedColumn);
            var match = await Task.Run(() => FindNextDbcCell(document, query, selectedRow, selectedColumn, direction));
            if (!ReferenceEquals(document, Current)) return;
            if (match is null) { StatusText.Text = $"No DBC cell contains “{query}”"; return; }
            ActiveDbcView.SelectSourceRow(match.Value.Row, match.Value.Column);
            StatusText.Text = $"Found “{query}” at row {match.Value.Row + 1:N0}, {document.Schema.Columns[match.Value.Column].Name}";
            return;
        }
        RefreshVisibleUiMatches(query);
        if (_uiFindMatches.Count == 0) { StatusText.Text = $"No visible text contains “{query}”"; return; }
        _uiFindMatchIndex = (_uiFindMatchIndex + direction + _uiFindMatches.Count) % _uiFindMatches.Count;
        var uiMatch = _uiFindMatches[_uiFindMatchIndex];
        uiMatch.Control.BringIntoView(); uiMatch.Control.Focus();
        if (uiMatch.Control is TextBox box) { box.SelectionStart = uiMatch.CharacterIndex; box.SelectionEnd = uiMatch.CharacterIndex + query.Length; }
        StatusText.Text = $"Visible match {_uiFindMatchIndex + 1:N0} of {_uiFindMatches.Count:N0}";
    }

    private static (int Row, int Column)? FindNextDbcCell(DbcDocumentSession document, string query, int startRow, int startColumn, int direction)
    {
        var rows = document.File.RowCount;
        var columns = document.Schema.Columns.Count;
        if (rows == 0 || columns == 0) return null;
        var total = checked((long)rows * columns);
        var start = (long)Math.Clamp(startRow, 0, rows - 1) * columns + Math.Clamp(startColumn, 0, columns - 1);
        for (long step = 1; step <= total; step++)
        {
            var linear = (start + direction * step) % total;
            if (linear < 0) linear += total;
            var row = (int)(linear / columns);
            var columnIndex = (int)(linear % columns);
            var column = document.Schema.Columns[columnIndex];
            var rawDisplay = Convert.ToString(document.File.GetDisplayValue(row, column), CultureInfo.InvariantCulture) ?? string.Empty;
            var semantic = DbcSemanticCatalog.Get(document.File.LogicalTableName, column.Index, document.File, row)?.Format(document.File.GetRaw(row, column));
            if (rawDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) || semantic?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                return (row, columnIndex);
        }
        return null;
    }

    private void RefreshVisibleUiMatches(string query)
    {
        var root = FeatureWorkspaceHost.IsVisible ? (Visual)FeatureWorkspaceHost : RootLayout;
        _uiFindMatches = root.GetVisualDescendants().OfType<Control>().Select(control => (Control: control, Text: control switch
        {
            TextBox box => box.Text ?? string.Empty,
            TextBlock block => block.Text ?? string.Empty,
            ContentControl content when content.Content is string text => text,
            _ => string.Empty
        })).Where(entry => entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
          .Select(entry => (entry.Control, entry.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        _uiFindMatchIndex = -1;
    }

    private async void ReplaceOneClick(object? sender, RoutedEventArgs e) => await ReplaceDbcAsync(false);
    private async void ReplaceAllClick(object? sender, RoutedEventArgs e) => await ReplaceDbcAsync(true);

    private async Task ReplaceDbcAsync(bool all)
    {
        if (!CommitPendingDbcEdits()) return;
        var find = SearchBox.Text ?? string.Empty;
        if (find.Length == 0) { OpenFindReplace(); return; }
        var replacement = ReplaceBox.Text ?? string.Empty;
        var document = Current;
        if (DbcHost.IsVisible && document is not null)
        {
            if (!await EnsureBackupChoiceAsync()) return;
            if (all && !await ConfirmAsync("Replace every matching DBC cell?", $"Replace “{find}” with “{replacement}” throughout {Path.GetFileName(document.File.SourcePath)}? The operation is atomic, but bulk replacement clears per-cell undo history.")) return;
            try
            {
                var startRow = Math.Max(0, ActiveDbcView.SelectedSourceRow);
                var startColumn = Math.Max(0, ActiveDbcView.SelectedColumn);
                var changed = await Task.Run(() => DbcRangeTransferService.ReplaceText(document.File, document.Schema.Columns, find, replacement, all, startRow, startColumn));
                document.History.Clear(); ActiveDbcView.RefreshDocument(startRow); RefreshTabs();
                StatusText.Text = changed == 0 ? $"No writable DBC value contains “{find}”" : $"Replaced {changed:N0} DBC cell(s) · save is still required";
                if (!all && changed > 0) await NavigateFindAsync(1);
            }
            catch (Exception exception) { DesktopCrashLogger.Log("DBC find/replace failed", exception); await ShowErrorAsync("Could not replace DBC values", exception.Message); }
            return;
        }

        RefreshVisibleUiMatches(find);
        var writable = _uiFindMatches.Select(match => match.Control).OfType<TextBox>().Where(box => !box.IsReadOnly).Distinct().ToArray();
        if (writable.Length == 0) { StatusText.Text = "Find works in this view, but it has no directly writable text field matches."; return; }
        var targets = all ? writable : writable.Take(1);
        var changedFields = 0;
        foreach (var box in targets)
        {
            var before = box.Text ?? string.Empty;
            var after = ReplaceIgnoreCase(before, find, replacement);
            if (before == after) continue;
            box.Text = after; changedFields++;
        }
        StatusText.Text = $"Replaced text in {changedFields:N0} visible field(s)";
    }

    private static string ReplaceIgnoreCase(string text, string find, string replacement)
    {
        var result = new System.Text.StringBuilder(text.Length); var start = 0;
        while (true)
        {
            var match = text.IndexOf(find, start, StringComparison.OrdinalIgnoreCase);
            if (match < 0) { result.Append(text, start, text.Length - start); return result.ToString(); }
            result.Append(text, start, match - start); result.Append(replacement); start = match + find.Length;
        }
    }

    private async void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var token = _searchCancellation.Token;
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var document = Current;
        if (!DbcHost.IsVisible || document is null)
        {
            if (query.Length == 0) { _uiFindMatches = []; _uiFindMatchIndex = -1; return; }
            RefreshVisibleUiMatches(query);
            StatusText.Text = $"{_uiFindMatches.Count:N0} visible interface match(es) · Enter/Next moves through them";
            return;
        }
        document.FilterText = query;
        var view = ActiveDbcView;
        if (query.Length == 0)
        {
            if (view.IsFiltered) { view.SetFilteredRows(null); RowEditor.SelectRow(document, -1); }
            StatusText.Text = $"Showing all {document.File.RowCount:N0} records";
            return;
        }
        try
        {
            var stopwatch = Stopwatch.StartNew();
            DesktopCrashLogger.Debug("DBC", "search-start", ("path", document.FullPath), ("query", query), ("rows", document.File.RowCount));
            await Task.Delay(180, token);
            SetBusy($"Searching {document.File.RowCount:N0} records…");
            var decoded = DecodedToggle.IsChecked == true;
            var table = document.File.LogicalTableName;
            var semanticColumns = decoded ? DbcSemanticCatalog.GetColumns(table).Where(index => index >= 0 && index < document.Schema.Columns.Count).ToArray() : [];
            var rows = await Task.Run(() => Enumerable.Range(0, document.File.RowCount).AsParallel().AsOrdered().WithCancellation(token)
                .Where(row => document.File.RowContains(row, query, document.Schema.Columns) || semanticColumns.Any(index =>
                    DbcSemanticCatalog.Get(table, index, document.File, row)?.Format(document.File.GetRaw(row, document.Schema.Columns[index])).Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                .ToArray(), token);
            if (token.IsCancellationRequested || !ReferenceEquals(document, Current) || !ReferenceEquals(view, ActiveDbcView)) return;
            if (!CommitPendingDbcEdits()) return;
            view.SetFilteredRows(rows);
            RowEditor.SelectRow(document, -1);
            StatusText.Text = $"{rows.Length:N0} of {document.File.RowCount:N0} records match “{query}”";
            DesktopCrashLogger.Debug("DBC", "search-success", ("path", document.FullPath), ("query", query), ("matches", rows.Length), ("duration_ms", stopwatch.Elapsed.TotalMilliseconds));
        }
        catch (OperationCanceledException) { DesktopCrashLogger.Debug("DBC", "search-cancelled", ("path", document.FullPath), ("query", query)); }
    }

    private async void OpenM2Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open M2 model", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("M2 models") { Patterns = ["*.m2"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await LoadM2Async(path);
    }

    private async Task LoadM2Async(string path)
    {
        await OpenModelBrowserAsync(Path.GetDirectoryName(Path.GetFullPath(path)), path);
    }

    public void OpenItemWorkbench()
    {
        if (_itemWorkbenchView is null)
        {
            _itemWorkbenchView = new ItemWorkbenchView(_workspaceSession);
            _itemWorkbenchView.SqlStudioRequested += (_, _) => OpenSqlWorkspace();
            _itemWorkbenchView.SqlFavoritesRequested += (_, _) => OpenSqlFavorites();
            _itemWorkbenchView.MpqWorkspaceRequested += (_, _) => OpenMpqMergeWorkspace();
            _itemWorkbenchView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace();
            _itemWorkbenchView.FullSqlEditRequested += async (_, request) => await OpenCompleteSqlRowAsync(request);
            _itemWorkbenchView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
            _itemWorkbenchView.ItemBrowserRequested += (_, _) => OpenItemBrowser();
        }
        OpenFeatureWorkspace(_itemWorkbenchView, "Items & Sets");
    }

    private void OpenItemBrowser()
    {
        if (_itemBrowserView is null)
        {
            _itemBrowserView = new ItemBrowserView(_workspaceSession);
            _itemBrowserView.ItemOpened += (_, row) =>
            {
                if (_itemBrowserView is not { } view) return;
                _itemWorkbenchView!.OpenItemRow(row);
                RemoveFeatureWorkspace(view);
                view.Dispose();
                _itemBrowserView = null;
                OpenItemWorkbench();
            };
        }
        OpenFeatureWorkspace(_itemBrowserView, "Open existing item");
        if (ReferenceEquals(FeatureWorkspaceHost.Child, _itemBrowserView)) _ = _itemBrowserView.InitializeAsync();
    }
    public void OpenItemAcquisition(string? exactIds = null)
    {
        OpenItemWorkbench();
        _itemWorkbenchView!.ActivateAcquisition(exactIds);
    }
    public void OpenCreatureWorkspace()
    {
        if (_creatureWorkspaceView is null)
        {
            _creatureWorkspaceView = new CreatureWorkspaceView(_workspaceSession);
            _creatureWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _creatureWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace();
            _creatureWorkspaceView.MpqWorkspaceRequested += (_, _) => OpenMpqWorkspace();
            _creatureWorkspaceView.PatchEntriesRequested += (_, entries) => OpenPatchBuilderWithEntries(entries);
            _creatureWorkspaceView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        }
        OpenFeatureWorkspace(_creatureWorkspaceView, "Creatures & NPCs");
    }
    public void OpenGameObjectWorkspace()
    {
        if (_gameObjectWorkspaceView is null)
        {
            _gameObjectWorkspaceView = new GameObjectWorkspaceView(_workspaceSession);
            _gameObjectWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _gameObjectWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace();
            _gameObjectWorkspaceView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        }
        OpenFeatureWorkspace(_gameObjectWorkspaceView, "Gameobjects");
    }
    public void OpenQuestWorkspace()
    {
        if (_questWorkspaceView is null)
        {
            _questWorkspaceView = new QuestWorkspaceView(_workspaceSession);
            _questWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _questWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace();
            _questWorkspaceView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        }
        OpenFeatureWorkspace(_questWorkspaceView, "Quests");
    }
    public void OpenBehaviorWorkspace()
    {
        OpenFeatureWorkspace(EnsureWorldDataWorkspace(), "Behaviors & dialogue");
    }
    public void OpenPetWorkspace()
    {
        var view = EnsureWorldDataWorkspace(); view.SelectDomain("pet-level-stats"); OpenFeatureWorkspace(view, "Pets & companions");
    }
    private BehaviorWorkspaceView EnsureWorldDataWorkspace()
    {
        if (_behaviorWorkspaceView is not null) return _behaviorWorkspaceView;
        _behaviorWorkspaceView = new BehaviorWorkspaceView(_workspaceSession);
        _behaviorWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
        _behaviorWorkspaceView.PetCurveRequested += (_, _) => OpenPetLevelCurveWorkspace();
        _behaviorWorkspaceView.PetAbilityGraphRequested += (_, _) => OpenPetAbilityGraphWorkspace();
        _behaviorWorkspaceView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        return _behaviorWorkspaceView;
    }
    public void OpenPetLevelCurveWorkspace()
    {
        if (_petLevelCurveView is null)
        {
            _petLevelCurveView = new PetLevelCurveView(_workspaceSession);
            _petLevelCurveView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _petLevelCurveView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        }
        OpenFeatureWorkspace(_petLevelCurveView, "Pet level curve");
    }
    public void OpenPetAbilityGraphWorkspace()
    {
        if (_petAbilityGraphView is null)
        {
            _petAbilityGraphView = new PetAbilityGraphView(_workspaceSession);
            _petAbilityGraphView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _petAbilityGraphView.ReferenceLookupRequested += (_, request) => _ = OpenReferencePickerAsync(request);
        }
        OpenFeatureWorkspace(_petAbilityGraphView, "Pet talents & abilities");
    }
    public async Task OpenModelBrowserAsync(string? folder = null, string? selectedPath = null)
    {
        var created = _modelBrowserView is null;
        if (created)
        {
            _modelBrowserView = new ModelBrowserView(_workspaceSession.Settings);
            Closed += (_, _) => _modelBrowserView.Dispose();
        }
        OpenFeatureWorkspace(_modelBrowserView!, "Model Browser");
        if (created || folder is not null) await _modelBrowserView!.OpenAsync(folder, selectedPath);
    }
    public void OpenNativeConversionWorkspace()
    {
        if (_nativeConversionWorkspaceView is null)
        {
            _nativeConversionWorkspaceView = new NativeConversionWorkspaceView(_workspaceSession.Settings);
            _nativeConversionWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        OpenFeatureWorkspace(_nativeConversionWorkspaceView, "Modern Asset Conversion");
    }
    public void OpenAddonAudit()
    {
        if (_addonAuditView is null) { _addonAuditView = new AddonAuditView(); _addonAuditView.BackRequested += (_, _) => CloseFeatureWorkspace(); }
        OpenFeatureWorkspace(_addonAuditView, "Addons");
    }
    public async Task OpenToolInventoryAsync()
    {
        if (_toolInventoryView is null) { _toolInventoryView = new ToolInventoryView(); _toolInventoryView.BackRequested += (_, _) => CloseFeatureWorkspace(); }
        OpenFeatureWorkspace(_toolInventoryView, "Tool Inventory"); await _toolInventoryView.ActivateAsync();
    }
    public void OpenCompatibilityLab()
    {
        if (_compatibilityLabView is null)
        {
            _compatibilityLabView = new CompatibilityLabView(_workspaceSession.Settings);
            _compatibilityLabView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        OpenFeatureWorkspace(_compatibilityLabView, "Client & Server File Checks");
    }
    public async Task OpenKnowledgeAsync(string? query = null)
    {
        if (_knowledgeWorkspaceView is null) { _knowledgeWorkspaceView = new KnowledgeWorkspaceView(); _knowledgeWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace(); }
        OpenFeatureWorkspace(_knowledgeWorkspaceView, "Offline Knowledge & Field Reference"); await _knowledgeWorkspaceView.ActivateAsync(query);
    }
    private void OpenEditorWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        ShowTableWorkspace();
        if (Current is not null) ActivateDocument(ActiveDocumentIndex);
        else
        {
            DbcHost.IsVisible = false;
            WelcomePanel.IsVisible = true;
            StartPage.IsVisible = false;
            TableStartPanel.IsVisible = true;
            RefreshShellContext();
        }
    }
    private void OpenLayeredDbcsClick(object? sender, RoutedEventArgs e)
    {
        if (_layeredDbcWorkspaceView is null)
        {
            _layeredDbcWorkspaceView = new LayeredDbcWorkspaceView(_workspaceSession);
            _layeredDbcWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _layeredDbcWorkspaceView.OpenDbcRequested += async (_, path) => { ShowTableWorkspace(); await LoadDbcAsync(path); };
            _layeredDbcWorkspaceView.StageOverridesRequested += (_, paths) => OpenPatchBuilderWithPaths(paths);
        }
        OpenFeatureWorkspace(_layeredDbcWorkspaceView, "DBC Layers & Promotion");
    }
    public void OpenDbdSchemaAudit()
    {
        if (_dbdSchemaAuditView is null)
        {
            _dbdSchemaAuditView = new DbdSchemaAuditView(_workspaceSession);
            _dbdSchemaAuditView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        OpenFeatureWorkspace(_dbdSchemaAuditView, "DBD Schemas & Audit");
    }
    public void OpenCacheTableWorkspace()
    {
        if (_cacheTableWorkspaceView is null)
        {
            _cacheTableWorkspaceView = new CacheTableWorkspaceView(_workspaceSession);
            _cacheTableWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _cacheTableWorkspaceView.SqlStudioRequested += (_, _) => OpenSqlWorkspace();
        }
        OpenFeatureWorkspace(_cacheTableWorkspaceView, "Client Cache Tables");
    }
    public async Task OpenCacheTableAsync(string path)
    {
        OpenCacheTableWorkspace();
        await _cacheTableWorkspaceView!.LoadAsync(path);
    }
    public void OpenProjectWorkspace()
    {
        if (_projectWorkspaceView is null)
        {
            _projectWorkspaceView = new ProjectWorkspaceView(_workspaceSession);
            _projectWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _projectWorkspaceView.ServerSqlRequested += (_, _) => OpenServerSqlWorkspace();
        }
        OpenFeatureWorkspace(_projectWorkspaceView, "Projects & Shared IDs"); _projectWorkspaceView.Activate();
    }
    public void OpenMpqWorkspace()
    {
        if (_mpqWorkspaceView is null)
        {
            _mpqWorkspaceView = new MpqWorkspaceView(_workspaceSession);
            _mpqWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _mpqWorkspaceView.OpenFileRequested += async (_, request) => await OpenArchiveFileAsync(request.Archive, request.Entry);
        }
        OpenFeatureWorkspace(_mpqWorkspaceView, "MPQ Patches & Archives");
    }
    public void OpenMpqMergeWorkspace()
    {
        OpenMpqWorkspace();
        _mpqWorkspaceView!.ActivateMerge();
    }
    private void OpenClientWorkspaceClick(object? sender, RoutedEventArgs e) => OpenClientWorkspace();
    public void OpenClientWorkspace()
    {
        if (_clientWorkspaceView is null)
        {
            _clientWorkspaceView = new ClientWorkspaceView(_workspaceSession);
            _clientWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _clientWorkspaceView.OpenArchiveRequested += async (_, path) => await OpenIndexedArchiveAsync(path);
        }
        OpenFeatureWorkspace(_clientWorkspaceView, "Client Workshop");
    }

    public void OpenMapWorkspace(string? path = null)
    {
        if (_mapWorkspaceView is null) { _mapWorkspaceView = new MapWorkspaceView(_workspaceSession); _mapWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace(); _mapWorkspaceView.OpenDbcRecordRequested += async (_, request) => await OpenDbcRecordAsync(request); }
        OpenFeatureWorkspace(_mapWorkspaceView, "Maps & World"); if (!string.IsNullOrWhiteSpace(path)) _ = _mapWorkspaceView.OpenAsync(path);
    }
    public void OpenLightingWorkspace(uint? lightId = null) { OpenMapWorkspace(); _mapWorkspaceView!.OpenLighting(lightId); }
    private async Task OpenDbcRecordAsync(DbcRecordNavigationRequest request)
    {
        ShowTableWorkspace(); await LoadDbcAsync(request.Path); var document = Current;
        if (document is null || !document.FullPath.Equals(Path.GetFullPath(request.Path), StringComparison.OrdinalIgnoreCase)) return;
        var rows = DbcRecordIdentity.IndexRows(document.File, document.Schema.Columns, document.Schema.KeyStrategy);
        if (!rows.TryGetValue(request.Id, out var row)) { StatusText.Text = $"Opened {Path.GetFileName(request.Path)}, but record {request.Id:N0} is missing."; return; }
        ActiveDbcView.SelectSourceRow(row); StatusText.Text = $"Opened {Path.GetFileName(request.Path)} at exact record {request.Id:N0} · edit normally, then save or stage for MPQ.";
    }
    private async Task OpenMapWorkspaceAsync(string path) { OpenMapWorkspace(); await _mapWorkspaceView!.OpenAsync(path); }
    public void OpenTextureWorkspace(string? path = null)
    {
        if (_textureWorkspaceView is null)
        {
            _textureWorkspaceView = new TextureWorkspaceView(_workspaceSession);
            _textureWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _textureWorkspaceView.ConsumerOpenRequested += async (_, consumerPath) => await OpenTextureConsumerAsync(consumerPath);
            _textureWorkspaceView.AppearanceDbcOpenRequested += async (_, request) => await OpenDbcRecordAsync(request);
            _textureWorkspaceView.AppearanceSqlOpenRequested += async (_, request) => await OpenCompleteSqlRowAsync(request);
        }
        OpenFeatureWorkspace(_textureWorkspaceView, "Texture Lab");
        if (!string.IsNullOrWhiteSpace(path)) _ = _textureWorkspaceView.OpenAsync(path);
    }

    private async Task OpenTextureWorkspaceAsync(string path)
    {
        OpenTextureWorkspace();
        await _textureWorkspaceView!.OpenAsync(path);
    }

    private async Task OpenTextureConsumerAsync(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".m2") { ShowTableWorkspace(); await LoadM2Async(path); return; }
        if (extension is ".adt" or ".wdt") { await OpenMapWorkspaceAsync(path); return; }
        if (extension == ".wmo") { OpenNativeConversionWorkspace(); await _nativeConversionWorkspaceView!.OpenAsync(path); return; }
        await ShowErrorAsync("Unsupported texture consumer", $"Crucible indexed '{extension}', but no same-window viewer route exists for it.");
    }

    private async Task OpenIndexedArchiveAsync(string path)
    {
        OpenMpqWorkspace();
        await _mpqWorkspaceView!.OpenArchiveAsync(path);
    }

    private void OpenPatchBuilderWithPaths(IReadOnlyList<string> paths)
    {
        OpenMpqWorkspace();
        _mpqWorkspaceView!.StagePaths(paths);
    }
    private void OpenPatchBuilderWithEntries(IReadOnlyList<PatchEntry> entries)
    {
        OpenMpqWorkspace();
        _mpqWorkspaceView!.StageEntries(entries);
    }
    private void OpenWorkspaceSetup()
    {
        if (_workspaceSetupView is null)
        {
            _workspaceSetupView = new WorkspaceSetupView(_workspaceSession);
            _workspaceSetupView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        _workspaceSetupView.Activate();
        OpenFeatureWorkspace(_workspaceSetupView, "Workspace Setup");
    }
    internal void OpenServerSqlWorkspace()
    {
        if (_serverSqlWorkspaceView is null)
        {
            _serverSqlWorkspaceView = new ServerSqlWorkspaceView(_workspaceSession);
            _serverSqlWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        OpenFeatureWorkspace(_serverSqlWorkspaceView, "Server & SQL");
        _serverSqlWorkspaceView.Activate();
    }
    public void OpenSqlWorkspace()
    {
        if (_sqlWorkspaceView is null)
        {
            _sqlWorkspaceView = new SqlWorkspaceView(_workspaceSession);
            _sqlWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace();
            _sqlWorkspaceView.ConnectionRequested += (_, _) => OpenServerSqlWorkspace();
            _sqlWorkspaceView.GuidedEditRequested += (_, request) => OpenGuidedSqlRow(request);
            _sqlWorkspaceView.OpenDbcRequested += async (_, path) => { ShowTableWorkspace(); await LoadDbcAsync(path); };
            _sqlWorkspaceView.OpenMpqRequested += async (_, path) => await OpenIndexedArchiveAsync(path);
            _sqlWorkspaceView.KnowledgeRequested += async (_, query) => await OpenKnowledgeAsync(query);
        }
        OpenFeatureWorkspace(_sqlWorkspaceView, "SQL Studio"); _sqlWorkspaceView.Activate();
    }

    public void OpenSqlFavorites()
    {
        OpenSqlWorkspace();
        _sqlWorkspaceView!.ActivateFavorites();
    }

    private async Task OpenCompleteSqlRowAsync(SqlGuidedEditRequest request)
    {
        try
        {
            OpenSqlWorkspace();
            await _sqlWorkspaceView!.OpenExactRowAsync(request.Table, request.Row);
        }
        catch (Exception exception)
        {
            DesktopCrashLogger.Log("Complete SQL row navigation failed", exception);
            await ShowErrorAsync("Could not open complete SQL row", exception.Message);
        }
    }

    private void OpenGuidedSqlRow(SqlGuidedEditRequest request)
    {
        if (request.Table.Equals("item_template", StringComparison.OrdinalIgnoreCase))
        {
            if (_itemWorkbenchView is null) { _itemWorkbenchView = new ItemWorkbenchView(_workspaceSession); _itemWorkbenchView.SqlStudioRequested += (_, _) => OpenSqlWorkspace(); _itemWorkbenchView.SqlFavoritesRequested += (_, _) => OpenSqlFavorites(); _itemWorkbenchView.MpqWorkspaceRequested += (_, _) => OpenMpqMergeWorkspace(); _itemWorkbenchView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace(); _itemWorkbenchView.FullSqlEditRequested += async (_, sqlRequest) => await OpenCompleteSqlRowAsync(sqlRequest); _itemWorkbenchView.ReferenceLookupRequested += (_, lookupRequest) => _ = OpenReferencePickerAsync(lookupRequest); _itemWorkbenchView.ItemBrowserRequested += (_, _) => OpenItemBrowser(); }
            _itemWorkbenchView.OpenItemRow(request.Row); OpenFeatureWorkspace(_itemWorkbenchView, "Items & Sets");
        }
        else if (request.Table.Equals("creature_template", StringComparison.OrdinalIgnoreCase))
        {
            if (_creatureWorkspaceView is null) { _creatureWorkspaceView = new CreatureWorkspaceView(_workspaceSession); _creatureWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace(); _creatureWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace(); _creatureWorkspaceView.MpqWorkspaceRequested += (_, _) => OpenMpqWorkspace(); _creatureWorkspaceView.PatchEntriesRequested += (_, entries) => OpenPatchBuilderWithEntries(entries); _creatureWorkspaceView.ReferenceLookupRequested += (_, lookupRequest) => _ = OpenReferencePickerAsync(lookupRequest); }
            _creatureWorkspaceView.OpenCreatureRow(request.Row); OpenFeatureWorkspace(_creatureWorkspaceView, "Creatures & NPCs");
        }
        else if (request.Table.Equals("gameobject_template", StringComparison.OrdinalIgnoreCase))
        {
            if (_gameObjectWorkspaceView is null) { _gameObjectWorkspaceView = new GameObjectWorkspaceView(_workspaceSession); _gameObjectWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace(); _gameObjectWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace(); _gameObjectWorkspaceView.ReferenceLookupRequested += (_, lookupRequest) => _ = OpenReferencePickerAsync(lookupRequest); }
            _gameObjectWorkspaceView.OpenGameObjectRow(request.Row); OpenFeatureWorkspace(_gameObjectWorkspaceView, "Gameobjects");
        }
        else if (request.Table.Equals("quest_template", StringComparison.OrdinalIgnoreCase))
        {
            if (_questWorkspaceView is null) { _questWorkspaceView = new QuestWorkspaceView(_workspaceSession); _questWorkspaceView.BackRequested += (_, _) => CloseFeatureWorkspace(); _questWorkspaceView.ProjectWorkspaceRequested += (_, _) => OpenProjectWorkspace(); _questWorkspaceView.ReferenceLookupRequested += (_, lookupRequest) => _ = OpenReferencePickerAsync(lookupRequest); }
            _questWorkspaceView.OpenQuestRow(request.Row); OpenFeatureWorkspace(_questWorkspaceView, "Quests");
        }
        else if (BehaviorDomainCatalog.All.Any(domain => domain.TableName.Equals(request.Table, StringComparison.OrdinalIgnoreCase)))
        {
            var view = EnsureWorldDataWorkspace(); view.OpenRow(request.Table, request.Row);
            var title = request.Table.StartsWith("pet_", StringComparison.OrdinalIgnoreCase) || request.Table.Equals("spell_pet_auras", StringComparison.OrdinalIgnoreCase) ? "Pets & companions" : "Behaviors & dialogue";
            OpenFeatureWorkspace(view, title);
        }
    }

    private async Task RestoreWorkspaceSessionAsync()
    {
        try
        {
            StatusText.Text = "Restoring the saved Crucible workspace…";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var saved = (_workspaceSession.Settings.SavedWorkspaces ?? []).FirstOrDefault(profile =>
                profile.Name.Equals(_workspaceSession.Settings.WorkspaceName, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(profile.RootPath));
            saved ??= CrucibleWorkspaceLayoutService.LoadAllProfiles().FirstOrDefault(profile =>
                profile.Name.Equals(_workspaceSession.Settings.WorkspaceName, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(profile.RootPath));
            if (saved is not null)
            {
                await _workspaceSession.ConfigureWorkspaceAsync(saved, timeout.Token);
            }
            else await _workspaceSession.DetectServerAndConnectAsync(_workspaceSession.Settings.ServerRootPath, timeout.Token);
            StatusText.Text = $"Server ready · {_workspaceSession.Server?.CoreFamily} · {_workspaceSession.DatabaseCapabilities?.Database} · MySQL {_workspaceSession.DatabaseCapabilities?.ServerVersion} · {_workspaceSession.DatabaseTransportDescription}";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Saved server workspace is currently unavailable: {exception.Message}";
        }
    }

    public void OpenAssetComparison(string? libraryRoot = null)
    {
        if (_assetComparisonView is null)
        {
            _assetComparisonView = new AssetComparisonView(_workspaceSession);
            _assetComparisonView.BackRequested += (_, _) => CloseFeatureWorkspace();
        }
        _assetComparisonView.Activate(libraryRoot);
        OpenFeatureWorkspace(_assetComparisonView, "Asset Comparison");
        Dispatcher.UIThread.Post(() => _assetComparisonView.Focus(), DispatcherPriority.Input);
        DesktopCrashLogger.Debug("UI", "asset-workspace-opened", ("library", libraryRoot));
    }

    private void OpenFeatureWorkspace(Control workspace, string title)
    {
        if (!CommitPendingDbcEdits()) return;
        // A tool opened from the list, a menu or Find a command keeps the name it has there.
        if (_openingCommand is { } command && command.StartsWith("workspace.", StringComparison.Ordinal)) title = WorkspaceNavigation.Label(command);
        var id = _workspacePages.FirstOrDefault(pair => ReferenceEquals(pair.Value.View, workspace)).Key;
        id ??= $"editor-{_nextWorkspacePageId++}";
        _workspacePages[id] = new(workspace, title, _openingCommand ?? _workspacePages.GetValueOrDefault(id)?.Command);
        _workspaceTabs.Open(id, title);
        ShowSelectedWorkspace();
        DesktopCrashLogger.Debug("UI", "feature-workspace-opened", ("title", title), ("view", workspace.GetType().Name));
    }

    private void CloseFeatureWorkspace()
    {
        if (!CommitPendingDbcEdits()) return;
        _workspaceTabs.Back();
        ShowSelectedWorkspace();
    }

    private void ShowTableWorkspace(bool selectTables = true)
    {
        if (selectTables) _workspaceTabs.Select("tables");
        _featureTitle = string.Empty;
        _assetComparisonView?.Suspend();
        FeatureWorkspaceHost.IsVisible = false;
        FeatureWorkspaceHost.Child = null;
        FeatureToolbarHost.Child = null;
        FeatureToolbarHost.IsVisible = false;
        _editorPaneLayoutMenu.IsEnabled = false;
        _editorPaneLayoutMenu.IsVisible = false;
        MainHeader.IsVisible = EditorWorkspace.IsVisible = true;
        DetachPageStatus();
        ToolBrowser.SelectCommand("workspace.dbc");
        RefreshShellContext();
        Title = "WoW Crucible — Data tables";
    }

    private static void SuppressLegacyFeatureNavigation(Control workspace)
    {
        foreach (var (control, parent, wrapper) in WalkWorkspaceControls(workspace))
        {
            if (control is not Button { Content: string label } button || label is not ("← Editor" or "← DBC editor" or "← DBC table" or "← Pets" or "← Back")) continue;
            button.IsVisible = false;
            if (parent is null) continue;
            var title = WalkWorkspaceControls(parent)
                .Select(entry => entry.Control)
                .OfType<TextBlock>()
                .FirstOrDefault(text => text.FontSize >= 16);
            if (title is not null) title.IsVisible = false;
            if (WalkWorkspaceControls(parent).Skip(1).All(entry => !entry.Control.IsVisible))
            {
                parent.IsVisible = false;
                if (wrapper is Border or ContentControl) wrapper.IsVisible = false;
            }
        }
    }

    private static IEnumerable<(Control Control, Control? Parent, Control? Wrapper)> WalkWorkspaceControls(Control root, bool includeItems = false)
    {
        var stack = new Stack<(Control Control, Control? Parent, Control? Wrapper)>();
        stack.Push((root, null, null));
        while (stack.TryPop(out var current))
        {
            yield return current;
            var children = current.Control switch
            {
                Panel panel => panel.Children.OfType<Control>(),
                ItemsControl items when includeItems => items.Items.OfType<Control>(),
                Border { Child: Control child } => [child],
                ContentControl { Content: Control child } => [child],
                _ => []
            };
            foreach (var child in children.Reverse())
                stack.Push((child, current.Control, current.Parent));
        }
    }
    private async void OpenCliGuideClick(object? sender, RoutedEventArgs e)
    {
        // The reference is embedded in the exe, so it is always the one that matches this build.
        await using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("WoWCrucible.Desktop.docs.CLI-REFERENCE.md");
        var text = stream is null
            ? "The CLI reference is missing from this build. Run \"WoW Crucible.exe\" --help or \"WoW Crucible.exe\" <group> --help for the built-in command map."
            : await new StreamReader(stream).ReadToEndAsync();
        var back = new Button { Content = "← Editor", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        back.Click += (_, _) => CloseFeatureWorkspace();
        var view = new UserControl
        {
            Content = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = new Thickness(16),
                Children =
                {
                    back,
                    WithGridRow(new TextBlock { Text = "Every command of \"WoW Crucible.exe\" when it is run with a command. The same text is docs\\CLI-REFERENCE.md in the repository.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10) }, 1),
                    WithGridRow(new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Classes = { "code" } }, 2)
                }
            }
        };
        OpenFeatureWorkspace(view, "Command-line guide");
    }

    private static T WithGridRow<T>(T control, int row) where T : Control { Grid.SetRow(control, row); return control; }

    private void DbcScrollChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingScrollbars) return;
        DbcView.SetScrollOffsets(HorizontalDbcScroll.Value, VerticalDbcScroll.Value);
    }

    private void SyncScrollbars()
    {
        _syncingScrollbars = true;
        VerticalDbcScroll.Maximum = DbcView.VerticalMaximum;
        HorizontalDbcScroll.Maximum = DbcView.HorizontalMaximum;
        VerticalDbcScroll.ViewportSize = Math.Max(1, DbcView.Bounds.Height - 32);
        HorizontalDbcScroll.ViewportSize = Math.Max(1, DbcView.HorizontalViewportSize);
        VerticalDbcScroll.Value = Math.Min(DbcView.VerticalOffset, VerticalDbcScroll.Maximum);
        HorizontalDbcScroll.Value = Math.Min(DbcView.HorizontalOffset, HorizontalDbcScroll.Maximum);
        _syncingScrollbars = false;
    }

    private void SecondaryDbcScrollChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingScrollbars) return;
        SecondaryDbcView.SetScrollOffsets(SecondaryHorizontalDbcScroll.Value, SecondaryVerticalDbcScroll.Value);
    }

    private void SyncSecondaryScrollbars()
    {
        _syncingScrollbars = true;
        SecondaryVerticalDbcScroll.Maximum = SecondaryDbcView.VerticalMaximum;
        SecondaryHorizontalDbcScroll.Maximum = SecondaryDbcView.HorizontalMaximum;
        SecondaryVerticalDbcScroll.ViewportSize = Math.Max(1, SecondaryDbcView.Bounds.Height - 32);
        SecondaryHorizontalDbcScroll.ViewportSize = Math.Max(1, SecondaryDbcView.HorizontalViewportSize);
        SecondaryVerticalDbcScroll.Value = Math.Min(SecondaryDbcView.VerticalOffset, SecondaryVerticalDbcScroll.Maximum);
        SecondaryHorizontalDbcScroll.Value = Math.Min(SecondaryDbcView.HorizontalOffset, SecondaryHorizontalDbcScroll.Maximum);
        _syncingScrollbars = false;
    }

    private void OpenCommandPaletteClick(object? sender, RoutedEventArgs e) => OpenCommandPalette();
    private void CloseCommandPaletteClick(object? sender, RoutedEventArgs e) => CloseCommandPalette();

    public void OpenCommandPalette(string? query = null)
    {
        if (DialogOverlayHost.IsVisible) return;
        if (query is not null) CommandPaletteSearch.Text = query;
        CommandPaletteHost.IsVisible = true;
        RefreshCommandPalette();
        Dispatcher.UIThread.Post(() => { CommandPaletteSearch.Focus(); CommandPaletteSearch.SelectAll(); }, DispatcherPriority.Input);
        DesktopCrashLogger.Debug("UI", "command-palette-opened", ("workspace", _featureTitle.Length == 0 ? "DBC tables" : _featureTitle), ("query", CommandPaletteSearch.Text), ("matches", _commandMatches.Count));
    }

    private async Task ExecuteRuntimeCommandAsync(string command)
    {
        try
        {
            if (command.Equals("ui.commands", StringComparison.Ordinal))
            {
                OpenCommandPalette();
                return;
            }
            if (!_commandRoutes.TryGetValue(command, out var route))
                throw new InvalidOperationException($"The application menu command '{command}' has no route.");
            _openingCommand = command;
            try { await route(); }
            finally { _openingCommand = null; }
        }
        catch (Exception exception)
        {
            DesktopCrashLogger.Log($"Application menu command failed: {command}", exception);
            await ShowErrorAsync("Could not open that Crucible workspace", exception.Message);
        }
    }

    private void CloseCommandPalette()
    {
        if (!CommandPaletteHost.IsVisible) return;
        CommandPaletteHost.IsVisible = false;
        DesktopCrashLogger.Debug("UI", "command-palette-closed", ("query", CommandPaletteSearch.Text), ("matches", _commandMatches.Count));
    }

    private void RefreshCommandPalette()
    {
        _commandMatches = CrucibleCommandCatalog.Search(CommandPaletteSearch.Text, 60);
        CommandPaletteResults.ItemsSource = _commandMatches;
        CommandPaletteResults.SelectedIndex = _commandMatches.Count > 0 ? 0 : -1;
        CommandPaletteEmptyText.IsVisible = _commandMatches.Count == 0;
        CommandPaletteStatus.Text = $"{_commandMatches.Count:N0} match(es) · {CrucibleCommandCatalog.All.Count:N0} native command(s)";
    }

    private static Control BuildCommandPaletteRow(CrucibleCommandDescriptor command)
    {
        var title = new TextBlock { Text = command.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var category = new TextBlock { Text = command.Category.ToUpperInvariant(), Foreground = UiTheme.Accent, FontSize = UiTheme.FontCaption, FontWeight = FontWeight.Bold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var description = new TextBlock { Text = command.Description, TextWrapping = TextWrapping.Wrap, Foreground = UiTheme.TextMuted, FontSize = UiTheme.FontCaption, Margin = new Thickness(0, 3, 8, 0) };
        var shortcut = new TextBlock { Text = command.Shortcut ?? string.Empty, Foreground = UiTheme.TextMuted, FontSize = UiTheme.FontCaption, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(category, 1); Grid.SetRow(description, 1); Grid.SetColumn(shortcut, 1); Grid.SetRow(shortcut, 1);
        return new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 10, Margin = new Thickness(4, 5), Children = { title, category, description, shortcut } };
    }

    private IReadOnlyDictionary<string, Func<Task>> BuildCommandRoutes()
    {
        Func<Task> Done(Action action) => () => { action(); return Task.CompletedTask; };
        // Every tool opens under the name it has in the tool list, however it is opened.
        return Routes().ToDictionary(route => route.Key, route => !route.Key.StartsWith("workspace.", StringComparison.Ordinal) ? route.Value : async () =>
        {
            var outer = _openingCommand;
            _openingCommand ??= route.Key;
            try { await route.Value(); }
            finally { _openingCommand = outer; }
        }, StringComparer.Ordinal);

        Dictionary<string, Func<Task>> Routes() => new(StringComparer.Ordinal)
        {
            ["workspace.setup"] = Done(OpenWorkspaceSetup),
            ["workspace.dbc"] = Done(() => OpenEditorWorkspaceClick(null, new RoutedEventArgs())),
            ["workspace.dbc-layers"] = Done(() => OpenLayeredDbcsClick(null, new RoutedEventArgs())),
            ["workspace.dbd"] = Done(OpenDbdSchemaAudit),
            ["workspace.cache"] = Done(OpenCacheTableWorkspace),
            ["workspace.projects"] = Done(OpenProjectWorkspace),
            ["workspace.class-studio"] = Done(OpenClassStudio),
            ["workspace.items"] = Done(OpenItemWorkbench),
            ["workspace.item-acquisition"] = Done(() => OpenItemAcquisition()),
            ["workspace.creatures"] = Done(OpenCreatureWorkspace),
            ["workspace.gameobjects"] = Done(OpenGameObjectWorkspace),
            ["workspace.quests"] = Done(OpenQuestWorkspace),
            ["workspace.pets"] = Done(OpenPetWorkspace),
            ["workspace.behaviors"] = Done(OpenBehaviorWorkspace),
            ["workspace.mpq"] = Done(OpenMpqWorkspace),
            ["workspace.mpq-merge"] = Done(OpenMpqMergeWorkspace),
            ["workspace.client"] = Done(() => OpenClientWorkspaceClick(null, new RoutedEventArgs())),
            ["workspace.maps"] = Done(() => OpenMapWorkspace()),
            ["workspace.lighting"] = Done(() => OpenLightingWorkspace()),
            ["workspace.textures"] = Done(() => OpenTextureWorkspace()),
            ["workspace.assets"] = Done(() => OpenAssetComparison()),
            ["workspace.models"] = async () => await OpenModelBrowserAsync(),
            ["workspace.conversion"] = Done(OpenNativeConversionWorkspace),
            ["workspace.compatibility-lab"] = Done(OpenCompatibilityLab),
            ["workspace.knowledge"] = () => OpenKnowledgeAsync(_knowledgeContext),
            ["workspace.tools"] = OpenToolInventoryAsync,
            ["workspace.addons"] = Done(OpenAddonAudit),
            ["workspace.server"] = Done(OpenServerSqlWorkspace),
            ["workspace.sql"] = Done(OpenSqlWorkspace),
            ["workspace.sql-favorites"] = Done(OpenSqlFavorites),
            ["workspace.cli-guide"] = Done(() => OpenCliGuideClick(null, new RoutedEventArgs())),
            ["action.open-dbc"] = Done(() => OpenDbcClick(null, new RoutedEventArgs())),
            ["action.open-file"] = () => OpenGameFilesAsync(),
            ["action.open-m2"] = Done(() => OpenM2Click(null, new RoutedEventArgs())),
            ["action.save"] = () => SaveVisibleTableAsync(false),
            ["action.save-as"] = () => SaveVisibleTableAsync(true),
            ["action.export-rows"] = Done(() => OpenDbcExportClick(null, new RoutedEventArgs())),
            ["action.import-rows"] = Done(() => OpenDbcImportClick(null, new RoutedEventArgs())),
            ["action.dbc-staging"] = Done(() => OpenDbcStagingClick(null, new RoutedEventArgs())),
            ["action.spell"] = Done(() => OpenSpellWorkspaceClick(null, new RoutedEventArgs())),
            ["action.logs"] = Done(DesktopCrashLogger.OpenDirectory),
            ["action.devbug"] = Done(() => DevbugModeToggle.IsChecked = DevbugModeToggle.IsChecked != true),
            ["action.back"] = Done(CloseFeatureWorkspace)
        };
    }

    private async Task ExecuteSelectedCommandAsync()
    {
        if (CommandPaletteResults.SelectedItem is not CrucibleCommandMatch match) return;
        CloseCommandPalette();
        await ExecuteRuntimeCommandAsync(match.Command.Id);
    }

    private async Task SaveVisibleTableAsync(bool saveAs)
    {
        if (FeatureWorkspaceHost.IsVisible || WelcomePanel.IsVisible)
        {
            await ShowErrorAsync("No active data table", "This command saves a DBC / DB2 table. Select Data tables first. Other editors have their own save, export and apply actions.");
            return;
        }
        await SaveCurrentAsync(saveAs);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _savingDbc || DialogOverlayHost.IsVisible) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.F or Key.H)
        {
            OpenFindReplace(e.Key == Key.H);
            e.Handled = true; return;
        }
        if (FindReplaceBar.IsVisible && e.Key == Key.Escape && (SearchBox.IsFocused || ReplaceBox.IsFocused))
        {
            ClearFilter();
            CloseFindReplace(); e.Handled = true; return;
        }
        if (FindReplaceBar.IsVisible && e.Key == Key.Enter && (SearchBox.IsFocused || ReplaceBox.IsFocused) && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _ = NavigateFindAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true; return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.K)
        {
            if (CommandPaletteHost.IsVisible) CloseCommandPalette(); else OpenCommandPalette();
            e.Handled = true; return;
        }
        if (e.Key == Key.F1) { _ = OpenKnowledgeAsync(_knowledgeContext); e.Handled = true; return; }
        if (CommandPaletteHost.IsVisible)
        {
            if (e.Key == Key.Escape) CloseCommandPalette();
            else if (e.Key == Key.Enter) _ = ExecuteSelectedCommandAsync();
            else if (e.Key == Key.Down && _commandMatches.Count > 0) CommandPaletteResults.SelectedIndex = Math.Min(_commandMatches.Count - 1, CommandPaletteResults.SelectedIndex + 1);
            else if (e.Key == Key.Up && _commandMatches.Count > 0) CommandPaletteResults.SelectedIndex = Math.Max(0, CommandPaletteResults.SelectedIndex - 1);
            else return;
            e.Handled = true; return;
        }
        if (e.Key == Key.F6) { ToggleEditorFocus(); e.Handled = true; return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Tab)
        {
            var tabs = _workspaceTabs.Tabs;
            var current = tabs.ToList().FindIndex(tab => tab.Id == _workspaceTabs.SelectedId);
            var delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
            SelectWorkspaceTab(tabs[(current + delta + tabs.Count) % tabs.Count].Id);
            e.Handled = true; return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key == Key.Left) { CloseFeatureWorkspace(); e.Handled = true; return; }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (e.Key == Key.W && FeatureWorkspaceHost.IsVisible) _ = CloseWorkspaceTabAsync(_workspaceTabs.SelectedId);
        else if (e.Key == Key.O) _ = OpenGameFilesAsync();
        else if (!FeatureWorkspaceHost.IsVisible && !WelcomePanel.IsVisible)
        {
            if (e.Key == Key.Z) Undo();
            else if (e.Key == Key.Y) Redo();
            else if (e.Key == Key.S) _ = SaveCurrentAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            else if (e.Key == Key.W) _ = CloseCurrentDocumentAsync();
            else return;
        }
        else return;
        e.Handled = true;
    }

    private async void WindowClosing(object? sender, WindowClosingEventArgs e)
    {
        SavePlacement();
        if (_closingApproved) return;
        if (_closingPromptActive) { e.Cancel = true; return; }
        if (_savingDbc || !CommitPendingDbcEdits()) { e.Cancel = true; return; }
        var dirty = _documents.Where(document => document.File.IsDirty).ToArray();
        // Class Studio drafts save after every change, so only DBC documents can have unsaved work.
        if (dirty.Length == 0) return;
        e.Cancel = true;
        _closingPromptActive = true;
        try
        {
            var choice = dirty.Length == 0 ? SaveChoice.Discard : await PromptSaveAsync($"{dirty.Length:N0} modified DBC file(s)");
            if (choice == SaveChoice.Cancel) return;
            if (choice == SaveChoice.Save)
            {
                if (!await EnsureBackupChoiceAsync()) return;
                foreach (var document in dirty)
                {
                    try { await Task.Run(document.Save); }
                    catch (Exception exception) { DesktopCrashLogger.Log("Shutdown DBC save failed", exception); await ShowErrorAsync("Could not save all DBCs", exception.Message); return; }
                }
            }
            _closingApproved = true;
            Close();
        }
        finally { _closingPromptActive = false; }
    }

    private async Task<int?> PromptCloneCountAsync()
    {
        var input = new NumericUpDown { Minimum = 2, Maximum = 100_000, Value = 100, Increment = 1, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        var completion = new TaskCompletionSource<int?>();
        var cancel = new Button { Content = "Cancel" }; var create = new Button { Content = "Create clones", Classes = { "accent" } };
        cancel.Click += (_, _) => CompleteInlineDialog(completion, null); create.Click += (_, _) => CompleteInlineDialog(completion, (int?)input.Value);
        ShowInlineDialog(new StackPanel { Spacing = 14, Children = { new TextBlock { Text = "Number of copies", FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold }, input, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { cancel, create } } } });
        return await completion.Task;
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var completion = new TaskCompletionSource<bool>();
        var no = new Button { Content = "Cancel" }; var yes = new Button { Content = "Continue", Classes = { "accent" } };
        no.Click += (_, _) => CompleteInlineDialog(completion, false); yes.Click += (_, _) => CompleteInlineDialog(completion, true);
        ShowInlineDialog(new StackPanel { Spacing = 15, Children = { new TextBlock { Text = title, FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } } } });
        return await completion.Task;
    }

    private async Task<bool> EnsureBackupChoiceAsync()
    {
        if (_workspaceSession.Settings.BackupChoiceRemembered || _backupChoiceMadeThisSession) return true;
        var completion = new TaskCompletionSource<bool>();
        var remember = new CheckBox { Content = "Remember this choice" };
        var no = new Button { Content = "Edit without backups" };
        var yes = new Button { Content = "Keep backups", Classes = { "accent" } };
        void Complete(bool enabled)
        {
            _workspaceSession.Settings.BackupsEnabled = enabled;
            _backupChoiceMadeThisSession = true;
            if (remember.IsChecked == true)
            {
                _workspaceSession.Settings.BackupChoiceRemembered = true;
                _workspaceSession.Settings.Save();
            }
            CrucibleBackupService.Configure(_workspaceSession.Settings.BackupRootPath, enabled, Math.Clamp(_workspaceSession.Settings.BackupRetentionPerSource, 1, 100), (long)Math.Clamp(_workspaceSession.Settings.BackupStorageLimitGiB, 1, 1024) * 1024 * 1024 * 1024);
            CompleteInlineDialog(completion, true);
        }
        no.Click += (_, _) => Complete(false); yes.Click += (_, _) => Complete(true);
        ShowInlineDialog(new StackPanel
        {
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = "Safety backups", FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Would you like Crucible to make a safety backup before it replaces an existing file? Backups are stored in the visible Backups folder beside WoWCrucible.exe, have per-file retention and a total storage ceiling, and can be disabled or moved later in Workspace settings.", TextWrapping = TextWrapping.Wrap },
                remember,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } }
            }
        });
        return await completion.Task;
    }

    private async Task<SaveChoice> PromptSaveAsync(string name)
    {
        var completion = new TaskCompletionSource<SaveChoice>();
        var cancel = new Button { Content = "Cancel" }; var discard = new Button { Content = "Discard" }; var save = new Button { Content = "Save", Classes = { "accent" } };
        cancel.Click += (_, _) => CompleteInlineDialog(completion, SaveChoice.Cancel); discard.Click += (_, _) => CompleteInlineDialog(completion, SaveChoice.Discard); save.Click += (_, _) => CompleteInlineDialog(completion, SaveChoice.Save);
        ShowInlineDialog(new StackPanel { Spacing = 15, Children = { new TextBlock { Text = "Unsaved changes", FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = $"Save changes to {name} before continuing?", TextWrapping = TextWrapping.Wrap }, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { cancel, discard, save } } } });
        return await completion.Task;
    }

    private void SetBusy(string message) => StatusText.Text = message;

    private async Task ShowErrorAsync(string title, string message)
    {
        var completion = new TaskCompletionSource<bool>();
        var close = new Button { Content = "Close", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        close.Click += (_, _) => CompleteInlineDialog(completion, true);
        ShowInlineDialog(new StackPanel { Spacing = 14, Children = { new TextBlock { Text = title, FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, close } });
        await completion.Task;
    }

    private void ShowInlineDialog(Control content)
    {
        DialogContent.Content = content;
        DialogOverlayHost.IsVisible = true;
        Dispatcher.UIThread.Post(() => content.Focus(), DispatcherPriority.Input);
    }

    private void CompleteInlineDialog<T>(TaskCompletionSource<T> completion, T value)
    {
        if (!completion.TrySetResult(value)) return;
        DialogOverlayHost.IsVisible = false;
        DialogContent.Content = null;
    }

    private enum SaveChoice { Cancel, Discard, Save }
}
