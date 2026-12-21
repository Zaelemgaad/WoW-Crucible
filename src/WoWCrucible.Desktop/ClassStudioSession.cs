using Avalonia.Media.Imaging;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop;

/// <summary>
/// Everything Class Studio keeps between edits: the drafts on disk (saved after every change, so work is never lost),
/// one undo history per draft, the game data folder used for spell names and checks, and
/// the talent icons.
/// </summary>
internal sealed class ClassStudioSession
{
    private readonly Dictionary<string, ClassDesignHistory> _histories = [];
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
    public ClassStudioArtwork Artwork { get; }
    private string? _iconRoot;
    private Task<IReadOnlyList<string>>? _availableIcons;

    public Task<IReadOnlyList<string>> AvailableIconsAsync() => _availableIcons ??= _iconRoot is { } root
        ? Task.Run(() => Artwork.Available(root)) : Task.FromResult<IReadOnlyList<string>>([]);
    public ClassDesignStore Store { get; }
    public List<string> Problems { get; } = [];
    public ClassDataLibrary? Library { get; private set; }
    public string? LibraryError { get; private set; }
    public event EventHandler? DesignsChanged;
    public event EventHandler<ClassDesign>? DesignSaved;

    public ClassStudioSession(ClassDesignStore store, string? webWorkspace = null)
    {
        Store = store;
        Artwork = new(store);
        _iconRoot = Artwork.Selected;
        var migrated = Path.Combine(store.Directory, "web-drafts.imported");
        var firstOpen = !File.Exists(migrated) && (!Directory.Exists(store.Directory) ||
            !Directory.EnumerateFiles(store.Directory, "*.json").Any());
        foreach (var design in store.LoadAll(Problems)) Track(design);
        // The first time, drafts of the earlier web Class Studio come along.
        if (webWorkspace is not null && File.Exists(webWorkspace) && !File.Exists(migrated))
        {
            if (firstOpen)
                foreach (var design in ClassDesignImport.FromWebWorkspace(webWorkspace, Problems)) Add(design);
            Directory.CreateDirectory(store.Directory);
            File.WriteAllText(migrated, Path.GetFileName(webWorkspace));
        }
    }

    public IEnumerable<ClassDesign> Designs => _histories.Values.Select(history => history.Design)
        .OrderBy(design => design.Name, StringComparer.CurrentCultureIgnoreCase);

    public ClassDesignHistory History(ClassDesign design) => _histories.Values.First(history => ReferenceEquals(history.Design, design) || history.Design.Id == design.Id);
    public ClassDesignHistory? History(string id) => _histories.GetValueOrDefault(id);

    public ClassDesign Add(ClassDesign design)
    {
        design.Normalize();
        Track(design);
        Store.Save(design);
        DesignsChanged?.Invoke(this, EventArgs.Empty);
        return design;
    }

    public void Delete(ClassDesign design)
    {
        _histories.Remove(design.Id);
        Store.Delete(design);
        DesignsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Track(ClassDesign design)
    {
        var history = new ClassDesignHistory(design);
        history.Changed += (_, _) => { Store.Save(history.Design); DesignSaved?.Invoke(this, history.Design); };
        _histories[design.Id] = history;
    }

    /// <summary>Reads the class tables of a DBC folder for spell names, starting points and checks.</summary>
    public async Task LoadLibraryAsync(string? path)
    {
        Library = null; LibraryError = null;
        if (string.IsNullOrWhiteSpace(path)) { LibraryError = "No game data folder is chosen."; return; }
        try { Library = await Task.Run(() => ClassDataLibrary.Load(path)); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { LibraryError = error.Message; }
    }

    public void ReloadIcons(string root)
    {
        _iconRoot = root;
        _icons.Clear();
        _availableIcons = null;
    }

    public Bitmap? Icon(string? name)
    {
        if (_iconRoot is null || string.IsNullOrWhiteSpace(name) || !ClassStudioArtwork.Valid(name)) return null;
        if (_icons.TryGetValue(name, out var cached)) return cached;
        var path = Artwork.FileOf(_iconRoot, name);
        if (!File.Exists(path)) return _icons[name] = null;
        try
        {
            using var stream = File.OpenRead(path);
            return _icons[name] = new Bitmap(stream);
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException)
        {
            Problems.Add($"{name}: {error.Message}");
            return _icons[name] = null;
        }
    }

    public string SpellName(uint id) => Library?.Spells.GetValueOrDefault(id) is { } spell ? spell.Name + (spell.Rank.Length > 0 ? $" ({spell.Rank})" : "") : string.Empty;
}
