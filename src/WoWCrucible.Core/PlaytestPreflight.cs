using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace WoWCrucible.Core;

public sealed record TableCoverage(string Table, string Provider, int ClientCount, int SourceCount,
    uint[] ClientOnly, uint[] SourceOnly)
{
    public string Summary => $"{Table}    Client {ClientCount:N0}    Source {SourceCount:N0}    " +
        $"Client only {ClientOnly.Length:N0}    Source only {SourceOnly.Length:N0}\n" +
        $"    {Provider}" + Sample("Client only", ClientOnly) + Sample("Source only", SourceOnly);

    private static string Sample(string label, uint[] keys) => keys.Length == 0 ? "" :
        $"\n    {label}  {string.Join(", ", keys.Take(12))}" + (keys.Length > 12 ? " …" : "");
}

/// <summary>Read the actual last provider of each named table without unpacking the client.</summary>
public sealed class PlaytestPreflight
{
    private readonly string[] _archives;
    private readonly PatchArchiveService _mpq = new();
    public static readonly string[] Tables = ["Spell", "Item", "SkillLine", "ChrClasses", "CharStartOutfit", "Talent", "TalentTab", "SkillLineAbility"];

    public static string? FindManifest(string root, string dbcDirectory)
    {
        foreach (var start in new[] { root, dbcDirectory }.Where(Directory.Exists))
            for (DirectoryInfo? dir = new(start); dir != null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "var", "extractors", "client-archives.txt");
                if (File.Exists(path)) return path;
            }
        return null;
    }

    public PlaytestPreflight(string manifest, string? clientData = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        _archives = File.ReadLines(manifest).Select(line => line.Trim())
            .Where(line => line.Length != 0 && !line.StartsWith('#'))
            .Select(line => Path.GetFullPath(line, folder)).ToArray();
        if (_archives.Length == 0 || _archives.Distinct(StringComparer.OrdinalIgnoreCase).Count() != _archives.Length)
            throw new InvalidDataException("The archive list is empty or contains a duplicate path.");
        foreach (var path in _archives)
            if (!File.Exists(path) || !path.EndsWith(".mpq", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Missing or invalid archive {path}");
        if (!string.IsNullOrWhiteSpace(clientData))
        {
            var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientData));
            var prefix = data + Path.DirectorySeparatorChar;
            if (_archives.Any(path => !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The archive list belongs to a different client. Check the selected Data folder.");
            var unlisted = Directory.EnumerateFiles(data, "patch-*.MPQ").Except(_archives, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (unlisted != null) throw new InvalidDataException($"Refresh the archive list. Missing patch {unlisted}");
        }
    }

    public TableCoverage Compare(string sourceDirectory, string table)
    {
        var file = table + ".dbc";
        var member = @"DBFilesClient\" + file;
        foreach (var archive in _archives.Reverse())
        {
            using var client = _mpq.OpenMemberSnapshot(archive, member);
            if (client == null) continue;
            using var source = File.OpenRead(Path.Combine(sourceDirectory, file));
            return Compare(file, archive, client, source);
        }
        throw new InvalidDataException($"No client provider found for {member}.");
    }

    public static TableCoverage Compare(string file, string provider, Stream client, Stream source)
    {
        var a = Keys(client, file, out var layout);
        var b = Keys(source, file, out var other);
        if (layout != other) throw new InvalidDataException($"{file} layouts differ ({layout} and {other}).");
        return new(file, provider, a.Count, b.Count, a.Except(b).Order().ToArray(), b.Except(a).Order().ToArray());
    }

    // Only the fixed Wrath ID-first tables used by Class Studio and the session checks.
    // CharBaseInfo instead uses a packed race/class pair.
    private static HashSet<uint> Keys(Stream stream, string file, out (int Fields, int Size) layout)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 0x43424457) throw new InvalidDataException($"{file} requires a WDBC table.");
        int count = reader.ReadInt32(), fields = reader.ReadInt32(), size = reader.ReadInt32(), strings = reader.ReadInt32();
        layout = (fields, size);
        bool pairs = file.Equals("CharBaseInfo.dbc", StringComparison.OrdinalIgnoreCase);
        if (count < 0 || fields <= 0 || strings < 0 || size > 65536 || (pairs ? size != 2 : size < 4) ||
            20L + (long)count * size + strings != stream.Length)
            throw new InvalidDataException($"Invalid {file} record layout or length.");
        var ids = new HashSet<uint>();
        var row = new byte[size];
        for (int i = 0; i < count; i++)
        {
            stream.ReadExactly(row);
            uint id = pairs ? BinaryPrimitives.ReadUInt16LittleEndian(row) : BinaryPrimitives.ReadUInt32LittleEndian(row);
            if (!ids.Add(id)) throw new InvalidDataException($"{file} has duplicate key {id}.");
        }
        return ids;
    }

    public static string Inspect(string serverRoot, string manifest, string? data, string? clientExe)
    {
        var server = ServerWorkspaceDetector.DetectLocal(serverRoot);
        var stack = new PlaytestPreflight(manifest, data);
        var report = new StringBuilder();
        report.AppendLine($"World database    {server.WorldDatabase.Database}");
        report.AppendLine($"Server tables    {server.DbcPath}");
        report.AppendLine($"Client stack    {stack._archives.Length} archives from {manifest}");
        report.AppendLine(ProcessStatus(Path.Combine(server.RootPath, "worldserver.exe")));
        if (!string.IsNullOrWhiteSpace(clientExe)) report.AppendLine(ProcessStatus(clientExe));
        report.AppendLine("\nID coverage only. Client-only records can be intentional. Never replace a richer client table with the server copy.");
        foreach (var table in Tables)
        {
            report.AppendLine();
            report.AppendLine(stack.Compare(server.DbcPath, table).Summary);
        }
        return report.ToString();
    }

    private static string ProcessStatus(string path)
    {
        if (!File.Exists(path)) return $"Missing executable    {path}";
        var pids = MatchingProcesses(path);
        return $"{path}    " + (pids.Count == 0 ? "Stopped" : $"PID {string.Join(", ", pids)}");
    }

    internal static List<int> MatchingProcesses(string path)
    {
        var pids = new List<int>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                        pids.Add(process.Id);
                }
                catch (InvalidOperationException) when (process.HasExited) { continue; }
            }
        }
        return pids;
    }
}
