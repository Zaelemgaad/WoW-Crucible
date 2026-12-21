using Row = System.Collections.Generic.IReadOnlyDictionary<string, object?>;

namespace WoWCrucible.Core;

/// <summary>CoA advancement graphs are editing sources. Their keys are not stock Talent or TalentTab IDs.</summary>
internal sealed class CoAEditingTrees
{
    private readonly ILookup<uint, Row> _entries;
    private readonly IReadOnlyList<Row> _specs;

    private static uint Id(Row row, string field) => (uint)row[field]!;

    private CoAEditingTrees(string directory)
    {
        IReadOnlyList<Row> Read(string name)
        {
            var path = Path.Combine(directory, name + ".dbc");
            return CoAClassStudioSource.ReadTable(path, "client", path).Rows;
        }
        var groups = Read("CharacterAdvancementClassTypes").ToDictionary(r => Id(r, "ID"), r => Id(r, "ClassID"));
        _entries = Read("CharacterAdvancement").ToLookup(r => groups.GetValueOrDefault(Id(r, "ClassGroup")));
        _specs = Read("ChrSpecs");
    }

    internal static CoAEditingTrees? Load(string directory)
    {
        if (!File.Exists(Path.Combine(directory, "CharacterAdvancement.dbc"))) return null;
        return new(directory);
    }

    internal bool TryPopulate(ClassDesign design, ClassDataLibrary library)
    {
        var rows = _entries[design.ClassId].ToDictionary(r => Id(r, "ID"));
        if (rows.Count == 0) return false;
        var visible = rows.Values.Where(r => Id(r, "AvailableCoA") != 0 && (Id(r, "Flags") & 0x20809) == 0)
            .ToLookup(r => Id(r, "Tab"));
        var seen = new HashSet<uint>();
        var nodes = new Dictionary<uint, TalentDesign>();
        foreach (var spec in _specs)
        {
            if (!rows.TryGetValue(Id(spec, "RootEntry"), out var root)) continue;
            var tab = Id(root, "Tab");
            if (!seen.Add(tab) || !visible.Contains(tab)) continue;
            var tree = new TalentTreeDesign { Name = (string)spec["Name"]! };
            foreach (var row in visible[tab])
            {
                var id = Id(row, "ID");
                var ranks = Enumerable.Range(0, TalentDesign.MaxRanks).Select(i => Id(row, $"SpellRank[{i}]"))
                    .Where(spell => spell != 0).ToArray();
                var first = ranks.FirstOrDefault();
                var icon = (string)row["TextureFilename"]!;
                var talent = new TalentDesign
                {
                    Origin = $"CoA advancement {id}",
                    Name = row["Name"] is string { Length: > 0 } name ? name : library.Spells.GetValueOrDefault(first)?.Name ?? $"Entry {id}",
                    Column = Coordinate(row, "PositionX"), Row = Coordinate(row, "PositionY"),
                    IconName = icon.Length == 0 ? library.SpellIconName(first) : Path.GetFileNameWithoutExtension(icon.Replace('\\', '/')).ToLowerInvariant(),
                    Ranks = ranks.Select(spell => new TalentRank { SpellId = spell,
                        Description = library.Spells.GetValueOrDefault(spell)?.Description ?? string.Empty }).ToList()
                };
                nodes.Add(id, talent);
                tree.Talents.Add(talent);
            }
            design.Trees.Add(tree);
        }
        foreach (var (id, node) in nodes)
            if (nodes.TryGetValue(Id(rows[id], "RequiredEntry[0]"), out var parent))
                node.Requires = new() { TalentKey = parent.Key, Rank = Math.Max(1, parent.MaxRank) };
        return design.Trees.Count != 0;
    }

    private static int Coordinate(Row row, string field)
    {
        var value = (float)row[field]!;
        if (!float.IsFinite(value) || value != MathF.Truncate(value))
            throw new InvalidDataException($"CoA advancement {row["ID"]} has a non-grid {field} of {value}.");
        return checked((int)value);
    }
}
