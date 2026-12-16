using System.IO.Compression;
using LibOrbisPkg.PFS;

namespace OrbisBatch.Core;

internal static class CompressedInnerPfs
{
    private const int BlockSize = 0x10000;
    private const long TableStart = 0x400;

    internal static FSFile Create(PfsBuilder builder, string workspace,
        Action<int, string> report, CancellationToken cancellation)
    {
        long size = builder.CalculatePfsSize();
        int blockCount = checked((int)((size + BlockSize - 1) / BlockSize));
        long headerSize = ((TableStart + (blockCount + 1L) * sizeof(long) + BlockSize - 1) / BlockSize) * BlockSize;
        var packedPath = Path.Combine(workspace, "inner.pfsc");
        var offsets = new long[blockCount + 1];
        var buffer = new byte[BlockSize];
        using (var raw = new FileStream(Path.Combine(workspace, "inner.pfs"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, bufferSize: BlockSize, options: FileOptions.DeleteOnClose))
        using (var packed = new FileStream(packedPath, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var compressed = new MemoryStream(BlockSize + 1024))
        {
            report(0, "Preparing the inner filesystem for compression.");
            raw.SetLength(size);
            builder.WriteImage(raw);
            raw.Position = 0;
            packed.Position = headerSize;
            var options = new ZLibCompressionOptions
            {
                CompressionLevel = 4,
                CompressionStrategy = ZLibCompressionStrategy.RunLengthEncoding
            };
            for (int block = 0; block < blockCount; block++)
            {
                cancellation.ThrowIfCancellationRequested();
                int count = (int)Math.Min(BlockSize, size - (long)block * BlockSize);
                raw.ReadExactly(buffer.AsSpan(0, count));
                buffer.AsSpan(count).Clear();
                offsets[block] = packed.Position;
                compressed.SetLength(0);
                using (var zlib = new ZLibStream(compressed, options, leaveOpen: true))
                    zlib.Write(buffer);
                if (compressed.Length < BlockSize)
                {
                    // zlib's RLE strategy never uses a match distance above one.
                    // The payload therefore fits the 4 KiB window that PS4 expects.
                    var bytes = compressed.GetBuffer();
                    bytes[0] = 0x48;
                    bytes[1] = 0x89;
                    packed.Write(bytes, 0, (int)compressed.Length);
                }
                else
                    packed.Write(buffer);
                if (block % 128 == 0)
                    report((int)(70L * (block + 1) / blockCount), "Compressing the inner filesystem.");
            }
            offsets[blockCount] = packed.Position;
            packed.Position = 0;
            using var header = new BinaryWriter(packed);
            header.Write("PFSC"u8);
            header.Write(0);
            header.Write(6);
            header.Write(BlockSize);
            header.Write((long)BlockSize);
            header.Write(TableStart);
            header.Write(headerSize);
            header.Write((long)blockCount * BlockSize);
            packed.Position = TableStart;
            foreach (long offset in offsets)
                header.Write(offset);
        }
        long packedSize = offsets[blockCount];
        return new FSFile(destination =>
        {
            using var source = File.OpenRead(packedPath);
            var bytes = new byte[128 * 1024];
            for (int read; (read = source.Read(bytes)) > 0;)
            {
                cancellation.ThrowIfCancellationRequested();
                destination.Write(bytes, 0, read);
            }
        }, "pfs_image.dat", packedSize, size) { Compress = true };
    }
}
