using Avalonia.Platform.Storage;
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
            _workspaceSession, PickClassStudioFolderAsync, PickClassStudioFileAsync, PickClassStudioSaveAsync);
        OpenFeatureWorkspace(_classStudio, "Classes & talents");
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
