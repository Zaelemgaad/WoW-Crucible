namespace WoWCrucible.Core;

public enum MergeDuplicateAction
{
    /// <summary>Keep the talent already in the target; the incoming copy is left out.</summary>
    KeepExisting,
    /// <summary>The incoming talent replaces the one in the target, in the target's position.</summary>
    UseIncoming,
    /// <summary>Add the incoming talent anyway, as a separate talent.</summary>
    KeepBoth
}

public sealed record MergeConflict(string Incoming, string Existing, string Reason);
public sealed record MergeReport(int Added, int Replaced, int Skipped, int Moved, IReadOnlyList<MergeConflict> Duplicates, IReadOnlyList<string> Notes);

/// <summary>
/// Pulls talents or whole trees from other classes into one class. Duplicates are found by shared spell IDs, by a
/// shared rank chain (the same spell name in the loaded Spell data), or by the same talent name. Clashing positions
/// move to the nearest free cell in the same row, then lower rows. Requirements follow when both talents move.
/// </summary>
public static class ClassDesignMerger
{
    public static MergeReport Merge(ClassDesign target, TalentTreeDesign targetTree, IReadOnlyList<TalentDesign> incoming,
        MergeDuplicateAction duplicates, ClassDataLibrary? library = null, string origin = "")
    {
        if (!target.Trees.Contains(targetTree)) throw new ArgumentException("The target tree is not part of the target class.", nameof(targetTree));
        var conflicts = new List<MergeConflict>(); var notes = new List<string>();
        int added = 0, replaced = 0, skipped = 0, moved = 0;
        var copies = new Dictionary<string, TalentDesign>();
        var created = new HashSet<TalentDesign>();
        foreach (var source in incoming.OrderBy(t => t.Row).ThenBy(t => t.Column))
        {
            var copy = Copy(source, origin);
            var existing = FindDuplicate(target, source, library, out var reason);
            if (existing is not null)
            {
                conflicts.Add(new(source.Name, existing.Name, reason));
                if (duplicates == MergeDuplicateAction.KeepExisting) { skipped++; copies[source.Key] = existing; continue; }
                if (duplicates == MergeDuplicateAction.UseIncoming)
                {
                    var tree = target.TreeOf(existing)!;
                    copy.Row = existing.Row; copy.Column = existing.Column; copy.TalentId = existing.TalentId;
                    tree.Talents[tree.Talents.IndexOf(existing)] = copy;
                    foreach (var dependant in target.AllTalents.Where(t => t.Requires?.TalentKey == existing.Key))
                        dependant.Requires!.TalentKey = copy.Key;
                    copies[source.Key] = copy; created.Add(copy); replaced++;
                    continue;
                }
                copy.TalentId = 0;
            }
            if (copy.TalentId != 0 && target.AllTalents.Any(t => t.TalentId == copy.TalentId)) copy.TalentId = 0;
            var cell = FreeCell(targetTree, copy.Row, copy.Column);
            if (cell is null) { notes.Add($"{copy.Name}: {targetTree.Name} has no free cell left; not added."); skipped++; continue; }
            if (cell != (copy.Row, copy.Column)) { moved++; notes.Add($"{copy.Name} moved from row {copy.Row + 1}, column {copy.Column + 1} to row {cell.Value.Row + 1}, column {cell.Value.Column + 1}."); }
            (copy.Row, copy.Column) = cell.Value;
            targetTree.Talents.Add(copy); copies[source.Key] = copy; created.Add(copy); added++;
        }
        // Requirements are rewired only to talents that came along; others are dropped and reported.
        foreach (var source in incoming)
        {
            if (source.Requires is null || !copies.TryGetValue(source.Key, out var copy) || !created.Contains(copy)) continue;
            if (copies.TryGetValue(source.Requires.TalentKey, out var required) && target.TreeOf(required) == target.TreeOf(copy) && required.Row <= copy.Row)
                copy.Requires = new() { TalentKey = required.Key, Rank = Math.Min(source.Requires.Rank, required.MaxRank) };
            else
            {
                copy.Requires = null;
                notes.Add($"{copy.Name}: its requirement did not come along, so it was removed.");
            }
        }
        target.Normalize();
        return new(added, replaced, skipped, moved, conflicts, notes);
    }

    /// <summary>Adds a whole tree from another class as a new tree of the target.</summary>
    public static TalentTreeDesign MergeTree(ClassDesign target, TalentTreeDesign source, string origin, MergeDuplicateAction duplicates,
        ClassDataLibrary? library, out MergeReport report)
    {
        var tree = new TalentTreeDesign { Name = source.Name, IconName = source.IconName, Background = source.Background, SkillLine = source.SkillLine };
        target.Trees.Add(tree);
        report = Merge(target, tree, source.Talents, duplicates, library, origin);
        return tree;
    }

    public static TalentDesign? FindDuplicate(ClassDesign target, TalentDesign incoming, ClassDataLibrary? library, out string reason)
    {
        var spells = incoming.SpellIds.ToHashSet();
        foreach (var talent in target.AllTalents)
        {
            if (spells.Count > 0 && talent.SpellIds.Any(spells.Contains)) { reason = "same spell"; return talent; }
            if (library is not null && SpellName(library, talent) is { Length: > 0 } a && a.Equals(SpellName(library, incoming), StringComparison.OrdinalIgnoreCase))
            { reason = "same spell under another ID or rank"; return talent; }
            if (Normalize(talent.Name) == Normalize(incoming.Name)) { reason = "same name"; return talent; }
        }
        reason = string.Empty;
        return null;
    }

    private static string? SpellName(ClassDataLibrary library, TalentDesign talent) =>
        talent.SpellIds.Select(id => library.Spells.GetValueOrDefault(id)?.Name).FirstOrDefault(name => !string.IsNullOrEmpty(name));

    private static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static TalentDesign Copy(TalentDesign source, string origin) => new()
    {
        TalentId = source.TalentId, Name = source.Name, Row = source.Row, Column = source.Column, IconName = source.IconName,
        Ranks = source.Ranks.Select(rank => new TalentRank { SpellId = rank.SpellId, Description = rank.Description }).ToList(),
        Flags = source.Flags, RequiredSpellId = source.RequiredSpellId, CategoryMask0 = source.CategoryMask0, CategoryMask1 = source.CategoryMask1,
        Origin = origin.Length > 0 ? origin : source.Origin
    };

    public static (int Row, int Column)? FreeCell(TalentTreeDesign tree, int row, int column)
    {
        row = Math.Clamp(row, 0, TalentDesign.Rows - 1); column = Math.Clamp(column, 0, TalentDesign.Columns - 1);
        for (var r = row; r < TalentDesign.Rows; r++)
            foreach (var c in Enumerable.Range(0, TalentDesign.Columns).OrderBy(c => Math.Abs(c - (r == row ? column : 0))))
                if (tree.At(r, c) is null) return (r, c);
        for (var r = row - 1; r >= 0; r--)
            for (var c = 0; c < TalentDesign.Columns; c++)
                if (tree.At(r, c) is null) return (r, c);
        return null;
    }
}
