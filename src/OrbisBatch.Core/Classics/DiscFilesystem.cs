using System.Buffers.Binary;
using System.Text;

namespace OrbisBatch.Core.Classics;

internal sealed class DiscFilesystem : IDisposable
{
    internal sealed record Entry(string Name, uint Sector, uint Length, byte Flags)
    {
        internal bool Directory => (Flags & 2) != 0;
    }

    private const int BlockSize = 2048;
    private readonly FileStream stream;
    private readonly int sectorSize;
    private readonly long dataStart;
    private readonly Entry root;

    internal DiscFilesystem(string path, int sectorSize = BlockSize, long dataStart = 0)
    {
        this.sectorSize = sectorSize;
        this.dataStart = dataStart;
        stream = File.OpenRead(path);
        try
        {
            var descriptor = new byte[BlockSize];
            for (int sector = 16; sector < 80; sector++)
            {
                ReadBlock(sector, descriptor);
                if (!descriptor.AsSpan(1, 5).SequenceEqual("CD001"u8))
                    break;
                if (descriptor[0] == 255)
                    break;
                if (descriptor[0] != 1)
                    continue;
                if (BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(128)) != BlockSize)
                    throw new InvalidDataException("The disc does not use 2048-byte ISO blocks.");
                root = ParseEntry(descriptor.AsSpan(156, descriptor[156]));
                if (!root.Directory)
                    throw new InvalidDataException("The disc root record is invalid.");
                return;
            }
            throw new InvalidDataException($"No ISO 9660 primary volume found in {path}.");
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal Entry? Find(string path)
    {
        var current = root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!current.Directory)
                return null;
            var next = List(current).FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (next is null)
                return null;
            current = next;
        }
        return current;
    }

    internal IReadOnlyList<Entry> RootEntries() => List(root);
    internal long Offset(Entry entry) => checked(dataStart + (long)entry.Sector * sectorSize);

    internal byte[] Read(Entry entry, int limit)
    {
        if ((entry.Flags & 0x80) != 0)
            throw new InvalidDataException($"Multi-extent disc entry is unsupported: {entry.Name}");
        if (entry.Length > limit)
            throw new InvalidDataException($"Disc entry exceeds the read limit: {entry.Name}");
        var result = new byte[(int)entry.Length];
        for (int offset = 0; offset < result.Length; offset += BlockSize)
            ReadBlock(entry.Sector + offset / BlockSize, result.AsSpan(offset, Math.Min(BlockSize, result.Length - offset)));
        return result;
    }

    private IReadOnlyList<Entry> List(Entry directory)
    {
        var data = Read(directory, 16 * 1024 * 1024);
        var entries = new List<Entry>();
        for (int offset = 0; offset < data.Length;)
        {
            int length = data[offset];
            if (length == 0)
            {
                offset = (offset / BlockSize + 1) * BlockSize;
                continue;
            }
            if (length > data.Length - offset || offset % BlockSize + length > BlockSize)
                throw new InvalidDataException("A disc directory record crosses a block boundary.");
            var record = data.AsSpan(offset, length);
            if (record.Length < 34 || record[32] == 0 || record[32] > record.Length - 33)
                throw new InvalidDataException("A disc directory entry has an invalid name.");
            if (record[32] != 1 || record[33] > 1)
                entries.Add(ParseEntry(record));
            offset += length;
        }
        return entries;
    }

    private static Entry ParseEntry(ReadOnlySpan<byte> record)
    {
        if (record.Length < 34 || record[32] > record.Length - 33 || record[1] != 0 ||
            record[26] != 0 || record[27] != 0)
            throw new InvalidDataException("Invalid or interleaved ISO directory record.");
        uint sector = BinaryPrimitives.ReadUInt32LittleEndian(record[2..]);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(record[10..]);
        if (sector != BinaryPrimitives.ReadUInt32BigEndian(record[6..]) ||
            length != BinaryPrimitives.ReadUInt32BigEndian(record[14..]))
            throw new InvalidDataException("The ISO directory contains inconsistent extent data.");
        var name = Encoding.ASCII.GetString(record.Slice(33, record[32])).Split(';', 2)[0].TrimEnd('.');
        return new(name, sector, length, record[25]);
    }

    private void ReadBlock(long sector, Span<byte> data)
    {
        long offset = checked(dataStart + sector * sectorSize);
        if (offset > stream.Length - data.Length)
            throw new InvalidDataException("A disc extent goes past the end of the image.");
        stream.Position = offset;
        stream.ReadExactly(data);
    }

    public void Dispose() => stream.Dispose();
}
