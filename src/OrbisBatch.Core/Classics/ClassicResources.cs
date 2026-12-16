using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OrbisBatch.Core.Classics;

public sealed class ClassicResources
{
    private readonly string tools;
    private readonly string ps4;

    public ClassicResources(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException("Choose the local Classics resources folder in Setup.");
        var root = Path.GetFullPath(folder);
        string? nested = Subdirectory(root, "Tools");
        tools = nested ?? root;
        ps4 = Subdirectory(tools, "PS4") ?? tools;
    }

    internal string Runtime(ClassicPlatform platform, Ps2Runtime runtime)
    {
        string name = platform switch
        {
            ClassicPlatform.Ps1 => "ps1hd",
            ClassicPlatform.Psp => "psphd",
            ClassicPlatform.Ps2 when runtime == Ps2Runtime.RogueV1 => "Rogue v1",
            ClassicPlatform.Ps2 => "Jak v2",
            _ => throw new ArgumentOutOfRangeException(nameof(platform))
        };
        string? emus = Subdirectory(ps4, "emus");
        string? result = emus is null ? null : Subdirectory(emus, name);
        if (result is null || ChildFile(result, "eboot.bin") is null)
            throw new FileNotFoundException($"Missing emulator template or eboot.bin at {Path.Combine(ps4, "emus", name)}.");
        PathRules.EnsureNoLinks(result);
        return result;
    }

    public string? FindTitle(ClassicDiscInfo disc)
    {
        if (disc.Platform == ClassicPlatform.Psp || disc.Serial.Length == 0)
            return null;
        var path = ChildFile(tools, disc.Platform == ClassicPlatform.Ps1 ? "ps1ids.txt" : "ps2ids.txt");
        if (path is null)
            return null;
        foreach (var line in ReadList(path))
        {
            var parts = line.Split(';', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && ClassicDisc.NormalizeSerial(parts[0]) == disc.Serial)
                return parts[1].Length > 0 ? parts[1] : null;
        }
        return null;
    }

    internal string? LibCrypt(string serial)
    {
        var path = ChildFile(tools, "libcrypt.txt");
        if (path is null || serial.Length == 0)
            return null;
        foreach (string line in ReadList(path))
        {
            var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 2 || ClassicDisc.NormalizeSerial(columns[0]) != serial)
                continue;
            const string HexWord = @"\A(?:0[xX])?[0-9A-Fa-f]{1,4}\z";
            if (!Regex.IsMatch(columns[1], HexWord))
                throw new InvalidDataException($"Invalid LibCrypt profile value for {serial} in {path}.");
            return columns[1];
        }
        return null;
    }

    internal byte[]? Ps2Profile(string group, string archive, IEnumerable<string> names)
    {
        var configs = Subdirectory(ps4, "ps2-configs");
        if (configs is null)
            return null;
        var directory = Subdirectory(configs, group);
        var candidates = names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (directory is not null)
        {
            foreach (var name in candidates)
                if (ChildFile(directory, name) is { } path)
                    return ReadFile(path, 8 * 1024 * 1024);
        }
        if (ChildFile(configs, archive) is not { } archivePath)
            return null;
        using var disc = new DiscFilesystem(archivePath);
        foreach (var name in candidates)
            if (disc.Find(name) is { Directory: false } entry)
                return disc.Read(entry, 8 * 1024 * 1024);
        return null;
    }

    internal string? LuaIncludes => Subdirectory(ps4, "lua_include");
    internal string? PspDecrypt => ChildFile(tools, OperatingSystem.IsWindows() ? "pspdecrypt.exe" : "pspdecrypt");

    internal static byte[] ReadFile(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit)
            throw new InvalidDataException($"File exceeds the {limit / (1024 * 1024)} MiB limit: {path}");
        var result = new byte[(int)stream.Length];
        stream.ReadExactly(result);
        return result;
    }

    internal static string ReadConfig(string path) => Decode(ReadFile(path, 8 * 1024 * 1024));
    internal static string Decode(byte[] data) => new UTF8Encoding(false, true).GetString(data).TrimStart('\ufeff');

    internal static string? ChildFile(string root, string name) =>
        Directory.EnumerateFiles(root).FirstOrDefault(file => Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string? Subdirectory(string root, string name) =>
        Directory.EnumerateDirectories(root).FirstOrDefault(dir => Path.GetFileName(dir).Equals(name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> ReadList(string path)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024)
            throw new InvalidDataException($"Classics database exceeds 32 MiB: {path}");
        return File.ReadLines(path);
    }
}
