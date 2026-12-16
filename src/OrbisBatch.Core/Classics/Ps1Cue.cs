using System.Globalization;
using System.Text.RegularExpressions;

namespace OrbisBatch.Core.Classics;

internal sealed class Ps1Cue
{
    private sealed record Track(string Mode, int? Pregap, int Start);
    private readonly Track[] tracks;
    private readonly int sectors;
    internal string ImagePath { get; }
    internal int SectorSize => tracks[0].Mode == "MODE1/2048" ? 2048 : 2352;
    internal long DataStart => (long)tracks[0].Start * SectorSize + (tracks[0].Mode switch
    {
        "MODE1/2352" => 16,
        "MODE2/2352" => 24,
        _ => 0
    });
    internal int AudioTracks => tracks.Count(track => track.Mode == "AUDIO");

    private Ps1Cue(string image, Track[] tracks)
    {
        ImagePath = image;
        this.tracks = tracks;
        var length = new FileInfo(image).Length;
        if (length == 0 || length % SectorSize != 0 || length / SectorSize >= 100 * 60 * 75 - 150)
            throw new InvalidDataException("The PS1 BIN length does not match the CUE sector size or supported disc duration.");
        sectors = (int)(length / SectorSize);
        int previous = -1;
        foreach (var track in tracks)
        {
            if (track.Start <= previous || track.Start >= sectors ||
                track.Pregap is { } gap && (gap <= previous || gap > track.Start))
                throw new InvalidDataException("CUE track indexes must be ordered and within the BIN.");
            previous = track.Start;
        }
    }

    internal static Ps1Cue Open(string path)
    {
        if (Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase))
            return Parse(path);
        if (!Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PS1 requires a BIN image or its CUE sheet.");
        string? cue = FindSiblingCue(path);
        if (cue is not null)
        {
            var resolved = Parse(cue);
            if (!PathRules.Comparer.Equals(resolved.ImagePath, path))
                throw new InvalidDataException($"The CUE beside {path} references a different BIN.");
            return resolved;
        }
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        stream.ReadExactly(header);
        string mode = header[..12].SequenceEqual(new byte[] { 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0 })
            ? header[15] switch { 1 => "MODE1/2352", 2 => "MODE2/2352", _ => throw new InvalidDataException("Unknown PS1 sector mode.") }
            : "MODE1/2048";
        return new(path, [new(mode, null, 0)]);
    }

    private static string? FindSiblingCue(string bin) => Directory.EnumerateFiles(Path.GetDirectoryName(bin)!)
        .FirstOrDefault(path => Path.GetFileName(path).Equals(Path.GetFileNameWithoutExtension(bin) + ".cue", StringComparison.OrdinalIgnoreCase));

    private static Ps1Cue Parse(string cue)
    {
        if (new FileInfo(cue).Length > 1024 * 1024)
            throw new InvalidDataException("The CUE sheet exceeds 1 MiB.");
        string? image = null;
        var tracks = new List<Track>();
        foreach (var raw in File.ReadLines(cue))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            var command = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0].ToUpperInvariant();
            if (command == "FILE")
            {
                if (image is not null)
                    throw new NotSupportedException("A CUE with multiple BIN files must be merged into one BIN per disc.");
                var match = Regex.Match(line, """^FILE\s+(?:"([^"]+)"|(\S+))\s+BINARY$""", RegexOptions.IgnoreCase);
                if (!match.Success)
                    throw new InvalidDataException("CUE FILE must identify a BINARY image.");
                var name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                if (name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
                    throw new InvalidDataException("The CUE must reference a BIN beside the sheet.");
                var directory = Path.GetDirectoryName(cue)!;
                image = Directory.EnumerateFiles(directory).FirstOrDefault(file =>
                    Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase)) ??
                    throw new FileNotFoundException($"CUE references missing file '{name}'.", Path.Combine(directory, name));
            }
            else if (command == "TRACK")
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (image is null || parts.Length != 3 || !int.TryParse(parts[1], out int number) ||
                    number != tracks.Count + 1 || number > 99)
                    throw new InvalidDataException($"Invalid or out of order CUE track: {line}");
                string mode = parts[2].ToUpperInvariant();
                if (number == 1 ? mode is not ("MODE1/2352" or "MODE2/2352" or "MODE1/2048") :
                    mode != "AUDIO" || tracks[0].Mode == "MODE1/2048")
                    throw new NotSupportedException("Expected one PS1 data track followed by optional CDDA tracks.");
                tracks.Add(new(mode, null, -1));
            }
            else if (command == "INDEX")
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tracks.Count == 0 || parts.Length != 3)
                    throw new InvalidDataException($"Invalid CUE index: {line}");
                int offset = ParseTime(parts[2]);
                var track = tracks[^1];
                tracks[^1] = parts[1] switch
                {
                    "00" when track.Pregap is null && track.Start < 0 => track with { Pregap = offset },
                    "01" when track.Start < 0 => track with { Start = offset },
                    _ => throw new NotSupportedException($"Unsupported or repeated CUE index: {line}")
                };
            }
            else if (command is "PREGAP" or "POSTGAP" or "FLAGS")
                throw new NotSupportedException($"Use a BIN/CUE with stored pregaps and no custom track flags: {line}");
        }
        if (image is null || tracks.Count == 0 || tracks.Any(track => track.Start < 0))
            throw new InvalidDataException("The CUE needs a BIN and an INDEX 01 for every track.");
        return new(image, tracks.ToArray());
    }

    internal string WriteCue(string name)
    {
        var lines = new List<string> { $"FILE \"{name}\" BINARY" };
        for (int index = 0; index < tracks.Length; index++)
        {
            var track = tracks[index];
            lines.Add($"  TRACK {index + 1:D2} {track.Mode}");
            if (track.Pregap is int pregap)
                lines.Add($"    INDEX 00 {Time(pregap)}");
            lines.Add($"    INDEX 01 {Time(track.Start)}");
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    internal byte[] WriteToc()
    {
        // Each record is ten bytes of CD Q data. The emulator expects BCD and
        // a 150-frame lead-in. Whole-second audio points use the frame-75 form.
        var toc = new byte[(3 + tracks.Length) * 10];
        toc[0] = 0x41;
        toc[2] = 0xa0;
        toc[7] = 1;
        toc[8] = 0x20;
        toc[10] = toc[20] = 1;
        toc[12] = 0xa1;
        toc[17] = Bcd(tracks.Length);
        toc[22] = 0xa2;
        PutTime(toc.AsSpan(27, 3), sectors + 150, true);
        for (int i = 0; i < tracks.Length; i++)
        {
            var record = toc.AsSpan((3 + i) * 10, 10);
            var track = tracks[i];
            record[0] = i == 0 ? (byte)0x41 : (byte)1;
            record[2] = Bcd(i + 1);
            if (i > 0)
                PutTime(record[3..6], (track.Pregap ?? track.Start) + 150, true);
            PutTime(record[7..10], track.Start + 150, i > 0);
        }
        return toc;
    }

    private static int ParseTime(string value)
    {
        var pieces = value.Split(':');
        if (pieces.Length != 3 || !pieces.All(piece => piece.Length == 2 && piece.All(char.IsAsciiDigit)))
            throw new InvalidDataException($"Invalid CUE time: {value}");
        int[] numbers = pieces.Select(piece => int.Parse(piece, CultureInfo.InvariantCulture)).ToArray();
        if (numbers[1] >= 60 || numbers[2] >= 75)
            throw new InvalidDataException($"Invalid CUE time: {value}");
        return (numbers[0] * 60 + numbers[1]) * 75 + numbers[2];
    }

    private static string Time(int frames) => FormattableString.Invariant($"{frames / 4500:D2}:{frames / 75 % 60:D2}:{frames % 75:D2}");
    private static byte Bcd(int value) => (byte)((value / 10 << 4) | value % 10);

    private static void PutTime(Span<byte> target, int frames, bool frame75)
    {
        int seconds = frames / 75;
        int fraction = frames % 75;
        if (frame75 && fraction == 0)
        {
            seconds--;
            fraction = 75;
        }
        target[0] = Bcd(seconds / 60);
        target[1] = Bcd(seconds % 60);
        target[2] = Bcd(fraction);
    }
}
