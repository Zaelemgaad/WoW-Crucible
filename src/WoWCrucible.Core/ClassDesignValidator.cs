namespace WoWCrucible.Core;

public enum ClassDesignSeverity { Error, Warning }

/// <summary>One problem in a design. <see cref="TalentKey"/> names the talent it is about, when there is one.</summary>
public sealed record ClassDesignIssue(ClassDesignSeverity Severity, string Message, string? TreeKey = null, string? TalentKey = null);

/// <summary>Checks a design before export: errors stop an export, warnings are worth reading.</summary>
public static class ClassDesignValidator
{
    public const int PointsPerRow = 5;

    public static IReadOnlyList<ClassDesignIssue> Validate(ClassDesign design, ClassDataLibrary? library = null)
    {
        var issues = new List<ClassDesignIssue>();
        void Error(string message, TalentTreeDesign? tree = null, TalentDesign? talent = null) => issues.Add(new(ClassDesignSeverity.Error, message, tree?.Key, talent?.Key));
        void Warn(string message, TalentTreeDesign? tree = null, TalentDesign? talent = null) => issues.Add(new(ClassDesignSeverity.Warning, message, tree?.Key, talent?.Key));

        if (string.IsNullOrWhiteSpace(design.Name)) Error("The class has no name.");
        if (string.IsNullOrWhiteSpace(design.Token) || design.Token.Length > 32 || design.Token.Any(c => !char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c) && c != '_'))
            Error("The class token must be 1–32 capital letters, digits or underscores (for example TEMPLAR).");
        if (design.ClassId is 0) Warn("No class ID is chosen yet; choose one on the Class page before exporting.");
        else if (design.ClassId > 31) Error($"Class ID {design.ClassId} is above 31; 3.3.5 class masks are 32 bits.");
        if (!Enum.IsDefined(design.Power)) Error($"Power type {(uint)design.Power} is not a 3.3.5 power type.");
        if (design.TemplateClassId == 0)
        {
            if (library?.Classes.Any(c => c.Id == design.ClassId) == true)
                Error($"Blank class ID {design.ClassId} is occupied. Import that class to edit it or choose a free ID.");
            if (design.Token == "NEWCLASS") Error("Choose a distinct class token before exporting.");
            Warn("Blank classes require explicit server starting positions, actions and stats before they can be played.");
        }
        if (library?.Classes.Any(c => c.Id != design.ClassId && string.Equals(c.Token, design.Token, StringComparison.OrdinalIgnoreCase)) == true)
            Error($"Another class already uses token {design.Token}.");
        if (design.TemplateClassId != 0 && library is not null && design.ClassId != 0 && library.Classes.All(c => c.Id != design.ClassId) && library.Classes.All(c => c.Id != design.TemplateClassId))
            Error($"Class {design.ClassId} is new, and template class {design.TemplateClassId} does not exist to copy its rows from.");
        if (design.Trees.Count == 0) Warn("The class has no talent trees.");
        if (design.Trees.Count > 3) Warn($"The class has {design.Trees.Count} trees; the stock 3.3.5 talent frame shows three tabs.");

        var talentIds = new Dictionary<uint, TalentDesign>();
        var spellOwners = new Dictionary<uint, TalentDesign>();
        var tabIds = new HashSet<uint>();
        foreach (var tree in design.Trees)
        {
            if (string.IsNullOrWhiteSpace(tree.Name)) Error("A tree has no name.", tree);
            if (tree.TabId != 0 && !tabIds.Add(tree.TabId)) Error($"TalentTab ID {tree.TabId} is used by two trees.", tree);
            if (tree.Talents.Count == 0) Warn($"{tree.Name} has no talents.", tree);
            var cells = new Dictionary<(int, int), TalentDesign>();
            foreach (var talent in tree.Talents)
            {
                var where = $"{tree.Name} / {talent.Name}";
                if (string.IsNullOrWhiteSpace(talent.Name)) Error($"A talent in {tree.Name} has no name.", tree, talent);
                if (talent.Row is < 0 or >= TalentDesign.Rows || talent.Column is < 0 or >= TalentDesign.Columns)
                    Error($"{where} is at row {talent.Row + 1}, column {talent.Column + 1}; the frame has {TalentDesign.Rows} rows and {TalentDesign.Columns} columns.", tree, talent);
                else if (cells.TryGetValue((talent.Row, talent.Column), out var other))
                    Error($"{where} and {other.Name} share row {talent.Row + 1}, column {talent.Column + 1}.", tree, talent);
                else cells[(talent.Row, talent.Column)] = talent;
                if (talent.Ranks.Count is 0 or > TalentDesign.MaxRanks) Error($"{where} has {talent.Ranks.Count} ranks; Talent.dbc holds 1 to {TalentDesign.MaxRanks}.", tree, talent);
                else if (talent.Ranks.Count > 5) Warn($"{where} has {talent.Ranks.Count} ranks; stock talents have at most 5.", tree, talent);
                if (talent.TalentId != 0 && !talentIds.TryAdd(talent.TalentId, talent))
                    Error($"{where} and {talentIds[talent.TalentId].Name} both use Talent ID {talent.TalentId}.", tree, talent);
                var missing = talent.Ranks.Select((rank, index) => (rank, index)).Where(pair => pair.rank.SpellId == 0).Select(pair => pair.index + 1).ToArray();
                if (missing.Length > 0 && missing.Length < talent.Ranks.Count)
                    Warn($"{where}: rank {string.Join(", ", missing)} has no spell while other ranks do; export creates placeholder spells for the gaps.", tree, talent);
                else if (missing.Length > 0)
                    Warn($"{where} has no spells yet; export creates {missing.Length} passive placeholder spell(s) that do nothing until scripted or edited.", tree, talent);
                foreach (var (rank, index) in talent.Ranks.Select((rank, index) => (rank, index)))
                {
                    if (rank.SpellId == 0) continue;
                    if (spellOwners.TryGetValue(rank.SpellId, out var owner) && owner != talent)
                        Error($"{where} rank {index + 1} uses spell {rank.SpellId}, which {owner.Name} also uses.", tree, talent);
                    else spellOwners[rank.SpellId] = talent;
                    if (talent.Ranks.Take(index).Any(earlier => earlier.SpellId == rank.SpellId))
                        Error($"{where} uses spell {rank.SpellId} for two ranks.", tree, talent);
                    if (library is not null && !library.Spells.ContainsKey(rank.SpellId))
                        Error($"{where} rank {index + 1}: spell {rank.SpellId} is not in Spell.dbc.", tree, talent);
                }
                if (string.IsNullOrWhiteSpace(talent.IconName)) Warn($"{where} has no icon.", tree, talent);
                else if (library is not null && !library.Icons.Values.Contains(talent.IconName.ToLowerInvariant()))
                    Warn($"{where}: icon {talent.IconName} is not in SpellIcon.dbc; export adds it, so the client needs Interface\\Icons\\{talent.IconName}.blp.", tree, talent);
                if (talent.Requires is { TalentKey: "", TalentId: not 0 } outside)
                    Warn($"{where} requires Talent.dbc ID {outside.TalentId}, which is not part of this class; it is exported unchanged.", tree, talent);
                else if (talent.Requires is { } requirement)
                {
                    var required = design.FindTalent(requirement.TalentKey);
                    if (required is null) Error($"{where} requires a talent that is no longer in the class.", tree, talent);
                    else if (!tree.Talents.Contains(required)) Error($"{where} requires {required.Name}, which is in another tree; requirements must stay in one tree.", tree, talent);
                    else
                    {
                        if (requirement.Rank < 1 || requirement.Rank > required.MaxRank)
                            Error($"{where} requires rank {requirement.Rank} of {required.Name}, which has {required.MaxRank} rank(s).", tree, talent);
                        if (required.Row > talent.Row)
                            Error($"{where} requires {required.Name}, which is lower in the tree; the requirement must be above or beside it.", tree, talent);
                        if (Cycle(design, talent)) Error($"{where} takes part in a requirement loop.", tree, talent);
                    }
                }
            }
            // A talent in row r needs 5·r points spent in rows above it.
            for (var row = 1; row < TalentDesign.Rows; row++)
            {
                var inRow = tree.Talents.Where(t => t.Row == row).ToArray();
                if (inRow.Length == 0) continue;
                var available = tree.Talents.Where(t => t.Row < row).Sum(t => t.MaxRank);
                if (available < row * PointsPerRow)
                    Warn($"{tree.Name} row {row + 1} needs {row * PointsPerRow} points above it, but only {available} can be spent there, so {string.Join(", ", inRow.Select(t => t.Name))} can never be learned.", tree, inRow[0]);
            }
        }
        var seenSpells = new HashSet<uint>();
        foreach (var spell in design.Spells)
        {
            if (spell.SpellId == 0) Error("A class spell has no spell ID.");
            else if (!seenSpells.Add(spell.SpellId)) Warn($"Spell {spell.SpellId} is in the spell list twice.");
            else if (spellOwners.ContainsKey(spell.SpellId)) Warn($"Spell {spell.SpellId} ({spell.Name}) is both a class spell and a talent rank.");
            else if (library is not null && !library.Spells.ContainsKey(spell.SpellId)) Error($"Class spell {spell.SpellId} is not in Spell.dbc.");
            if (spell.Level is 0 or > 80) Warn($"{(spell.Name.Length > 0 ? spell.Name : "Spell " + spell.SpellId)} is taught at level {spell.Level}; 3.3.5 levels are 1–80.");
        }
        return issues;
    }

    private static bool Cycle(ClassDesign design, TalentDesign start)
    {
        var seen = new HashSet<string>();
        for (var current = start; current?.Requires is { } requirement; current = design.FindTalent(requirement.TalentKey))
            if (!seen.Add(current.Key)) return true;
        return false;
    }
}
