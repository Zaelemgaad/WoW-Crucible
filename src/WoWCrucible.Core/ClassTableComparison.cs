namespace WoWCrucible.Core;

public sealed record ClassTableDifferences(IReadOnlyList<string> Lines, string Summary);

/// <summary>Compares one class's rows (ChrClasses, TalentTab, Talent and its talent spells' text) in two DBC folders by ID.</summary>
public static class ClassTableComparison
{
    public static ClassTableDifferences Compare(string first, string second, uint classId)
    {
        var a = ClassDataLibrary.Load(first); var b = ClassDataLibrary.Load(second);
        var mask = 1u << (int)(classId - 1);
        var lines = new List<string>();
        int rows = 0;
        void Rows(string table, Func<ClassDataLibrary.Table, int, bool> select)
        {
            var left = Index(a[table], select); var right = Index(b[table], select);
            foreach (var id in left.Keys.Union(right.Keys).Order())
            {
                rows++;
                if (!left.TryGetValue(id, out var l)) { lines.Add($"{table} {id}: only in the second folder"); continue; }
                if (!right.TryGetValue(id, out var r)) { lines.Add($"{table} {id}: only in the first folder"); continue; }
                foreach (var column in a[table].Schema.Columns)
                {
                    if (column.Name.Contains("[Flags]", StringComparison.Ordinal) || column.Type == DbcValueType.StringOffset && !column.Name.Contains("enUS", StringComparison.Ordinal) && !column.Name.Equals("BackgroundFile") && !column.Name.Equals("Filename")) continue;
                    var x = a[table].Text(l, column.Name); var y = b[table].Text(r, column.Name);
                    if (x != y) lines.Add($"{table} {id} {column.Name}: {Short(x)} → {Short(y)}");
                }
            }
        }
        Rows("ChrClasses", (t, row) => t.Raw(row, "ID") == classId);
        Rows("TalentTab", (t, row) => (t.Raw(row, "ClassMask") & mask) != 0 && t.Raw(row, "PetTalentMask") == 0);
        var tabsA = TabIds(a, mask); var tabsB = TabIds(b, mask);
        Rows("Talent", (t, row) => (t == a["Talent"] ? tabsA : tabsB).Contains(t.Raw(row, "TabID")));
        // The talents' spells: what the talent frame shows.
        var spells = new HashSet<uint>();
        foreach (var library in new[] { a, b })
        {
            var talents = library["Talent"]; var tabs = library == a ? tabsA : tabsB;
            foreach (var row in talents.Rows.Where(row => tabs.Contains(talents.Raw(row, "TabID"))))
                for (var rank = 0; rank < TalentDesign.MaxRanks; rank++)
                    if (talents.Raw(row, $"SpellRank[{rank}]") is var spell and not 0) spells.Add(spell);
        }
        foreach (var id in spells.Order())
        {
            var x = a.Spells.GetValueOrDefault(id); var y = b.Spells.GetValueOrDefault(id);
            if (x is null || y is null) { lines.Add($"Spell {id}: only in the {(x is null ? "second" : "first")} folder"); continue; }
            if (x.Name != y.Name) lines.Add($"Spell {id} name: {Short(x.Name)} → {Short(y.Name)}");
            if (x.Description != y.Description) lines.Add($"Spell {id} description: {Short(x.Description)} → {Short(y.Description)}");
            if (a.Icons.GetValueOrDefault(x.IconId) != b.Icons.GetValueOrDefault(y.IconId)) lines.Add($"Spell {id} icon: {a.Icons.GetValueOrDefault(x.IconId)} → {b.Icons.GetValueOrDefault(y.IconId)}");
        }
        var summary = lines.Count == 0
            ? $"Class {classId}: {rows} ChrClasses/TalentTab/Talent rows and {spells.Count} talent spells are equivalent."
            : $"Class {classId}: {lines.Count} difference(s) across {rows} rows and {spells.Count} talent spells.";
        return new(lines, summary);
    }

    /// <summary>
    /// Compares what a player sees, ignoring which IDs were allocated: trees in order, and talents matched by tree and
    /// position, with names, ranks, requirements, icons and each rank's spell text. ID-only differences are listed
    /// separately, prefixed "id:".
    /// </summary>
    public static ClassTableDifferences CompareStructure(string first, string second, uint classId)
    {
        var libraryA = ClassDataLibrary.Load(first); var libraryB = ClassDataLibrary.Load(second);
        var a = libraryA.ImportClass(classId); var b = libraryB.ImportClass(classId);
        var lines = new List<string>(); var ids = new List<string>();
        void Check(string where, string what, string x, string y) { if (x != y) lines.Add($"{where} {what}: {Short(x)} → {Short(y)}"); }
        Check("Class", "name", a.Name, b.Name); Check("Class", "token", a.Token, b.Token); Check("Class", "power", a.Power.ToString(), b.Power.ToString());
        Check("Class", "trees", string.Join(" / ", a.Trees.Select(t => t.Name)), string.Join(" / ", b.Trees.Select(t => t.Name)));
        var talents = 0;
        foreach (var (treeA, treeB) in a.Trees.Zip(b.Trees))
        {
            Check(treeA.Name, "icon", treeA.IconName, treeB.IconName); Check(treeA.Name, "background", treeA.Background, treeB.Background);
            if (treeA.TabId != treeB.TabId) ids.Add($"id: {treeA.Name} TalentTab {treeA.TabId} → {treeB.TabId}");
            foreach (var cell in treeA.Talents.Select(t => (t.Row, t.Column)).Union(treeB.Talents.Select(t => (t.Row, t.Column))).Order())
            {
                talents++;
                var x = treeA.At(cell.Row, cell.Column); var y = treeB.At(cell.Row, cell.Column);
                var where = $"{treeA.Name} row {cell.Row + 1} column {cell.Column + 1}";
                if (x is null || y is null) { lines.Add($"{where}: {(x is null ? "only " + y!.Name + " in the second" : "only " + x.Name + " in the first")}"); continue; }
                where += $" ({x.Name})";
                Check(where, "name", x.Name, y.Name); Check(where, "ranks", x.MaxRank.ToString(), y.MaxRank.ToString()); Check(where, "icon", x.IconName, y.IconName);
                Check(where, "flags", x.Flags.ToString(), y.Flags.ToString());
                string Requirement(ClassDesign design, TalentDesign talent) => talent.Requires is { } r ? design.FindTalent(r.TalentKey) is { } t ? $"{t.Name} rank {r.Rank}" : $"Talent {r.TalentId} rank {r.Rank}" : "none";
                Check(where, "requires", Requirement(a, x), Requirement(b, y));
                if (x.TalentId != y.TalentId) ids.Add($"id: {where} Talent {x.TalentId} → {y.TalentId}");
                for (var rank = 0; rank < Math.Min(x.MaxRank, y.MaxRank); rank++)
                {
                    var spellX = x.Ranks[rank].SpellId; var spellY = y.Ranks[rank].SpellId;
                    if (spellX != spellY) ids.Add($"id: {where} rank {rank + 1} spell {spellX} → {spellY}");
                    var textX = libraryA.Spells.GetValueOrDefault(spellX); var textY = libraryB.Spells.GetValueOrDefault(spellY);
                    if (textX is null || textY is null) { lines.Add($"{where} rank {rank + 1}: spell {(textX is null ? spellX : spellY)} is missing"); continue; }
                    Check($"{where} rank {rank + 1}", "spell name", textX.Name, textY.Name);
                    Check($"{where} rank {rank + 1}", "spell icon", libraryA.SpellIconName(spellX), libraryB.SpellIconName(spellY));
                    var shownX = libraryA.RenderDescription(spellX, textX.Description); var shownY = libraryB.RenderDescription(spellY, textY.Description);
                    if (textX.Description != textY.Description && shownX == shownY) ids.Add($"id: {where} rank {rank + 1} description shows the same text ({Short(textX.Description)} → {Short(textY.Description)})");
                    else Check($"{where} rank {rank + 1}", "description", shownX, shownY);
                }
            }
        }
        var summary = $"Class {classId}: {a.Trees.Count}/{b.Trees.Count} trees, {talents} talent positions; {lines.Count} visible difference(s), {ids.Count} ID-only or same-text difference(s).";
        return new([.. lines, .. ids], summary);
    }

    private static HashSet<uint> TabIds(ClassDataLibrary library, uint mask)
    {
        var tabs = library["TalentTab"];
        return tabs.Rows.Where(row => (tabs.Raw(row, "ClassMask") & mask) != 0 && tabs.Raw(row, "PetTalentMask") == 0).Select(row => tabs.Raw(row, "ID")).ToHashSet();
    }

    private static Dictionary<uint, int> Index(ClassDataLibrary.Table table, Func<ClassDataLibrary.Table, int, bool> select) =>
        table.Rows.Where(row => select(table, row)).ToDictionary(row => table.Raw(row, "ID"));

    private static string Short(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length > 70 ? text[..70] + "…" : text;
    }
}
