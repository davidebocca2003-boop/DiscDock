using System.Text;
using OrbisPkgTool;
using OrbisPkgTool.Media;
using OrbisPkgTool.Pfs;
using OrbisPkgTool.Pkg;
using OrbisPkgTool.Sfo;
using OrbisPkgTool.Trp;

namespace OrbisBatch.Core;

public sealed record PackageEntryInfo(string Path, long Size);
public sealed record PackageDirectory(IReadOnlyList<PackageEntryInfo> Entries, string? Warning);

public static class PackageTools
{
    public static PkgInfo Inspect(string path, string passcode)
    {
        using var pkg = Open(path, passcode);
        return pkg.GetInfo();
    }

    public static string Rename(string path, string name)
    {
        RequirePackageExtension(path);
        path = Path.GetFullPath(path);
        name = name.Trim();
        RequireFileName(name);
        if (!Path.GetExtension(name).Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            name += ".pkg";
        var destination = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name);
        if (!PathRules.Comparer.Equals(path, destination))
            File.Move(path, destination);
        return destination;
    }

    public static PackageDirectory Browse(string path, string passcode)
    {
        using var pkg = Open(path, passcode);
        var files = pkg.ListFiles().Where(f => !f.IsDirectory)
            .Select(f => new PackageEntryInfo(f.Path, f.Size)).OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        return new(files, pkg.LastPfsError);
    }

    public static string Preview(string path, string passcode, string entry)
    {
        using var pkg = Open(path, passcode);
        var file = pkg.ListFiles().FirstOrDefault(f => !f.IsDirectory && f.Path == entry)
            ?? throw new FileNotFoundException($"Package entry not found: {entry}");
        if (file.Size > 512 * 1024)
            throw new InvalidDataException("Text preview is limited to 512 KiB. Extract this file to open it.");
        var extension = Path.GetExtension(entry).ToLowerInvariant();
        if (extension is ".sfo")
            return $"{entry}\n\n{DescribeSfo(ParamSfo.Parse(pkg.ExtractEntryBytes(entry)))}";
        if (extension is not (".txt" or ".xml" or ".json" or ".ini" or ".cfg" or ".csv" or ".log" or ".md"))
            throw new InvalidDataException("This format does not have a text preview. Extract the file to open it.");
        var bytes = pkg.ExtractEntryBytes(entry);
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(bytes).TrimStart('﻿');
        if (text.Contains('\0'))
            throw new InvalidDataException("The selected entry is not plain UTF-8 text.");
        return $"{entry}\n\n{text}";
    }

    public static string Describe(string path, string passcode, bool includeFiles)
    {
        using var pkg = Open(path, passcode);
        var text = new StringBuilder(pkg.GetInfo().ToString()).AppendLine().AppendLine(path);
        if (pkg.ReadParamSfo() is { } sfo)
            text.AppendLine().AppendLine("PARAM.SFO").AppendLine(DescribeSfo(sfo));
        if (includeFiles)
        {
            text.AppendLine().AppendLine("Package files");
            int count = 0;
            foreach (var file in pkg.ListFiles().Where(f => !f.IsDirectory))
            {
                if (++count > 20_000 || text.Length > 2_000_000)
                {
                    text.AppendLine("File listing truncated.");
                    break;
                }
                text.AppendLine($"{file.Size,14:N0}  {file.Path}");
            }
            if (pkg.LastPfsError is { Length: > 0 } error)
                text.AppendLine().AppendLine($"Image0: {error}");
        }
        return text.ToString();
    }

    public static string Validate(string path, string passcode, Action<string> progress)
    {
        RequirePackageExtension(path);
        new OrbisBackend().Validate(path, Code(passcode), (percent, step) => progress($"{percent}%  {step}"));
        return $"Structural validation passed.\n{path}";
    }

    public static string Verify(string path, string passcode)
    {
        using var pkg = Open(path, passcode);
        var findings = pkg.VerifyIntegrity();
        if (findings.Count > 0)
            throw new InvalidDataException("Entry digest verification failed.\n" + string.Join(Environment.NewLine, findings));
        return $"Entry digests matched.\n{path}";
    }

    public static string Extract(string path, string passcode, string output, string? entry,
        Action<string> progress)
    {
        using var pkg = Open(path, passcode);
        var name = Path.GetFileNameWithoutExtension(path);
        return InWorkspace(output, work =>
        {
            var staging = Path.Combine(work, "extract");
            Directory.CreateDirectory(staging);
            if (string.IsNullOrWhiteSpace(entry))
            {
                ExtractComplete(pkg, staging, progress);
            }
            else
            {
                var files = pkg.ListFiles().Where(f => !f.IsDirectory).Select(f => f.Path);
                if (!files.Contains(entry, StringComparer.Ordinal))
                    throw new FileNotFoundException($"Package entry not found: {entry}");
                var fileName = entry.Split('/')[^1];
                RequireFileName(fileName);
                pkg.ExtractFileTo(entry, Path.Combine(staging, fileName));
            }
            var destination = UniquePath(output, name + (string.IsNullOrWhiteSpace(entry) ? "_extracted" : "_entry"), "");
            Directory.Move(staging, destination);
            return destination;
        });
    }

    private static void ExtractComplete(PkgReader pkg, string directory, Action<string> progress)
    {
        pkg.ListFiles();
        if (pkg.LastPfsError is { Length: > 0 } error)
            throw new InvalidDataException($"Image0 is unreadable: {error}");
        pkg.ExtractAll(directory, new CallbackProgress<(int Current, int Total, string CurrentFile)>(p =>
            progress($"{p.Current}/{p.Total}  {p.CurrentFile}")));
    }

    public static async Task<string> RebuildAsync(string path, string passcode, string output, Action<string> progress)
    {
        var staging = Directory.CreateDirectory(Path.Combine(output, $".orbis-rebuild-{Guid.NewGuid():N}"));
        try
        {
            var dump = Path.Combine(staging.FullName, "dump");
            using (var pkg = Open(path, passcode))
            {
                if (pkg.GetInfo().Type is not (PkgType.Game or PkgType.Patch or PkgType.Dlc))
                    throw new NotSupportedException("Rebuild is available for base, patch and data add-on PKGs.");
                ExtractComplete(pkg, dump, progress);
            }
            var queue = new BatchQueue(new OrbisBackend());
            var items = BatchQueue.Discover([dump]);
            if (items.Count != 1)
                throw new InvalidDataException("The PKG did not extract to a single rebuildable dump.");
            await queue.RunAsync(items, Path.Combine(staging.FullName, "output"), retry: false,
                changed: row => progress($"{row.Progress}%  {row.Phase}")).ConfigureAwait(false);
            var result = items[0];
            if (result.Status != JobStatus.Complete || result.PkgPath is null)
                throw new InvalidDataException($"Rebuild failed. {result.Message}");
            var target = UniquePath(output, Path.GetFileNameWithoutExtension(path) + "_rebuilt", ".pkg");
            File.Move(result.PkgPath, target);
            return target;
        }
        finally { CleanWorkspace(staging); }
    }

    public static string Merge(string basePkg, string patchPkg, string basePasscode, string patchPasscode,
        string output, Action<string> progress)
    {
        return InWorkspace(output, work =>
        {
            var staging = Path.Combine(work, "merged.pkg");
            var result = new PkgMergeService().Merge(new PkgMergeRequest
            {
                BasePkgPath = basePkg, UpdatePkgPath = patchPkg, OutputPkgPath = staging,
                BasePasscode = Code(basePasscode), UpdatePasscode = Code(patchPasscode), WorkDirectory = work,
                CleanupWorkDirectoryOnFailure = true, ValidateAfterBuild = true,
                WorkerCount = Math.Clamp(Environment.ProcessorCount, 1, 4),
                Progress = new CallbackProgress<PkgMergeProgress>(p =>
                    progress($"{p.Step}/{p.TotalSteps}  {p.Stage}  {p.CurrentFile}"))
            });
            var destination = UniquePath(output, Path.GetFileNameWithoutExtension(basePkg) + "_merged", ".pkg");
            File.Move(result.OutputPkgPath, destination);
            return destination;
        });
    }

    public static string Profile(string path, string passcode, string output)
    {
        var profile = PfscProfiler.Profile(path, Code(passcode), out var stats, out var error)
            ?? throw new InvalidDataException(error ?? "No PFSC profile available.");
        var file = WriteNew(output, Path.GetFileNameWithoutExtension(path) + "_pfsc", ".json",
            Encoding.UTF8.GetBytes(PfscProfiler.ToJson(profile)));
        return $"{stats.RawBlocks:N0} raw blocks · {stats.CompressedBlocks:N0} compressed blocks\n{file}";
    }

    public static string InspectAsset(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".sfo" => DescribeSfo(ParamSfo.Parse(ReadAsset(path))),
            ".trp" => string.Join(Environment.NewLine, Trp.Read(ReadAsset(path)).Select(f => $"{f.DataSize,12:N0}  {f.Name}")),
            _ => throw new InvalidDataException("Choose a PARAM.SFO or TRP file.")
        };
    }

    public static string EditSfoText(string path, string key, string value, string output)
    {
        if (!Path.GetExtension(path).Equals(".sfo", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .sfo file.");
        var sfo = ParamSfo.Parse(ReadAsset(path));
        var field = sfo.Values.SingleOrDefault(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (field is null || field.Format is not (ParamSfo.FormatUtf8 or ParamSfo.FormatUtf8Special))
            throw new InvalidDataException($"No editable text field named '{key}' was found.");
        var data = Encoding.UTF8.GetBytes(value + "\0");
        if (value.Contains('\0') || data.Length > field.MaxLength)
            throw new InvalidDataException($"'{field.Key}' accepts at most {field.MaxLength - 1} UTF-8 bytes.");
        field.Data = data;
        return WriteNew(output, Path.GetFileNameWithoutExtension(path) + "_edited", ".sfo", sfo.Serialize());
    }

    public static string UnpackTrophies(string path, string output)
    {
        var entries = Trp.Read(ReadAsset(path));
        return InWorkspace(output, work =>
        {
            var staging = Directory.CreateDirectory(Path.Combine(work, "trophies"));
            foreach (var entry in entries)
            {
                RequireFileName(entry.Name);
                using var file = new FileStream(Path.Combine(staging.FullName, entry.Name), FileMode.CreateNew);
                file.Write(entry.Data);
            }
            var destination = UniquePath(output, Path.GetFileNameWithoutExtension(path) + "_trophies", "");
            Directory.Move(staging.FullName, destination);
            return destination;
        });
    }

    public static string PackTrophies(IEnumerable<string> inputs, string output)
    {
        var entries = new List<TrpEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var input in inputs)
        {
            var name = Path.GetFileName(input);
            RequireFileName(name);
            if (name.Length >= 32 || name.Any(c => c is < ' ' or > '~') || !names.Add(name))
                throw new InvalidDataException($"TRP filename is too long, duplicated or contains non-ASCII characters: {name}");
            total += new FileInfo(input).Length;
            if (total > 128 * 1024 * 1024)
                throw new InvalidDataException("The selected trophy files exceed 128 MiB.");
            entries.Add(new TrpEntry { Name = name, Data = ReadAsset(input) });
        }
        if (entries.Count == 0)
            throw new InvalidDataException("Choose at least one trophy file.");
        return WriteNew(output, "trophies", ".trp", Trp.Write(entries));
    }

    public static string CheckOfficialUpdate(string titleId)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(titleId, @"\A[A-Z]{4}[0-9]{5}\z"))
            throw new InvalidDataException($"Invalid Title ID: {titleId}");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var update = OrbisPkgTool.Psn.UpdateCheck.CheckForUpdate(titleId, client)?.Tag?.Package;
        return update is null ? $"PSN returned no update information for {titleId}." :
            $"{titleId}\nOfficial patch version: {update.Version}\nSize: {update.Size} bytes\nManifest: {update.ManifestUrl}";
    }

    private static void RequireFileName(string name)
    {
        if (name is "" or "." or ".." || name.Contains('\\') || name.Contains('/') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException($"Invalid filename: {name}");
    }

    public static string ConvertAudio(string path, string output)
    {
        if (!Path.GetExtension(path).Equals(".at9", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an ATRAC9 .at9 file.");
        return WriteNew(output, Path.GetFileNameWithoutExtension(path), ".wav", At9Decoder.DecodeToWav(ReadAsset(path)));
    }

    private static string DescribeSfo(ParamSfo sfo) =>
        string.Join(Environment.NewLine, sfo.Tables.Select(v => $"{v.Name} = {v.Value}"));

    private static PkgReader Open(string path, string passcode = "")
    {
        RequirePackageExtension(path);
        return new PkgReader(path, Code(passcode));
    }

    private static void RequirePackageExtension(string path)
    {
        if (!Path.GetExtension(path).Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .pkg file.");
    }

    private static string Code(string value) => string.IsNullOrEmpty(value) ? PkgReader.DefaultPasscode :
        value.Length == 32 && value.All(c => c is >= ' ' and <= '~') ? value :
        throw new InvalidDataException("A passcode must contain 32 printable ASCII characters.");

    private static byte[] ReadAsset(string path)
    {
        if (new FileInfo(path).Length > 128 * 1024 * 1024)
            throw new InvalidDataException("The selected asset exceeds 128 MiB.");
        return File.ReadAllBytes(path);
    }

    private static string UniquePath(string directory, string name, string extension)
    {
        for (int i = 0; ; i++)
        {
            var candidate = Path.Combine(directory, name + (i == 0 ? "" : $"_{i + 1}") + extension);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
    }

    private static string WriteNew(string folder, string name, string extension, byte[] contents)
    {
        var path = UniquePath(folder, name, extension);
        using var output = new FileStream(path, FileMode.CreateNew);
        output.Write(contents);
        return path;
    }

    private static string InWorkspace(string output, Func<string, string> action)
    {
        // Stage on the destination filesystem so the final move is atomic.
        var staging = Directory.CreateDirectory(Path.Combine(output, $".orbis-tools-{Guid.NewGuid():N}"));
        try { return action(staging.FullName); }
        finally { CleanWorkspace(staging); }
    }

    private static void CleanWorkspace(DirectoryInfo staging)
    {
        try { staging.Delete(recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
