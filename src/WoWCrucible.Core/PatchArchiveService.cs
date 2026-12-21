using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WoWCrucible.Core;

public sealed record PatchEntry(string SourcePath, string ArchivePath, uint Locale = 0);
public sealed record MpqSourcePathPreflightEntry(string SourcePath, string ArchivePath, int NativeCharacters, bool Safe);
public sealed record MpqSourcePathPreflight(int MaximumNativeCharacters, int LongestNativeCharacters,
    IReadOnlyList<MpqSourcePathPreflightEntry> Entries)
{
    public bool Safe => Entries.All(entry => entry.Safe);
    public IReadOnlyList<MpqSourcePathPreflightEntry> UnsafeEntries => Entries.Where(entry => !entry.Safe).ToArray();
}
public sealed record MpqFileEntry(string ArchivePath, long Size, long CompressedSize, uint Flags, uint Locale, uint BlockIndex = uint.MaxValue)
{
    public bool IsMetadata => MpqPathClassifier.IsMetadata(ArchivePath);
}
public sealed record PatchPathAssessment(bool HasWarning, string Message);

public static class MpqLocale
{
    private const uint MaximumCompoundLocale = 0x00FFFFFF;
    private static readonly IReadOnlyDictionary<string, uint> Named = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
    {
        ["neutral"] = 0, ["none"] = 0,
        ["enUS"] = 0x0409, ["koKR"] = 0x0412, ["frFR"] = 0x040C, ["deDE"] = 0x0407,
        ["zhCN"] = 0x0804, ["zhTW"] = 0x0404, ["esES"] = 0x0C0A, ["esMX"] = 0x080A,
        ["ruRU"] = 0x0419, ["ptBR"] = 0x0416, ["itIT"] = 0x0410
    };
    private static readonly IReadOnlyDictionary<uint, string> Names = Named.Where(pair => pair.Value != 0).GroupBy(pair => pair.Value).ToDictionary(group => group.Key, group => group.First().Key);

    public static uint Parse(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return 0;
        if (Named.TryGetValue(value, out var named)) return named;
        uint parsed;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out parsed))
                throw new FormatException($"Invalid MPQ locale '{value}'. Use neutral, a client locale such as enUS, decimal LCID, or hexadecimal 0x0409.");
        }
        else if (!uint.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsed))
            throw new FormatException($"Invalid MPQ locale '{value}'. Use neutral, a client locale such as enUS, decimal LCID, or hexadecimal 0x0409.");
        Validate(parsed); return parsed;
    }

    public static void Validate(uint locale)
    {
        if (locale > MaximumCompoundLocale) throw new ArgumentOutOfRangeException(nameof(locale), locale, "An MPQ locale/platform identity must fit StormLib's 24-bit compound LCID.");
    }

    public static string Format(uint locale)
    {
        Validate(locale);
        return locale == 0 ? "neutral (0x0000)" : Names.TryGetValue(locale, out var name) ? $"{name} (0x{locale:X4})" : $"0x{locale:X8}";
    }

    public static string Token(uint locale) => locale == 0 ? "neutral" : Names.GetValueOrDefault(locale) ?? $"0x{locale:X8}";
    public static string Identity(string archivePath, uint locale) => $"{PatchInputMapper.NormalizeArchivePath(archivePath).ToUpperInvariant()}\u001F{locale:X8}";
}

public static class MpqPathClassifier
{
    public static bool IsMetadata(string path) => path.Equals("(listfile)", StringComparison.OrdinalIgnoreCase) || path.Equals("(attributes)", StringComparison.OrdinalIgnoreCase) || path.Equals("(signature)", StringComparison.OrdinalIgnoreCase);
}

public static class MpqPathFilter
{
    public static bool Matches(string path, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        path = path.Replace('/', '\\'); filter = filter.Replace('/', '\\');
        if (!filter.Contains('*') && !filter.Contains('?')) return path.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var pattern = "^" + Regex.Escape(filter).Replace("\\*\\*", ".*").Replace("\\*", "[^\\\\]*").Replace("\\?", "[^\\\\]") + "$";
        return Regex.IsMatch(path, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool MatchesArchiveQuery(string path, string? filter)
    {
        if (Matches(path, filter)) return true;
        if (string.IsNullOrWhiteSpace(filter) || filter.IndexOfAny(['*', '?']) < 0) return false;

        var normalizedFilter = filter.Replace('/', '\\');
        if (normalizedFilter.Contains('\\')) return false;
        return Matches(Path.GetFileName(path.Replace('/', '\\')), normalizedFilter);
    }
}

public static class PatchInputMapper
{
    private static readonly HashSet<string> KnownClientRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "DBFilesClient", "Interface", "Character", "Creature", "World", "Textures", "Sound", "Fonts",
        "Cameras", "Dungeons", "Environments", "Item", "Particles", "Spells", "Tileset", "XTextures"
    };

    public static IReadOnlyList<PatchEntry> Map(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, PatchEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in MapCandidates(paths)) result[entry.ArchivePath] = entry;
        return result.Values.OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<PatchEntry> MapCandidates(IEnumerable<string> paths)
    {
        var result = new List<PatchEntry>();
        foreach (var input in paths)
        {
            var fullPath = Path.GetFullPath(input);
            if (File.Exists(fullPath))
            {
                var archivePath = ClientTableCompatibilityPolicy.IsTableExtension(fullPath)
                    ? ClientTableCompatibilityPolicy.ArchivePathFor(fullPath)
                    : Path.GetFileName(fullPath);
                result.Add(new(fullPath, archivePath));
                continue;
            }
            if (!Directory.Exists(fullPath)) continue;

            var selectedRootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath));
            foreach (var file in Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(fullPath, file);
                var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var knownRoot = Array.FindIndex(parts, part => KnownClientRoots.Contains(part));
                if (knownRoot >= 0) relative = Path.Combine(parts[knownRoot..]);
                else if (KnownClientRoots.Contains(selectedRootName)) relative = Path.Combine(selectedRootName, relative);
                else if (ClientTableCompatibilityPolicy.IsTableExtension(file)) relative = Path.Combine("DBFilesClient", Path.GetFileName(file));
                var archivePath = NormalizeArchivePath(relative);
                result.Add(new(Path.GetFullPath(file), archivePath));
            }
        }
        return result.OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string NormalizeArchivePath(string path)
    {
        var normalized = path.Replace('/', '\\').TrimStart('\\');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Split('\\').Any(part => part is "" or "." or ".."))
            throw new ArgumentException($"Invalid MPQ path: {path}", nameof(path));
        return normalized;
    }

    public static PatchPathAssessment AssessArchivePath(string path)
    {
        var normalized = NormalizeArchivePath(path);
        if (normalized.StartsWith("Interface\\GlueXML\\", StringComparison.OrdinalIgnoreCase) || normalized.Equals("Interface\\GlueXML", StringComparison.OrdinalIgnoreCase))
            return new(true, "Protected login GlueXML requires a compatible build-12340 executable; stock Wow.exe may reject it via GLUEXML.TOC.SIG");
        var root = normalized.Split('\\', 2)[0];
        if (KnownClientRoots.Contains(root)) return new(false, "Recognized client root");
        if (!normalized.Contains('\\')) return new(true, "Top-level file; verify that WoW expects it at the MPQ root");
        return new(true, $"Unrecognized client root '{root}'; verify the archive path");
    }
}

public sealed class PatchArchiveService
{
    // StormLib's legacy Windows file-opening path rejects an otherwise valid source
    // when its absolute path reaches MAX_PATH (260 including the terminator).
    public const int MaximumNativeSourcePathCharacters = 259;
    public const long MaximumSafeUpdateBytes = 2L * 1024 * 1024 * 1024;
    public const int MaximumExtractionWorkers = 16;
    public static int RecommendedExtractionWorkers => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    private const uint CreateListFile = 0x00100000;
    private const uint CreateArchiveV2 = 0x01000000;
    private const uint FileCompress = 0x00000200;
    private const uint FileReplaceExisting = 0x80000000;
    private const uint CompressionZlib = 0x02;
    private const uint OpenReadOnly = 0x00000100;
    // StormLib's current locale is process-global. Every set+operation sequence must
    // therefore be isolated and restore the caller's previous locale.
    private static readonly object LocaleOperationLock = new();
    private sealed record ExtractionItem(MpqFileEntry Entry, string InternalPath, string OutputPath, string Destination, string LookupPath);

    public static string GetRecoveryListFilePath(string archivePath) => Path.GetFullPath(archivePath) + ".listfile.txt";

    public void Create(string outputPath, IEnumerable<PatchEntry> sourceEntries)
    {
        var entries = ValidateEntries(sourceEntries);
        RequireSafeSourcePaths(entries);

        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var tempPath = outputPath + ".tmp";
        var listFilePath = GetRecoveryListFilePath(outputPath);
        var temporaryListFile = listFilePath + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var hadOutput = File.Exists(outputPath);
        string? rollbackSnapshot = null;
        File.Delete(tempPath);
        IntPtr archive = IntPtr.Zero;
        try
        {
            WriteRecoveryListFile(temporaryListFile, entries.Select(entry => entry.ArchivePath));
            if (!Native.SFileCreateArchive(tempPath, CreateListFile | CreateArchiveV2, (uint)Math.Max(16, entries.Length + 8), out archive))
                ThrowNative("create the MPQ archive");
            foreach (var entry in entries)
            {
                if (!WithLocale(entry.Locale, () => Native.SFileAddFileEx(archive, entry.SourcePath, entry.ArchivePath, FileCompress | FileReplaceExisting, CompressionZlib, 0xFFFFFFFF)))
                    ThrowNative($"add '{entry.ArchivePath}'");
            }
            if (!Native.SFileCloseArchive(archive)) ThrowNative("finalize the MPQ archive");
            archive = IntPtr.Zero;
            if (hadOutput)
            {
                rollbackSnapshot = CrucibleBackupService.CreateTransactionSnapshot(outputPath);
                CrucibleBackupService.Create(outputPath, "MPQ");
            }
            File.Move(tempPath, outputPath, true);
            try
            {
                if (File.Exists(listFilePath)) CrucibleBackupService.Create(listFilePath, "MPQ-Listfiles");
                File.Move(temporaryListFile, listFilePath, true);
            }
            catch
            {
                if (rollbackSnapshot is not null && File.Exists(rollbackSnapshot)) File.Copy(rollbackSnapshot, outputPath, true);
                else File.Delete(outputPath);
                throw;
            }
        }
        finally
        {
            if (archive != IntPtr.Zero) Native.SFileCloseArchive(archive);
            File.Delete(tempPath);
            File.Delete(temporaryListFile);
            if (rollbackSnapshot is not null) File.Delete(rollbackSnapshot);
        }
    }

    // Snapshot one named table in memory. An unreadable provider must not fall through
    // to a lower priority archive, since that would invalidate the coverage check.
    internal MemoryStream? OpenMemberSnapshot(string archivePath, string internalPath)
    {
        var archive = OpenArchiveWithRetry(Path.GetFullPath(archivePath), "read the client table");
        try
        {
            return ReadSnapshot(archive, archivePath, internalPath, 0);
        }
        finally { Native.SFileCloseArchive(archive); }
    }

    private static MemoryStream? ReadSnapshot(IntPtr archive, string archivePath, string internalPath, uint locale)
    {
        return WithLocale<MemoryStream?>(locale, () =>
        {
            if (!Native.SFileHasFile(archive, internalPath)) return null;
            if (!Native.SFileOpenFileEx(archive, internalPath, 0, out var file)) ThrowNative($"open {internalPath}");
            try
            {
                var length = Native.SFileGetFileSize(file, out var high);
                if (high != 0 || length > Array.MaxLength) throw new InvalidDataException($"Invalid size for {internalPath}.");
                var bytes = new byte[length];
                if (!Native.SFileReadFile(file, bytes, length, out var read, IntPtr.Zero) || read != length)
                    throw new IOException($"Incomplete {internalPath} in {archivePath}.");
                return new MemoryStream(bytes, writable: false);
            }
            finally { Native.SFileCloseFile(file); }
        });
    }

    internal static IEnumerable<(string Name, MemoryStream Data)> ReadBatch(string archivePath,
        IEnumerable<MpqFileEntry> entries, CancellationToken token)
    {
        var archive = OpenArchiveWithRetry(archivePath, "read client artwork");
        try
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var stream = ReadSnapshot(archive, archivePath, entry.ArchivePath, entry.Locale);
                if (stream is null || stream.Length != entry.Size)
                    throw new IOException($"Indexed member changed: {entry.ArchivePath} in {archivePath}.");
                yield return (entry.ArchivePath, stream);
            }
        }
        finally { Native.SFileCloseArchive(archive); }
    }

    public bool Contains(string archivePath, string internalPath, uint locale = 0)
    {
        var archive = OpenArchiveWithRetry(Path.GetFullPath(archivePath), "open the MPQ archive");
        try { var path = PatchInputMapper.NormalizeArchivePath(internalPath); return WithLocale(locale, () => Native.SFileHasFile(archive, path)); }
        finally { Native.SFileCloseArchive(archive); }
    }

    /// <summary>Returns which of <paramref name="internalPaths"/> the archive contains, opening it once.</summary>
    public IReadOnlyList<string> ContainsAll(string archivePath, IEnumerable<string> internalPaths, uint locale = 0)
    {
        var archive = OpenArchiveWithRetry(Path.GetFullPath(archivePath), "open the MPQ archive");
        try { return internalPaths.Where(path => WithLocale(locale, () => Native.SFileHasFile(archive, PatchInputMapper.NormalizeArchivePath(path)))).ToArray(); }
        finally { Native.SFileCloseArchive(archive); }
    }

    public IReadOnlyList<MpqFileEntry> ListFiles(string archivePath, string mask = "*", string? externalListFile = null)
    {
        archivePath = Path.GetFullPath(archivePath);
        externalListFile = string.IsNullOrWhiteSpace(externalListFile) ? null : Path.GetFullPath(externalListFile);
        if (externalListFile is not null && !File.Exists(externalListFile)) throw new FileNotFoundException("The external MPQ listfile was not found.", externalListFile);
        var archive = OpenArchiveWithRetry(archivePath, "open the MPQ archive");
        string? embeddedListFile = null;
        try
        {
            var result = EnumerateFiles(archive, mask, externalListFile);
            if (externalListFile is null && mask == "*" && result.Any(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath)) && result.Any(entry => entry.ArchivePath.Equals("(listfile)", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    embeddedListFile = Path.Combine(Path.GetTempPath(), $"wow-crucible-embedded-listfile-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
                    bool extracted;
                    extracted = WithLocale(0, () => Native.SFileExtractFile(archive, "(listfile)", embeddedListFile, 0));
                    if (extracted && File.Exists(embeddedListFile) && new FileInfo(embeddedListFile).Length > 0)
                    {
                        var recovered = EnumerateFiles(archive, mask, embeddedListFile);
                        var anonymousBefore = result.Count(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath));
                        var anonymousAfter = recovered.Count(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath));
                        if (anonymousAfter < anonymousBefore && HasSamePhysicalEntries(result, recovered)) result = recovered;
                    }
                }
                catch (Exception) { /* Embedded metadata recovery is best-effort; retain the complete anonymous physical index. */ }
            }
            if (externalListFile is null && mask == "*" && result.Any(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath)))
            {
                var recoveryListFile = GetRecoveryListFilePath(archivePath);
                if (File.Exists(recoveryListFile))
                {
                    try
                    {
                        var recovered = EnumerateFiles(archive, mask, recoveryListFile);
                        if (recovered.Count(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath)) < result.Count(entry => ClientArchiveIndexService.IsAnonymous(entry.ArchivePath)) && HasSamePhysicalEntries(result, recovered))
                            result = recovered;
                    }
                    catch (Exception) { /* A stale/damaged recovery sidecar can never replace the physical archive index. */ }
                }
            }
            return result.OrderBy(entry => entry.ArchivePath, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally
        {
            Native.SFileCloseArchive(archive);
            if (embeddedListFile is not null) try { File.Delete(embeddedListFile); } catch { }
        }
    }

    public IReadOnlyList<MpqFileEntry> ListNamedFiles(string archivePath, IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var archive = OpenArchiveWithRetry(Path.GetFullPath(archivePath), "open the MPQ archive");
        try
        {
            var result = new List<MpqFileEntry>();
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = PatchInputMapper.NormalizeArchivePath(path);
                if (name.IndexOfAny(['*', '?']) >= 0) throw new ArgumentException("Exact archive paths are required.", nameof(paths));
                result.AddRange(EnumerateFiles(archive, name, null));
            }
            return result;
        }
        finally { Native.SFileCloseArchive(archive); }
    }

    private static List<MpqFileEntry> EnumerateFiles(IntPtr archive, string mask, string? listFile)
    {
        var result = new List<MpqFileEntry>();
        var data = new Native.SFileFindData();
        var find = Native.SFileFindFirstFile(archive, mask, ref data, listFile);
        if (find == IntPtr.Zero) return result;
        try
        {
            do
            {
                if (!string.IsNullOrWhiteSpace(data.FileName)) result.Add(new(data.FileName, data.FileSize, data.CompressedSize, data.FileFlags, data.Locale, data.BlockIndex));
                data = new Native.SFileFindData();
            } while (Native.SFileFindNextFile(find, ref data));
        }
        finally { Native.SFileFindClose(find); }
        return result;
    }

    private static bool HasSamePhysicalEntries(IReadOnlyList<MpqFileEntry> left, IReadOnlyList<MpqFileEntry> right)
    {
        if (left.Count != right.Count) return false;
        static Dictionary<(uint Block, uint Locale, long Size, long CompressedSize, uint Flags), int> Counts(IReadOnlyList<MpqFileEntry> entries)
        {
            var counts = new Dictionary<(uint, uint, long, long, uint), int>();
            foreach (var entry in entries)
            {
                var identity = (entry.BlockIndex, entry.Locale, entry.Size, entry.CompressedSize, entry.Flags);
                counts.TryGetValue(identity, out var count); counts[identity] = count + 1;
            }
            return counts;
        }
        var expected = Counts(left); var actual = Counts(right);
        return expected.Count == actual.Count && expected.All(pair => actual.TryGetValue(pair.Key, out var count) && count == pair.Value);
    }

    public void Extract(string archivePath, string destinationRoot, IEnumerable<MpqFileEntry> files, IProgress<(int Done, int Total, string Path)>? progress = null, CancellationToken cancellationToken = default,
        bool overwriteExisting = true, bool preserveLocaleVariants = true, Action<MpqFileEntry, Exception>? extractionFailure = null, int workers = 0)
    {
        if (workers is < 0 or > MaximumExtractionWorkers) throw new ArgumentOutOfRangeException(nameof(workers), $"Extraction workers must be auto (0) or from 1 to {MaximumExtractionWorkers}.");
        archivePath = Path.GetFullPath(archivePath);
        destinationRoot = Path.GetFullPath(destinationRoot);
        var entries = files.ToArray();
        var normalizedPaths = entries.Select(entry => PatchInputMapper.NormalizeArchivePath(entry.ArchivePath)).ToArray();
        var duplicatePaths = preserveLocaleVariants
            ? normalizedPaths.GroupBy(path => path, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var occurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var work = new List<ExtractionItem>(entries.Length);
        for (var index = 0; index < entries.Length; index++)
        {
            var internalPath = normalizedPaths[index];
            var outputPath = internalPath;
            if (duplicatePaths.Contains(internalPath))
            {
                occurrences.TryGetValue(internalPath, out var occurrence); occurrences[internalPath] = ++occurrence;
                var extension = Path.GetExtension(internalPath); var stem = internalPath[..^extension.Length];
                outputPath = $"{stem}.locale-{entries[index].Locale:X4}.variant-{occurrence:D2}{extension}";
            }
            var destination = Path.GetFullPath(Path.Combine(destinationRoot, outputPath.Replace('\\', Path.DirectorySeparatorChar)));
            var relativeDestination = Path.GetRelativePath(destinationRoot, destination);
            if (relativeDestination.Equals("..", StringComparison.Ordinal) || relativeDestination.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unsafe archive path: {internalPath}");
            work.Add(CreateExtractionItem(entries[index], internalPath, outputPath, destination));
        }

        Directory.CreateDirectory(destinationRoot);
        var done = 0;
        var progressLock = new object();
        void Report(ExtractionItem item)
        {
            var completed = Interlocked.Increment(ref done);
            if (progress is not null) lock (progressLock) progress.Report((completed, entries.Length, item.OutputPath));
        }

        var pending = new List<ExtractionItem>(work.Count);
        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!overwriteExisting && File.Exists(item.Destination)) Report(item);
            else pending.Add(item);
        }
        if (pending.Count == 0) return;

        // Entries sharing one output path remain ordered on one worker when a caller explicitly opts
        // out of variant preservation. Correctness-first callers preserve variants by default.
        var groups = pending.GroupBy(item => item.Destination, StringComparer.OrdinalIgnoreCase).Select(group => group.ToArray()).ToArray();
        var workerCount = Math.Min(groups.Length, workers == 0 ? RecommendedExtractionWorkers : workers);
        var archives = new IntPtr[workerCount];
        try
        {
            for (var index = 0; index < archives.Length; index++) archives[index] = OpenArchiveWithRetry(archivePath, "open the MPQ archive for parallel extraction");
            var nextGroup = -1;
            ExceptionDispatchInfo? fatal = null;
            var failureLock = new object();
            Parallel.For(0, workerCount, new ParallelOptions { MaxDegreeOfParallelism = workerCount }, workerIndex =>
            {
                try
                {
                    while (!cancellationToken.IsCancellationRequested && Volatile.Read(ref fatal) is null)
                    {
                        var groupIndex = Interlocked.Increment(ref nextGroup);
                        if (groupIndex >= groups.Length) break;
                        foreach (var item in groups[groupIndex])
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            try
                            {
                                ExtractFileAtomically(item.Destination, overwriteExisting,
                                    temporary => ExtractNative(archives[workerIndex], item, temporary),
                                    () => ThrowNative($"extract '{item.InternalPath}'"));
                            }
                            catch (Exception exception) when (extractionFailure is not null)
                            {
                                lock (failureLock) extractionFailure(item.Entry, exception);
                            }
                            Report(item);
                        }
                    }
                }
                catch (Exception exception)
                {
                    lock (failureLock) fatal ??= ExceptionDispatchInfo.Capture(exception);
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
            fatal?.Throw();
        }
        finally { foreach (var archive in archives) if (archive != IntPtr.Zero) Native.SFileCloseArchive(archive); }
    }

    /// <summary>Extracts exactly one selected archive entry to the chosen filename.</summary>
    public void ExtractFile(string archivePath, string destinationPath, MpqFileEntry entry,
        CancellationToken cancellationToken = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        destinationPath = Path.GetFullPath(destinationPath);
        if (archivePath.Equals(destinationPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The extraction destination cannot replace the source MPQ.");
        var internalPath = PatchInputMapper.NormalizeArchivePath(entry.ArchivePath);
        var item = CreateExtractionItem(entry, internalPath, internalPath, destinationPath);
        cancellationToken.ThrowIfCancellationRequested();
        var archive = OpenArchiveWithRetry(archivePath, "open the MPQ archive for single-file extraction");
        try
        {
            ExtractFileAtomically(destinationPath, true, temporary =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var extracted = ExtractNative(archive, item, temporary);
                cancellationToken.ThrowIfCancellationRequested();
                return extracted;
            }, () => ThrowNative($"extract '{internalPath}'"));
        }
        finally { Native.SFileCloseArchive(archive); }
    }

    private static ExtractionItem CreateExtractionItem(MpqFileEntry entry, string internalPath,
        string outputPath, string destination)
    {
        var extension = Path.GetExtension(internalPath);
        if (string.IsNullOrEmpty(extension)) extension = ".bin";
        var lookupPath = entry.BlockIndex <= 99_999_999 ? $"File{entry.BlockIndex:D8}{extension}" : internalPath;
        return new(entry, internalPath, outputPath, destination, lookupPath);
    }

    private static bool ExtractNative(IntPtr archive, ExtractionItem item, string temporary)
    {
        // A real listfile name is the most reliable identity and preserves locale selection.
        // StormLib's synthetic File######## alias is only a fallback for anonymous physical
        // entries; preferring it caused valid named entries to fail on some freshly-created
        // and third-party archives even though ordinary MPQ editors extracted them normally.
        if (WithLocale(item.Entry.Locale, () => Native.SFileExtractFile(archive, item.InternalPath, temporary, 0)))
            return true;
        if (WithLocale(item.Entry.Locale, () => ExtractByStreaming(archive, item.InternalPath, temporary)))
            return true;
        if (item.LookupPath.Equals(item.InternalPath, StringComparison.Ordinal))
            return false;
        try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        return WithLocale(item.Entry.Locale, () => Native.SFileExtractFile(archive, item.LookupPath, temporary, 0)) ||
               WithLocale(item.Entry.Locale, () => ExtractByStreaming(archive, item.LookupPath, temporary));
    }

    private static bool ExtractByStreaming(IntPtr archive, string internalPath, string destination)
    {
        if (!Native.SFileOpenFileEx(archive, internalPath, 0, out var file)) return false;
        try
        {
            var low = Native.SFileGetFileSize(file, out var high);
            if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return false;
            var remaining = ((long)high << 32) | low;
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            var buffer = new byte[1 << 20];
            while (remaining > 0)
            {
                var requested = (uint)Math.Min(buffer.Length, remaining);
                if (!Native.SFileReadFile(file, buffer, requested, out var read, IntPtr.Zero) || read == 0) return false;
                output.Write(buffer, 0, checked((int)read));
                remaining -= read;
            }
            output.Flush(true);
            return true;
        }
        finally { Native.SFileCloseFile(file); }
    }

    internal IReadOnlyList<(MpqFileEntry Entry, string FilePath)> ExtractFlat(string archivePath, string destinationRoot, IEnumerable<MpqFileEntry> files, CancellationToken cancellationToken = default)
    {
        archivePath = Path.GetFullPath(archivePath); destinationRoot = Path.GetFullPath(destinationRoot); Directory.CreateDirectory(destinationRoot); var entries = files.ToArray(); var result = new List<(MpqFileEntry, string)>(entries.Length);
        var archive = OpenArchiveWithRetry(archivePath, "open the MPQ archive");
        try
        {
            for (var index = 0; index < entries.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested(); var internalPath = PatchInputMapper.NormalizeArchivePath(entries[index].ArchivePath); var destination = Path.Combine(destinationRoot, $"{index:X8}.bin");
                ExtractFileAtomically(destination, overwriteExisting: false, temporary => WithLocale(entries[index].Locale, () => Native.SFileExtractFile(archive, internalPath, temporary, 0)), () => ThrowNative($"extract '{internalPath}' locale {MpqLocale.Format(entries[index].Locale)}")); result.Add((entries[index], destination));
            }
        }
        finally { Native.SFileCloseArchive(archive); }
        return result;
    }

    internal static void ExtractFileAtomically(string destination, bool overwriteExisting, Func<string, bool> extractToTemporary, Action throwExtractionError)
    {
        destination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + $".{Environment.ProcessId}.{Guid.NewGuid():N}.extracting";
        try
        {
            if (!extractToTemporary(temporary))
            {
                throwExtractionError();
                throw new IOException($"Archive extraction failed without reporting an operating-system error: {destination}");
            }
            if (!File.Exists(temporary)) throw new IOException($"Archive extraction reported success but created no file: {destination}");
            File.Move(temporary, destination, overwriteExisting);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            throw;
        }
    }

    public void Update(string archivePath, IEnumerable<PatchEntry> sourceEntries, string? externalListFile = null)
    {
        archivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(archivePath)) throw new FileNotFoundException("The MPQ patch does not exist.", archivePath);
        if (new FileInfo(archivePath).Length > MaximumSafeUpdateBytes)
            throw new InvalidOperationException($"Refusing to copy-update this {new FileInfo(archivePath).Length / (1024d * 1024 * 1024):0.##} GB archive. Build a small manifest-driven patch MPQ instead; large source layers must remain immutable.");
        var entries = ValidateEntries(sourceEntries);
        RequireSafeSourcePaths(entries);
        externalListFile = string.IsNullOrWhiteSpace(externalListFile) ? null : Path.GetFullPath(externalListFile);
        if (externalListFile is not null && !File.Exists(externalListFile)) throw new FileNotFoundException("The external MPQ listfile was not found.", externalListFile);
        var recoveryListFile = GetRecoveryListFilePath(archivePath);
        var lookupListFile = externalListFile ?? (File.Exists(recoveryListFile) ? recoveryListFile : null);
        var existing = ListFiles(archivePath, "*", lookupListFile);
        var anonymous = existing.FirstOrDefault(entry => !entry.IsMetadata && ClientArchiveIndexService.IsAnonymous(entry.ArchivePath));
        if (anonymous is not null)
            throw new InvalidDataException($"The existing MPQ still has unresolved hash-only paths such as '{anonymous.ArchivePath}'. Supply its original listfile with --listfile before updating; Crucible will not publish an incomplete recovery listfile.");
        var retainedPaths = existing.Where(entry => !entry.IsMetadata).Select(entry => entry.ArchivePath).Concat(entries.Select(entry => entry.ArchivePath));
        var tempPath = archivePath + ".tmp";
        var temporaryListFile = recoveryListFile + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        string? rollbackSnapshot = null;
        WriteRecoveryListFile(temporaryListFile, retainedPaths);
        File.Copy(archivePath, tempPath, true);
        IntPtr archive = IntPtr.Zero;
        try
        {
            archive = OpenArchiveWithRetry(tempPath, "open the MPQ archive for updating", 0);
            foreach (var entry in entries)
                if (!WithLocale(entry.Locale, () => Native.SFileAddFileEx(archive, entry.SourcePath, entry.ArchivePath, FileCompress | FileReplaceExisting, CompressionZlib, 0xFFFFFFFF)))
                    ThrowNative($"add '{entry.ArchivePath}'");
            if (!Native.SFileCloseArchive(archive)) ThrowNative("finalize the updated MPQ archive");
            archive = IntPtr.Zero;
            rollbackSnapshot = CrucibleBackupService.CreateTransactionSnapshot(archivePath);
            CrucibleBackupService.Create(archivePath, "MPQ");
            File.Move(tempPath, archivePath, true);
            try
            {
                if (File.Exists(recoveryListFile)) CrucibleBackupService.Create(recoveryListFile, "MPQ-Listfiles");
                File.Move(temporaryListFile, recoveryListFile, true);
            }
            catch
            {
                if (rollbackSnapshot is not null && File.Exists(rollbackSnapshot)) File.Copy(rollbackSnapshot, archivePath, true);
                throw;
            }
        }
        finally
        {
            if (archive != IntPtr.Zero) Native.SFileCloseArchive(archive);
            File.Delete(tempPath);
            File.Delete(temporaryListFile);
            if (rollbackSnapshot is not null) File.Delete(rollbackSnapshot);
        }
    }

    private static void WriteRecoveryListFile(string path, IEnumerable<string> archivePaths)
    {
        var lines = archivePaths.Select(PatchInputMapper.NormalizeArchivePath).Append("(listfile)")
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllLines(path, lines, new System.Text.UTF8Encoding(false));
    }

    private static PatchEntry[] ValidateEntries(IEnumerable<PatchEntry> sourceEntries)
    {
        var entries = sourceEntries.Select(entry => { MpqLocale.Validate(entry.Locale); return entry with { SourcePath = Path.GetFullPath(entry.SourcePath), ArchivePath = PatchInputMapper.NormalizeArchivePath(entry.ArchivePath) }; }).ToArray();
        if (entries.Length == 0) throw new InvalidOperationException("Add at least one file to the patch.");
        if (entries.Any(entry => !File.Exists(entry.SourcePath))) throw new FileNotFoundException("One or more patch source files no longer exist.");
        var duplicate = entries.GroupBy(entry => MpqLocale.Identity(entry.ArchivePath, entry.Locale), StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null) { var entry = duplicate.First(); throw new InvalidOperationException($"Duplicate MPQ identity: {entry.ArchivePath} · {MpqLocale.Format(entry.Locale)}"); }
        return entries;
    }

    public static MpqSourcePathPreflight PreflightSources(IEnumerable<PatchEntry> sourceEntries)
    {
        var entries = ValidateEntries(sourceEntries);
        return AssessSourcePaths(entries);
    }

    private static MpqSourcePathPreflight AssessSourcePaths(IReadOnlyList<PatchEntry> entries)
    {
        var assessed = entries.Select(entry => new MpqSourcePathPreflightEntry(
            entry.SourcePath, entry.ArchivePath, entry.SourcePath.Length,
            entry.SourcePath.Length <= MaximumNativeSourcePathCharacters)).ToArray();
        return new(MaximumNativeSourcePathCharacters,
            assessed.Length == 0 ? 0 : assessed.Max(entry => entry.NativeCharacters), assessed);
    }

    private static void RequireSafeSourcePaths(IReadOnlyList<PatchEntry> entries)
    {
        var preflight = AssessSourcePaths(entries);
        if (preflight.Safe) return;
        var longest = preflight.UnsafeEntries.OrderByDescending(entry => entry.NativeCharacters).First();
        throw new PathTooLongException(
            $"StormLib cannot safely open MPQ source paths longer than {MaximumNativeSourcePathCharacters:N0} characters. " +
            $"Longest planned source is {longest.NativeCharacters:N0} characters: {longest.SourcePath}. " +
            "Use a short same-volume staging directory; the logical archive path does not need to change.");
    }

    private static T WithLocale<T>(uint locale, Func<T> operation)
    {
        MpqLocale.Validate(locale);
        lock (LocaleOperationLock)
        {
            var previous = Native.SFileGetLocale();
            try { Native.SFileSetLocale(locale); return operation(); }
            finally { Native.SFileSetLocale(previous); }
        }
    }

    private static void ThrowNative(string operation) => throw new Win32Exception(Marshal.GetLastWin32Error(), $"StormLib could not {operation}");

    private static IntPtr OpenArchiveWithRetry(string archivePath, string operation, uint flags = OpenReadOnly)
    {
        const int attempts = 3;
        var error = 0;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            if (Native.SFileOpenArchive(archivePath, 0, flags, out var archive)) return archive;
            error = Marshal.GetLastWin32Error();
            if (attempt < attempts) Thread.Sleep(attempt * 150);
        }
        throw new Win32Exception(error, $"StormLib could not {operation} after {attempts} attempts: {archivePath}");
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        internal struct SFileFindData
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
            public IntPtr PlainName;
            public uint HashIndex;
            public uint BlockIndex;
            public uint FileSize;
            public uint FileFlags;
            public uint CompressedSize;
            public uint FileTimeLo;
            public uint FileTimeHi;
            public uint Locale;
        }

        [DllImport("StormLib.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileCreateArchive(string archiveName, uint createFlags, uint maxFileCount, out IntPtr archive);

        [DllImport("StormLib.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileOpenArchive(string archiveName, uint priority, uint flags, out IntPtr archive);

        [DllImport("StormLib.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileCloseArchive(IntPtr archive);

        [DllImport("StormLib.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileAddFileEx(IntPtr archive, string sourcePath, [MarshalAs(UnmanagedType.LPStr)] string archivePath, uint flags, uint compression, uint nextCompression);

        [DllImport("StormLib.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileHasFile(IntPtr archive, string archivePath);

        [DllImport("StormLib.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        internal static extern IntPtr SFileFindFirstFile(IntPtr archive, string mask, ref SFileFindData findData, [MarshalAs(UnmanagedType.LPTStr)] string? listFile);

        [DllImport("StormLib.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileFindNextFile(IntPtr find, ref SFileFindData findData);

        [DllImport("StormLib.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileFindClose(IntPtr find);

        [DllImport("StormLib.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileExtractFile(IntPtr archive, [MarshalAs(UnmanagedType.LPStr)] string internalPath, string destinationPath, uint searchScope);

        [DllImport("StormLib.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileOpenFileEx(IntPtr archive, string internalPath, uint searchScope, out IntPtr file);

        [DllImport("StormLib.dll", SetLastError = true)]
        internal static extern uint SFileGetFileSize(IntPtr file, out uint fileSizeHigh);

        [DllImport("StormLib.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileReadFile(IntPtr file, byte[] buffer, uint bytesToRead, out uint bytesRead, IntPtr overlapped);

        [DllImport("StormLib.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        internal static extern bool SFileCloseFile(IntPtr file);

        [DllImport("StormLib.dll", SetLastError = true)]
        internal static extern uint SFileSetLocale(uint locale);

        [DllImport("StormLib.dll")]
        internal static extern uint SFileGetLocale();
    }
}
