using System.Diagnostics;
using System.Xml.Linq;
using OrbisPkgTool;
using OrbisPkgTool.Gp4;
using OrbisPkgTool.Pkg;
using LibProject = LibOrbisPkg.GP4.Gp4Project;
using LibProperties = LibOrbisPkg.PKG.PkgProperties;
using LibBuilder = LibOrbisPkg.PKG.PkgBuilder;

namespace OrbisBatch.Core;

public sealed class OrbisBackend
{
    internal void Generate(string root, PackageKind kind, string project)
    {
        if (kind is not (PackageKind.Base or PackageKind.Patch))
            throw new NotSupportedException($"Folder generation is unavailable for {kind}.");
        var generated = Gp4Project.FromFolder(root, isPatch: kind == PackageKind.Patch);
        File.WriteAllText(project, generated.Serialize());
    }

    internal void GenerateSplit((string Image, string Sc0) dump, PackageMetadata metadata, string project)
    {
        var generated = Gp4Project.FromFolder(dump.Image, metadata.Kind == PackageKind.Patch,
            metadata.Title, metadata.TitleId, metadata.ContentId);
        if (!string.IsNullOrEmpty(metadata.AppVersion))
            generated.AppVersion = metadata.AppVersion;
        if (!string.IsNullOrEmpty(metadata.Version))
            generated.Version = metadata.Version;

        // Overlay the extracted Sc0 paths as sce_sys entries, without copying
        // the payload or changing the extracted dump.
        var entries = new Dictionary<string, Gp4Project.Gp4File>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in generated.Files)
        {
            if (!entries.TryAdd(item.TargPath, new Gp4Project.Gp4File
            {
                TargPath = item.TargPath,
                OrigPath = Path.GetFullPath(item.OrigPath, dump.Image),
                PfsCompression = item.PfsCompression
            }))
                throw new InvalidDataException($"Duplicate Image0 target: {item.TargPath}");
        }
        var sc0Targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(dump.Sc0, "*", SearchOption.AllDirectories))
        {
            string target = "sce_sys/" + Path.GetRelativePath(dump.Sc0, path).Replace('\\', '/');
            if (!sc0Targets.Add(target))
                throw new InvalidDataException($"Duplicate Sc0 target: {target}");
            // Drop old generated PlayGo data because the new filesystem can
            // have different physical offsets.
            if (target.StartsWith("sce_sys/playgo-", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("sce_sys/app/playgo-", StringComparison.OrdinalIgnoreCase))
                continue;
            entries[target] = new Gp4Project.Gp4File { TargPath = target, OrigPath = path };
        }
        generated.Files = entries.Values.OrderBy(entry => entry.TargPath, StringComparer.OrdinalIgnoreCase).ToList();
        if (metadata.Kind == PackageKind.AddOn)
        {
            generated.VolumeType = VolumeType.PkgPs4AcData;
            var xml = XDocument.Parse(generated.Serialize());
            xml.Root!.Element("volume")!.Element("package")!.SetAttributeValue("entitlement_key",
                ProjectFile.ReadAddOnEntitlement(dump.Sc0, metadata.ContentId));
            xml.Save(project);
        }
        else
            File.WriteAllText(project, generated.Serialize());
    }

    internal void Build(string project, string root, string pkg, PackageKind kind, string passcode,
        Action<int, string> report, CancellationToken cancellation, bool compressInnerImage = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (kind is PackageKind.Base or PackageKind.AddOn)
        {
            using var input = File.OpenRead(project);
            var parsed = LibProject.ReadFrom(input);
            var properties = LibProperties.FromGp4(parsed, root);
            if (compressInnerImage)
                properties.CreateInnerFile = builder =>
                    CompressedInnerPfs.Create(builder, Path.GetDirectoryName(pkg)!, report, cancellation);
            using var output = new FileStream(pkg, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            new LibBuilder(properties).Write(output, line =>
            {
                cancellation.ThrowIfCancellationRequested();
                report(0, line);
            });
            return;
        }

        PkgBuilder.Build(project, root, pkg, new BuildOptions
        {
            Passcode = passcode,
            Quiet = true,
            CancellationToken = cancellation,
            TempDirectory = Path.GetDirectoryName(pkg),
            Workers = Math.Clamp(Environment.ProcessorCount, 1, 4),
            Progress = (stage, done, total) =>
                report(total > 0 ? (int)Math.Clamp(100d * done / total, 0, 100) : 0, stage.ToString())
        });
    }

    internal void Validate(string pkg, string passcode, Action<int, string> report)
    {
        try
        {
            PkgValidator.ValidatePkgFile(pkg, passcode, (stage, detail) =>
                report(int.TryParse(stage, out int index) ? Math.Clamp(index, 0, 8) * 100 / 8 : 0, detail));
        }
        catch (ValidationFailure error)
        {
            throw new InvalidDataException(
                $"Structural validation failed at stage {error.Stage}, {error.Structure}, offset {error.Offset}. {error.Message}",
                error);
        }
    }

    internal void VerifyPayload(string pkg, string passcode, PackageKind kind,
        IReadOnlyList<(string Target, string Source, long Size)> expected,
        Action<int, string> report, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var reader = new PkgReader(pkg, passcode);
        if (kind == PackageKind.Base)
        {
            var chunks = reader.ExtractEntryBytes("Sc0/playgo-chunk.dat");
            var hashes = reader.ExtractEntryBytes("Sc0/playgo-chunk.sha");
            if (chunks.Length < 4 || !chunks.AsSpan(0, 4).SequenceEqual("plgo"u8) ||
                hashes.Length <= 4 || !hashes.Any(value => value != 0))
                throw new InvalidDataException("The built base PKG has incomplete PlayGo chunk data or block hashes.");
        }
        var actual = reader.ListFiles().Where(f => !f.IsDirectory && f.Path.StartsWith("Image0/", StringComparison.Ordinal))
            .ToDictionary(f => f.Path["Image0/".Length..], StringComparer.Ordinal);
        var inner = reader.InnerPfs ?? throw new InvalidDataException("The built PKG has no readable Image0 filesystem.");
        var sourceBuffer = new byte[128 * 1024];
        var packageBuffer = new byte[sourceBuffer.Length];
        long totalBytes = expected.Sum(item => item.Size);
        long completedBytes = 0;
        var lastUpdate = Stopwatch.StartNew();
        foreach (var (target, source, size) in expected)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!actual.TryGetValue(target, out var entry))
                throw new InvalidDataException($"The built PKG is missing Image0/{target}.");
            if (entry.Size != size)
                throw new InvalidDataException($"Image0/{target} has size {entry.Size}, expected {size} bytes.");

            var inode = entry.Inode ?? inner.FindFile(target)
                ?? throw new InvalidDataException($"Could not open Image0/{target} in the built PKG.");
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                sourceBuffer.Length, FileOptions.SequentialScan);
            using var packed = inner.OpenFileStream(inode);
            if (input.Length != size)
                throw new IOException($"Source file changed size during the build: {source}");
            for (long offset = 0; offset < size;)
            {
                cancellation.ThrowIfCancellationRequested();
                int count = (int)Math.Min(size - offset, sourceBuffer.Length);
                var inputBytes = sourceBuffer.AsSpan(0, count);
                var packedBytes = packageBuffer.AsSpan(0, count);
                input.ReadExactly(inputBytes);
                packed.ReadExactly(packedBytes);
                if (!inputBytes.SequenceEqual(packedBytes))
                    throw new InvalidDataException($"Payload differs from the source in Image0/{target}, at byte range {offset}–{offset + count - 1}.");
                offset += count;
                completedBytes += count;
                if (lastUpdate.ElapsedMilliseconds >= 250)
                {
                    report((int)(100d * completedBytes / totalBytes), $"Comparing Image0/{target}");
                    lastUpdate.Restart();
                }
            }
        }
    }

    public PkgInfo Inspect(string pkg)
    {
        using var reader = new PkgReader(pkg);
        return reader.GetInfo();
    }
}
