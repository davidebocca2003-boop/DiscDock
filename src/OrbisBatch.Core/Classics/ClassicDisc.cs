using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace OrbisBatch.Core.Classics;

public enum ClassicPlatform { Ps1, Ps2, Psp }

public sealed record ClassicDiscInfo(ClassicPlatform Platform, string Path, string Serial, string Title,
    int AudioTracks = 0, string? Executable = null, string? ElfCrc = null)
{
    internal string DashedSerial => Serial.Length == 9 ? $"{Serial[..4]}-{Serial[4..]}" : Serial;
    internal string Ps2DatabaseId => Serial.Length == 9 ? $"{Serial[..4]}_{Serial[4..7]}.{Serial[7..]}" : Serial;
}

public static partial class ClassicDisc
{
    [GeneratedRegex(@"\b[A-Z]{4}[-_]?\d{3}\.?\d{2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SerialPattern();
    [GeneratedRegex(@"^\s*BOOT(2)?\s*=\s*cdrom0?\s*:\s*([^;\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex BootPattern();

    public static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".bin" or ".cue" or ".iso";

    public static int DiscLimit(ClassicPlatform platform) => platform switch
    {
        ClassicPlatform.Ps1 => 4,
        ClassicPlatform.Ps2 => 5,
        ClassicPlatform.Psp => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(platform))
    };

    public static ClassicDiscInfo Inspect(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("The selected disc image is missing.", path);
        var title = Path.GetFileNameWithoutExtension(path);
        if (Path.GetExtension(path).ToLowerInvariant() is ".bin" or ".cue")
        {
            var cue = Ps1Cue.Open(path);
            using var disc = new DiscFilesystem(cue.ImagePath, cue.SectorSize, cue.DataStart);
            var (serial, _, _) = ReadBoot(disc);
            return new(ClassicPlatform.Ps1, path, serial, title, cue.AudioTracks);
        }
        if (!Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a PS1 BIN/CUE or a PS2/PSP ISO.");
        using var iso = new DiscFilesystem(path);
        if (iso.Find("PSP_GAME/PARAM.SFO") is { Directory: false } metadata)
        {
            var values = Sfo.Read(iso.Read(metadata, 1024 * 1024));
            string gameCode = values.GetValueOrDefault("DISC_ID", "");
            if (NormalizeSerial(gameCode).Length == 0 && iso.Find("UMD_DATA.BIN") is { Directory: false } umdData)
                gameCode = Encoding.ASCII.GetString(iso.Read(umdData, 1024 * 1024));
            string pspTitle = values.GetValueOrDefault("TITLE", "");
            return new(ClassicPlatform.Psp, path, NormalizeSerial(gameCode), pspTitle.Length > 0 ? pspTitle : title);
        }

        var (ps2Serial, executable, boot2) = ReadBoot(iso);
        if (!boot2 && ps2Serial.Length == 0)
        {
            var candidate = iso.RootEntries().FirstOrDefault(entry => !entry.Directory &&
                entry.Name.Length == 11 && NormalizeSerial(entry.Name).Length == 9);
            ps2Serial = NormalizeSerial(candidate?.Name ?? "");
            executable = candidate?.Name;
        }
        else if (!boot2)
            throw new InvalidDataException("This ISO has a PS1 boot record. Select the original PS1 BIN/CUE.");
        if (ps2Serial.Length == 0 && !boot2)
            throw new InvalidDataException("The ISO does not have recognizable PS2 or PSP metadata.");
        var program = executable is null ? null : iso.Find(executable);
        string? crc = program is { Directory: false } && program.Length <= 64 * 1024 * 1024
            ? ComputeElfCrc(iso.Read(program, 64 * 1024 * 1024)) : null;
        return new(ClassicPlatform.Ps2, path, ps2Serial, title, Executable: executable, ElfCrc: crc);
    }

    private static (string Serial, string? Executable, bool IsPs2) ReadBoot(DiscFilesystem disc)
    {
        if (disc.Find("SYSTEM.CNF") is not { Directory: false } system)
            return ("", null, false);
        var boot = BootPattern().Match(Encoding.ASCII.GetString(disc.Read(system, 64 * 1024)));
        if (!boot.Success)
            return ("", null, false);
        string executable = boot.Groups[2].Value.Trim().Replace('\\', '/').TrimStart('/');
        return (NormalizeSerial(executable), executable, boot.Groups[1].Success);
    }

    internal static string NormalizeSerial(string value)
    {
        var match = SerialPattern().Match(value);
        return match.Success ? match.Value.ToUpperInvariant().Replace("-", "").Replace("_", "").Replace(".", "") : "";
    }

    private static string? ComputeElfCrc(ReadOnlySpan<byte> executable)
    {
        if (!executable.StartsWith("\u007fELF"u8))
            return null;
        uint crc = 0;
        for (int position = 0; position <= executable.Length - 4; position += 4)
            crc ^= BinaryPrimitives.ReadUInt32LittleEndian(executable[position..]);
        return crc.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
    }
}
