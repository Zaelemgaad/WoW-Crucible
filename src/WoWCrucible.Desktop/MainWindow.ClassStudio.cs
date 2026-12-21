using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WoWCrucible.Core;
using WoWCrucible.Desktop.Controls;

namespace WoWCrucible.Desktop;

public partial class MainWindow
{
    private ClassStudioView? _classStudio;

    internal void OpenClassStudio()
    {
        // Drafts live in Config\ClassStudio; the first open brings along the earlier web Class Studio's drafts.
        _classStudio ??= new ClassStudioView(new ClassStudioSession(ClassDesignStore.Default, Path.Combine(CruciblePaths.SettingsDirectory, "class-studio.json")),
            _workspaceSession, PickClassStudioFolderAsync, PickClassStudioFileAsync, PickClassStudioSaveAsync, OpenClientLibraryAsync);
        OpenFeatureWorkspace(_classStudio, "Classes & talents");
    }

    private CancellationTokenSource? _libraryImport;
    private bool _offeringLibrary;

    private string? LinkedClient() => string.IsNullOrWhiteSpace(_workspaceSession.Settings.ClientDataPath)
        ? new ClassStudioArtwork(ClassDesignStore.Default).Selected : _workspaceSession.Settings.ClientDataPath;

    private void OfferClientLibrary() => Dispatcher.UIThread.Post(async () =>
    {
        if (!IsVisible || _offeringLibrary || DialogOverlayHost.IsVisible || LinkedClient() is not { Length: > 0 } root) return;
        var library = new ClientCreationLibrary(root, ClassDesignStore.Default);
        if (library.Ready && _classStudio is not null)
            await _classStudio.UseLibraryAsync(library);
        else if (library.ShouldAsk && Directory.Exists(Path.Combine(library.Root, "Data")))
            await ChooseLibraryAsync(library);
    }, DispatcherPriority.Background);

    private async Task OpenClientLibraryAsync()
    {
        var root = LinkedClient() ?? await PickClassStudioFolderAsync("Choose the client folder");
        if (string.IsNullOrWhiteSpace(root)) return;
        await ChooseLibraryAsync(new ClientCreationLibrary(root, ClassDesignStore.Default));
    }

    private async Task ChooseLibraryAsync(ClientCreationLibrary library)
    {
        if (_offeringLibrary || DialogOverlayHost.IsVisible) return;
        _offeringLibrary = true;
        try
        {
            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = library.Ready ? "Client library" : "Import game data into Crucible?",
                FontSize = UiTheme.FontTitle, FontWeight = FontWeight.SemiBold });
            panel.Children.Add(new TextBlock { Text = library.Root, TextWrapping = TextWrapping.Wrap });
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = library.Ready
                ? "Open a local table or import missing data. Existing edits will be kept."
                : "Save classes, talents, spells, items and icons beside Crucible for offline editing? Your client files stay untouched. You can also import just the tables and load icons as needed." };
            panel.Children.Add(message);
            var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            panel.Children.Add(buttons);
            void ActionButton(string label, string value, bool accent = false)
            {
                var button = new Button { Content = label };
                if (accent) button.Classes.Add("accent");
                button.Click += (_, _) => CompleteInlineDialog(answer, value);
                buttons.Children.Add(button);
            }
            if (library.Ready)
            {
                foreach (var name in new[] { "ChrClasses", "Talent", "Spell", "Item", "ItemDisplayInfo" })
                    ActionButton(name, name);
                ActionButton("All tables", "browse");
            }
            ActionButton(library.Ready ? "Close" : "No thanks", "skip");
            if (!library.Ready) ActionButton("Tables only", "tables");
            ActionButton(library.Ready ? "Import missing data" : "Import everything", "full", true);
            ShowInlineDialog(panel);
            var choice = await answer.Task;
            if (choice == "skip") { library.Decline(); return; }
            if (choice == "browse") { await OpenGameFilesAsync(true, library.DirectoryPath); return; }
            if (choice is not ("full" or "tables"))
            {
                if (CommitPendingDbcEdits()) { ShowTableWorkspace(); await LoadDbcAsync(Path.Combine(library.DirectoryPath, choice + ".dbc")); }
                return;
            }

            using var cancel = new CancellationTokenSource();
            _libraryImport = cancel;
            var stop = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right };
            stop.Click += (_, _) => { cancel.Cancel(); stop.IsEnabled = false; };
            var progress = new Progress<string>(text => message.Text = text);
            buttons.Children.Clear();
            buttons.Children.Add(stop);
            message.Text = "Reading client archives...";
            ShowInlineDialog(panel);
            CreationImportResult result;
            try
            {
                result = await Task.Run(() => library.Import(choice == "full", progress, cancel.Token));
            }
            finally
            {
                _libraryImport = null;
                DialogOverlayHost.IsVisible = false;
                DialogContent.Content = null;
            }
            if (!IsVisible) return;
            if (_classStudio is not null) await _classStudio.UseLibraryAsync(library);
            StatusText.Text = $"Imported {result.Tables} tables and {result.Icons:N0} icons. Open Client library in Classes & talents." +
                (result.Report is null ? "" : $" {result.Missing:N0} icons unavailable. Details in {result.Report}");
        }
        catch (OperationCanceledException) { StatusText.Text = "Import stopped. Completed files can be reused."; }
        catch (Exception error)
        {
            DesktopCrashLogger.Debug("LIBRARY", "import-failed", ("error", error.ToString()));
            if (IsVisible) await ShowErrorAsync("Client library import failed", error.Message);
        }
        finally { _offeringLibrary = false; }
    }

    private async Task<string?> PickClassStudioFolderAsync(string title)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickClassStudioFileAsync(string title)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Class designs and talent files") { Patterns = ["*.json"] }, FilePickerFileTypes.All]
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickClassStudioSaveAsync(string title, string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName, ShowOverwritePrompt = true, DefaultExtension = "json" });
        return file?.TryGetLocalPath();
    }
}
