using WoWCrucible.Core;

public static partial class CrucibleCommandLine
{
    private const string ClassUsage = """
        Usage:
          wowcrucible class list <dbc>
          wowcrucible class library <client-root> [--tables-only]
          wowcrucible class icons <client-root> [--refresh]
          wowcrucible class import <dbc> <class-id> --out=<design.json>
          wowcrucible class import-file <talents.json|class-studio.json> --out=<folder-or-design.json>
          wowcrucible class validate <design.json> [--dbc=<dbc>]
          wowcrucible class export <design.json> --dbc=<dbc> --out=<folder> [--trainer=<id>] [--first-spell=<id>]
              [--template-spell=<id>] [--archives=<ordered-archive-list>] [--no-sql] [--no-spell-text] [--keep-ids]
          wowcrucible class compare <dbc-a> <dbc-b> --class=<id> [--by-position]

        Class Studio designs from the command line. <dbc> is a DBC folder, or a server/client folder that holds one
        (dbc, data\dbc or DBFilesClient). import reads one class's trees, talents, ranks, requirements, spells and
        proficiencies from ChrClasses, TalentTab, Talent, Spell, SpellIcon, SkillLineAbility, SkillLine and
        SkillRaceClassInfo. import-file reads a talent file or the drafts of the earlier web Class Studio.
        validate lists errors (which stop an export) and warnings; with --dbc it also checks spells and icons exist.
        export writes the changed standard tables (ChrClasses, TalentTab, Talent, Spell, SpellIcon, SkillLineAbility,
        SkillRaceClassInfo, CharBaseInfo) and an AzerothCore SQL script into --out; the source folder is only read.
        --keep-ids writes the allocated talent, tab and spell IDs back into the design file. compare lists the
        differences between one class's TalentTab and Talent rows in two DBC folders, matched by ID; --by-position matches
        talents by tree and position instead and compares what the talent frame shows, listing ID-only differences last.
        Exit 3: validation errors or compare differences.
        """;

    internal static int ClassStudioCommand(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(ClassUsage); return args.Length == 0 ? 2 : 0; }
        var positional = args[1..].Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var options = args[1..].Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .ToDictionary(a => a[2..].Split('=', 2)[0].ToLowerInvariant(), a => a.Contains('=') ? a.Split('=', 2)[1] : "", StringComparer.Ordinal);
        string? Option(string name) => options.TryGetValue(name, out var value) && value.Length > 0 ? value : null;
        uint Number(string name) => Option(name) is { } text ? uint.Parse(text) : 0;
        switch (args[0].ToLowerInvariant())
        {
            case "library" when positional.Length == 1:
            {
                var library = new ClientCreationLibrary(positional[0], ClassDesignStore.Default);
                var result = library.Import(!options.ContainsKey("tables-only"), new Progress<string>(Console.WriteLine));
                Console.WriteLine($"{result.Tables} tables, {result.Icons} icons, {result.Missing} unavailable. {result.Directory}");
                if (result.Report is not null) Console.WriteLine(result.Report);
                return result.Missing == 0 ? 0 : 3;
            }
            case "icons" when positional.Length == 1:
            {
                var store = ClassDesignStore.Default;
                var names = ClassStudioArtwork.Names(store.LoadAll());
                var notices = new List<string>();
                var count = new ClassStudioArtwork(store).Import(positional[0], names, options.ContainsKey("refresh"), notices);
                Console.WriteLine($"Class Studio icons: {count}/{names.Length}");
                foreach (var notice in notices) Console.Error.WriteLine(notice);
                return count == names.Length ? 0 : 3;
            }
            case "list" when positional.Length == 1:
            {
                var library = ClassDataLibrary.Load(positional[0]);
                Console.WriteLine($"{library.Directory}");
                foreach (var info in library.Classes)
                {
                    var design = library.ImportForEditing(info.Id);
                    Console.WriteLine($"{info.Id,3}  {info.Name,-16} {info.Token,-14} {info.Power,-11} {string.Join(" / ", design.Trees.Select(t => $"{t.Name} ({t.Talents.Count})"))}");
                }
                return 0;
            }
            case "import" when positional.Length == 2 && Option("out") is { } output:
            {
                var design = ClassDataLibrary.Load(positional[0]).ImportForEditing(uint.Parse(positional[1]));
                File.WriteAllText(output, design.ToJson());
                Console.WriteLine($"{design.Name}: {design.Trees.Count} trees, {design.AllTalents.Count()} talents, {design.Spells.Count} spells -> {Path.GetFullPath(output)}");
                return 0;
            }
            case "import-file" when positional.Length == 1 && Option("out") is { } output:
            {
                var designs = Path.GetFileName(positional[0]).Equals("class-studio.json", StringComparison.OrdinalIgnoreCase)
                    ? ClassDesignImport.FromWebWorkspace(positional[0]) : [ClassDesignImport.FromFile(positional[0])];
                if (designs.Count == 0) { Console.Error.WriteLine("No class drafts were found."); return 3; }
                foreach (var design in designs)
                {
                    var path = designs.Count == 1 && output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? output : Path.Combine(output, design.Id + ".json");
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                    File.WriteAllText(path, design.ToJson());
                    Console.WriteLine($"{design.Name}: {design.Trees.Count} trees, {design.AllTalents.Count()} talents -> {Path.GetFullPath(path)}");
                }
                return 0;
            }
            case "validate" when positional.Length == 1:
            {
                var design = ClassDesign.FromJson(File.ReadAllText(positional[0]));
                var issues = ClassDesignValidator.Validate(design, Option("dbc") is { } dbc ? ClassDataLibrary.Load(dbc) : null);
                foreach (var issue in issues) Console.WriteLine($"{(issue.Severity == ClassDesignSeverity.Error ? "ERROR  " : "warning")} {issue.Message}");
                var errors = issues.Count(i => i.Severity == ClassDesignSeverity.Error);
                Console.WriteLine($"{design.Name}: {errors} error(s), {issues.Count - errors} warning(s).");
                return errors > 0 ? 3 : 0;
            }
            case "export" when positional.Length == 1 && Option("dbc") is { } dbc && Option("out") is { } output:
            {
                var design = ClassDesign.FromJson(File.ReadAllText(positional[0]));
                var result = ClassDesignExporter.Export(design, new()
                {
                    ClientArchiveList = Option("archives"),
                    SourceDbcDirectory = dbc, OutputDirectory = output, TrainerId = Number("trainer"), FirstNewSpellId = Number("first-spell"),
                    PlaceholderTemplateSpellId = Number("template-spell"), WriteSql = !options.ContainsKey("no-sql"), UpdateSpellText = !options.ContainsKey("no-spell-text")
                });
                foreach (var note in result.Notes) Console.WriteLine("note: " + note);
                foreach (var file in result.Files) Console.WriteLine("wrote " + file);
                Console.WriteLine($"{design.Name}: class {result.ClassId}, {result.TabIds.Count} trees, {result.TalentIds.Count} talents, {result.NewSpells} new spell(s).");
                if (options.ContainsKey("keep-ids"))
                {
                    ClassDesignExporter.KeepAllocatedIds(design, result);
                    File.WriteAllText(positional[0], design.ToJson());
                }
                return 0;
            }
            case "compare" when positional.Length == 2 && Option("class") is { } classText:
            {
                var differences = options.ContainsKey("by-position")
                    ? ClassTableComparison.CompareStructure(positional[0], positional[1], uint.Parse(classText))
                    : ClassTableComparison.Compare(positional[0], positional[1], uint.Parse(classText));
                foreach (var line in differences.Lines) Console.WriteLine(line);
                Console.WriteLine(differences.Summary);
                return differences.Lines.Count > 0 ? 3 : 0;
            }
            default:
                Console.Error.WriteLine("Unknown or incomplete class command. Run: wowcrucible class --help");
                return 2;
        }
    }
}
