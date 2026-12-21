using System.Text;
using WoWCrucible.Core;

/// <summary>Class Studio designs: import from DBC, legacy files, checks, merging, undo, drafts and the standard export.</summary>
internal static class ClassDesignTestSuite
{
    private static readonly DbcSchemaCatalog Schemas = DbcSchemaCatalog.CreateBuiltIn12340();

    private static void CheckClientCoverage()
    {
        static MemoryStream Table(params uint[] ids)
        {
            var data = new MemoryStream();
            using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
            writer.Write(0x43424457); writer.Write(ids.Length); writer.Write(1); writer.Write(4); writer.Write(1);
            foreach (var id in ids) writer.Write(id);
            writer.Write((byte)0);
            data.Position = 0;
            return data;
        }

        using var client = Table(1, 42, uint.MaxValue);
        using var source = Table(42, 1, 9);
        var result = PlaytestPreflight.Compare("Spell.dbc", "patch-test.MPQ", client, source);
        Require(result.ClientOnly.SequenceEqual(new[] { uint.MaxValue }) && result.SourceOnly.SequenceEqual(new uint[] { 9 }),
            "Equal row counts hid a missing client ID.");
        using var duplicate = Table(1, 1);
        client.Position = 0;
        try { PlaytestPreflight.Compare("Spell.dbc", "patch-test.MPQ", client, duplicate); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Duplicate IDs must stop an export check.");
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "Crucible-ClassDesign-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var dbc = Path.Combine(root, "dbc"); Directory.CreateDirectory(dbc);
            WriteFixture(dbc);
            CheckClientCoverage();
            if (OperatingSystem.IsWindows()) CheckLibrary(root, dbc);
            var library = ClassDataLibrary.Load(dbc);
            var paladin = library.ImportClass(2);
            Require(paladin.Name == "Paladin" && paladin.Token == "PALADIN" && paladin.Power == ClassPowerType.Mana, "Class identity was not read.");
            Require(paladin.Trees.Select(t => t.Name).SequenceEqual(["Holy", "Protection"]) && paladin.Trees[0].TabId == 10, "Trees were not read in order.");
            var power = paladin.Trees[0].Talents.Single(t => t.TalentId == 1000);
            var light = paladin.Trees[0].Talents.Single(t => t.TalentId == 1001);
            Require(power.Name == "Divine Power" && power.MaxRank == 2 && power.Ranks[1].SpellId == 102 && power.IconName == "spell_holy_power", "Ranks, spells or icon were not read.");
            Require(light.Requires?.TalentKey == power.Key && light.Requires.Rank == 2, "The requirement was not read.");
            Require(paladin.Races.SequenceEqual([1u, 3u]), "Races were not read from CharBaseInfo.");
            Require(ClassDesignValidator.Validate(paladin, library).All(i => i.Severity != ClassDesignSeverity.Error), "A valid imported class failed its check.");

            // Exporting an unchanged class writes no table.
            var unchanged = ClassDesignExporter.Export(paladin, new() { SourceDbcDirectory = dbc, OutputDirectory = Path.Combine(root, "same"), WriteSql = false });
            Require(unchanged.Files.Count == 0 && unchanged.TalentIds[light.Key] == 1001, "An unchanged class was rewritten: " + string.Join(", ", unchanged.Files));

            // Edit through the history: a new talent without a spell, a rename and a requirement.
            var history = new ClassDesignHistory(paladin);
            var added = new TalentDesign { Name = "Holy Zeal", Row = 1, Column = 0, IconName = "ability_parry", Ranks = [new() { Description = "Zeal one." }, new() { Description = "Zeal two." }] };
            history.Apply("Add a talent", d => d.Trees[1].Talents.Add(added));
            history.Apply("Rename", d => d.Trees[0].Name = "Light");
            history.Apply("Require", d => d.FindTalent(added.Key)!.Requires = new() { TalentKey = d.Trees[1].Talents[0].Key, Rank = 1 });
            Require(history.CanUndo && history.UndoLabel == "Require", "History did not record changes.");
            history.Undo(); Require(history.Design.FindTalent(added.Key)!.Requires is null, "Undo did not restore the previous design.");
            history.Redo(); Require(history.Design.FindTalent(added.Key)!.Requires is not null, "Redo did not reapply the change.");
            try { history.Apply("Broken", d => { d.Name = "Half done"; throw new InvalidOperationException("stop"); }); }
            catch (InvalidOperationException) { }
            Require(history.Design.Name == "Paladin" && history.UndoLabel == "Require", "A failed change left a half-applied design.");
            var edited = history.Design;

            var output = Path.Combine(root, "out");
            var result = ClassDesignExporter.Export(edited, new() { SourceDbcDirectory = dbc, OutputDirectory = output, TrainerId = 77 });
            Require(result.NewSpells == 2 && result.Files.Any(f => f.EndsWith("Spell.dbc")) && result.Files.Any(f => f.EndsWith("Talent.dbc")) && result.Files.Any(f => f.EndsWith("TalentTab.dbc")),
                "The export did not write the changed tables: " + string.Join(", ", result.Files));
            Require(File.ReadAllBytes(Path.Combine(dbc, "Talent.dbc")).Length == new FileInfo(Path.Combine(dbc, "Talent.dbc")).Length && ClassDataLibrary.Load(dbc).ImportClass(2).Trees[0].Name == "Holy", "The source folder changed.");
            var merged = Path.Combine(root, "merged"); Directory.CreateDirectory(merged);
            foreach (var file in Directory.GetFiles(dbc)) File.Copy(file, Path.Combine(merged, Path.GetFileName(file)));
            foreach (var file in Directory.GetFiles(output, "*.dbc")) File.Copy(file, Path.Combine(merged, Path.GetFileName(file)), true);
            // The last patch adds IDs missing from the server. A new export must not overwrite them.
            var archive = new PatchArchiveService();
            var list = Path.Combine(root, "archives.txt");
            foreach (var folder in new[] { dbc, merged })
                archive.Create(folder + ".MPQ", Directory.GetFiles(folder, "*.dbc")
                    .Select(file => new PatchEntry(file, @"DBFilesClient\" + Path.GetFileName(file))));
            File.WriteAllLines(list, [dbc + ".MPQ", merged + ".MPQ"]);
            var blocked = Path.Combine(root, "blocked");
            try
            {
                ClassDesignExporter.Export(edited, new() { SourceDbcDirectory = dbc, OutputDirectory = blocked, ClientArchiveList = list });
                throw new InvalidOperationException("An incomplete export was allowed.");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("source lacks client records") && ex.Message.Contains("merged.MPQ"))
            {
                Require(!Directory.Exists(blocked), "Rejected export left partial files.");
            }
            var reread = ClassDataLibrary.Load(merged).ImportClass(2);
            var zeal = reread.Trees[1].Talents.Single(t => t.Name == "Holy Zeal");
            Require(reread.Trees[0].Name == "Light" && zeal.MaxRank == 2 && zeal.Ranks.All(r => r.SpellId >= 105) && zeal.Requires is not null, "The exported tables did not read back as the design.");
            Require(ClassDataLibrary.Load(merged).Spells[zeal.Ranks[1].SpellId] is { Name: "Holy Zeal", Rank: "Rank 2", Description: "Zeal two." }, "Placeholder spell text was not written.");
            Require(ClassTableComparison.CompareStructure(merged, merged, 2).Lines.Count == 0, "A folder differs from itself.");
            var sql = File.ReadAllText(result.Files.Single(f => f.EndsWith(".sql")));
            Require(sql.Contains("playercreateinfo_spell_custom") && sql.Contains("`trainer_spell` WHERE `TrainerId` = 77"), "The SQL script is incomplete.");

            // Keeping the allocated IDs makes the next export write the same rows.
            ClassDesignExporter.KeepAllocatedIds(edited, result);
            Require(edited.FindTalent(added.Key)!.TalentId == result.TalentIds[added.Key] && edited.FindTalent(added.Key)!.Ranks[0].SpellId != 0, "Allocated IDs were not kept.");
            var again = ClassDesignExporter.Export(edited, new() { SourceDbcDirectory = merged, OutputDirectory = Path.Combine(root, "again"), WriteSql = false });
            Require(again.Files.Count == 0, "Re-exporting with kept IDs changed tables: " + string.Join(", ", again.Files));

            // A new class copies its template's rows.
            var templar = edited.Clone(); templar.Id = ClassDesign.NewKey(); templar.ClassId = 12; templar.TemplateClassId = 2; templar.Name = "Templar"; templar.Token = "TEMPLAR"; templar.Races = [1];
            foreach (var tree in templar.Trees) { tree.TabId = 0; foreach (var talent in tree.Talents) { talent.TalentId = 0; foreach (var rank in talent.Ranks) rank.SpellId = 0; } }
            var created = ClassDesignExporter.Export(templar, new() { SourceDbcDirectory = dbc, OutputDirectory = Path.Combine(root, "new") });
            var classes = ClassDataLibrary.LoadTable(Path.Combine(root, "new", "ChrClasses.dbc"));
            Require(classes.File.RowCount == 3 && File.ReadAllText(created.Files.Single(f => f.EndsWith(".sql"))).Contains("FROM `playercreateinfo` WHERE `class` = 2"), "A new class did not copy its template.");
            Require(ClassDataLibrary.ReadCharBaseInfo(Path.Combine(root, "new")).Contains((1u, 12u)), "Race/class pairs were not written.");
            Require(created.TabIds.Values.All(id => id > 11) && created.TalentIds.Values.All(id => id > 1001), "A new class reused another class's IDs.");

            var blank = new ClassDesign { Name = "Independent", Token = "INDEPENDENT", ClassId = 12, Races = [1],
                SpellClassSet = 77, ClassFlags = 12, CinematicSequenceId = 5, RequiredExpansion = 1,
                Trees = [new() { Name = "First", Talents = [new() { Name = "Independent talent", Ranks = [new()] }] }] };
            var fresh = ClassDesignExporter.Export(blank, new() { SourceDbcDirectory = dbc, OutputDirectory = Path.Combine(root, "blank") });
            var rows = ClassDataLibrary.LoadTable(Path.Combine(root, "blank", "ChrClasses.dbc"));
            var index = rows.Rows.Single(i => rows.Raw(i, "ID") == 12);
            Require(rows.Raw(index, "SpellClassSet") == 77 && rows.Raw(index, "Flags") == 12 &&
                rows.Raw(index, "CinematicSequenceID") == 5 && rows.Raw(index, "Required_Expansion") == 1 &&
                rows.Text(index, "Filename") == "INDEPENDENT" && rows.Raw(index, "PetNameToken") == 0 &&
                !File.ReadAllText(fresh.Files.Single(f => f.EndsWith(".sql"))).Contains("class_studio_copy"), "Blank class inherited a template.");
            var spells = ClassDataLibrary.LoadTable(Path.Combine(root, "blank", "Spell.dbc"));
            var generated = spells.Rows.Single(i => spells.Raw(i, "ID") == fresh.TalentSpells.Values.Single().Single());
            Require(spells.Raw(generated, "SpellClassSet") == 77 && spells.Raw(generated, "Attributes") == 0x40,
                "The blank talent did not use the authored spell family.");
            blank.ClassId = 2;
            Require(ClassDesignValidator.Validate(blank, library).Any(i => i.Severity == ClassDesignSeverity.Error && i.Message.Contains("occupied")),
                "A blank class could replace an existing class.");

            // Checks.
            var broken = edited.Clone();
            broken.Trees[0].Talents[0].Row = 1; broken.Trees[0].Talents[0].Column = 1;
            broken.Trees[1].Talents[0].Ranks.Add(new() { SpellId = 999999 });
            var issues = ClassDesignValidator.Validate(broken, library);
            Require(issues.Any(i => i.Message.Contains("share row")) && issues.Any(i => i.Message.Contains("not in Spell.dbc")) && issues.Any(i => i.Message.Contains("lower in the tree") || i.Message.Contains("share row")),
                "The check missed duplicate positions or missing spells: " + string.Join(" | ", issues.Select(i => i.Message)));
            var unreachable = new ClassDesign { Name = "X", Token = "X", ClassId = 3, Trees = [new() { Name = "T", Talents = [new() { Name = "Deep", Row = 4 }] }] };
            Require(ClassDesignValidator.Validate(unreachable).Any(i => i.Message.Contains("can never be learned")), "An unreachable row was not reported.");
            Require(ClassDesignValidator.Validate(new ClassDesign { Token = "bad token" }).Any(i => i.Severity == ClassDesignSeverity.Error && i.Message.Contains("token")), "A bad token passed.");

            // Merging: duplicates by spell and by name, requirements that follow, positions that move.
            var warrior = library.ImportClass(1);
            var target = edited.Clone();
            var report = ClassDesignMerger.Merge(target, target.Trees[1], warrior.Trees[0].Talents, MergeDuplicateAction.KeepExisting, library, "Warrior / Arms");
            Require(report.Added == 3 && report.Duplicates.Count == 1 && report.Duplicates[0].Reason == "same spell", "Merge did not find the duplicate: " + string.Join(", ", report.Duplicates));
            var follower = target.Trees[1].Talents.Single(t => t.Name == "Follow");
            Require(follower.Requires is not null && target.FindTalent(follower.Requires.TalentKey)!.Name == "Deflection" && follower.Origin == "Warrior / Arms", "A requirement did not follow its talent.");
            Require(ClassDesignValidator.Validate(target, library).All(i => !i.Message.Contains("share row")), "Merged talents overlap.");
            var replace = edited.Clone();
            var replaced = ClassDesignMerger.Merge(replace, replace.Trees[0], warrior.Trees[0].Talents, MergeDuplicateAction.UseIncoming, library);
            Require(replaced.Replaced == 1 && replace.Trees[0].Talents.Any(t => t.Name == "Shared Power"), "Replace did not swap the duplicate in.");

            // Drafts and files of the earlier web Class Studio.
            var store = new ClassDesignStore(Path.Combine(root, "drafts"));
            store.Save(edited);
            Require(store.LoadAll().Single().ToJson() == edited.ToJson(), "A draft did not round-trip.");
            var legacy = Path.Combine(root, "talents.json");
            File.WriteAllText(legacy, """{"name":"Templar","trees":[{"n":"Divine","t":[{"i":1627,"n":"Divine Power","m":2,"d":["a","b"],"s":[null,null],"x":1,"y":0,"iconname":"spell_holy_power"},{"i":900002,"n":"Healing Prayers","m":1,"d":["c"],"s":[48],"x":1,"y":1,"iconname":"spell_holy_prayerofhealing02","r":{"reqId":1627,"reqRank":2}}]}]}""");
            var imported = ClassDesignImport.FromFile(legacy);
            var prayers = imported.Trees[0].Talents[1];
            Require(imported.Trees[0].Talents[0].TalentId == 1627 && prayers.TalentId == 0 && prayers.Ranks[0].SpellId == 48 && prayers.Requires?.Rank == 2, "A web Class Studio talent file was not read.");
            var workspace = Path.Combine(root, "class-studio.json");
            File.WriteAllText(workspace, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["twc.class.9"] = File.ReadAllText(legacy), ["twc.layout.9"] = "{}" }));
            Require(ClassDesignImport.FromWebWorkspace(workspace) is [{ ClassId: 9, Name: "Templar" }], "Web Class Studio drafts were not found.");
            Console.WriteLine("PASS Class Studio designs: DBC import, checks, merge, undo, drafts, web files, unchanged/changed/new-class export, stable IDs and SQL.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>Two classes: Warrior (1, Arms) and Paladin (2, Holy and Protection), with their spells and icons.</summary>
    private static void CheckLibrary(string root, string dbc)
    {
        var client = Path.Combine(root, "client");
        var data = Path.Combine(client, "Data");
        Directory.CreateDirectory(data);
        var store = new ClassDesignStore(Path.Combine(root, "drafts-local"));
        var library = new ClientCreationLibrary(data, store);
        Require(library.ShouldAsk, "A newly linked client must offer local import.");
        library.Decline();
        Require(!new ClientCreationLibrary(client, store).ShouldAsk && !library.Ready, "Decline was lost.");
        var item = Path.Combine(root, "Item.dbc");
        File.Copy(Path.Combine(dbc, "ChrClasses.dbc"), item);
        Table(root, "ItemDisplayInfo", 25, (_, _) => { });
        var icon = Path.Combine(root, "icon.blp");
        BlpTextureService.EncodeBlp2(new RgbaTexture(8, 8, Enumerable.Repeat((byte)255, 256).ToArray()), icon);
        var entries = Directory.GetFiles(dbc, "*.dbc").Append(item).Append(Path.Combine(root, "ItemDisplayInfo.dbc"))
            .Select(file => new PatchEntry(file, @"DBFilesClient\" + Path.GetFileName(file))).ToList();
        entries.Add(new(icon, @"Interface\Icons\spell_holy_power.blp"));
        entries.Add(new(icon, @"Interface\Icons\unreferenced.blp"));
        new PatchArchiveService().Create(Path.Combine(data, "patch.MPQ"), entries);
        var tables = library.Import(false);
        Require(tables.Icons == 0 && library.Ready && !library.ShouldAsk, "Tables-only import failed.");
        var edited = Path.Combine(library.DirectoryPath, "Item.dbc");
        File.WriteAllText(edited, "local edit");
        var full = library.Import(true);
        Require(full.Icons == 2 && File.ReadAllText(edited) == "local edit", "Import lost edits or skipped unreferenced icons.");
        Require(File.Exists(new ClassStudioArtwork(store).FileOf(client, "unreferenced")), "Missing offline artwork.");
    }

    private static void WriteFixture(string directory)
    {
        Table(directory, "ChrClasses", 60, (file, add) =>
        {
            add([("ID", "1"), ("DisplayPower", "1"), ("Name_Lang[enUS]", "Warrior"), ("Filename", "WARRIOR")]);
            add([("ID", "2"), ("DisplayPower", "0"), ("Name_Lang[enUS]", "Paladin"), ("Filename", "PALADIN")]);
        });
        Table(directory, "SpellIcon", 2, (file, add) =>
        {
            add([("ID", "1"), ("TextureFilename", @"Interface\Icons\Spell_Holy_Power")]);
            add([("ID", "2"), ("TextureFilename", @"Interface\Icons\Ability_Parry")]);
        });
        Table(directory, "Spell", 234, (file, add) =>
        {
            foreach (var (id, name, rank, icon) in new[] { (101, "Divine Power", "Rank 1", 1), (102, "Divine Power", "Rank 2", 1), (103, "Holy Light", "", 1), (104, "Shield Wall", "", 2), (201, "Deflection", "", 2), (202, "Follow", "", 2), (203, "Shared Power", "", 1) })
                add([("ID", id.ToString()), ("Attributes", "64"), ("Name[enUS]", name), ("NameSubtext[enUS]", rank), ("Description[enUS]", name + " text."), ("SpellIconID", icon.ToString())]);
        });
        Table(directory, "TalentTab", 24, (file, add) =>
        {
            add([("ID", "10"), ("Name_Lang[enUS]", "Holy"), ("ClassMask", "2"), ("OrderIndex", "0"), ("SpellIconID", "1"), ("BackgroundFile", "PaladinHoly")]);
            add([("ID", "11"), ("Name_Lang[enUS]", "Protection"), ("ClassMask", "2"), ("OrderIndex", "1"), ("SpellIconID", "2"), ("BackgroundFile", "PaladinProtection")]);
            add([("ID", "5"), ("Name_Lang[enUS]", "Arms"), ("ClassMask", "1"), ("OrderIndex", "0"), ("SpellIconID", "2"), ("BackgroundFile", "WarriorArms")]);
        });
        Table(directory, "Talent", 23, (file, add) =>
        {
            add([("ID", "1000"), ("TabID", "10"), ("TierID", "0"), ("ColumnIndex", "1"), ("SpellRank[0]", "101"), ("SpellRank[1]", "102")]);
            add([("ID", "1001"), ("TabID", "10"), ("TierID", "1"), ("ColumnIndex", "1"), ("SpellRank[0]", "103"), ("PrereqTalent[0]", "1000"), ("PrereqRank[0]", "1")]);
            add([("ID", "1002"), ("TabID", "11"), ("TierID", "0"), ("ColumnIndex", "0"), ("SpellRank[0]", "104")]);
            add([("ID", "500"), ("TabID", "5"), ("TierID", "0"), ("ColumnIndex", "0"), ("SpellRank[0]", "201")]);
            add([("ID", "501"), ("TabID", "5"), ("TierID", "1"), ("ColumnIndex", "0"), ("SpellRank[0]", "202"), ("PrereqTalent[0]", "500")]);
            add([("ID", "502"), ("TabID", "5"), ("TierID", "0"), ("ColumnIndex", "2"), ("SpellRank[0]", "102")]);
            add([("ID", "503"), ("TabID", "5"), ("TierID", "0"), ("ColumnIndex", "3"), ("SpellRank[0]", "203")]);
        });
        using (var writer = new BinaryWriter(File.Create(Path.Combine(directory, "CharBaseInfo.dbc"))))
        {
            writer.Write("WDBC"u8); writer.Write(3); writer.Write(2); writer.Write(2); writer.Write(1);
            foreach (var (race, @class) in new[] { (1, 1), (1, 2), (3, 2) }) { writer.Write((byte)race); writer.Write((byte)@class); }
            writer.Write((byte)0);
        }
    }

    private static void Table(string directory, string name, int fields, Action<WdbcFile, Action<(string Column, string Value)[]>> fill)
    {
        var path = Path.Combine(directory, name + ".dbc");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(Encoding.ASCII.GetBytes("WDBC")); writer.Write(0); writer.Write(fields); writer.Write(fields * 4); writer.Write(1); writer.Write((byte)0);
        }
        var file = WdbcFile.Load(path);
        var columns = Schemas.ResolveColumns(name, fields).Columns;
        fill(file, values =>
        {
            var row = file.AddBlankRow();
            foreach (var (column, value) in values) file.SetDisplayValue(row, columns.Single(c => c.Name == column), value);
        });
        file.Save(path, createBackup: false);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
