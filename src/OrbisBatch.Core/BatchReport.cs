using System.Globalization;
using System.Text.Json;

namespace OrbisBatch.Core;

public static class BatchReport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Save(IReadOnlyList<BatchRow> jobs, string outputDirectory, string appVersion)
    {
        if (jobs.Count == 0)
            throw new InvalidOperationException("Add at least one item to export a batch report.");

        var output = Path.GetFullPath(outputDirectory);
        if (jobs.FirstOrDefault(job => !job.IsProject && PathRules.Inside(job.Root, output)) is { } dump)
            throw new InvalidDataException($"Choose an output folder outside the dump at {dump.Root}.");
        PathRules.EnsureNoLinkAncestors(output);

        var exportedAt = DateTimeOffset.UtcNow;
        var items = jobs.Select(job => new
        {
            source = job.Source,
            inputType = job.IsProject ? "Gp4" : "DumpFolder",
            rootOverride = job.RootOverride,
            baseOverride = job.BaseOverride,
            packageType = job.Metadata?.Kind.ToString(),
            title = job.Metadata?.Title,
            titleId = job.Metadata?.TitleId,
            contentId = job.Metadata?.ContentId,
            appVersion = job.Metadata?.AppVersion,
            status = job.Status.ToString(),
            phase = job.Phase,
            progressPercent = job.Progress,
            message = job.Message,
            errorDetails = job.ErrorDetails,
            buildSucceeded = job.BuildSucceeded,
            structureValidated = job.StructureValidated,
            generatedGp4 = job.Gp4Path,
            publishedPkg = job.PkgPath
        }).ToArray();
        var report = new
        {
            schemaVersion = 1,
            orbisBatchVersion = appVersion,
            exportedAtUtc = exportedAt,
            outputDirectory = output,
            summary = new
            {
                total = items.Length,
                pending = items.Count(item => item.status == nameof(JobStatus.Pending)),
                running = items.Count(item => item.status == nameof(JobStatus.Running)),
                completed = items.Count(item => item.status == nameof(JobStatus.Complete)),
                failed = items.Count(item => item.status == nameof(JobStatus.Failed)),
                unsupported = items.Count(item => item.status == nameof(JobStatus.Unsupported))
            },
            items
        };

        var stamp = exportedAt.ToString("yyyyMMdd-HHmmss'Z'", CultureInfo.InvariantCulture);
        var suffix = Guid.NewGuid().ToString("N");
        var path = Path.Combine(output, $"discdock-report-{stamp}-{suffix[..8]}.json");
        var temporary = Path.Combine(output, $".orbisbatch-report-{suffix}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, report, JsonOptions);
            File.Move(temporary, path);
            return path;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
