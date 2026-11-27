using System.Reflection;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop;

/// <summary>
/// Everything Class Studio keeps between edits: the drafts on disk (saved after every change, so work is never lost),
/// one undo history per draft, the game data folder used for spell names and checks, the bundled Wrath reference and
/// the talent icons.
/// </summary>
internal sealed class ClassStudioSession
{
    private const string AssetRoot = "avares://WoWCrucible.Desktop/ClassStudio/";
    private readonly Dictionary<string, ClassDesignHistory> _histories = [];
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ClassDesign>? _reference;
    public ClassDesignStore Store { get; }
    public List<string> Problems { get; } = [];
    public ClassDataLibrary? Library { get; private set; }
    public string? LibraryError { get; private set; }
    public event EventHandler? DesignsChanged;
    public event EventHandler<ClassDesign>? DesignSaved;

    public ClassStudioSession(ClassDesignStore store, string? webWorkspace = null)
    {
        Store = store;
        var firstOpen = !Directory.Exists(store.Directory);
        foreach (var design in store.LoadAll(Problems)) Track(design);
        // The first time, drafts of the earlier web Class Studio come along.
        if (firstOpen && webWorkspace is not null && File.Exists(webWorkspace))
            foreach (var design in ClassDesignImport.FromWebWorkspace(webWorkspace, Problems)) Add(design);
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

    /// <summary>The ten stock Wrath classes that shipped with Class Studio, for starting points without game data.</summary>
    public IReadOnlyList<ClassDesign> Reference
    {
        get
        {
            if (_reference is not null) return _reference;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WoWCrucible.Desktop.ClassStudio.talents.js");
            if (stream is null) return _reference = [];
            using var reader = new StreamReader(stream);
            return _reference = ClassDesignImport.FromBundledReferenceText(reader.ReadToEnd());
        }
    }

    /// <summary>A talent icon from the bundled set; null when it is not bundled.</summary>
    public Bitmap? Icon(string? name, bool disabled = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.ToLowerInvariant() + (disabled ? "_disabled" : "");
        if (_icons.TryGetValue(key, out var cached)) return cached;
        Bitmap? bitmap = null;
        foreach (var extension in new[] { ".png", ".jpg" })
        {
            var uri = new Uri(AssetRoot + "icons/" + key + extension);
            if (!AssetLoader.Exists(uri)) continue;
            using var stream = AssetLoader.Open(uri);
            bitmap = new Bitmap(stream);
            break;
        }
        return _icons[key] = bitmap;
    }

    public static Bitmap? Background(string token, int index)
    {
        var uri = new Uri($"{AssetRoot}backgrounds/{token.ToLowerInvariant()}_{index + 1}.jpg");
        if (!AssetLoader.Exists(uri)) return null;
        using var stream = AssetLoader.Open(uri);
        return new Bitmap(stream);
    }

    public static Bitmap? ClassIcon(string token)
    {
        var uri = new Uri($"{AssetRoot}classicons/{token.ToLowerInvariant()}.jpg");
        if (!AssetLoader.Exists(uri)) return null;
        using var stream = AssetLoader.Open(uri);
        return new Bitmap(stream);
    }

    public string SpellName(uint id) => Library?.Spells.GetValueOrDefault(id) is { } spell ? spell.Name + (spell.Rank.Length > 0 ? $" ({spell.Rank})" : "") : string.Empty;
}
