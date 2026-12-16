using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace OrbisBatch.Core;

internal sealed class ProjectFile
{
    internal const string SfoTarget = "sce_sys/param.sfo";
    internal const string DefaultPasscode = "00000000000000000000000000000000";
    private readonly XDocument document;
    private readonly XElement package;
    private readonly List<(XElement Element, string Target, string Source)> files;
    private readonly List<(string Target, string Source, long Size)> payload = [];
    private string? resolvedSfo;
    internal PackageKind Kind { get; }
    internal string BaseReference => Value(package, "app_path");
    internal string Passcode { get; }
    internal PackageMetadata Declared { get; }

    internal ProjectFile(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 96 * 1024 * 1024)
            throw new InvalidDataException($"GP4 is too large: {path}");
        using var reader = new StreamReader(file);
        string xml = reader.ReadToEnd();
        // Sony GP4 files can declare XML 1.1. The document body uses XML 1.0 syntax.
        xml = xml.TrimStart();
        int declarationEnd = xml.IndexOf("?>", StringComparison.Ordinal);
        if (xml.StartsWith("<?xml", StringComparison.Ordinal) && declarationEnd >= 0)
            xml = xml[(declarationEnd + 2)..];
        using var input = new StringReader(xml);
        using var parser = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 96 * 1024 * 1024
        });
        document = XDocument.Load(parser);
        var root = document.Root;
        if (root?.Name != "psproject" || (string?)root.Attribute("fmt") != "gp4")
            throw new InvalidDataException("Missing psproject element with fmt=gp4.");
        var volume = root.Element("volume");
        var volumeType = volume?.Element("volume_type")?.Value.Trim();
        Kind = volumeType switch
        {
            "pkg_ps4_app" => PackageKind.Base,
            "pkg_ps4_patch" => PackageKind.Patch,
            "pkg_ps4_ac_data" => PackageKind.AddOn,
            "pkg_ps4_ac_nodata" => PackageKind.AddOnNoData,
            null or "" => throw new InvalidDataException("Missing volume_type element in GP4."),
            _ => throw new InvalidDataException($"Unsupported volume_type '{volumeType}'.")
        };
        package = volume!.Element("package")
            ?? throw new InvalidDataException("Missing volume/package element in GP4.");
        var id = Value(package, "content_id");
        var titleId = PackageMetadata.TitleFromContentId(id);
        var declaredTitleId = Value(package, "title_id");
        if (declaredTitleId.Length > 0 && declaredTitleId != titleId)
            throw new InvalidDataException($"GP4 title_id '{declaredTitleId}' conflicts with content_id '{id}'.");
        Declared = new(Kind, id, titleId, Value(package, "title"), Value(package, "version"), Value(package, "app_version"));
        if (Kind == PackageKind.AddOn && !Regex.IsMatch(Value(package, "entitlement_key"), @"\A[0-9A-Fa-f]{32}\z"))
            throw new InvalidDataException("Missing or invalid GP4 entitlement_key. Expected 32 hexadecimal characters.");
        var passcode = Value(package, "passcode");
        Passcode = passcode.Length == 0 ? DefaultPasscode : passcode;
        if (Passcode.Length != 32 || Passcode.Any(c => c < 0x20 || c > 0x7e))
            throw new InvalidDataException("The GP4 passcode must contain 32 printable ASCII characters.");

        files = [];
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in root.Elements("files").Elements("file"))
        {
            var target = ((string?)item.Element("entry")?.Attribute("path") ?? Value(item, "targ_path")).Replace('\\', '/');
            var source = Value(item, "orig_path");
            var parts = target.TrimEnd('/').Split('/');
            if (parts.Any(p => p is "" or "." or ".." || p.Contains(':') || p.Any(char.IsControl)))
                throw new InvalidDataException($"Invalid GP4 targ_path '{target}'.");
            // The upstream builder strips Image0/ for non-sce_sys files.
            var normalized = target.StartsWith("Image0/", StringComparison.OrdinalIgnoreCase) ? target[7..] : target;
            if (normalized.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase)
                && target != normalized)
                throw new InvalidDataException($"Use '{normalized}' as targ_path for Sc0 metadata.");
            if (!targets.Add(normalized.TrimEnd('/')))
                throw new InvalidDataException($"Duplicate GP4 targ_path: {target}");
            files.Add((item, target, source.Length == 0 ? target : source));
        }
        if (Kind != PackageKind.AddOnNoData && files.Count == 0)
            throw new InvalidDataException("Missing files/file entries in GP4.");
    }

    private static string Value(XElement element, string name) =>
        (element.Element(name)?.Value ?? (string?)element.Attribute(name) ?? "").Trim();

    internal PackageMetadata Inspect(string root, bool remap, bool resolvePayload)
    {
        var sfoEntry = files.FirstOrDefault(f => f.Target.Equals(SfoTarget, StringComparison.OrdinalIgnoreCase));
        string? sfoPath = sfoEntry.Element is not null ? Resolve(root, sfoEntry.Source, SfoTarget, remap) :
            FindSfo(root);
        var metadata = Declared;
        resolvedSfo = sfoPath;
        if (sfoPath is not null)
        {
            var sfo = PackageMetadata.ReadSfo(sfoPath, Kind);
            if (sfo.ContentId != Declared.ContentId)
                throw new InvalidDataException($"CONTENT_ID mismatch. GP4 has {Declared.ContentId}, param.sfo has {sfo.ContentId}.");
            if (Kind == PackageKind.Patch && Declared.AppVersion.Length > 0 &&
                sfo.AppVersion.Length > 0 && Declared.AppVersion != sfo.AppVersion)
                throw new InvalidDataException($"APP_VER mismatch. GP4 has {Declared.AppVersion}, param.sfo has {sfo.AppVersion}.");
            metadata = sfo with
            {
                Title = sfo.Title.Length > 0 ? sfo.Title : Declared.Title,
                Version = Declared.Version.Length > 0 ? Declared.Version : sfo.Version,
                AppVersion = Declared.AppVersion.Length > 0 ? Declared.AppVersion : sfo.AppVersion
            };
        }
        if (Kind == PackageKind.Patch && metadata.AppVersion.Length == 0)
            throw new InvalidDataException("The patch needs app_version in GP4 or APP_VER in sce_sys/param.sfo.");
        if (!resolvePayload)
            return metadata;
        if (Kind == PackageKind.AddOn && !files.Any(f => !f.Target.EndsWith('/') &&
            !f.Target.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The pkg_ps4_ac_data volume requires at least one payload file.");
        payload.Clear();
        foreach (var f in files)
        {
            f.Element.Element("entry")?.Remove();
            f.Element.Element("orig_path")?.Remove();
            f.Element.SetAttributeValue("targ_path", f.Target.Equals(SfoTarget, StringComparison.OrdinalIgnoreCase) ? SfoTarget : f.Target);
            if (!f.Target.EndsWith('/'))
            {
                var source = Resolve(root, f.Source, f.Target, remap);
                f.Element.SetAttributeValue("orig_path", source);
                if (!f.Target.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase))
                    payload.Add((StripImagePrefix(f.Target), source, new FileInfo(source).Length));
            }
        }
        SetMetadata("title", metadata.Title);
        SetMetadata("title_id", metadata.TitleId);
        SetMetadata("version", metadata.Version.Length > 0 ? metadata.Version : "01.00");
        SetMetadata("app_version", metadata.AppVersion.Length > 0 ? metadata.AppVersion : "01.00");
        return metadata;
    }

    private void SetMetadata(string name, string value)
    {
        package.Element(name)?.Remove();
        package.SetAttributeValue(name, value);
    }

    internal void Save(string path) => document.Save(path);

    internal IReadOnlyList<(string Target, string Source, long Size)> ExpectedPayload() => payload;

    private static string StripImagePrefix(string path) =>
        path.StartsWith("Image0/", StringComparison.OrdinalIgnoreCase) ? path[7..] : path;

    // LibOrbisPkg's XML deserializer expects attribute-based package fields and
    // an explicit directory tree. Build a private, canonical copy.
    internal void PrepareLibOrbisBuild(string path, PackageMetadata metadata)
    {
        if (resolvedSfo is null && Kind == PackageKind.AddOn)
            throw new FileNotFoundException("Missing sce_sys/param.sfo for the add-on builder. Add it to the GP4 or choose its source root.");
        var root = document.Root!;
        var listing = new XElement("files", new XAttribute("img_no", "0"));
        var dirs = new XElement("rootdir");
        foreach (var entry in files)
        {
            var target = StripImagePrefix(entry.Target);
            if (target.Equals("sce_sys/license.dat", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("sce_sys/license.info", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("sce_sys/psreserved.dat", StringComparison.OrdinalIgnoreCase))
                continue; // LibOrbisPkg writes these entries itself.
            if (Kind == PackageKind.Base && target.StartsWith("sce_sys/playgo-", StringComparison.OrdinalIgnoreCase)
                && target.Count(character => character == '/') == 1)
                continue; // The current PFS layout needs a fresh chunk table and hash list.
            if (target.Equals(SfoTarget, StringComparison.OrdinalIgnoreCase))
                target = SfoTarget;
            AddDirectories(dirs, target);
            if (!target.EndsWith('/'))
            {
                var source = (string)entry.Element.Attribute("orig_path")!;
                listing.Add(new XElement("file", new XAttribute("targ_path", target), new XAttribute("orig_path", source)));
            }
        }
        if (!listing.Elements("file").Any(file => (string?)file.Attribute("targ_path") == SfoTarget))
        {
            AddDirectories(dirs, SfoTarget);
            listing.Add(new XElement("file", new XAttribute("targ_path", SfoTarget),
                new XAttribute("orig_path", resolvedSfo ?? WriteBaseSfo(path, metadata))));
        }
        root.Elements("files").Remove();
        root.Elements("rootdir").Remove();
        root.Add(listing, dirs);
        SetMetadata("content_id", Declared.ContentId);
        SetMetadata("passcode", Passcode);
        if (Kind == PackageKind.AddOn)
            SetMetadata("entitlement_key", Value(package, "entitlement_key"));
        var volume = root.Element("volume")!;
        if (string.IsNullOrWhiteSpace((string?)volume.Element("volume_ts")))
            volume.SetElementValue("volume_ts", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        Save(path);
    }

    private static string WriteBaseSfo(string projectPath, PackageMetadata metadata)
    {
        var sfo = new LibOrbisPkg.SFO.ParamSfo { Values = [.. LibOrbisPkg.SFO.ParamSfo.DefaultGD.Values] };
        sfo["APP_TYPE"] = new LibOrbisPkg.SFO.IntegerValue("APP_TYPE", 1);
        sfo["ATTRIBUTE"] = new LibOrbisPkg.SFO.IntegerValue("ATTRIBUTE", 0x00800002);
        sfo["SYSTEM_VER"] = new LibOrbisPkg.SFO.IntegerValue("SYSTEM_VER", 0x02700000);
        sfo["CONTENT_ID"] = new LibOrbisPkg.SFO.Utf8Value("CONTENT_ID", metadata.ContentId, 48);
        sfo["TITLE_ID"] = new LibOrbisPkg.SFO.Utf8Value("TITLE_ID", metadata.TitleId, 12);
        sfo["TITLE"] = new LibOrbisPkg.SFO.Utf8Value("TITLE",
            metadata.Title.Length > 0 ? metadata.Title : metadata.TitleId, 128);
        if (metadata.AppVersion.Length > 0)
            sfo["APP_VER"] = new LibOrbisPkg.SFO.Utf8Value("APP_VER", metadata.AppVersion, 8);
        if (metadata.Version.Length > 0)
            sfo["VERSION"] = new LibOrbisPkg.SFO.Utf8Value("VERSION", metadata.Version, 8);
        string path = Path.Combine(Path.GetDirectoryName(projectPath)!, "generated-param.sfo");
        File.WriteAllBytes(path, sfo.Serialize());
        return path;
    }

    private static void AddDirectories(XElement root, string target)
    {
        var parent = root;
        foreach (var name in target.Split('/').SkipLast(1))
        {
            var existing = parent.Elements("dir").SingleOrDefault(d => (string?)d.Attribute("targ_name") == name);
            if (existing is null)
            {
                existing = new XElement("dir", new XAttribute("targ_name", name));
                parent.Add(existing);
            }
            parent = existing;
        }
    }

    internal string BuildRoot(string sourceRoot, string workspace)
    {
        if (resolvedSfo is null || Kind != PackageKind.Patch ||
            PathRules.Comparer.Equals(resolvedSfo, Path.Combine(sourceRoot, "sce_sys", "param.sfo")))
            return sourceRoot;

        // The native writer reads its SFO override from the build root. All GP4
        // source references have already been resolved to absolute paths.
        string root = Path.Combine(workspace, "metadata");
        var system = Directory.CreateDirectory(Path.Combine(root, "sce_sys"));
        File.Copy(resolvedSfo, Path.Combine(system.FullName, "param.sfo"));
        return root;
    }

    internal static string? FindSystemDirectory(string root) => FindDirectory(root, "sce_sys");

    internal static (string Image, string Sc0)? FindSplitDump(string root)
    {
        var image = FindDirectory(root, "Image0");
        var sc0 = FindDirectory(root, "Sc0");
        return image is not null && sc0 is not null ? (image, sc0) : null;
    }

    private static string? FindDirectory(string root, string name) => !Directory.Exists(root) ? null :
        Directory.EnumerateDirectories(root)
            .SingleOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static string? FindSfo(string root)
    {
        var system = FindSystemDirectory(root) ?? FindSplitDump(root)?.Sc0;
        return system is null ? null : Directory.EnumerateFiles(system)
            .SingleOrDefault(p => Path.GetFileName(p).Equals("param.sfo", StringComparison.OrdinalIgnoreCase));
    }

    internal static string Resolve(string root, string source, string target, bool remap)
    {
        var normalized = source.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var windowsAbsolute = Regex.IsMatch(source, @"\A[A-Za-z]:[\\/]|\A\\\\");
        var original = windowsAbsolute && !OperatingSystem.IsWindows()
            ? null : Path.GetFullPath(normalized, root);
        if (remap)
        {
            // A user-selected root takes priority over existing absolute references.
            if (!Path.IsPathRooted(normalized) && !windowsAbsolute && original is not null &&
                PathRules.Inside(root, original) && File.Exists(original))
                return original;
            var fromTarget = Path.GetFullPath(target.Replace('/', Path.DirectorySeparatorChar), root);
            if (PathRules.Inside(root, fromTarget) && File.Exists(fromTarget))
                return fromTarget;
        }
        else if (original is not null && File.Exists(original))
            return original;
        throw new FileNotFoundException($"Missing source '{source}' (targ_path '{target}', root '{root}').", original);
    }

    internal static string ReadAddOnEntitlement(string? sc0, string contentId)
    {
        if (sc0 is null)
            return DefaultPasscode;
        var license = Directory.EnumerateFiles(sc0)
            .SingleOrDefault(path => Path.GetFileName(path).Equals("license.info", StringComparison.OrdinalIgnoreCase));
        if (license is null)
            return DefaultPasscode;

        using var stream = File.OpenRead(license);
        Span<byte> header = stackalloc byte[0x48];
        if (stream.Length < header.Length)
            throw new InvalidDataException($"The extracted add-on license.info is incomplete: {license}");
        stream.ReadExactly(header);
        if (Encoding.ASCII.GetString(header[..36]) != contentId ||
            BinaryPrimitives.ReadUInt32BigEndian(header[0x44..]) != 0x1B)
            throw new InvalidDataException($"The extracted license.info does not describe this data add-on: {license}");
        return Convert.ToHexString(header.Slice(0x30, 16));
    }

    internal static void CreateAddOn(string root, PackageMetadata metadata, string path)
    {
        var listing = new XElement("files", new XAttribute("img_no", "0"));
        var rootdir = new XElement("rootdir");
        foreach (var source in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, source).Replace('\\', '/');
            var target = relative.Equals(SfoTarget, StringComparison.OrdinalIgnoreCase) ? SfoTarget : relative;
            listing.Add(new XElement("file", new XAttribute("targ_path", target), new XAttribute("orig_path", source)));
            AddDirectories(rootdir, target);
        }
        var doc = new XDocument(new XElement("psproject", new XAttribute("fmt", "gp4"),
            new XAttribute("version", "1000"),
            new XElement("volume", new XElement("volume_type", "pkg_ps4_ac_data"),
                new XElement("volume_id", "PS4VOLUME"),
                new XElement("volume_ts", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)),
                new XElement("package", new XAttribute("content_id", metadata.ContentId),
                    new XAttribute("passcode", DefaultPasscode),
                    new XAttribute("entitlement_key", ReadAddOnEntitlement(FindSystemDirectory(root), metadata.ContentId)))),
            listing, rootdir));
        doc.Save(path);
    }
}

internal static class PathRules
{
    internal static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool Inside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static void EnsureNoLinks(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var dir))
        {
            EnsureNoLinkAncestors(dir);
            foreach (var path in Directory.EnumerateFileSystemEntries(dir))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Symbolic link inside source folder: {path}");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(path);
            }
        }
    }

    internal static void EnsureNoLinkAncestors(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Symbolic link in source path: {current}");
        }
    }
}
