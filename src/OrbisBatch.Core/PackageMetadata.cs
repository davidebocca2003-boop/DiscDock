using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace OrbisBatch.Core;

public enum PackageKind { Base, Patch, AddOn, AddOnNoData }

public sealed record PackageMetadata(PackageKind Kind, string ContentId, string TitleId,
    string Title, string Version, string AppVersion)
{
    private static readonly Regex ContentIdPattern = new(
        @"\A[A-Z]{2}[0-9]{4}-(?<title>[A-Z]{4}[0-9]{5})_[0-9]{2}-[A-Z0-9_]{16}\z",
        RegexOptions.CultureInvariant);

    public static string TitleFromContentId(string contentId)
    {
        var match = ContentIdPattern.Match(contentId);
        return match.Success ? match.Groups["title"].Value
            : throw new InvalidDataException($"Missing or invalid CONTENT_ID '{contentId}'.");
    }

    public static PackageMetadata ReadSfo(string path, PackageKind? declaredKind = null)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024)
            throw new InvalidDataException($"param.sfo is too large: {path}");
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return FromSfo(Sfo.Read(data), declaredKind);
    }

    private static PackageMetadata FromSfo(Dictionary<string, string> values, PackageKind? declaredKind)
    {
        string Get(string key) => values.GetValueOrDefault(key, "");
        string Require(string key) => Get(key) is { Length: > 0 } value ? value
            : throw new InvalidDataException($"Missing {key} in param.sfo.");
        var category = Require("CATEGORY");
        var kind = category switch
        {
            "gd" => PackageKind.Base,
            "gp" => PackageKind.Patch,
            "ac" => declaredKind == PackageKind.AddOnNoData ? PackageKind.AddOnNoData : PackageKind.AddOn,
            "al" => PackageKind.AddOnNoData,
            _ => throw new InvalidDataException($"Unsupported CATEGORY '{category}'.")
        };
        if (declaredKind.HasValue && declaredKind != kind)
            throw new InvalidDataException($"CATEGORY '{category}' conflicts with GP4 volume_type.");
        var contentId = Require("CONTENT_ID");
        var embeddedTitleId = TitleFromContentId(contentId);
        var titleId = Get("TITLE_ID");
        if (titleId.Length > 0 && titleId != embeddedTitleId)
            throw new InvalidDataException($"TITLE_ID '{titleId}' conflicts with CONTENT_ID '{contentId}'.");
        var title = Get("TITLE");
        var version = Get("VERSION");
        var appVersion = Get("APP_VER");
        if (kind == PackageKind.Patch && declaredKind is null && appVersion.Length == 0)
            throw new InvalidDataException("Missing APP_VER in the patch param.sfo.");
        return new(kind, contentId, embeddedTitleId, title, version, appVersion);
    }
}

internal static class Sfo
{
    internal static Dictionary<string, string> Read(byte[] data)
    {
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("\0PSF"u8))
            throw new InvalidDataException("Invalid param.sfo signature.");
        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        long keyTable = U32(8), valueTable = U32(12), count = U32(16);
        if (20 + count * 16 > keyTable || keyTable > valueTable || valueTable > data.Length)
            throw new InvalidDataException("The param.sfo key or value table is out of bounds.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int record = 20 + i * 16;
            long keyOffset = keyTable + U16(record);
            long valueOffset = valueTable + U32(record + 12);
            long length = U32(record + 4);
            if (keyOffset >= valueTable || valueOffset + length > data.Length)
                throw new InvalidDataException("A param.sfo entry is out of bounds.");
            int end = Array.IndexOf(data, (byte)0, (int)keyOffset, (int)(valueTable - keyOffset));
            if (end < 0)
                throw new InvalidDataException("A param.sfo key is missing a null terminator.");
            if (U16(record + 2) is not (0x0204 or 0x0004))
                continue;
            var key = Encoding.UTF8.GetString(data, (int)keyOffset, end - (int)keyOffset);
            var value = Encoding.UTF8.GetString(data, (int)valueOffset, (int)length).TrimEnd('\0');
            if (!result.TryAdd(key, value))
                throw new InvalidDataException($"Duplicate param.sfo key: {key}.");
        }
        return result;
    }
}

internal sealed record PackageIdentity(uint Type, string ContentId, Dictionary<string, string> Sfo)
{
    internal static PackageIdentity Read(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[0x78];
        file.ReadExactly(header);
        if (!header[..4].SequenceEqual(new byte[] { 0x7f, 0x43, 0x4e, 0x54 }))
            throw new InvalidDataException($"Invalid PKG signature: {path}");
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[0x10..]);
        long table = BinaryPrimitives.ReadUInt32BigEndian(header[0x18..]);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(header[0x74..]);
        string id = Encoding.ASCII.GetString(header.Slice(0x40, 0x30)).TrimEnd('\0');
        if (table + (long)count * 32 > file.Length)
            throw new InvalidDataException($"PKG entry table is out of bounds: {path}");
        file.Position = table;
        Span<byte> entry = stackalloc byte[32];
        for (uint i = 0; i < count; i++)
        {
            file.ReadExactly(entry);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) != 0x1000)
                continue;
            long offset = BinaryPrimitives.ReadUInt32BigEndian(entry[16..]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(entry[20..]);
            if (length > 1024 * 1024 || offset + length > file.Length)
                throw new InvalidDataException($"The PKG param.sfo entry is out of bounds: {path}");
            file.Position = offset;
            var sfo = new byte[(int)length];
            file.ReadExactly(sfo);
            return new(type, id, global::OrbisBatch.Core.Sfo.Read(sfo));
        }
        throw new InvalidDataException($"Missing param.sfo entry in PKG: {path}");
    }

    internal void Match(PackageMetadata expected)
    {
        (uint type, string category) = expected.Kind switch
        {
            PackageKind.Base => (0x1au, "gd"),
            PackageKind.Patch => (0x1eu, "gp"),
            PackageKind.AddOn => (0x1bu, "ac"),
            _ => throw new NotSupportedException($"No PKG identity rule for {expected.Kind}.")
        };
        if (Type != type || Sfo.GetValueOrDefault("CATEGORY") != category)
            throw new InvalidDataException($"The built PKG has the wrong type or category. Expected 0x{type:X} and CATEGORY={category}.");
        if (ContentId != expected.ContentId || Sfo.GetValueOrDefault("CONTENT_ID") != expected.ContentId)
            throw new InvalidDataException($"PKG CONTENT_ID does not match {expected.ContentId}.");
        var actualTitleId = Sfo.GetValueOrDefault("TITLE_ID", "");
        if ((expected.Kind != PackageKind.AddOn || actualTitleId.Length > 0) && actualTitleId != expected.TitleId)
            throw new InvalidDataException($"PKG TITLE_ID does not match {expected.TitleId}.");
        if (expected.Title.Length > 0 && Sfo.GetValueOrDefault("TITLE") != expected.Title)
            throw new InvalidDataException($"PKG TITLE does not match '{expected.Title}'.");
        if (expected.Version.Length > 0 && Sfo.GetValueOrDefault("VERSION") != expected.Version)
            throw new InvalidDataException($"PKG VERSION does not match {expected.Version}.");
        if (expected.AppVersion.Length > 0 && Sfo.GetValueOrDefault("APP_VER") != expected.AppVersion)
            throw new InvalidDataException($"PKG APP_VER does not match {expected.AppVersion}.");
    }
}
