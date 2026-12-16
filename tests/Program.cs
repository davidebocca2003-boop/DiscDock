using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using OrbisBatch.Core;
using OrbisPkgTool;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: BatchProbe <fixture directory created by probe.py>");
    return 2;
}

var work = Path.GetFullPath(args[0]);
var destination = Path.Combine(work, "batch output " + Guid.NewGuid().ToString("N"));
var importedProject = Path.Combine(work, "ready", "project.gp4");
var missingProject = Path.Combine(work, "missing", "project.gp4");
var dumps = Path.Combine(work, "mixed dumps");
var inputs = new[] { dumps, missingProject, importedProject };
var jobs = BatchQueue.Discover(inputs);
Require(jobs.Count == 5, "Found all five inputs in the mixed batch");

var originalFiles = Directory.EnumerateFiles(dumps, "*", SearchOption.AllDirectories)
    .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(importedProject)!, "*", SearchOption.AllDirectories))
    .Concat(Directory.EnumerateFiles(Path.GetDirectoryName(missingProject)!, "*", SearchOption.AllDirectories))
    .ToDictionary(path => path, Hash);
var addOnRoot = Path.Combine(dumps, "audio pack");
var nativeGenerated = OrbisPkgTool.Gp4.Gp4Project.FromFolder(addOnRoot, isPatch: false);
Require(nativeGenerated.VolumeType == OrbisPkgTool.Gp4.VolumeType.PkgPs4App,
    "The native folder generator emits a base volume for the data add-on");
var nativeSample = Path.Combine(destination, "native-addon-sample.pkg");
Directory.CreateDirectory(destination);
OrbisPkgTool.Pkg.PkgBuilder.Build(Path.Combine(work, "probe-audio pack.gp4"), addOnRoot, nativeSample,
    new OrbisPkgTool.Pkg.BuildOptions { Quiet = true, TempDirectory = destination });
using (var sample = new PkgReader(nativeSample))
{
    var info = sample.GetInfo();
    string category = OrbisPkgTool.Sfo.ParamSfo.Parse(sample.ExtractEntryBytes(0x1000u)).GetString("CATEGORY");
    Console.WriteLine($"Native add-on probe: build succeeded, type=0x{info.ContentType:X}, raw SFO CATEGORY={category}");
    Require(info.ContentType == 0x1B && category == "ac",
        "The native builder can carry the add-on CATEGORY from root sce_sys");
}
OrbisPkgTool.Pkg.PkgValidator.ValidatePkgFile(nativeSample, PkgReader.DefaultPasscode, tempDirectory: destination);
Console.WriteLine("Native add-on probe: structural validation passed");
File.Delete(nativeSample);

var queue = new BatchQueue(new OrbisBackend());
var observed = new List<(string Source, JobStatus Status)>();
await queue.RunAsync(jobs, destination, retry: false, changed: row =>
    observed.Add((row.Source, row.Status)));
Report(jobs);

var missing = jobs.Single(j => j.Source == missingProject);
var ready = jobs.Single(j => j.Source == importedProject);
var addon = jobs.Single(j => j.Metadata?.Kind == PackageKind.AddOn);
var baseGame = jobs.Single(j => !j.IsProject && j.Metadata?.Kind == PackageKind.Base);
var update = jobs.Single(j => j.Metadata?.Kind == PackageKind.Patch);
Require(missing.Status == JobStatus.Failed && missing.Message.Contains("missing.bin"),
    "Missing GP4 reference fails with the exact source name");
Require(missing.ErrorDetails is { } failureDetails && failureDetails.Contains("FileNotFoundException") &&
    failureDetails.Contains("missing.bin"), "Failed rows retain the exception type and exact missing file");
Require(File.Exists(addon.Gp4Path), "The audio pack retains its own GP4");
Require(XDocument.Load(addon.Gp4Path!).Root?.Element("volume")?.Element("volume_type")?.Value == "pkg_ps4_ac_data",
    "The retained add-on GP4 declares pkg_ps4_ac_data");
Require(baseGame.Metadata!.ContentId == update.Metadata!.ContentId, "The patch shares the base package Content ID");

foreach (var job in new[] { baseGame, ready, update, addon })
{
    Require(job is { Status: JobStatus.Complete, BuildSucceeded: true, StructureValidated: true } && File.Exists(job.PkgPath),
        $"Build and structural validation for {Path.GetFileName(job.Source)}");
    string payload = job == addon ? "audio.dat" : "eboot.bin";
    using var pkg = new PkgReader(job.PkgPath!);
    if (job.Metadata!.Kind == PackageKind.Base)
    {
        var chunk = pkg.ExtractEntryBytes("Sc0/playgo-chunk.dat");
        var hashes = pkg.ExtractEntryBytes("Sc0/playgo-chunk.sha");
        Require(chunk.Length == 416 && chunk.AsSpan(0, 4).SequenceEqual("plgo"u8) &&
            hashes.Length > 4 && hashes.Any(value => value != 0),
            $"Base package has a PlayGo chunk table and block hashes for {Path.GetFileName(job.Source)}");
    }
    Require(pkg.ExtractEntryBytes("Image0/" + payload).SequenceEqual(File.ReadAllBytes(Path.Combine(job.Root, payload))),
        $"Extracted payload matches {Path.Combine(job.Root, payload)} byte for byte");
}

int failure = observed.FindIndex(x => x == (missingProject, JobStatus.Failed));
int independentSuccess = observed.FindIndex(x => x == (importedProject, JobStatus.Complete));
Require(failure >= 0 && independentSuccess > failure, "An independent row completes after the missing-file error");

var reportPath = BatchReport.Save(jobs, destination, "0.1.0");
using (var report = JsonDocument.Parse(File.ReadAllBytes(reportPath)))
{
    var root = report.RootElement;
    var items = root.GetProperty("items").EnumerateArray().ToArray();
    var success = items.Single(item => item.GetProperty("source").GetString() == importedProject);
    var error = items.Single(item => item.GetProperty("source").GetString() == missingProject);
    Require(root.GetProperty("schemaVersion").GetInt32() == 1 && items.Length == 5 &&
        root.GetProperty("summary").GetProperty("completed").GetInt32() == 4 &&
        root.GetProperty("summary").GetProperty("failed").GetInt32() == 1 &&
        success.GetProperty("buildSucceeded").GetBoolean() && success.GetProperty("structureValidated").GetBoolean() &&
        success.GetProperty("publishedPkg").GetString() == ready.PkgPath &&
        !error.GetProperty("buildSucceeded").GetBoolean() && error.GetProperty("publishedPkg").ValueKind == JsonValueKind.Null &&
        error.GetProperty("message").GetString()!.Contains("missing.bin"),
        "The report records the mixed batch with separate build, structural and publication results");
}
Require(BatchReport.Save(jobs, destination, "0.1.0") != reportPath && File.Exists(reportPath),
    "Exporting the queue again keeps the existing report");

var redirectedRoot = Path.Combine(work, "replacement root");
Directory.CreateDirectory(Path.Combine(redirectedRoot, "sce_sys"));
File.Copy(Path.Combine(work, "missing", "sce_sys", "param.sfo"), Path.Combine(redirectedRoot, "sce_sys", "param.sfo"));
File.WriteAllBytes(Path.Combine(redirectedRoot, "missing.bin"), new byte[8192]);
missing.SetRoot(redirectedRoot);
observed.Clear();
await queue.RunAsync(jobs, destination, retry: true, changed: row =>
    observed.Add((row.Source, row.Status)));
Report([missing]);
Require(observed.Count > 0 && observed.All(x => x.Source == missingProject), "Retry only runs the failed row");
Require(missing.Status == JobStatus.Complete && missing.StructureValidated, "Retry succeeds with the replacement root");
Require(missing.ErrorDetails is null, "A successful retry clears the previous attempt's error from the row");
Require(originalFiles.All(pair => Hash(pair.Key) == pair.Value), "Original source files are byte-for-byte unchanged");

var toolOutput = Directory.CreateDirectory(Path.Combine(work, "tool output")).FullName;
Require(PackageTools.Inspect(baseGame.PkgPath!, "").ContentId == baseGame.Metadata.ContentId,
    "The package inspector reads metadata from the opened file");
Require(PackageTools.Describe(baseGame.PkgPath!, "", true).Contains("Image0/eboot.bin"), "File browser lists the base payload");
Require(PackageTools.Validate(baseGame.PkgPath!, "", _ => { }).Contains("validation passed"), "PKG structural validation passes");
Require(PackageTools.Verify(baseGame.PkgPath!, "").Contains("Entry digests matched"), "PKG digest verification passes");
var extract = PackageTools.Extract(baseGame.PkgPath!, "", toolOutput, "Image0/eboot.bin", _ => { });
Require(Hash(Path.Combine(extract, "eboot.bin")) == Hash(Path.Combine(baseGame.Root, "eboot.bin")), "Single entry extraction matches the source");
var full = PackageTools.Extract(baseGame.PkgPath!, "", toolOutput, null, _ => { });
Require(Hash(Path.Combine(full, "Image0", "eboot.bin")) == Hash(Path.Combine(baseGame.Root, "eboot.bin")), "Full extraction matches the source");
Require(PackageTools.InspectAsset(Path.Combine(baseGame.Root, "sce_sys", "param.sfo")).Contains(baseGame.Metadata.ContentId), "SFO inspector reads the Content ID");
Require(PackageTools.Profile(baseGame.PkgPath!, "", toolOutput).Contains("_pfsc.json"), "PFSC profile was exported");

var sourceSfo = Path.Combine(baseGame.Root, "sce_sys", "param.sfo");
var editedSfo = PackageTools.EditSfoText(sourceSfo, "TITLE", "Demo", toolOutput);
Require(PackageTools.InspectAsset(editedSfo).Contains("TITLE = Demo") &&
    Hash(sourceSfo) == originalFiles[sourceSfo], "SFO edits create a separate copy and preserve the source");
var trophyAsset = Path.Combine(toolOutput, "ICON0.PNG");
File.WriteAllBytes(trophyAsset, [1, 3, 5, 7]);
var trophyArchive = PackageTools.PackTrophies([trophyAsset], toolOutput);
var unpackedTrophies = PackageTools.UnpackTrophies(trophyArchive, toolOutput);
Require(Hash(Path.Combine(unpackedTrophies, "ICON0.PNG")) == Hash(trophyAsset), "TRP round trip preserves trophy bytes");

var renameCopy = Path.Combine(toolOutput, "rename-source.pkg");
File.Copy(baseGame.PkgPath!, renameCopy);
var renamed = PackageTools.Rename(renameCopy, "renamed");
Require(!File.Exists(renameCopy) && PackageTools.Inspect(renamed, "").ContentId == baseGame.Metadata.ContentId &&
    Hash(renamed) == Hash(baseGame.PkgPath!), "PKG rename preserves metadata and bytes");

var merged = PackageTools.Merge(baseGame.PkgPath!, update.PkgPath!, "", "", toolOutput, _ => { });
using (var pkg = new PkgReader(merged))
{
    var info = pkg.GetInfo();
    Require(info.Type == PkgType.Game && info.AppVersion == update.Metadata.AppVersion, "Merged package is a base game at the patch version");
    Require(pkg.ExtractEntryBytes("Image0/eboot.bin").SequenceEqual(File.ReadAllBytes(Path.Combine(update.Root, "eboot.bin"))),
        "Merge overlays patch bytes over the base payload");
}

var settingsRoot = Directory.CreateDirectory(Path.Combine(work, "settings-test")).FullName;
var settings = new OutputFolderSettings(settingsRoot);
Require(settings.Read() is null, "A new workspace has no stored output folder");
var formerCatalog = Path.Combine(settingsRoot, "catalog.json");
File.WriteAllText(formerCatalog, System.Text.Json.JsonSerializer.Serialize(new
{
    OutputDirectory = toolOutput,
    Packages = new[] { new { Path = baseGame.PkgPath } }
}));
string catalogHash = Hash(formerCatalog);
Require(settings.Read() == toolOutput, "The output folder is recovered from a previous catalog");
settings.Save(destination);
var settingsFile = Path.Combine(settingsRoot, "settings.json");
Require(new OutputFolderSettings(settingsRoot).Read() == destination &&
    !File.ReadAllText(settingsFile).Contains("Packages") && Hash(formerCatalog) == catalogHash,
    "Output settings persist without saving or modifying package records");

var packageDirectory = PackageTools.Browse(baseGame.PkgPath!, "");
Require(packageDirectory.Warning is null && packageDirectory.Entries.Any(e => e.Path == "Image0/eboot.bin" &&
    e.Size == new FileInfo(Path.Combine(baseGame.Root, "eboot.bin")).Length),
    "The package browser exposes exact selectable entry paths and sizes");

var cancelDestination = Path.Combine(work, "cancel-and-resume");
var cancelJobs = BatchQueue.Discover([baseGame.Source, importedProject]);
using (var cancellation = new CancellationTokenSource())
{
    await queue.RunAsync(cancelJobs, cancelDestination, retry: false, changed: row =>
    {
        if (row.Phase == "Build PKG")
            cancellation.Cancel();
    }, cancellation.Token);
}
Require(cancelJobs.All(j => j.Status == JobStatus.Pending) &&
    Directory.GetFiles(cancelDestination, "*.pkg").Length == 0 &&
    !Directory.EnumerateDirectories(cancelDestination, ".orbisbatch-*").Any(),
    "Cancelling a build preserves the queue and removes staged PKG output");
await queue.RunAsync(cancelJobs, cancelDestination, retry: false);
Require(cancelJobs.All(j => j.Status == JobStatus.Complete && j.StructureValidated),
    "The cancelled batch can be resumed and validated");

var splitJobs = BatchQueue.Discover([full]);
var splitDestination = Path.Combine(work, "from split extraction");
Require(splitJobs.Count == 1 && splitJobs[0].Source == full, "An extracted Image0/Sc0 directory is recognized as one dump");
await queue.RunAsync(splitJobs, splitDestination, retry: false);
Report(splitJobs);
var splitJob = splitJobs.Single();
Require(splitJob.Status == JobStatus.Complete && splitJob.StructureValidated && File.Exists(splitJob.PkgPath),
    "A split extraction rebuilds without relocating source files");
using (var pkg = new PkgReader(splitJob.PkgPath!))
    Require(pkg.ExtractEntryBytes("Image0/eboot.bin").SequenceEqual(File.ReadAllBytes(Path.Combine(full, "Image0", "eboot.bin"))),
        "The rebuilt split extraction preserves the game payload byte for byte");

Require(PackageTools.Preview(baseGame.PkgPath!, "", "Sc0/param.sfo").Contains(baseGame.Metadata.ContentId),
    "Preview parses PARAM.SFO directly from the selected package");
foreach (var job in new[] { baseGame, update, addon })
{
    string sourceHash = Hash(job.PkgPath!);
    using var originalPackage = new PkgReader(job.PkgPath!);
    var expectedIdentity = originalPackage.GetInfo();
    var rebuilt = await PackageTools.RebuildAsync(job.PkgPath!, "", toolOutput, _ => { });
    using var pkg = new PkgReader(rebuilt);
    var metadata = pkg.GetInfo();
    Require(metadata.ContentId == expectedIdentity.ContentId && metadata.Type == expectedIdentity.Type &&
        metadata.Category == expectedIdentity.Category && metadata.AppVersion == expectedIdentity.AppVersion &&
        Hash(job.PkgPath!) == sourceHash, $"Rebuild preserves the {job.Metadata!.Kind} identity and original PKG");
    string payload = job == addon ? "audio.dat" : "eboot.bin";
    Require(pkg.ExtractEntryBytes("Image0/" + payload).SequenceEqual(File.ReadAllBytes(Path.Combine(job.Root, payload))),
        $"Rebuilt {job.Metadata.Kind} payload matches the source");
}

var keyedRoot = Directory.CreateDirectory(Path.Combine(work, "keyed add-on")).FullName;
var keyedProject = XDocument.Load(addon.Gp4Path!);
var expectedKey = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
keyedProject.Root!.Element("volume")!.Element("package")!.SetAttributeValue("entitlement_key", Convert.ToHexString(expectedKey));
var keyedGp4 = Path.Combine(keyedRoot, "audio.gp4");
keyedProject.Save(keyedGp4);
var keyedItems = BatchQueue.Discover([keyedGp4]);
await queue.RunAsync(keyedItems, keyedRoot, retry: false);
Require(keyedItems[0].Status == JobStatus.Complete, $"Explicit add-on entitlement fixture builds. {keyedItems[0].Message}");
var keyedRebuilt = await PackageTools.RebuildAsync(keyedItems[0].PkgPath!, "", toolOutput, _ => { });
using (var reopened = new PkgReader(keyedRebuilt))
    Require(reopened.ExtractEntryBytes("Sc0/license.info").AsSpan(0x30, 16).SequenceEqual(expectedKey),
        "A data add-on rebuild preserves the original entitlement value");

// Give the legacy temp-directory option a path that cannot become a
// directory. All eight stages must still complete without a PFS sidecar.
var noTempDirectory = Path.Combine(work, "validation must not write here");
File.WriteAllText(noTempDirectory, "sentinel");
var validationStages = new List<string>();
OrbisPkgTool.Pkg.PkgValidator.ValidatePkgFile(baseGame.PkgPath!, PkgReader.DefaultPasscode,
    (stage, _) => validationStages.Add(stage), tempDirectory: noTempDirectory);
Require(validationStages.SequenceEqual(Enumerable.Range(1, 8).Select(i => i.ToString())) &&
    File.ReadAllText(noTempDirectory) == "sentinel", "All eight validation stages run without a temporary inner PFS");

var invalidPkg = Path.Combine(toolOutput, "tampered.pkg");
File.Copy(baseGame.PkgPath!, invalidPkg);
using (var file = new FileStream(invalidPkg, FileMode.Open, FileAccess.ReadWrite))
{
    file.Position = 0xfe0;
    var value = file.ReadByte();
    file.Position--;
    file.WriteByte((byte)(value ^ 1));
}
try
{
    PackageTools.Validate(invalidPkg, "", _ => { });
    Require(false, "A package with a tampered header digest must be rejected");
}
catch (InvalidDataException error)
{
    Require(error.Message.Contains("digest", StringComparison.OrdinalIgnoreCase),
        "The validator rejects a tampered package digest");
}

var manyFiles = Directory.CreateDirectory(Path.Combine(work, "many files")).FullName;
Directory.CreateDirectory(Path.Combine(manyFiles, "sce_sys"));
File.Copy(sourceSfo, Path.Combine(manyFiles, "sce_sys", "param.sfo"));
var flatDirectory = Directory.CreateDirectory(Path.Combine(manyFiles, "data")).FullName;
for (var index = 0; index < 1200; index++)
    File.WriteAllBytes(Path.Combine(flatDirectory, $"file-{index:D4}.bin"), BitConverter.GetBytes(index));
var manyJobs = BatchQueue.Discover([manyFiles]);
await queue.RunAsync(manyJobs, Path.Combine(work, "many files output"), retry: false);
Require(manyJobs[0].Status == JobStatus.Complete && manyJobs[0].StructureValidated,
    $"A package with 1,200 sibling files builds and verifies. {manyJobs[0].Message}");
using (var pkg = new PkgReader(manyJobs[0].PkgPath!))
    Require(pkg.ExtractEntryBytes("Image0/data/file-1199.bin").SequenceEqual(BitConverter.GetBytes(1199)),
        "The indexed verification fixture preserves the final sibling file");

var sfoLessRoot = Directory.CreateDirectory(Path.Combine(work, "metadata-only GP4")).FullName;
var sfoLessPath = Path.Combine(sfoLessRoot, "project.gp4");
var sfoLess = XDocument.Load(baseGame.Gp4Path!);
sfoLess.Root!.Elements("files").Elements("file")
    .Single(file => (string?)file.Attribute("targ_path") == "sce_sys/param.sfo").Remove();
sfoLess.Save(sfoLessPath);
var sfoLessJobs = BatchQueue.Discover([sfoLessPath]);
await queue.RunAsync(sfoLessJobs, Path.Combine(work, "metadata-only output"), retry: false);
Require(sfoLessJobs[0].Status == JobStatus.Complete && sfoLessJobs[0].StructureValidated,
    $"A base GP4 can supply identity without an SFO. {sfoLessJobs[0].Message}");

var linkedFolder = Directory.CreateDirectory(Path.Combine(work, "base-linked project")).FullName;
var linkedGp4 = Path.Combine(linkedFolder, "linked.gp4");
var linkedXml = XDocument.Load(update.Gp4Path!);
linkedXml.Root!.Element("volume")!.Element("package")!.SetAttributeValue("app_path", "absent-base.pkg");
linkedXml.Save(linkedGp4);
var linkedJobs = BatchQueue.Discover([linkedGp4]);
var linkedOutput = Path.Combine(work, "base-linked output");
await queue.RunAsync(linkedJobs, linkedOutput, retry: false);
Require(linkedJobs[0].Status == JobStatus.Failed && linkedJobs[0].Message.Contains("absent-base.pkg"),
    "A base-linked GP4 explains which base package is missing");
linkedJobs[0].SetBase(baseGame.PkgPath);
await queue.RunAsync(linkedJobs, linkedOutput, retry: true);
Require(linkedJobs[0].Status == JobStatus.Unsupported && !Directory.EnumerateFiles(linkedOutput, "*.pkg").Any(),
    "An explicit base dependency stays unsupported after verifying the selected base");

await ClassicsProbe.Run(Path.Combine(work, "classics"), Require);

return 0;

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}

static void Report(IEnumerable<BatchRow> jobs)
{
    foreach (var job in jobs)
        Console.WriteLine($"{job.Source}\n  {job.Status} | build={job.BuildSucceeded} | structure={job.StructureValidated}\n  {job.Message}");
}
