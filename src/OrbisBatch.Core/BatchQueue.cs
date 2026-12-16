using System.ComponentModel;

namespace OrbisBatch.Core;

public enum JobStatus { Pending, Running, Complete, Failed, Unsupported }

public sealed class BatchRow(string source, bool isProject)
{
    public string Source { get; } = Path.GetFullPath(source);
    public bool IsProject { get; } = isProject;
    public string? RootOverride { get; private set; }
    public string? BaseOverride { get; private set; }
    public string Root => RootOverride ?? (IsProject ? Path.GetDirectoryName(Source)! : Source);

    public PackageMetadata? Metadata { get; internal set; }
    public JobStatus Status { get; internal set; }
    public string Phase { get; internal set; } = "Queued";
    public int Progress { get; internal set; }
    public string Message { get; internal set; } = "";
    public string? ErrorDetails { get; internal set; }
    public string? Gp4Path { get; internal set; }
    public string? PkgPath { get; internal set; }
    public bool BuildSucceeded { get; internal set; }
    public bool StructureValidated { get; internal set; }
    internal string? DiscoveryError { get; init; }
    internal bool CompressInnerImage { get; init; }

    public void SetRoot(string root)
    {
        if (!IsProject)
            throw new InvalidOperationException("A source root override is available for imported GP4 files.");
        RootOverride = Path.GetFullPath(root);
    }

    public void SetBase(string? path) => BaseOverride = path is null ? null : Path.GetFullPath(path);
}

public sealed class BatchQueue(OrbisBackend backend)
{
    public static IReadOnlyList<BatchRow> Discover(IEnumerable<string> inputs)
    {
        var found = new Dictionary<string, BatchRow>(PathRules.Comparer);
        foreach (var input in inputs)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            if (File.Exists(path) && Path.GetExtension(path).Equals(".gp4", StringComparison.OrdinalIgnoreCase))
                found.TryAdd(path, new(path, true));
            else if (Directory.Exists(path))
            {
                var pending = new Stack<string>();
                pending.Push(path);
                bool hasDump = false;
                while (pending.TryPop(out var folder))
                {
                    try
                    {
                        PathRules.EnsureNoLinkAncestors(folder);
                        if (ProjectFile.FindSystemDirectory(folder) is not null || ProjectFile.FindSplitDump(folder) is not null)
                        {
                            found.TryAdd(folder, new(folder, false));
                            hasDump = true;
                            continue;
                        }
                        foreach (var child in Directory.EnumerateDirectories(folder).OrderDescending(StringComparer.Ordinal))
                        {
                            if (!Path.GetFileName(child).Equals("sce_sys", StringComparison.OrdinalIgnoreCase)
                                && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                                pending.Push(child);
                        }
                    }
                    catch (Exception error) when (RowError(error))
                    {
                        found.TryAdd(folder, new(folder, false) { DiscoveryError = error.Message });
                        hasDump = true;
                    }
                }
                if (!hasDump)
                    found.TryAdd(path, new(path, false));
            }
            else
                found.TryAdd(path, new(path, false) { DiscoveryError = $"Input is missing or is neither a folder nor a GP4 file: {path}" });
        }
        return found.Values.ToArray();
    }

    public void Preview(BatchRow row)
    {
        row.Metadata = null;
        row.Message = "";
        row.ErrorDetails = null;
        try
        {
            var project = ReadMetadata(row);
            project?.Inspect(row.Root, row.RootOverride is not null, resolvePayload: true);
        }
        catch (Exception error) when (RowError(error))
        {
            row.Message = error.Message;
            row.ErrorDetails = ErrorDetails.Describe(error);
        }
    }

    private static ProjectFile? ReadMetadata(BatchRow row)
    {
        if (row.DiscoveryError is { } discoveryError)
            throw new InvalidDataException(discoveryError);
        if (!row.IsProject)
        {
            var path = ProjectFile.FindSfo(row.Root) ??
                throw new FileNotFoundException($"Missing sce_sys/param.sfo (or Sc0/param.sfo for an Image0/Sc0 dump) in {row.Root}.");
            row.Metadata = PackageMetadata.ReadSfo(path);
            return null;
        }
        var gp4 = new ProjectFile(row.Source);
        row.Metadata = gp4.Declared;
        row.Metadata = gp4.Inspect(row.Root, row.RootOverride is not null, resolvePayload: false);
        return gp4;
    }

    public Task RunAsync(IReadOnlyList<BatchRow> queue, string outputDirectory, bool retry,
        Action<BatchRow>? changed = null, CancellationToken cancellation = default) =>
        Task.Run(() => Run(queue, outputDirectory, retry, changed, cancellation));

    private void Run(IReadOnlyList<BatchRow> queue, string outputDirectory, bool retry,
        Action<BatchRow>? changed, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
            return;
        var output = Path.GetFullPath(outputDirectory);
        var overlapping = queue.FirstOrDefault(r => !r.IsProject && PathRules.Inside(r.Root, output));
        if (overlapping is not null)
            throw new InvalidDataException($"Choose an output folder outside the dump at {overlapping.Root}.");
        Directory.CreateDirectory(output);
        var requested = retry ? JobStatus.Failed : JobStatus.Pending;
        var rows = queue.Where(r => r.Status == requested).ToArray();
        var projects = new Dictionary<BatchRow, ProjectFile?>();
        foreach (var row in rows)
        {
            if (cancellation.IsCancellationRequested)
                return;
            row.Metadata = null;
            row.ErrorDetails = null;
            row.BuildSucceeded = row.StructureValidated = false;
            row.Phase = "Read package metadata";
            row.Progress = 0;
            row.Message = "";
            try
            {
                projects.Add(row, ReadMetadata(row));
                changed?.Invoke(row);
            }
            catch (Exception error) when (RowError(error))
            {
                Fail(row, error.Message, error);
            }
        }

        // Completed rows reserve their identity during a retry. A base and its patch
        // share a Content ID by design, as can successive patch versions.
        var claimed = queue.Where(r => r.Status == JobStatus.Complete && r.Metadata is not null)
            .Select(r => Identity(r.Metadata!)).ToHashSet();
        foreach (var row in rows.OrderBy(r => r.Metadata?.Kind == PackageKind.Patch ? 1 : 0))
        {
            if (cancellation.IsCancellationRequested)
                return;
            if (!projects.TryGetValue(row, out var imported))
                continue;
            var metadata = row.Metadata!;
            var identity = Identity(metadata);
            if (!claimed.Add(identity))
            {
                Fail(row, $"Duplicate queue item: {metadata.ContentId} ({metadata.Kind}, APP_VER {metadata.AppVersion}).");
                continue;
            }

            row.Status = JobStatus.Running;
            Set(row, "Analyze input", 5, "");
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var sceSys = ProjectFile.FindSystemDirectory(row.Root);
                if (row.IsProject && sceSys is not null)
                    PathRules.EnsureNoLinks(sceSys);
                if (!row.IsProject && metadata.Kind != PackageKind.AddOnNoData)
                    PathRules.EnsureNoLinks(row.Root);
                if (metadata.Kind == PackageKind.AddOnNoData)
                {
                    imported?.Inspect(row.Root, row.RootOverride is not null, resolvePayload: true);
                    Limit(row, "This builder does not support add-ons without data.");
                    continue;
                }

                using var work = new BuildWorkspace(output);
                var projectPath = Path.Combine(work.Root, "project.gp4");
                if (imported is null)
                {
                    Set(row, "Generate GP4", 12, "");
                    if (sceSys is null && ProjectFile.FindSplitDump(row.Root) is { } split)
                        backend.GenerateSplit(split, metadata, projectPath);
                    else if (metadata.Kind == PackageKind.AddOn)
                        ProjectFile.CreateAddOn(row.Root, metadata, projectPath);
                    else
                        backend.Generate(row.Root, metadata.Kind, projectPath);
                }

                Set(row, "Validate GP4", 22, "");
                var gp4 = imported ?? new ProjectFile(projectPath);
                if (gp4.Kind != metadata.Kind || gp4.Declared.ContentId != metadata.ContentId)
                    throw new InvalidDataException("The generated GP4 type or CONTENT_ID does not match param.sfo.");
                metadata = gp4.Inspect(row.Root, row.RootOverride is not null, resolvePayload: true);
                row.Metadata = metadata;
                gp4.Save(projectPath);

                string name = metadata.Kind switch
                {
                    PackageKind.Base => $"{metadata.ContentId}_base",
                    PackageKind.Patch => $"{metadata.ContentId}_patch_{SafeVersion(metadata.AppVersion)}",
                    _ => $"{metadata.ContentId}_addon"
                };
                if (imported is null)
                    row.Gp4Path = Publish(projectPath, output, name, ".gp4", keepSource: true);
                if (metadata.Kind == PackageKind.Patch)
                {
                    Set(row, "Check base PKG", 28, "");
                    CheckBase(row, gp4, queue);
                    if (gp4.BaseReference.Length > 0)
                    {
                        Limit(row, "Found a compatible base. The bundled patch builder cannot link a patch to the base required by app_path.");
                        continue;
                    }
                }

                Set(row, "Build PKG", 32, "");
                var stagingPkg = Path.Combine(work.Root, "package.pkg");
                if (metadata.Kind is PackageKind.Base or PackageKind.AddOn)
                    gp4.PrepareLibOrbisBuild(projectPath, metadata);
                backend.Build(projectPath, gp4.BuildRoot(row.Root, work.Root), stagingPkg, metadata.Kind, gp4.Passcode,
                    (percent, detail) => Set(row, "Build PKG", Math.Max(row.Progress, 32 + percent * 48 / 100), detail),
                    cancellation, row.CompressInnerImage);
                if (!File.Exists(stagingPkg))
                    throw new InvalidDataException("The builder finished without producing the requested PKG.");
                row.BuildSucceeded = true;
                Set(row, "Validate PKG", 82, "Build succeeded.");
                backend.Validate(stagingPkg, gp4.Passcode, (percent, detail) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    Set(row, "Validate PKG", 82 + percent * 8 / 100, detail);
                });
                row.StructureValidated = true;
                Set(row, "Verify PKG identity and payload", 91, "Structural validation passed.");
                PackageIdentity.Read(stagingPkg).Match(metadata);
                backend.VerifyPayload(stagingPkg, gp4.Passcode, metadata.Kind, gp4.ExpectedPayload(),
                    (percent, detail) => Set(row, "Verify PKG identity and payload", 91 + percent * 8 / 100, detail), cancellation);
                cancellation.ThrowIfCancellationRequested();
                row.PkgPath = Publish(stagingPkg, output, name, ".pkg", keepSource: false);
                row.Status = JobStatus.Complete;
                Set(row, "Complete", 100, "Build succeeded. Structure, identity and payload bytes validated.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                row.Status = requested;
                Set(row, "Stopped", 0, "Cancelled before publication. This item can be resumed.");
                return;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var message = error.Message;
                if (row.Gp4Path is not null)
                    message += $" Validated GP4 retained at {row.Gp4Path}.";
                Fail(row, message, error);
            }
        }

        void Set(BatchRow row, string phase, int percent, string message)
        {
            row.Phase = phase;
            row.Progress = percent;
            row.Message = message;
            changed?.Invoke(row);
        }
        void Fail(BatchRow row, string reason, Exception? error = null)
        {
            row.Status = JobStatus.Failed;
            row.ErrorDetails = error is null ? reason : ErrorDetails.Describe(error);
            Set(row, row.Phase, row.Progress, reason);
        }
        void Limit(BatchRow row, string reason)
        {
            row.Status = JobStatus.Unsupported;
            row.ErrorDetails = reason;
            Set(row, "Backend limitation", row.Progress, reason);
        }
    }

    private static (PackageKind, string, string) Identity(PackageMetadata metadata) =>
        (metadata.Kind, metadata.ContentId, metadata.Kind == PackageKind.Patch ? metadata.AppVersion : "");

    private static string SafeVersion(string version)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"\A[0-9]{2}\.[0-9]{2}\z"))
            throw new InvalidDataException($"Invalid patch APP_VER '{version}'. Expected NN.NN.");
        return version;
    }

    private static void CheckBase(BatchRow row, ProjectFile gp4, IReadOnlyList<BatchRow> queue)
    {
        var metadata = row.Metadata!;
        string? basePath = row.BaseOverride;
        string? unavailable = null;
        if (basePath is null && gp4.BaseReference.Length > 0)
        {
            try
            {
                basePath = ProjectFile.Resolve(Path.GetDirectoryName(row.Source)!, gp4.BaseReference, "PKG base", false);
            }
            catch (FileNotFoundException error)
            {
                unavailable = error.Message;
            }
        }
        var related = queue.Where(r => r.Metadata?.Kind == PackageKind.Base &&
            r.Metadata?.TitleId == metadata.TitleId).ToArray();
        if (basePath is null)
            basePath = related.FirstOrDefault(r => r.Metadata!.ContentId == metadata.ContentId &&
                r.Status == JobStatus.Complete)?.PkgPath;
        if (basePath is not null)
        {
            var baseIdentity = PackageIdentity.Read(basePath);
            baseIdentity.Match(metadata with { Kind = PackageKind.Base, Title = "", Version = "", AppVersion = "" });
        }
        else if (unavailable is not null)
            throw new FileNotFoundException($"app_path requires a base PKG. {unavailable} Select a base with CONTENT_ID {metadata.ContentId}.");
        else if (related.Length > 0 && related.All(r => r.Metadata!.ContentId != metadata.ContentId))
            throw new InvalidDataException($"The queued base with TITLE_ID {metadata.TitleId} has a different CONTENT_ID from {metadata.ContentId}.");
    }

    private static string Publish(string source, string directory, string name, string extension, bool keepSource)
    {
        for (int i = 0; ; i++)
        {
            var path = Path.Combine(directory, name + (i == 0 ? "" : $"_{i + 1}") + extension);
            try
            {
                if (keepSource)
                    File.Copy(source, path);
                else
                    File.Move(source, path);
                return path;
            }
            catch (IOException) when (File.Exists(path)) { }
        }
    }

    private static bool RowError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or FormatException or NotSupportedException or InvalidOperationException
        or System.Xml.XmlException or Win32Exception;

    private sealed class BuildWorkspace : IDisposable
    {
        public string Root { get; }

        public BuildWorkspace(string output)
        {
            Root = Path.Combine(output, ".orbisbatch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
