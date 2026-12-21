namespace WoWCrucible.Core;

public sealed record CreationImportResult(string Directory, int Tables, int Icons, int Missing, string? Report);

/// <summary>Portable reference data. Client archives are read only. Reopening an import never overwrites edits.</summary>
public sealed class ClientCreationLibrary
{
    private static readonly string[] Tables = [.. ClassStudioDataService.ClientTables, .. ClassStudioDataService.CoATables,
        "ChrRaces", "CharStartOutfit", "CharBaseInfo", "SpellCastTimes", "SpellRange", "SpellItemEnchantment",
        "Item", "ItemDisplayInfo", "ItemClass", "ItemSubClass", "ItemSet", "ItemExtendedCost", "ItemRandomProperties",
        "ItemRandomSuffix", "ItemSubClassMask", "ItemLimitCategory", "ItemGroupSounds", "ItemVisuals", "ItemVisualEffects"];
    private static readonly HashSet<string> Required = ClassDataLibrary.RequiredTables.Concat(["Item", "ItemDisplayInfo"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public string Root { get; }
    private readonly string _location;
    private readonly ClassStudioArtwork _art;
    public string DirectoryPath => Path.Combine(_location, "DBFilesClient");
    private string Choice => Path.Combine(_location, "selection.txt");
    public bool Ready => File.Exists(Choice) && File.ReadAllText(Choice) != "skip" &&
        Required.All(t => File.Exists(Path.Combine(DirectoryPath, t + ".dbc")));
    public bool ShouldAsk => !File.Exists(Choice) || (File.ReadAllText(Choice) != "skip" && !Ready);

    public ClientCreationLibrary(string client, ClassDesignStore store)
    {
        Root = ClassStudioArtwork.RootOf(client);
        _location = Path.Combine(store.Directory, "Libraries", ClassStudioArtwork.Key(Root));
        _art = new(store);
    }

    public static string? LocalTables(string? client)
    {
        if (string.IsNullOrWhiteSpace(client)) client = new ClassStudioArtwork(ClassDesignStore.Default).Selected;
        if (string.IsNullOrWhiteSpace(client)) return null;
        var library = new ClientCreationLibrary(client, ClassDesignStore.Default);
        return library.Ready ? library.DirectoryPath : null;
    }

    public void Decline()
    {
        Directory.CreateDirectory(_location);
        if (!Ready) File.WriteAllText(Choice, "skip");
    }

    public CreationImportResult Import(bool includeIcons, IProgress<string>? progress = null, CancellationToken token = default)
    {
        progress?.Report("Reading client archives...");
        var (catalog, _) = ClassStudioArtwork.OpenCatalog(Root, token);
        var requests = catalog.ResolveMany(Tables.Select(name => $@"DBFilesClient\{name}.dbc"), token);
        var notices = new List<string>();
        foreach (var entry in requests.Where(e => e.State != ClientEffectiveAssetState.Effective))
        {
            if (Required.Contains(Path.GetFileNameWithoutExtension(entry.ClientPath))) throw new InvalidDataException(entry.Message);
            if (entry.State == ClientEffectiveAssetState.Ambiguous) notices.Add($"{entry.ClientPath}: {entry.Message}");
        }
        var files = requests.Where(e => e.State == ClientEffectiveAssetState.Effective).Select(e => e.Effective!).ToArray();
        progress?.Report($"Importing {files.Length} client tables...");
        var fresh = files.Where(f => !File.Exists(Path.Combine(_location, f.Entry.ArchivePath))).ToArray();
        if (fresh.Length != 0) catalog.ExtractEffectiveMany(fresh, _location, cancellationToken: token);
        var data = ClassDataLibrary.Load(DirectoryPath);
        int count = 0, missing = 0;
        if (includeIcons)
        {
            var names = catalog.FindKnownPaths(@"Interface\Icons", ".blp")
                .Where(path => Path.GetDirectoryName(path)!.Equals(@"Interface\Icons", StringComparison.OrdinalIgnoreCase))
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Concat(data.Icons.Values).Concat(data.Classes.Select(c => "classicon_" + c.Token))
                .Concat(ItemDisplayInfoService.InventoryIconNames(Path.Combine(DirectoryPath, "ItemDisplayInfo.dbc")))
                .Where(ClassStudioArtwork.Valid).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(6, Environment.ProcessorCount) };
            var saved = _art.Available(Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var remaining = names.Where(n => !saved.Contains(n)).ToArray();
            count = names.Length - remaining.Length;
            foreach (var pending in remaining.Chunk(2048))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Importing icons {count + missing:N0} / {names.Length:N0}...");
                int decoded = 0;
                var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var members = catalog.ReadEffectiveIcons(pending, notices, token);
                // Serialize access to each archive. Only decoded textures and their independent PNG writes run in parallel.
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(members,
                    System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), options, member =>
                {
                    using var input = member.Data;
                    var name = Path.GetFileNameWithoutExtension(member.Name);
                    try
                    {
                        var image = BlpTextureService.Decode(input, member.Name);
                        BlpTextureService.WritePng(_art.FileOf(Root, name), image);
                        Interlocked.Increment(ref decoded);
                    }
                    catch (Exception e) when (e is InvalidDataException or NotSupportedException)
                    {
                        errors.Enqueue($"{name}: {e.Message}");
                    }
                });
                notices.AddRange(errors);
                count += decoded;
                missing += pending.Length - decoded;
            }
        }
        token.ThrowIfCancellationRequested();
        string? report = null;
        if (notices.Count > 0)
        {
            report = Path.Combine(_location, "import-notices.txt");
            File.WriteAllLines(report, notices);
        }
        else if (includeIcons) File.Delete(Path.Combine(_location, "import-notices.txt"));
        _art.Select(Root);
        File.WriteAllText(Choice, includeIcons ? "full" : "tables");
        return new(DirectoryPath, files.Length, count, missing, report);
    }
}
