using System.Globalization;
using System.Text;

namespace WoWCrucible.Core;

public sealed class ClassExportOptions
{
    /// <summary>The DBC folder the export starts from; it is read, never written.</summary>
    public string SourceDbcDirectory { get; set; } = string.Empty;
    /// <summary>A folder for the changed DBC files and the SQL script.</summary>
    public string OutputDirectory { get; set; } = string.Empty;
    /// <summary>First ID for new placeholder spells; 0 = after the highest Spell.dbc ID.</summary>
    public uint FirstNewSpellId { get; set; }
    public string? ClientArchiveList { get; set; }
    public string? ClientDataPath { get; set; }
    /// <summary>Spell to copy for placeholder talent spells; 0 = a passive talent spell of the class.</summary>
    public uint PlaceholderTemplateSpellId { get; set; }
    /// <summary>Write edited talent names, descriptions and icons into their Spell.dbc rows.</summary>
    public bool UpdateSpellText { get; set; } = true;
    /// <summary>Take the class off spells its old talents used that the design no longer has (SkillLineAbility).</summary>
    public bool RetireOldTalentSpells { get; set; } = true;
    /// <summary>AzerothCore trainer_spell TrainerId for the class trainer; 0 = no trainer rows.</summary>
    public uint TrainerId { get; set; }
    public bool WriteSql { get; set; } = true;
}

public sealed record ClassExportResult(string OutputDirectory, IReadOnlyList<string> Files, uint ClassId,
    IReadOnlyDictionary<string, uint> TabIds, IReadOnlyDictionary<string, uint> TalentIds, IReadOnlyDictionary<string, uint[]> TalentSpells,
    int NewSpells, IReadOnlyList<string> Notes);

/// <summary>
/// Writes a class design into the standard 3.3.5 tables and an AzerothCore SQL script. Starts from a DBC folder,
/// changes only the class's rows, and saves changed tables into a separate output folder.
/// </summary>
public static class ClassDesignExporter
{
    private const uint SpellAttributePassive = 0x40;
    private const uint EffectApplyAura = 6, AuraDummy = 4, TargetUnitCaster = 1;

    public static ClassExportResult Export(ClassDesign design, ClassExportOptions options)
    {
        if (design.ClassId is < 1 or > 31) throw new InvalidDataException("Choose a class ID from 1 to 31 on the Class page before exporting.");
        var source = ClassDataLibrary.FindDirectory(options.SourceDbcDirectory) ?? throw new DirectoryNotFoundException($"No Spell.dbc in {options.SourceDbcDirectory}.");
        var output = Path.GetFullPath(options.OutputDirectory);
        if (string.Equals(Path.GetFullPath(source).TrimEnd('\\'), output.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Export to a different folder than the source DBC folder; the source is never overwritten.");
        var library = ClassDataLibrary.Load(source);
        var errors = ClassDesignValidator.Validate(design, library).Where(issue => issue.Severity == ClassDesignSeverity.Error).ToArray();
        if (errors.Length > 0) throw new InvalidDataException("Fix these before exporting:\n" + string.Join("\n", errors.Select(e => "• " + e.Message)));
        var run = new Run(design, options, library, source);
        run.Classes(); run.Tabs(); run.Talents(); run.SkillLines(); run.Proficiencies(); run.CharacterCreation();
        var manifest = options.ClientArchiveList ?? PlaytestPreflight.FindManifest("", source);
        if (manifest != null)
        {
            var stack = new PlaytestPreflight(manifest, options.ClientDataPath);
            var names = run.Changed.Keys.ToList();
            if (run.CharBaseInfo != null) names.Add("CharBaseInfo");
            foreach (var name in names)
            {
                var coverage = stack.Compare(source, name);
                if (coverage.ClientOnly.Length != 0)
                    throw new InvalidDataException("Export stopped before writing. The source lacks client records. " +
                        "Start from the effective client table and merge server changes.\n" + coverage.Summary);
            }
        }
        Directory.CreateDirectory(output);
        var files = new List<string>();
        foreach (var (name, table) in run.Changed)
        {
            var path = Path.Combine(output, name + ".dbc");
            table.File.Save(path, createBackup: false);
            files.Add(path);
        }
        if (run.CharBaseInfo is { } pairs)
        {
            var path = Path.Combine(output, "CharBaseInfo.dbc");
            WriteCharBaseInfo(path, pairs); files.Add(path);
        }
        if (options.WriteSql)
        {
            var path = Path.Combine(output, $"class-{design.ClassId}-{design.Token.ToLowerInvariant()}.sql");
            File.WriteAllText(path, run.Sql(), new UTF8Encoding(false)); files.Add(path);
        }
        return new(output, files, design.ClassId, run.TabIds, run.TalentIds, run.TalentSpells, run.NewSpells, run.Notes);
    }

    /// <summary>Stores the IDs an export allocated back in the design, so the next export writes the same rows.</summary>
    public static void KeepAllocatedIds(ClassDesign design, ClassExportResult result)
    {
        foreach (var tree in design.Trees)
        {
            if (result.TabIds.TryGetValue(tree.Key, out var tab)) tree.TabId = tab;
            foreach (var talent in tree.Talents)
            {
                if (result.TalentIds.TryGetValue(talent.Key, out var id)) talent.TalentId = id;
                if (result.TalentSpells.TryGetValue(talent.Key, out var spells))
                    for (var i = 0; i < Math.Min(spells.Length, talent.Ranks.Count); i++) talent.Ranks[i].SpellId = spells[i];
            }
        }
    }

    private sealed class Run(ClassDesign design, ClassExportOptions options, ClassDataLibrary library, string source)
    {
        public readonly SortedDictionary<string, ClassDataLibrary.Table> Changed = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, uint> TabIds = [];
        public readonly Dictionary<string, uint> TalentIds = [];
        public readonly Dictionary<string, uint[]> TalentSpells = [];
        public readonly List<string> Notes = [];
        public List<(uint Race, uint Class)>? CharBaseInfo;
        public int NewSpells;
        private readonly uint _mask = design.ClassMask;
        private bool _newClass;
        private readonly HashSet<uint> _retiredSpells = [];
        private readonly List<(uint Spell, uint Line)> _newSpellLines = [];
        private uint _nextSpell;

        private ClassDataLibrary.Table T(string name) => library[name];
        private void Touch(string name) => Changed[name] = T(name);
        private static int RowOf(ClassDataLibrary.Table table, uint id) => DbcRecordIdentity.IndexRows(table.File, table.Schema.Columns, table.Schema.KeyStrategy).GetValueOrDefault(id, -1);
        private static void SetText(ClassDataLibrary.Table table, int row, string column, string value, ref bool changed)
        {
            if (table.Text(row, column) == value) return;
            table.File.SetDisplayValue(row, table.Column(column), value); changed = true;
        }
        private static void SetRaw(ClassDataLibrary.Table table, int row, string column, uint value, ref bool changed)
        {
            if (table.Raw(row, column) == value) return;
            table.File.SetRaw(row, table.Column(column), value); changed = true;
        }

        public void Classes()
        {
            var classes = T("ChrClasses"); var changed = false;
            var row = RowOf(classes, design.ClassId);
            if (row < 0 && design.TemplateClassId == 0)
            {
                row = classes.File.AddBlankRow();
                _newClass = changed = true;
                SetRaw(classes, row, "ID", design.ClassId, ref changed);
                SetRaw(classes, row, "SpellClassSet", design.SpellClassSet, ref changed);
                SetRaw(classes, row, "Flags", design.ClassFlags, ref changed);
                SetRaw(classes, row, "CinematicSequenceID", design.CinematicSequenceId, ref changed);
                SetRaw(classes, row, "Required_Expansion", design.RequiredExpansion, ref changed);
                Notes.Add("Blank ChrClasses row. Server starting positions, actions and base stats still require explicit authoring.");
            }
            else if (row < 0)
            {
                var template = RowOf(classes, design.TemplateClassId);
                if (template < 0) throw new InvalidDataException($"ChrClasses has neither class {design.ClassId} nor template class {design.TemplateClassId}.");
                row = classes.File.CloneRowWithId(template, classes.Column("ID"), design.ClassId);
                _newClass = changed = true;
                Notes.Add($"New class {design.ClassId} copies the ChrClasses row of class {design.TemplateClassId}.");
            }
            // The female and male names follow a rename; an unchanged name leaves all three as they are.
            if (classes.Text(row, "Name_Lang[enUS]") != design.Name)
                foreach (var column in new[] { "Name_Lang[enUS]", "Name_Female_Lang[enUS]", "Name_Male_Lang[enUS]" }) SetText(classes, row, column, design.Name, ref changed);
            SetText(classes, row, "Filename", design.Token, ref changed);
            SetRaw(classes, row, "DisplayPower", (uint)design.Power, ref changed);
            if (changed) Touch("ChrClasses");
        }

        public void Tabs()
        {
            var tabs = T("TalentTab"); var changed = false;
            var owned = tabs.Rows.Where(row => (tabs.Raw(row, "ClassMask") & _mask) != 0 && tabs.Raw(row, "PetTalentMask") == 0).ToList();
            var free = owned.Where(row => tabs.Raw(row, "ClassMask") == _mask).Select(row => tabs.Raw(row, "ID")).ToList();
            var explicitIds = design.Trees.Where(tree => tree.TabId != 0).Select(tree => tree.TabId).ToHashSet();
            free.RemoveAll(explicitIds.Contains);
            var nextId = tabs.Rows.Select(row => tabs.Raw(row, "ID")).DefaultIfEmpty(0u).Max() + 1;
            var assigned = new List<uint>();
            foreach (var (tree, index) in design.Trees.Select((tree, index) => (tree, index)))
            {
                var id = tree.TabId != 0 ? tree.TabId : free.Count > 0 ? Take(free) : nextId++;
                var row = RowOf(tabs, id);
                if (row < 0)
                {
                    row = tabs.File.AddBlankRow(tabs.Column("ID"));
                    tabs.File.SetRaw(row, tabs.Column("ID"), id); changed = true;
                    Notes.Add($"New TalentTab {id} for {tree.Name}.");
                }
                SetText(tabs, row, "Name_Lang[enUS]", tree.Name, ref changed);
                if (tree.IconName.Length > 0) SetRaw(tabs, row, "SpellIconID", IconId(tree.IconName), ref changed);
                SetRaw(tabs, row, "ClassMask", _mask, ref changed);
                SetRaw(tabs, row, "PetTalentMask", 0, ref changed);
                SetRaw(tabs, row, "OrderIndex", (uint)index, ref changed);
                if (tree.Background.Length > 0) SetText(tabs, row, "BackgroundFile", tree.Background, ref changed);
                TabIds[tree.Key] = id; assigned.Add(id);
            }
            // Tabs the class no longer uses lose its bit. A tab left with no class would show for every class, so it goes.
            var removed = new List<int>();
            foreach (var row in owned.Where(row => !assigned.Contains(tabs.Raw(row, "ID"))))
            {
                var remaining = tabs.Raw(row, "ClassMask") & ~_mask;
                if (remaining == 0) { removed.Add(row); _removedTabs.Add(tabs.Raw(row, "ID")); Notes.Add($"TalentTab {tabs.Raw(row, "ID")} ({tabs.Text(row, "Name_Lang[enUS]")}) is no longer used and was removed."); }
                else SetRaw(tabs, row, "ClassMask", remaining, ref changed);
            }
            if (removed.Count > 0) { tabs.File.DeleteRows(removed); changed = true; }
            // The client lists a class's tabs in file order, not by OrderIndex: put the rows in tree order.
            var positions = tabs.Rows.Where(row => assigned.Contains(tabs.Raw(row, "ID"))).ToArray();
            var wanted = assigned.Select(id => RowOf(tabs, id)).ToArray();
            if (!positions.SequenceEqual(wanted))
            {
                var contents = wanted.Select(row => tabs.Schema.Columns.Select(column => tabs.File.GetRaw(row, column)).ToArray()).ToArray();
                for (var i = 0; i < positions.Length; i++)
                    foreach (var (column, value) in tabs.Schema.Columns.Zip(contents[i])) tabs.File.SetRaw(positions[i], column, value);
                changed = true;
            }
            if (changed) Touch("TalentTab");
        }

        private readonly HashSet<uint> _removedTabs = [];
        private static uint Take(List<uint> list) { var value = list[0]; list.RemoveAt(0); return value; }

        private uint IconId(string iconName)
        {
            var icons = T("SpellIcon");
            var name = iconName.ToLowerInvariant();
            foreach (var row in icons.Rows)
                if (ClassDataLibrary.IconBaseName(icons.Text(row, "TextureFilename")) == name) return icons.Raw(row, "ID");
            var added = icons.File.AddBlankRow(icons.Column("ID"));
            icons.File.SetDisplayValue(added, icons.Column("TextureFilename"), @"Interface\Icons\" + iconName);
            Touch("SpellIcon");
            Notes.Add($"Added SpellIcon {icons.Raw(added, "ID")} for {iconName}; the client needs Interface\\Icons\\{iconName}.blp.");
            return icons.Raw(added, "ID");
        }

        public void Talents()
        {
            var talents = T("Talent");
            var ours = TabIds.Values.Concat(_removedTabs).ToHashSet();
            var old = talents.Rows.Where(row => ours.Contains(talents.Raw(row, "TabID"))).ToArray();
            foreach (var row in old)
                for (var rank = 0; rank < TalentDesign.MaxRanks; rank++)
                    if (talents.Raw(row, $"SpellRank[{rank}]") is var spell and not 0) _retiredSpells.Add(spell);
            var before = old.Select(row => talents.Schema.Columns.Select(column => talents.File.GetRaw(row, column)).ToArray()).ToArray();
            talents.File.DeleteRows(old);
            var used = talents.Rows.Select(row => talents.Raw(row, "ID")).ToHashSet();
            var next = used.Concat(design.AllTalents.Select(t => t.TalentId)).DefaultIfEmpty(0u).Max() + 1;
            foreach (var tree in design.Trees)
                foreach (var talent in tree.Talents)
                {
                    var id = talent.TalentId != 0 && used.Add(talent.TalentId) ? talent.TalentId : NextFree(used, ref next);
                    TalentIds[talent.Key] = id;
                }
            var spellRows = DbcRecordIdentity.IndexRows(T("Spell").File, T("Spell").Schema.Columns, T("Spell").Schema.KeyStrategy);
            foreach (var tree in design.Trees)
                foreach (var talent in tree.Talents.OrderBy(t => t.Row).ThenBy(t => t.Column).ThenBy(t => TalentIds[t.Key]))
                {
                    var row = talents.File.AddBlankRow(talents.Column("ID"));
                    void Set(string column, uint value) => talents.File.SetRaw(row, talents.Column(column), value);
                    Set("ID", TalentIds[talent.Key]); Set("TabID", TabIds[tree.Key]); Set("TierID", (uint)talent.Row); Set("ColumnIndex", (uint)talent.Column);
                    var spells = talent.Ranks.Select((rank, index) => rank.SpellId != 0 ? rank.SpellId : NewSpell(talent, index, tree, spellRows)).ToArray();
                    for (var rank = 0; rank < spells.Length; rank++)
                    {
                        Set($"SpellRank[{rank}]", spells[rank]);
                        if (talent.Ranks[rank].SpellId != 0) UpdateSpell(talent, rank, spellRows);
                    }
                    TalentSpells[talent.Key] = spells;
                    if (talent.Requires is { } requirement && (design.FindTalent(requirement.TalentKey) is { } required ? TalentIds[required.Key] : requirement.TalentId) is var prerequisite and not 0)
                    {
                        Set("PrereqTalent[0]", prerequisite); Set("PrereqRank[0]", (uint)(requirement.Rank - 1));
                    }
                    else Set("PrereqRank[0]", talent.UnusedPrereqRank);
                    Set("Flags", talent.Flags); Set("RequiredSpellID", talent.RequiredSpellId);
                    Set("CategoryMask[0]", talent.CategoryMask0); Set("CategoryMask[1]", talent.CategoryMask1);
                }
            _retiredSpells.ExceptWith(TalentSpells.Values.SelectMany(spells => spells));
            // Rows are compared by ID: a tree's rows only have to stay together, so a different order alone is no change.
            var after = talents.Rows.Where(row => TabIds.ContainsValue(talents.Raw(row, "TabID"))).Select(row => talents.Schema.Columns.Select(column => talents.File.GetRaw(row, column)).ToArray()).OrderBy(row => row[0]).ToArray();
            before = before.OrderBy(row => row[0]).ToArray();
            if (before.Length != after.Length || before.Zip(after).Any(pair => !pair.First.SequenceEqual(pair.Second))) Touch("Talent");
        }

        private static uint NextFree(HashSet<uint> used, ref uint next)
        {
            while (!used.Add(next)) next++;
            return next++;
        }

        private uint NewSpell(TalentDesign talent, int rank, TalentTreeDesign tree, Dictionary<uint, int> spellRows)
        {
            var spell = T("Spell");
            var blank = design.TemplateClassId == 0 && options.PlaceholderTemplateSpellId == 0;
            if (_nextSpell == 0) _nextSpell = Math.Max(options.FirstNewSpellId, spellRows.Keys.DefaultIfEmpty(0u).Max() + 1);
            while (spellRows.ContainsKey(_nextSpell)) _nextSpell++;
            var id = _nextSpell++;
            int row;
            if (blank)
            {
                row = spell.File.AddBlankRow();
                spell.File.SetRaw(row, spell.Column("ID"), id);
                spell.File.SetRaw(row, spell.Column("Attributes"), SpellAttributePassive);
                spell.File.SetRaw(row, spell.Column("SpellClassSet"), design.SpellClassSet);
            }
            else row = spell.File.CloneRowWithId(TemplateSpell(spellRows), spell.Column("ID"), id);
            spellRows[id] = row;
            for (var effect = 0; effect < 3; effect++)
                foreach (var name in new[] { "Effect", "EffectDieSides", "EffectBasePoints", "EffectMechanic", "ImplicitTargetA", "ImplicitTargetB", "EffectRadiusIndex",
                             "EffectAura", "EffectAuraPeriod", "EffectChainTargets", "EffectItemType", "EffectMiscValue", "EffectMiscValueB", "EffectTriggerSpell" })
                    spell.File.SetRaw(row, spell.Column($"{name}[{effect}]"), 0);
            spell.File.SetRaw(row, spell.Column("Effect[0]"), EffectApplyAura);
            spell.File.SetRaw(row, spell.Column("EffectAura[0]"), AuraDummy);
            spell.File.SetRaw(row, spell.Column("ImplicitTargetA[0]"), TargetUnitCaster);
            spell.File.SetRaw(row, spell.Column("EffectBasePoints[0]"), (uint)rank);
            spell.File.SetDisplayValue(row, spell.Column("Name[enUS]"), talent.Name);
            spell.File.SetDisplayValue(row, spell.Column("NameSubtext[enUS]"), talent.Ranks.Count > 1 ? $"Rank {rank + 1}" : string.Empty);
            spell.File.SetDisplayValue(row, spell.Column("Description[enUS]"), talent.Ranks[rank].Description);
            spell.File.SetDisplayValue(row, spell.Column("AuraDescription[enUS]"), string.Empty);
            if (talent.IconName.Length > 0) spell.File.SetRaw(row, spell.Column("SpellIconID"), IconId(talent.IconName));
            Touch("Spell"); NewSpells++;
            if (tree.SkillLine != 0) _newSpellLines.Add((id, tree.SkillLine));
            return id;
        }

        private int _template = -1;
        private int TemplateSpell(Dictionary<uint, int> spellRows)
        {
            if (_template >= 0) return _template;
            var spell = T("Spell");
            bool Passive(uint id) => spellRows.TryGetValue(id, out var row) && (spell.Raw(row, "Attributes") & SpellAttributePassive) != 0;
            uint chosen = options.PlaceholderTemplateSpellId;
            if (chosen == 0) chosen = design.AllTalents.SelectMany(t => t.SpellIds).FirstOrDefault(Passive);
            if (chosen == 0)
            {
                var talents = T("Talent");
                chosen = talents.Rows.Select(row => talents.Raw(row, "SpellRank[0]")).FirstOrDefault(Passive);
            }
            if (chosen == 0 || !spellRows.TryGetValue(chosen, out _template)) throw new InvalidDataException("No passive talent spell to copy for placeholder spells; set a template spell ID.");
            Notes.Add($"Placeholder talent spells copy the attributes of spell {chosen} with one dummy aura.");
            return _template;
        }

        private void UpdateSpell(TalentDesign talent, int rank, Dictionary<uint, int> spellRows)
        {
            if (!options.UpdateSpellText || !spellRows.TryGetValue(talent.Ranks[rank].SpellId, out var row)) return;
            var spell = T("Spell"); var changed = false;
            var id = talent.Ranks[rank].SpellId;
            SetText(spell, row, "Name[enUS]", talent.Name, ref changed);
            var description = talent.Ranks[rank].Description;
            var current = spell.Text(row, "Description[enUS]");
            if (description.Length > 0 && description != current && description != library.RenderDescription(id, current))
                SetText(spell, row, "Description[enUS]", description, ref changed);
            if (talent.IconName.Length > 0 && !talent.IconName.Equals(library.SpellIconName(id), StringComparison.OrdinalIgnoreCase))
                SetRaw(spell, row, "SpellIconID", IconId(talent.IconName), ref changed);
            if (changed) Touch("Spell");
        }

        public void SkillLines()
        {
            if (!library.Has("SkillLineAbility")) { Notes.Add("SkillLineAbility.dbc is not in the source folder; spellbook rows were not written."); return; }
            var abilities = T("SkillLineAbility"); var changed = false;
            var bySpell = abilities.Rows.GroupBy(row => abilities.Raw(row, "Spell")).ToDictionary(group => group.Key, group => group.ToArray());
            void Add(uint spell, uint line)
            {
                if (bySpell.TryGetValue(spell, out var rows))
                {
                    if (rows.Any(row => (abilities.Raw(row, "ClassMask") & _mask) != 0 || abilities.Raw(row, "ClassMask") == 0)) return;
                    var first = rows[0]; SetRaw(abilities, first, "ClassMask", abilities.Raw(first, "ClassMask") | _mask, ref changed);
                    return;
                }
                if (line == 0) { Notes.Add($"Spell {spell} has no skill line, so it has no spellbook row; set the tree's skill line."); return; }
                var added = abilities.File.AddBlankRow(abilities.Column("ID"));
                abilities.File.SetRaw(added, abilities.Column("SkillLine"), line);
                abilities.File.SetRaw(added, abilities.Column("Spell"), spell);
                abilities.File.SetRaw(added, abilities.Column("ClassMask"), _mask);
                bySpell[spell] = [added]; changed = true;
            }
            foreach (var (spell, line) in _newSpellLines) Add(spell, line);
            var fallback = design.Trees.Select(t => t.SkillLine).FirstOrDefault(line => line != 0);
            foreach (var spell in design.Spells) Add(spell.SpellId, spell.SkillLine != 0 ? spell.SkillLine : fallback);
            if (options.RetireOldTalentSpells)
            {
                var remove = new List<int>();
                foreach (var spell in _retiredSpells)
                    foreach (var row in bySpell.GetValueOrDefault(spell) ?? [])
                    {
                        var mask = abilities.Raw(row, "ClassMask");
                        if ((mask & _mask) == 0) continue;
                        // ClassMask 0 means every class; a row only this class used is removed instead.
                        if ((mask & ~_mask) == 0) remove.Add(row);
                        else SetRaw(abilities, row, "ClassMask", mask & ~_mask, ref changed);
                    }
                if (remove.Count > 0) { abilities.File.DeleteRows(remove); changed = true; Notes.Add($"Removed {remove.Count} spellbook row(s) of talent spells the class no longer has."); }
            }
            if (changed) Touch("SkillLineAbility");
        }

        public void Proficiencies()
        {
            if (design.Skills.Count == 0 || !library.Has("SkillRaceClassInfo")) return;
            var info = T("SkillRaceClassInfo"); var changed = false;
            var known = ClassSkillCatalog.Armor.Concat(ClassSkillCatalog.Weapons).Select(s => s.Id).ToHashSet();
            var remove = new List<int>();
            foreach (var skill in known)
            {
                var rows = info.Rows.Where(row => info.Raw(row, "SkillID") == skill).ToArray();
                var wanted = design.Skills.Contains(skill);
                var has = rows.Any(row => (info.Raw(row, "ClassMask") & _mask) != 0);
                if (wanted && !has)
                {
                    if (rows.Length > 0) SetRaw(info, rows[0], "ClassMask", info.Raw(rows[0], "ClassMask") | _mask, ref changed);
                    else Notes.Add($"SkillRaceClassInfo has no {ClassSkillCatalog.Name(skill)} row to extend.");
                }
                else if (!wanted && has)
                    foreach (var row in rows.Where(row => (info.Raw(row, "ClassMask") & _mask) != 0))
                    {
                        var mask = info.Raw(row, "ClassMask") & ~_mask;
                        if (mask == 0) remove.Add(row); else SetRaw(info, row, "ClassMask", mask, ref changed);
                    }
            }
            if (remove.Count > 0) { info.File.DeleteRows(remove); changed = true; }
            if (changed) Touch("SkillRaceClassInfo");
        }

        public void CharacterCreation()
        {
            if (design.Races.Count == 0) return;
            var pairs = ReadCharBaseInfo(source);
            if (pairs is null) { Notes.Add("CharBaseInfo.dbc is not in the source folder; race/class pairs were not written."); return; }
            var wanted = design.Races.Select(race => (race, design.ClassId)).ToHashSet();
            var current = pairs.Where(pair => pair.Class == design.ClassId).ToHashSet();
            if (current.SetEquals(wanted)) return;
            CharBaseInfo = pairs.Where(pair => pair.Class != design.ClassId).Concat(wanted.OrderBy(pair => pair.race)).ToList();
        }

        public string Sql()
        {
            var sql = new StringBuilder();
            var id = design.ClassId; var mask = _mask.ToString(CultureInfo.InvariantCulture);
            sql.AppendLine($"-- Class Studio export: {design.Name} (class {id}, mask {mask}) for an AzerothCore world database.");
            sql.AppendLine("-- Talents and talent trees live in Talent.dbc and TalentTab.dbc; give the server the same DBC files as the client.");
            sql.AppendLine();
            var races = design.Races.Count > 0 ? string.Join(", ", design.Races) : null;
            if (_newClass && design.TemplateClassId == 0)
                sql.AppendLine("-- Incomplete for play. Author starting positions, actions and stats explicitly before deployment.");
            else if (_newClass && races is not null)
            {
                sql.AppendLine($"-- New class: copy starting positions, action bars and base stats from class {design.TemplateClassId}.");
                foreach (var (table, filter) in new[] { ("playercreateinfo", $"`class` = {design.TemplateClassId} AND `race` IN ({races})"),
                             ("playercreateinfo_action", $"`class` = {design.TemplateClassId} AND `race` IN ({races})"),
                             ("player_class_stats", $"`Class` = {design.TemplateClassId}") })
                {
                    var column = table == "player_class_stats" ? "Class" : "class";
                    sql.AppendLine($"DELETE FROM `{table}` WHERE `{column}` = {id};");
                    sql.AppendLine($"CREATE TEMPORARY TABLE `class_studio_copy` SELECT * FROM `{table}` WHERE {filter};");
                    sql.AppendLine($"UPDATE `class_studio_copy` SET `{column}` = {id};");
                    sql.AppendLine($"INSERT INTO `{table}` SELECT * FROM `class_studio_copy`;");
                    sql.AppendLine("DROP TEMPORARY TABLE `class_studio_copy`;");
                }
                sql.AppendLine();
            }
            var starting = design.Spells.Where(spell => spell.Starting).ToArray();
            sql.AppendLine("-- Spells every new character of the class starts with.");
            sql.AppendLine($"DELETE FROM `playercreateinfo_spell_custom` WHERE `classmask` = {mask};");
            if (starting.Length > 0)
                sql.AppendLine("INSERT INTO `playercreateinfo_spell_custom` (`racemask`, `classmask`, `Spell`, `Note`) VALUES\n" +
                    string.Join(",\n", starting.Select(spell => $"(0, {mask}, {spell.SpellId}, {Quote(spell.Name)})")) + ";");
            sql.AppendLine();
            if (options.TrainerId != 0)
            {
                var taught = design.Spells.Where(spell => !spell.Starting).OrderBy(spell => spell.Level).ThenBy(spell => spell.SpellId).ToArray();
                sql.AppendLine($"-- Class trainer {options.TrainerId}: every spell the class learns from a trainer. A higher rank requires the previous one.");
                sql.AppendLine($"DELETE FROM `trainer_spell` WHERE `TrainerId` = {options.TrainerId};");
                if (taught.Length > 0)
                {
                    var previous = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
                    var rows = new List<string>();
                    foreach (var spell in taught)
                    {
                        var name = library.Spells.GetValueOrDefault(spell.SpellId)?.Name ?? spell.Name;
                        var required = previous.GetValueOrDefault(name);
                        previous[name] = spell.SpellId;
                        rows.Add($"({options.TrainerId}, {spell.SpellId}, 0, 0, 0, {required}, 0, 0, {spell.Level}, 0)");
                    }
                    sql.AppendLine("INSERT INTO `trainer_spell` (`TrainerId`, `SpellId`, `MoneyCost`, `ReqSkillLine`, `ReqSkillRank`, `ReqAbility1`, `ReqAbility2`, `ReqAbility3`, `ReqLevel`, `VerifiedBuild`) VALUES\n" +
                        string.Join(",\n", rows) + ";");
                }
            }
            else sql.AppendLine("-- No trainer ID was given, so no trainer_spell rows were written.");
            return sql.ToString();
        }

        private static string Quote(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "''") + "'";
    }

    private static List<(uint Race, uint Class)>? ReadCharBaseInfo(string directory) =>
        File.Exists(Path.Combine(directory, "CharBaseInfo.dbc")) ? ClassDataLibrary.ReadCharBaseInfo(directory).ToList() : null;

    private static void WriteCharBaseInfo(string path, IReadOnlyList<(uint Race, uint Class)> pairs)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("WDBC"u8); writer.Write(pairs.Count); writer.Write(2); writer.Write(2); writer.Write(1);
        foreach (var (race, @class) in pairs) { writer.Write((byte)race); writer.Write((byte)@class); }
        writer.Write((byte)0);
    }
}
