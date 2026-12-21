using System.Globalization;

namespace WoWCrucible.Core;

public sealed record LibraryClass(uint Id, string Name, string Token, ClassPowerType Power);
public sealed record LibrarySpell(uint Id, string Name, string Rank, string Description, uint IconId, uint Level);

/// <summary>
/// The standard class tables of one DBC folder, read with exact 3.3.5 schemas: ChrClasses, TalentTab, Talent, Spell,
/// SpellIcon, SkillLineAbility, SkillLine and SkillRaceClassInfo. Class Studio uses it to start designs from existing
/// classes, to look up spells and icons, and to validate a design before export.
/// </summary>
public sealed class ClassDataLibrary
{
    private static readonly DbcSchemaCatalog Schemas = DbcSchemaCatalog.CreateBuiltIn12340();
    public static readonly string[] RequiredTables = ["ChrClasses", "TalentTab", "Talent", "Spell", "SpellIcon"];
    public static readonly string[] OptionalTables = ["SkillLineAbility", "SkillLine", "SkillRaceClassInfo"];

    public string Directory { get; }
    public IReadOnlyList<LibraryClass> Classes { get; }
    public IReadOnlyDictionary<uint, LibrarySpell> Spells { get; }
    public IReadOnlyDictionary<uint, string> Icons { get; }
    private readonly Dictionary<string, Table> _tables;
    private SpellDescriptionRenderer? _renderer;

    internal sealed record Table(WdbcFile File, DbcSchemaResolution Schema)
    {
        public DbcColumn Column(string name) => Schema.Columns.FirstOrDefault(column => column.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{File.LogicalTableName} has no {name} column.");
        public uint Raw(int row, string name) => File.GetRaw(row, Column(name));
        public string Text(int row, string name) => Convert.ToString(File.GetDisplayValue(row, Column(name)), CultureInfo.InvariantCulture) ?? string.Empty;
        public IEnumerable<int> Rows => Enumerable.Range(0, File.RowCount);
    }

    private ClassDataLibrary(string directory, Dictionary<string, Table> tables)
    {
        Directory = directory; _tables = tables;
        _advancement = new(() => CoAEditingTrees.Load(directory));
        var classes = tables["ChrClasses"];
        Classes = classes.Rows.Select(row => new LibraryClass(classes.Raw(row, "ID"), classes.Text(row, "Name_Lang[enUS]"), classes.Text(row, "Filename"),
            (ClassPowerType)classes.Raw(row, "DisplayPower"))).OrderBy(c => c.Id).ToArray();
        var icons = tables["SpellIcon"];
        Icons = icons.Rows.ToDictionary(row => icons.Raw(row, "ID"), row => IconBaseName(icons.Text(row, "TextureFilename")));
        var spell = tables["Spell"];
        var spells = new Dictionary<uint, LibrarySpell>(spell.File.RowCount);
        foreach (var row in spell.Rows)
        {
            var id = spell.Raw(row, "ID");
            spells[id] = new(id, spell.Text(row, "Name[enUS]"), spell.Text(row, "NameSubtext[enUS]"), spell.Text(row, "Description[enUS]"),
                spell.Raw(row, "SpellIconID"), spell.Raw(row, "SpellLevel"));
        }
        Spells = spells;
    }

    internal Table this[string name] => _tables[name];
    internal bool Has(string name) => _tables.ContainsKey(name);

    /// <summary>Finds the DBC folder in a server, data or client-extract folder, as the rest of Crucible does.</summary>
    public static string? FindDirectory(string path) => ClassStudioDataService.FindTableDirectory(path);

    public static ClassDataLibrary Load(string path)
    {
        var directory = FindDirectory(path) ?? throw new DirectoryNotFoundException($"No Spell.dbc in {path} or its dbc, data\\dbc or DBFilesClient folder.");
        var tables = new Dictionary<string, Table>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in RequiredTables.Concat(OptionalTables))
        {
            var file = Path.Combine(directory, name + ".dbc");
            if (!File.Exists(file))
            {
                if (RequiredTables.Contains(name)) throw new FileNotFoundException($"{name}.dbc is missing from {directory}.", file);
                continue;
            }
            tables[name] = LoadTable(file);
        }
        return new(directory, tables);
    }

    internal static Table LoadTable(string path)
    {
        var file = WdbcFile.Load(path);
        var schema = Schemas.ResolveColumns(file.LogicalTableName, file.FieldCount);
        if (schema.MatchKind != DbcSchemaMatchKind.NamedMatch)
            throw new InvalidDataException($"{Path.GetFileName(path)} has {file.FieldCount} fields; Class Studio reads the standard 3.3.5 (12340) layout only.");
        return new(file, schema);
    }

    public static string IconBaseName(string texture)
    {
        var name = texture.Replace('/', '\\');
        name = name[(name.LastIndexOf('\\') + 1)..];
        return (name.EndsWith(".blp", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }

    public string SpellIconName(uint spellId) => Spells.TryGetValue(spellId, out var spell) && Icons.TryGetValue(spell.IconId, out var icon) ? icon : string.Empty;

    /// <summary>A spell description with $-variables filled in from this folder's Spell data.</summary>
    public string RenderDescription(uint spellId, string text)
    {
        if (string.IsNullOrEmpty(text) || !SpellDescriptionRenderer.HasInstructions(text)) return text;
        try
        {
            _renderer ??= SpellTooltipService.CreateRenderer(this["Spell"].File);
            return _renderer.Render(text, spellId).Text;
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or KeyNotFoundException) { return SpellDescriptionRenderer.PlainText(text); }
    }

    /// <summary>The class exactly as these tables define it: trees, talents, ranks, requirements, spells and proficiencies.</summary>
    private void ImportStandardTrees(ClassDesign design, uint mask)
    {
        var tabs = this["TalentTab"]; var talents = this["Talent"];
        var classTabs = tabs.Rows.Where(row => (tabs.Raw(row, "ClassMask") & mask) != 0 && tabs.Raw(row, "PetTalentMask") == 0)
            .OrderBy(row => tabs.Raw(row, "OrderIndex")).ThenBy(row => row).ToArray();
        var byTalentId = new Dictionary<uint, TalentDesign>();
        var prerequisites = new List<(TalentDesign Talent, uint Required, uint Rank)>();
        foreach (var tabRow in classTabs)
        {
            var tabId = tabs.Raw(tabRow, "ID");
            var tree = new TalentTreeDesign
            {
                Name = tabs.Text(tabRow, "Name_Lang[enUS]"), TabId = tabId, Background = tabs.Text(tabRow, "BackgroundFile"),
                IconName = Icons.GetValueOrDefault(tabs.Raw(tabRow, "SpellIconID")) ?? string.Empty
            };
            foreach (var row in talents.Rows.Where(row => talents.Raw(row, "TabID") == tabId)
                         .OrderBy(row => talents.Raw(row, "TierID")).ThenBy(row => talents.Raw(row, "ColumnIndex")))
            {
                var spells = Enumerable.Range(0, TalentDesign.MaxRanks).Select(i => talents.Raw(row, $"SpellRank[{i}]")).TakeWhile(id => id != 0).ToArray();
                var first = spells.Length > 0 && Spells.TryGetValue(spells[0], out var spell) ? spell : null;
                var talent = new TalentDesign
                {
                    TalentId = talents.Raw(row, "ID"), Name = first?.Name ?? $"Talent {talents.Raw(row, "ID")}",
                    Row = (int)talents.Raw(row, "TierID"), Column = (int)talents.Raw(row, "ColumnIndex"),
                    IconName = spells.Length > 0 ? SpellIconName(spells[0]) : string.Empty,
                    Ranks = spells.Select(id => new TalentRank { SpellId = id, Description = Spells.GetValueOrDefault(id)?.Description ?? string.Empty }).ToList(),
                    Flags = talents.Raw(row, "Flags"), RequiredSpellId = talents.Raw(row, "RequiredSpellID"),
                    CategoryMask0 = talents.Raw(row, "CategoryMask[0]"), CategoryMask1 = talents.Raw(row, "CategoryMask[1]")
                };
                if (talent.Ranks.Count == 0) talent.Ranks.Add(new());
                tree.Talents.Add(talent);
                byTalentId[talent.TalentId] = talent;
                var required = talents.Raw(row, "PrereqTalent[0]");
                if (required != 0) prerequisites.Add((talent, required, talents.Raw(row, "PrereqRank[0]")));
                else talent.UnusedPrereqRank = talents.Raw(row, "PrereqRank[0]");
            }
            design.Trees.Add(tree);
        }
        foreach (var (talent, required, rank) in prerequisites)
            talent.Requires = byTalentId.TryGetValue(required, out var target)
                ? new() { TalentKey = target.Key, Rank = (int)rank + 1 }
                : new() { TalentId = required, Rank = (int)rank + 1 };
    }

    private readonly Lazy<CoAEditingTrees?> _advancement;

    public ClassDesign ImportForEditing(uint classId) =>
        ImportClass(classId, classId >= 12 ? _advancement.Value : null);

    public ClassDesign ImportClass(uint classId) => ImportClass(classId, null);

    private ClassDesign ImportClass(uint classId, CoAEditingTrees? advancement)
    {
        var info = Classes.FirstOrDefault(c => c.Id == classId) ?? throw new KeyNotFoundException($"ChrClasses has no class {classId}.");
        var mask = 1u << (int)(classId - 1);
        var design = new ClassDesign
        {
            Name = info.Name, Token = info.Token, ClassId = classId, TemplateClassId = classId, Power = info.Power,
            Origin = $"{Path.GetFileName(Directory)} class {classId}"
        };
        if (advancement?.TryPopulate(design, this) != true) ImportStandardTrees(design, mask);

        var talentSpells = design.AllTalents.SelectMany(t => t.SpellIds).ToHashSet();
        if (Has("SkillLineAbility") && Has("SkillLine"))
        {
            var lines = this["SkillLine"];
            var classLines = lines.Rows.Where(row => lines.Raw(row, "CategoryID") == 7).ToDictionary(row => lines.Raw(row, "ID"), row => lines.Text(row, "DisplayName_Lang[enUS]"));
            var abilities = this["SkillLineAbility"];
            var seen = new HashSet<uint>();
            foreach (var row in abilities.Rows)
            {
                var line = abilities.Raw(row, "SkillLine"); var spellId = abilities.Raw(row, "Spell");
                if (!classLines.ContainsKey(line) || (abilities.Raw(row, "ClassMask") & mask) == 0 || talentSpells.Contains(spellId) || !seen.Add(spellId)) continue;
                if (!Spells.TryGetValue(spellId, out var spell)) continue;
                design.Spells.Add(new() { SpellId = spellId, Level = Math.Max(1, spell.Level), Name = spell.Name + (spell.Rank.Length > 0 ? $" ({spell.Rank})" : ""), SkillLine = line });
            }
            // The spellbook tab of each tree is the class skill line most of its talent spells belong to.
            foreach (var tree in design.Trees)
            {
                var spellIds = tree.Talents.SelectMany(t => t.SpellIds).ToHashSet();
                tree.SkillLine = abilities.Rows.Where(row => spellIds.Contains(abilities.Raw(row, "Spell")) && classLines.ContainsKey(abilities.Raw(row, "SkillLine")))
                    .GroupBy(row => abilities.Raw(row, "SkillLine")).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
            }
        }
        if (Has("SkillRaceClassInfo"))
        {
            var info2 = this["SkillRaceClassInfo"];
            var known = ClassSkillCatalog.Armor.Concat(ClassSkillCatalog.Weapons).Select(s => s.Id).ToHashSet();
            design.Skills = info2.Rows.Where(row => (info2.Raw(row, "ClassMask") & mask) != 0 && known.Contains(info2.Raw(row, "SkillID")))
                .Select(row => info2.Raw(row, "SkillID")).Distinct().Order().ToList();
        }
        design.Races = ReadCharBaseInfo(Directory).Where(pair => pair.Class == classId).Select(pair => pair.Race).Distinct().Order().ToList();
        design.Normalize();
        return design;
    }

    /// <summary>CharBaseInfo.dbc: the race/class pairs the character screen offers, one byte each.</summary>
    public static IReadOnlyList<(uint Race, uint Class)> ReadCharBaseInfo(string directory)
    {
        var path = Path.Combine(directory, "CharBaseInfo.dbc");
        if (!File.Exists(path)) return [];
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || !bytes.AsSpan(0, 4).SequenceEqual("WDBC"u8)) return [];
        var rows = BitConverter.ToInt32(bytes, 4); var size = BitConverter.ToInt32(bytes, 12);
        if (size < 2 || 20L + (long)rows * size > bytes.Length) return [];
        return Enumerable.Range(0, rows).Select(row => ((uint)bytes[20 + row * size], (uint)bytes[21 + row * size])).ToArray();
    }
}
