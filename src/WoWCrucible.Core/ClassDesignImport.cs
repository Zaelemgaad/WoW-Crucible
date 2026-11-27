using System.Text.Json;
using System.Text.Json.Nodes;

namespace WoWCrucible.Core;

/// <summary>
/// Reads the talent files of the earlier web Class Studio: a class exported with "Talent JSON", the bundled Wrath
/// reference (data/talents.js), and the drafts it kept in Config/class-studio.json. Positions, ranks, spells,
/// descriptions, icons and requirements carry over; the old editor's own talent IDs become Talent.dbc IDs when
/// they are below 900000 (higher ones were editor-only and are allocated on export).
/// </summary>
public static class ClassDesignImport
{
    public const uint EditorOnlyTalentIds = 900000;

    /// <summary>A Class Studio design (current format) or an earlier web Class Studio talent export.</summary>
    public static ClassDesign FromFile(string path)
    {
        var text = File.ReadAllText(path);
        var node = JsonNode.Parse(text) ?? throw new InvalidDataException($"{Path.GetFileName(path)} is empty.");
        if (node is JsonObject root && root.ContainsKey("formatVersion")) return ClassDesign.FromJson(text);
        return FromLegacy(node, Path.GetFileName(path));
    }

    public static bool IsLegacyClass(JsonNode? node) => node is JsonObject root && root["trees"] is JsonArray trees && trees.All(tree => tree?["t"] is JsonArray);

    public static ClassDesign FromLegacy(JsonNode node, string origin)
    {
        if (!IsLegacyClass(node)) throw new InvalidDataException($"{origin} is not a Class Studio talent file (expected name and trees[].t[]).");
        var root = (JsonObject)node;
        var design = new ClassDesign { Name = Text(root["name"]) is { Length: > 0 } name ? name : "Imported class", Origin = origin };
        if (root["classId"] is JsonValue classIdNode && classIdNode.TryGetValue<int>(out var number) && number is >= 1 and <= 31)
        {
            design.ClassId = (uint)number; design.TemplateClassId = (uint)number;
        }
        if (Text(root["file"]) is { Length: > 0 } file) design.Token = file.ToUpperInvariant();
        else design.Token = new string(design.Name.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(32).ToArray()) is { Length: > 0 } token ? token : "NEWCLASS";
        var byEditorId = new Dictionary<long, TalentDesign>();
        var requirements = new List<(TalentDesign Talent, long Id, int Rank)>();
        foreach (var treeNode in (JsonArray)root["trees"]!)
        {
            var tree = new TalentTreeDesign { Name = Text(treeNode!["n"]) is { Length: > 0 } treeName ? treeName : "Tree" };
            foreach (var talentNode in (JsonArray)treeNode["t"]!)
            {
                if (talentNode is not JsonObject entry) continue;
                var editorId = Number(entry["i"]);
                var maxRank = (int)Math.Clamp(Number(entry["m"]), 1, TalentDesign.MaxRanks);
                var spells = entry["s"] as JsonArray; var descriptions = entry["d"] as JsonArray;
                var talent = new TalentDesign
                {
                    TalentId = editorId is > 0 and < EditorOnlyTalentIds ? (uint)editorId : 0,
                    Name = Text(entry["n"]) is { Length: > 0 } talentName ? talentName : "Talent",
                    Row = (int)Number(entry["y"]), Column = (int)Number(entry["x"]),
                    IconName = Text(entry["iconname"]).ToLowerInvariant(),
                    Ranks = Enumerable.Range(0, maxRank).Select(rank => new TalentRank
                    {
                        SpellId = rank < (spells?.Count ?? 0) && Number(spells![rank]) is > 0 and <= uint.MaxValue and var spell ? (uint)spell : 0,
                        Description = rank < (descriptions?.Count ?? 0) ? Text(descriptions![rank]) : string.Empty
                    }).ToList()
                };
                tree.Talents.Add(talent);
                if (editorId != 0) byEditorId.TryAdd(editorId, talent);
                if (entry["r"] is JsonObject requirement) requirements.Add((talent, Number(requirement["reqId"]), (int)Math.Max(1, Number(requirement["reqRank"]))));
            }
            design.Trees.Add(tree);
        }
        foreach (var (talent, requiredId, rank) in requirements)
            if (byEditorId.TryGetValue(requiredId, out var required)) talent.Requires = new() { TalentKey = required.Key, Rank = rank };
        design.Normalize();
        return design;
    }

    /// <summary>The bundled Wrath reference that shipped with the web Class Studio, keyed by class ID.</summary>
    public static IReadOnlyList<ClassDesign> FromBundledReference(string talentsJsPath) => FromBundledReferenceText(File.ReadAllText(talentsJsPath));

    public static IReadOnlyList<ClassDesign> FromBundledReferenceText(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end < start) throw new InvalidDataException("The bundled talent reference is not in the expected format.");
        var root = JsonNode.Parse(text[start..(end + 1)]) as JsonObject ?? throw new InvalidDataException("The bundled talent reference is empty.");
        return root.Select(pair => FromLegacy(pair.Value!, "Bundled Wrath reference")).OrderBy(design => design.ClassId).ToArray();
    }

    /// <summary>Class drafts the web Class Studio saved in Config/class-studio.json (keys twc.class.* and twc.source.*.class.*).</summary>
    public static IReadOnlyList<ClassDesign> FromWebWorkspace(string classStudioJsonPath, List<string>? problems = null)
    {
        if (!File.Exists(classStudioJsonPath)) return [];
        using var document = JsonDocument.Parse(File.ReadAllText(classStudioJsonPath));
        var designs = new List<ClassDesign>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var key = property.Name;
            var marker = key.LastIndexOf(".class.", StringComparison.Ordinal);
            if (!(key.StartsWith("twc.class.", StringComparison.Ordinal) || key.StartsWith("twc.source.", StringComparison.Ordinal) && marker > 0)) continue;
            if (property.Value.ValueKind != JsonValueKind.String) continue;
            try
            {
                var node = JsonNode.Parse(property.Value.GetString()!);
                if (!IsLegacyClass(node)) continue;
                var label = key.StartsWith("twc.class.", StringComparison.Ordinal) ? "web Class Studio draft" : "web Class Studio realm draft";
                var design = FromLegacy(node!, $"{label} ({key[(key.LastIndexOf('.') + 1)..]})");
                if (uint.TryParse(key[(key.LastIndexOf('.') + 1)..], out var classId) && classId is >= 1 and <= 31 && design.ClassId == 0)
                {
                    design.ClassId = classId; design.TemplateClassId = classId;
                }
                designs.Add(design);
            }
            catch (JsonException error) { problems?.Add($"{key}: {error.Message}"); }
        }
        return designs;
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;
    private static long Number(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<long>(out var number) ? number : value.TryGetValue<double>(out var real) ? (long)real : value.TryGetValue<string>(out var text) && long.TryParse(text, out var parsed) ? parsed : 0
        : 0;
}
