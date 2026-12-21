using System.Security.Cryptography;
using System.Text;

namespace WoWCrucible.Core;

/// <summary>Locally imported artwork, partitioned by client so same-name mods never overwrite another client's icons.</summary>
public sealed class ClassStudioArtwork(ClassDesignStore store)
{
    private readonly string _root = Path.Combine(store.Directory, "Artwork");
    private string Selection => Path.Combine(_root, "client.txt");
    public string? Selected => File.Exists(Selection) ? File.ReadAllText(Selection).Trim() : null;

    public static string RootOf(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.GetFileName(full).Equals("Data", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(full)! : full;
    }

    internal static string Key(string root) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];

    public static bool Valid(string name) => name.Length is > 0 and < 240 && !name.Contains("..") &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(['/', '\\', ':']) < 0;

    public IReadOnlyList<string> Available(string root)
    {
        var folder = Path.Combine(_root, Key(root));
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.png").Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public string FileOf(string root, string name)
    {
        if (!Valid(name)) throw new InvalidDataException("Invalid icon basename.");
        return Path.Combine(_root, Key(root), name.ToLowerInvariant() + ".png");
    }

    public static string[] Names(IEnumerable<ClassDesign> drafts) => drafts.SelectMany(d =>
        d.AllTalents.Select(t => t.IconName).Concat(d.Trees.Select(t => t.IconName)).Append("classicon_" + d.Token))
        .Where(n => !string.IsNullOrWhiteSpace(n) && Valid(n)).Select(n => n.ToLowerInvariant()).Distinct().ToArray();

    internal static (ClientEffectiveAssetCatalog Catalog, string Cache) OpenCatalog(string root, CancellationToken token = default)
    {
        var cache = Path.Combine(CruciblePaths.CacheDirectory, "ClassStudio", Key(root));
        new ClientArchiveIndexService().Build(root, cache, hashArchives: false, cancellationToken: token);
        var order = File.Exists(Path.Combine(root, "Ascension.exe")) ? ClientArchiveOrderPolicy.CoA : ClientArchiveOrderPolicy.StandardWrath;
        return (ClientEffectiveAssetCatalog.Load(cache, token, order), cache);
    }

    internal void Select(string root)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Selection, root);
    }

    public int Import(string root, string[] names, bool refresh, List<string> notices)
    {
        root = RootOf(root);
        var pending = names.Where(n => refresh || !File.Exists(FileOf(root, n))).ToArray();
        if (pending.Length != 0)
        {
            var (catalog, cache) = OpenCatalog(root);
            var files = ClassStudioIconService.Extract(catalog, pending, Path.Combine(cache, "icons"), notices);
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                try { BlpTextureService.DecodeToPng(file, FileOf(root, name), overwrite: true); }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    notices.Add($"{name}: {error.Message}");
                }
            }
        }
        var count = names.Count(name => File.Exists(FileOf(root, name)));
        if (count > 0 && !string.Equals(Selected, root, StringComparison.OrdinalIgnoreCase))
            Select(root);
        return count;
    }
}
