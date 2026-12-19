using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WoWCrucible.Core;

/// <summary>
/// One class as Class Studio edits it: identity, proficiencies, spell list and talent trees. It maps onto the standard
/// 3.3.5 tables (ChrClasses, TalentTab, Talent, Spell, SkillLineAbility, SkillRaceClassInfo) and AzerothCore SQL.
/// Zero IDs mean "allocate on export".
/// </summary>
public sealed class ClassDesign
{
    public const int CurrentFormatVersion = 1;
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string Id { get; set; } = NewKey();
    public string Name { get; set; } = "New class";
    /// <summary>ChrClasses.Filename, such as PALADIN. The client uses it for class colours, icons and scripts.</summary>
    public string Token { get; set; } = "NEWCLASS";
    /// <summary>The ChrClasses ID this design is exported as (1–31, because class masks are 32 bits). 0 = not chosen yet.</summary>
    public uint ClassId { get; set; }
    /// <summary>For a class that does not exist yet: the class whose ChrClasses, starting and stat rows are copied.</summary>
    public uint TemplateClassId { get; set; }
    // Zero means an explicitly blank row. Other IDs opt into copying existing data.
    public uint SpellClassSet { get; set; }
    public uint ClassFlags { get; set; }
    public uint CinematicSequenceId { get; set; }
    public uint RequiredExpansion { get; set; }
    public ClassPowerType Power { get; set; } = ClassPowerType.Mana;
    /// <summary>Race IDs that can create this class.</summary>
    public List<uint> Races { get; set; } = [];
    /// <summary>SkillLine IDs of the armour and weapon proficiencies the class can learn.</summary>
    public List<uint> Skills { get; set; } = [];
    /// <summary>Abilities the class learns outside its talents.</summary>
    public List<ClassSpellEntry> Spells { get; set; } = [];
    public List<TalentTreeDesign> Trees { get; set; } = [];
    /// <summary>Where the design came from, e.g. "Talent.dbc class 2" or "talents-v6.json".</summary>
    public string Origin { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;

    public uint ClassMask => ClassId is >= 1 and <= 32 ? 1u << (int)(ClassId - 1) : 0;
    public IEnumerable<TalentDesign> AllTalents => Trees.SelectMany(tree => tree.Talents);
    public TalentDesign? FindTalent(string key) => AllTalents.FirstOrDefault(talent => talent.Key == key);
    public TalentTreeDesign? TreeOf(TalentDesign talent) => Trees.FirstOrDefault(tree => tree.Talents.Contains(talent));

    public static string NewKey() => Guid.NewGuid().ToString("N")[..12];

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ClassDesign FromJson(string json)
    {
        var design = JsonSerializer.Deserialize<ClassDesign>(json, Json) ?? throw new InvalidDataException("The class design is empty.");
        if (design.FormatVersion > CurrentFormatVersion) throw new InvalidDataException($"This class design was written by a newer Crucible (format {design.FormatVersion}).");
        design.Normalize();
        return design;
    }

    public ClassDesign Clone() => FromJson(ToJson());

    /// <summary>Repairs what an older or hand-edited file may lack, so editors never see null lists or missing keys.</summary>
    public void Normalize()
    {
        Races ??= []; Skills ??= []; Spells ??= []; Trees ??= [];
        var keys = new HashSet<string>();
        foreach (var tree in Trees)
        {
            tree.Talents ??= [];
            if (string.IsNullOrWhiteSpace(tree.Key) || !keys.Add(tree.Key)) { tree.Key = NewKey(); keys.Add(tree.Key); }
            foreach (var talent in tree.Talents)
            {
                talent.Ranks ??= [];
                if (talent.Ranks.Count == 0) talent.Ranks.Add(new());
                if (string.IsNullOrWhiteSpace(talent.Key) || !keys.Add(talent.Key)) { talent.Key = NewKey(); keys.Add(talent.Key); }
            }
        }
    }
}

public enum ClassPowerType : uint { Mana = 0, Rage = 1, Focus = 2, Energy = 3, Happiness = 4, Runes = 5, RunicPower = 6 }

public sealed class ClassSpellEntry
{
    public uint SpellId { get; set; }
    /// <summary>Level the trainer teaches it at; 1 with <see cref="Starting"/> means the character starts with it.</summary>
    public uint Level { get; set; } = 1;
    public bool Starting { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>SkillLine that holds the spell in the spellbook. 0 = the tree's skill line or the class's first.</summary>
    public uint SkillLine { get; set; }
}

public sealed class TalentTreeDesign
{
    public string Key { get; set; } = ClassDesign.NewKey();
    public string Name { get; set; } = "New tree";
    /// <summary>TalentTab ID to write; 0 = reuse one of the class's tabs or allocate a new one.</summary>
    public uint TabId { get; set; }
    public string IconName { get; set; } = string.Empty;
    /// <summary>TalentTab.BackgroundFile, such as PaladinHoly (Interface\TalentFrame\&lt;name&gt;-TopLeft.blp).</summary>
    public string Background { get; set; } = string.Empty;
    /// <summary>SkillLine of this specialisation in the spellbook; 0 = unknown.</summary>
    public uint SkillLine { get; set; }
    public List<TalentDesign> Talents { get; set; } = [];

    public TalentDesign? At(int row, int column) => Talents.FirstOrDefault(talent => talent.Row == row && talent.Column == column);
}

public sealed class TalentDesign
{
    public const int Rows = 11;
    public const int Columns = 4;
    public const int MaxRanks = 9;

    public string Key { get; set; } = ClassDesign.NewKey();
    /// <summary>Talent.dbc ID; 0 = allocate on export.</summary>
    public uint TalentId { get; set; }
    public string Name { get; set; } = "New talent";
    public int Row { get; set; }
    public int Column { get; set; }
    public string IconName { get; set; } = string.Empty;
    public List<TalentRank> Ranks { get; set; } = [new()];
    public TalentRequirement? Requires { get; set; }
    /// <summary>Talent.Flags, RequiredSpellID and CategoryMask, kept so an imported talent exports unchanged.</summary>
    public uint Flags { get; set; }
    public uint RequiredSpellId { get; set; }
    public uint CategoryMask0 { get; set; }
    public uint CategoryMask1 { get; set; }
    /// <summary>A few stock rows have a PrereqRank without a required talent; the value is kept so they export unchanged.</summary>
    public uint UnusedPrereqRank { get; set; }
    /// <summary>Where a merged talent came from, e.g. "Priest / Discipline".</summary>
    public string Origin { get; set; } = string.Empty;

    [JsonIgnore] public int MaxRank => Ranks.Count;
    [JsonIgnore] public IEnumerable<uint> SpellIds => Ranks.Select(rank => rank.SpellId).Where(id => id != 0);
}

public sealed class TalentRank
{
    /// <summary>Spell this rank teaches; 0 = export creates a new passive placeholder spell.</summary>
    public uint SpellId { get; set; }
    public string Description { get; set; } = string.Empty;
}

public sealed class TalentRequirement
{
    public string TalentKey { get; set; } = string.Empty;
    /// <summary>Points needed in the required talent, 1-based.</summary>
    public int Rank { get; set; } = 1;
    /// <summary>A Talent.dbc ID kept as it is when the required talent is not part of this class (stock data has a few).</summary>
    public uint TalentId { get; set; }
}

/// <summary>Drafts on disk: one JSON file per class design, written atomically after every change.</summary>
public sealed class ClassDesignStore(string directory)
{
    public string Directory { get; } = Path.GetFullPath(directory);
    public static ClassDesignStore Default => new(Path.Combine(CruciblePaths.SettingsDirectory, "ClassStudio"));

    public IReadOnlyList<ClassDesign> LoadAll(List<string>? problems = null)
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var designs = new List<ClassDesign>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try { designs.Add(ClassDesign.FromJson(File.ReadAllText(path))); }
            catch (Exception error) when (error is JsonException or InvalidDataException or IOException) { problems?.Add($"{Path.GetFileName(path)}: {error.Message}"); }
        }
        return designs.OrderBy(design => design.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public string PathOf(ClassDesign design) => Path.Combine(Directory, design.Id + ".json");

    public void Save(ClassDesign design)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathOf(design);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, design.ToJson(), new UTF8Encoding(false));
        File.Move(temporary, path, true);
    }

    public void Delete(ClassDesign design)
    {
        var path = PathOf(design);
        if (File.Exists(path)) File.Delete(path);
    }
}

/// <summary>Undo and redo over whole-design snapshots. Every change is one step with a label.</summary>
public sealed class ClassDesignHistory
{
    private const int Limit = 300;
    private readonly LinkedList<(string Label, string Json)> _undo = new();
    private readonly Stack<(string Label, string Json)> _redo = new();
    public ClassDesign Design { get; private set; }
    public event EventHandler? Changed;

    public ClassDesignHistory(ClassDesign design) => Design = design;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Last?.Value.Label;
    public string? RedoLabel => _redo.TryPeek(out var next) ? next.Label : null;

    /// <summary>Applies one change. A change that throws leaves the design exactly as it was.</summary>
    public void Apply(string label, Action<ClassDesign> change)
    {
        var before = Design.ToJson();
        try { change(Design); }
        catch { Design = ClassDesign.FromJson(before); throw; }
        if (Design.ToJson() == before) return;
        Design.ModifiedUtc = DateTimeOffset.UtcNow;
        _undo.AddLast((label, before));
        if (_undo.Count > Limit) _undo.RemoveFirst();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undo.Last is not { } last) return false;
        _undo.RemoveLast();
        _redo.Push((last.Value.Label, Design.ToJson()));
        Design = ClassDesign.FromJson(last.Value.Json);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var next)) return false;
        _undo.AddLast((next.Label, Design.ToJson()));
        Design = ClassDesign.FromJson(next.Json);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

/// <summary>Standard WotLK skill lines Class Studio offers as proficiencies.</summary>
public static class ClassSkillCatalog
{
    public static readonly IReadOnlyList<(uint Id, string Name)> Armor =
        [(415, "Cloth"), (414, "Leather"), (413, "Mail"), (293, "Plate"), (433, "Shield")];

    public static readonly IReadOnlyList<(uint Id, string Name)> Weapons =
        [(43, "Swords"), (55, "Two-handed swords"), (44, "Axes"), (172, "Two-handed axes"), (54, "Maces"), (160, "Two-handed maces"),
         (229, "Polearms"), (136, "Staves"), (473, "Fist weapons"), (173, "Daggers"), (45, "Bows"), (46, "Guns"), (226, "Crossbows"),
         (176, "Thrown"), (228, "Wands")];

    public static readonly IReadOnlyList<(uint Id, string Name)> Races =
        [(1, "Human"), (2, "Orc"), (3, "Dwarf"), (4, "Night Elf"), (5, "Undead"), (6, "Tauren"), (7, "Gnome"), (8, "Troll"), (10, "Blood Elf"), (11, "Draenei")];

    public static string Name(uint id) => Armor.Concat(Weapons).FirstOrDefault(skill => skill.Id == id).Name ?? $"Skill {id}";
}
