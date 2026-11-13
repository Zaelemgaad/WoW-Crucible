using System.Buffers.Binary;
using System.Text;
using WoWCrucible.Core;

/// <summary>data export/build: TSV cells, DBC tables back to identical bytes, and world SQL from TSV.</summary>
internal static class GameDataTextTestSuite
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Game data text: " + message);
    }

    // ID, a float, a byte and padding, a string, and a localized string (16 slots + flags).
    private const string Definition = "COLUMNS\nint ID\nfloat Scale\nint Kind\nint Pad\nstring Path\nlocstring Name_lang\n\nBUILD 3.3.5.12340\n$id$ID<32>\nScale\nKind<u8>\nPad<u8>[3]\nPath\nName_lang\n";

    private static byte[] Table(IReadOnlyList<(uint Id, uint ScaleBits, string Path, string Name, string German)> rows, bool leadingNul, uint? brokenOffset = null, int brokenAt = 16 + 9 * 4)
    {
        var block = new List<byte>(); var offsets = new Dictionary<string, uint>();
        if (leadingNul) { block.Add(0); offsets[""] = 0; }
        uint Intern(string text)
        {
            if (offsets.TryGetValue(text, out var offset)) return offset;
            offset = (uint)block.Count; block.AddRange(Encoding.UTF8.GetBytes(text)); block.Add(0); offsets[text] = offset; return offset;
        }
        const int size = 4 + 4 + 4 + 4 + 17 * 4;
        var records = new byte[rows.Count * size];
        for (var i = 0; i < rows.Count; i++)
        {
            var span = records.AsSpan(i * size, size); var row = rows[i];
            BinaryPrimitives.WriteUInt32LittleEndian(span, row.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(span[4..], row.ScaleBits);
            span[8] = (byte)row.Id;
            BinaryPrimitives.WriteUInt32LittleEndian(span[12..], Intern(row.Path));
            BinaryPrimitives.WriteUInt32LittleEndian(span[16..], Intern(row.Name));
            for (var locale = 1; locale < 16; locale++) BinaryPrimitives.WriteUInt32LittleEndian(span[(16 + locale * 4)..], Intern(locale == 3 ? row.German : ""));
            BinaryPrimitives.WriteUInt32LittleEndian(span[80..], 0xFF01FE);
        }
        if (brokenOffset is { } broken) BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(brokenAt), broken);
        var bytes = new byte[20 + records.Length + block.Count];
        "WDBC"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), rows.Count);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 22);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), size);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), block.Count);
        records.CopyTo(bytes, 20); block.ToArray().CopyTo(bytes, 20 + records.Length);
        return bytes;
    }

    public static void Run(string corpus)
    {
        foreach (var text in new[] { "", "plain", "tab\there", "line\nbreak\r\n", "back\\slash", "\\N", "nul\0byte" })
            Require(GameDataTsv.Unescape(GameDataTsv.Escape(text)) == text && !GameDataTsv.Escape(text).Contains('\t') && !GameDataTsv.Escape(text).Contains('\n'), $"escape {text}");
        Require(GameDataTsv.Escape("\\N") != GameDataTsv.Null, "a \\N string is not NULL");
        byte[] invalid = [0x41, 0xFF, 0xC3, 0x0A];
        Require(GameDataTsv.EncodeBytes(invalid) == "A\\xFF\\xC3\\n" && GameDataTsv.DecodeBytes(GameDataTsv.EncodeBytes(invalid)).SequenceEqual(invalid), "invalid UTF-8 survives as \\xHH");
        Require(GameDataTsv.DecodeBytes(GameDataTsv.EncodeBytes(Encoding.UTF8.GetBytes("Ünïcode ✓"))).SequenceEqual(Encoding.UTF8.GetBytes("Ünïcode ✓")), "UTF-8 text stays text");

        var root = Path.Combine(Path.GetTempPath(), "crucible-gamedata-" + Guid.NewGuid().ToString("N"));
        try
        {
            var defs = Path.Combine(root, "defs"); Directory.CreateDirectory(defs);
            File.WriteAllText(Path.Combine(defs, "Sample.dbd"), Definition);
            string[] roots = [defs];
            (uint, uint, string, string, string)[] rows =
            [
                (1, BitConverter.SingleToUInt32Bits(1.5f), "World\\a.m2", "First", ""),
                (2, 0x7FC00001, "", "Second\twith tab", "Zweite"),
                (5, BitConverter.SingleToUInt32Bits(-0f), "World\\a.m2", "", ""),
            ];
            (uint, uint, string, string, string)[] english = rows.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, "")).ToArray();
            foreach (var leading in new[] { true, false })
            {
                // en-US only: a table whose other locales are empty rebuilds byte for byte, with no locale file.
                var source = Table(english, leading);
                var tsv = Path.Combine(root, "dbc", "server", "Sample.tsv");
                var entry = GameDataDbcService.ExportTable(source, "server", "Sample.dbc", tsv, roots, out var message);
                Require(entry.Strings == (leading ? "blizzard" : "inline") && message.Length == 0 && entry.Parts.Length == 0, $"layout {entry.Strings}: {message}");
                var header = File.ReadLines(tsv).First().Split('\t');
                Require(header.Contains("Name_lang[enUS]") && !header.Contains("Name_lang[deDE]") && header.Contains("Name_lang[Flags]"), "other locales leave the TSV");
                Require(!File.Exists(Path.ChangeExtension(tsv, ".locales.tsv")), "no locale file");
                Require(File.ReadAllText(tsv).Contains("0x7FC00001") && File.ReadAllText(tsv).Contains("\t-0\t"), "NaN payload and -0 are exact");
                var rebuilt = GameDataDbcService.BuildTable(entry, tsv, roots);
                Require(rebuilt.AsSpan().SequenceEqual(source), $"byte-identical rebuild ({(leading ? "blizzard" : "inline")})");
                Require(GameDataDbcService.Compare(source, rebuilt, "Sample", roots) == "identical", "compare says identical");

                // A German string is dropped: the TSV keeps en-US, the build writes the German column empty.
                var german = Table(rows, leading);
                var germanTsv = Path.Combine(root, "dbc", "client", "Sample.tsv");
                var stale = Path.ChangeExtension(germanTsv, ".locales.tsv");
                Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
                File.WriteAllText(stale, "ID\tcolumn\tvalue\n");
                var germanEntry = GameDataDbcService.ExportTable(german, "client", "Sample.dbc", germanTsv, roots, out var germanMessage);
                Require(germanEntry.Strings == entry.Strings && germanMessage.Contains("1 other-locale string(s) dropped"), "German dropped: " + germanMessage);
                Require(!File.Exists(stale) && !File.ReadAllText(germanTsv).Contains("Zweite"), "no German anywhere and a stale locale file is removed");
                var englishOnly = GameDataDbcService.BuildTable(germanEntry, germanTsv, roots);
                Require(englishOnly.AsSpan().SequenceEqual(source), "the German table builds as the en-US one");
                Require(GameDataDbcService.Compare(german, englishOnly, "Sample", roots) == "same en-US values", "verify: same en-US values");
            }

            // An en-US offset outside the block stays a number; text edits rebuild with the edit.
            var broken = Table(english, true, 0xFF01FE, 84 + 12); // row 2 Path, an empty string, so the block keeps its order
            var brokenTsv = Path.Combine(root, "dbc", "client", "Broken.tsv");
            File.Copy(Path.Combine(defs, "Sample.dbd"), Path.Combine(defs, "Broken.dbd"));
            var brokenEntry = GameDataDbcService.ExportTable(broken, "client", "Broken.dbc", brokenTsv, roots, out var brokenMessage);
            Require(brokenMessage.Contains("\\o<offset>") && File.ReadAllText(brokenTsv).Contains("\\o16712190"), "outside offsets are \\o cells: " + brokenMessage);
            Require(GameDataDbcService.BuildTable(brokenEntry, brokenTsv, roots).AsSpan().SequenceEqual(broken), "\\o cells rebuild exactly");
            File.WriteAllText(brokenTsv, File.ReadAllText(brokenTsv).Replace("Second", "Edited"));
            var edited = GameDataDbcService.BuildTable(brokenEntry, brokenTsv, roots);
            Require(GameDataDbcService.Compare(broken, edited, "Broken", roots).Contains("Name_lang[enUS] differs"), "an edit is reported as a difference");

            // A block with a string nothing uses (an editor's leftover) is rebuilt canonically and proven equal value by value.
            var leftover = Table(english, true).Concat(Encoding.UTF8.GetBytes("unused\0")).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(leftover.AsSpan(16), BinaryPrimitives.ReadInt32LittleEndian(leftover.AsSpan(16)) + 7);
            var leftoverTsv = Path.Combine(root, "dbc", "client", "Leftover.tsv");
            File.Copy(Path.Combine(defs, "Sample.dbd"), Path.Combine(defs, "Leftover.dbd"));
            var leftoverEntry = GameDataDbcService.ExportTable(leftover, "client", "Leftover.dbc", leftoverTsv, roots, out var leftoverMessage);
            Require(leftoverEntry.Strings == "blizzard" && leftoverMessage.Contains("1 unreferenced"), "leftover strings are explained: " + leftoverMessage);
            var canonical = GameDataDbcService.BuildTable(leftoverEntry, leftoverTsv, roots);
            Require(!canonical.AsSpan().SequenceEqual(leftover) && GameDataDbcService.Compare(leftover, canonical, "Leftover", roots) == "same values", "leftover block: same values");

            // Unknown tables: Field_<offset> columns, the block kept verbatim, still identical.
            var unknownTsv = Path.Combine(root, "dbc", "client", "Unknown.tsv");
            var unknownEntry = GameDataDbcService.ExportTable(broken, "client", "Unknown.dbc", unknownTsv, roots, out var unknownMessage);
            Require(unknownEntry.Strings == "raw" && unknownMessage.Contains("no 3.3.5.12340 definition") && File.Exists(Path.ChangeExtension(unknownTsv, ".strings.tsv")), "raw fallback");
            Require(GameDataDbcService.BuildTable(unknownEntry, unknownTsv, roots).AsSpan().SequenceEqual(broken), "raw rebuild is identical");

            // Large tables: ID-range parts, each with the header, read back in order; a smaller table is one file again.
            var many = Enumerable.Range(1, 30000).Select(id => ((uint)id, BitConverter.SingleToUInt32Bits(id / 4f), $"World\\path{id % 7}.m2", $"Name {id}", "")).ToArray();
            File.Copy(Path.Combine(defs, "Sample.dbd"), Path.Combine(defs, "Many.dbd"));
            var manySource = Table(many, true);
            var manyTsv = Path.Combine(root, "dbc", "server", "Many.tsv");
            var manyEntry = GameDataDbcService.ExportTable(manySource, "server", "Many.dbc", manyTsv, roots, out _, 400_000);
            Require(manyEntry.Parts.Length > 1 && !File.Exists(manyTsv) && manyEntry.Parts.All(part => System.Text.RegularExpressions.Regex.IsMatch(part, @"^Many\.\d+-\d+\.tsv$")), "split into ID ranges: " + string.Join(", ", manyEntry.Parts));
            Require(manyEntry.Parts.Skip(1).All(part => int.Parse(part.Split('.')[1].Split('-')[0]) % 1000 == 0) && manyEntry.Parts.All(part => new FileInfo(Path.Combine(root, "dbc", "server", part)).Length <= 400_000), "parts start at a thousand and stay under the limit: " + string.Join(", ", manyEntry.Parts));
            Require(manyEntry.Parts.All(part => File.ReadLines(Path.Combine(root, "dbc", "server", part)).First().StartsWith("ID\t")), "every part has the header");
            Require(GameDataDbcService.BuildTable(manyEntry, manyTsv, roots).AsSpan().SequenceEqual(manySource), "parts rebuild byte for byte");
            var single = GameDataDbcService.ExportTable(manySource, "server", "Many.dbc", manyTsv, roots, out _);
            Require(single.Parts.Length == 0 && File.Exists(manyTsv) && Directory.EnumerateFiles(Path.Combine(root, "dbc", "server"), "Many.*.tsv").Count() == 0, "re-export below the limit removes the parts");

            // A client table that differs in a few rows and its order is an overlay on the server table.
            var overlayRoot = Path.Combine(root, "overlay"); Directory.CreateDirectory(overlayRoot);
            var serverRows = Enumerable.Range(1, 200).Select(id => ((uint)id, BitConverter.SingleToUInt32Bits(1f), "", $"Spell {id}", "")).ToArray();
            var clientRows = serverRows.Where(row => row.Item1 != 50).Select(row => row.Item1 == 7 ? (row.Item1, row.Item2, "client\\only.m2", row.Item4, row.Item5) : row)
                .Take(120).Append(((uint)9001, BitConverter.SingleToUInt32Bits(2f), "", "Client only", "Nur Client")).Concat(serverRows.Skip(121)).ToArray();
            File.Copy(Path.Combine(defs, "Sample.dbd"), Path.Combine(defs, "Spellish.dbd"));
            var serverFile = Path.Combine(overlayRoot, "server.dbc"); File.WriteAllBytes(serverFile, Table(serverRows, true));
            var clientFile = Path.Combine(overlayRoot, "client.dbc"); File.WriteAllBytes(clientFile, Table(clientRows, true));
            var overlayData = Path.Combine(overlayRoot, "gamedata");
            var overlayResults = GameDataDbcService.Export(overlayData, new Dictionary<string, string> { ["Spellish.dbc"] = serverFile }, new Dictionary<string, string> { ["Spellish.dbc"] = clientFile }, roots);
            var clientResult = overlayResults.Single(result => result.Set == "client");
            Require(clientResult.Message.Contains("overlay on the server table: 2 row(s), 1 client-only") && clientResult.Message.Contains("run(s)"), "overlay chosen: " + clientResult.Message);
            Require(File.Exists(Path.Combine(overlayData, "dbc", "client", "Spellish.overlay.tsv")) && File.Exists(Path.Combine(overlayData, "dbc", "client", "Spellish.order.tsv")) && !File.Exists(Path.Combine(overlayData, "dbc", "client", "Spellish.tsv")), "overlay files only");
            var overlayManifest = GameDataDbcService.ReadManifest(overlayData);
            Require(overlayManifest.Single(entry => entry.Set == "client").Base == "server", "tables.tsv names the base");
            var overlayVerify = GameDataDbcService.Verify(overlayData, new Dictionary<string, string> { ["Spellish.dbc"] = serverFile }, new Dictionary<string, string> { ["Spellish.dbc"] = clientFile }, roots);
            Require(overlayVerify.Single(result => result.Set == "server").Status == "identical" && overlayVerify.Single(result => result.Set == "client").Status == "same en-US values", "overlay verify: " + string.Join("; ", overlayVerify.Select(result => $"{result.Set} {result.Status}")));
            // Without a German string the client rebuilds byte for byte from base + overlay + order.
            File.WriteAllBytes(clientFile, Table(clientRows.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, "")).ToArray(), true));
            GameDataDbcService.Export(overlayData, new Dictionary<string, string> { ["Spellish.dbc"] = serverFile }, new Dictionary<string, string> { ["Spellish.dbc"] = clientFile }, roots);
            var exact = GameDataDbcService.Verify(overlayData, null, new Dictionary<string, string> { ["Spellish.dbc"] = clientFile }, roots);
            Require(exact.Single().Status == "identical", "overlay rebuilds identically: " + exact.Single().Status);
            // A client that differs everywhere is stored whole.
            File.WriteAllBytes(clientFile, Table(serverRows.Select(row => (row.Item1, row.Item2, "elsewhere", row.Item4, "")).ToArray(), true));
            var whole = GameDataDbcService.Export(overlayData, new Dictionary<string, string> { ["Spellish.dbc"] = serverFile }, new Dictionary<string, string> { ["Spellish.dbc"] = clientFile }, roots);
            Require(!whole.Single(result => result.Set == "client").Message.Contains("overlay") && File.Exists(Path.Combine(overlayData, "dbc", "client", "Spellish.tsv")) && !File.Exists(Path.Combine(overlayData, "dbc", "client", "Spellish.overlay.tsv")), "a large difference is a table of its own");
            // Real Blizzard tables from the corpus, through the folder export, manifest and verify.
            File.WriteAllText(Path.Combine(defs, "SpellCastTimes.dbd"), "COLUMNS\nint ID\nint Base\nint PerLevel\nint Minimum\n\nBUILD 3.3.5.12340\n$id$ID<32>\nBase<32>\nPerLevel<32>\nMinimum<32>\n");
            var corpusTables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in new[] { "SpellCastTimes.dbc", "SpellDuration.dbc", "Light.dbc", "ScalingStatDistribution.dbc" })
                corpusTables[name] = Path.Combine(corpus, name);
            var gamedata = Path.Combine(root, "gamedata"); Directory.CreateDirectory(gamedata);
            var exported = GameDataDbcService.Export(gamedata, corpusTables, new Dictionary<string, string> { ["SpellCastTimes.dbc"] = corpusTables["SpellCastTimes.dbc"] }, roots);
            Require(exported.Single(result => result.Path == "SpellCastTimes.dbc").Set == "shared", "identical tables are shared");
            Require(exported.Single(result => result.Path == "SpellCastTimes.dbc").Status is "blizzard" or "inline", "a defined table is decoded");
            var verified = GameDataDbcService.Verify(gamedata, corpusTables, null, roots);
            Require(verified.Count == 4 && verified.All(result => result.Status == "identical"), "corpus tables rebuild identically: " + string.Join("; ", verified.Select(result => $"{result.Path} {result.Status}")));
            var built = GameDataDbcService.BuildAll(gamedata, Path.Combine(root, "out", "server"), Path.Combine(root, "out", "client"), roots);
            Require(built.Count == 4 && File.Exists(Path.Combine(root, "out", "client", "SpellCastTimes.dbc")) && !File.Exists(Path.Combine(root, "out", "client", "Light.dbc")), "build writes shared tables to both sides only");

            // World: schema.sql plus TSV become DROP/CREATE and INSERT with NULL, numbers, strings and binary.
            var world = Path.Combine(root, "world"); Directory.CreateDirectory(world);
            File.WriteAllText(Path.Combine(world, GameDataWorldService.SchemaName),
                "CREATE TABLE `t` (\n  `id` int unsigned NOT NULL,\n  `rate` float DEFAULT NULL,\n  `name` varchar(20) NOT NULL,\n  `blob` varbinary(4) DEFAULT NULL,\n  PRIMARY KEY (`id`)\n) ENGINE=InnoDB;\n\n");
            File.WriteAllText(Path.Combine(world, "t.tsv"), "id\trate\tname\tblob\n1\t0.1\tit's\\tok\t0x00FF\n2\t\\N\t\\\\N\t\\N\n");
            var sqlPath = Path.Combine(root, "world.sql");
            var sqlResults = GameDataWorldService.BuildSql(world, sqlPath, null);
            var sql = File.ReadAllText(sqlPath);
            Require(sqlResults.Single().Rows == 2 && sql.Contains("DROP TABLE IF EXISTS `t`;"), "world table built");
            Require(sql.Contains("(1,0.1,'it\\'s\tok',X'00FF')") && sql.Contains("(2,NULL,'\\\\N',NULL)"), "SQL literals: " + sql);
            File.WriteAllText(Path.Combine(world, "t.tsv"), "id\trate\tname\tblob\nx\t1\ta\t\\N\n");
            var refused = false;
            try { GameDataWorldService.BuildSql(world, sqlPath, null); } catch (InvalidDataException) { refused = true; }
            Require(refused, "a non-number in an int column is refused");

            // A split world table: tables.tsv lists its parts, read in order into one INSERT stream; *_locale tables are not game data.
            File.Delete(Path.Combine(world, "t.tsv"));
            File.WriteAllText(Path.Combine(world, "t.1-1.tsv"), "id\trate\tname\tblob\n1\t0.5\tfirst\t\\N\n");
            File.WriteAllText(Path.Combine(world, "t.1000-1000.tsv"), "id\trate\tname\tblob\n1000\t1\tsecond\t\\N\n");
            File.WriteAllText(Path.Combine(world, GameDataWorldService.ManifestName), "table\trows\tparts\nt\t2\tt.1-1.tsv;t.1000-1000.tsv\n");
            var parted = GameDataWorldService.BuildSql(world, sqlPath, null);
            var partedSql = File.ReadAllText(sqlPath);
            Require(parted.Single().Rows == 2 && partedSql.IndexOf("'first'", StringComparison.Ordinal) < partedSql.IndexOf("'second'", StringComparison.Ordinal), "parts build in order: " + partedSql);
            Require(GameDataWorldService.IsLocaleTable("creature_template_locale") && GameDataWorldService.IsLocaleTable("broadcast_text_locale") && !GameDataWorldService.IsLocaleTable("creature_template"), "locale tables are recognised");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        Console.WriteLine("Game data text checks passed.");
    }
}
