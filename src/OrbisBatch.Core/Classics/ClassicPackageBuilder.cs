using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LibOrbisPkg.SFO;

namespace OrbisBatch.Core.Classics;

public sealed class ClassicPackageBuilder
{
    public Task<ClassicBuildResult> BuildAsync(ClassicBuildRequest request,
        Action<ClassicBuildProgress>? progress = null, CancellationToken cancellation = default) =>
        Task.Run(() => Build(request, progress, cancellation), cancellation);

    private static async Task<ClassicBuildResult> Build(ClassicBuildRequest request,
        Action<ClassicBuildProgress>? progress, CancellationToken cancellation)
    {
        Report("Read discs", 0, "Checking input images and emulator resources.");
        var title = request.Title.Trim();
        string titleId = request.TitleId.Trim().ToUpperInvariant();
        if (title.Length == 0 || Encoding.UTF8.GetByteCount(title) >= 128 || title.Any(char.IsControl))
            throw new InvalidDataException("Enter a title of 1–127 UTF-8 bytes without control characters.");
        if (!Regex.IsMatch(titleId, @"\A[A-Z]{4}[0-9]{5}\z"))
            throw new InvalidDataException("The title ID must contain four letters and five digits, for example SLUS12345.");
        if (request.Discs.Count < 1 || request.Discs.Count > ClassicDisc.DiscLimit(request.Platform))
            throw new InvalidDataException($"Choose one to {ClassicDisc.DiscLimit(request.Platform)} discs for this platform.");
        var discs = new List<ClassicDiscInfo>();
        var paths = new HashSet<string>(PathRules.Comparer);
        foreach (var source in request.Discs)
        {
            cancellation.ThrowIfCancellationRequested();
            var disc = ClassicDisc.Inspect(source);
            if (disc.Platform != request.Platform)
                throw new InvalidDataException($"Disc {discs.Count + 1} is {disc.Platform}, expected {request.Platform}: {source}");
            string imagePath = disc.Platform == ClassicPlatform.Ps1 ? Ps1Cue.Open(disc.Path).ImagePath : disc.Path;
            if (!paths.Add(imagePath))
                throw new InvalidDataException($"Duplicate disc image: {imagePath}");
            discs.Add(disc);
        }

        var options = request.Options;
        var resources = new ClassicResources(request.ResourceDirectory);
        var runtime = resources.Runtime(request.Platform, options.Ps2Runtime);
        var output = Path.GetFullPath(request.OutputDirectory);
        if (PathRules.Inside(Path.GetFullPath(request.ResourceDirectory), output))
            throw new InvalidDataException("Choose an output folder outside the Classics resources folder.");
        Directory.CreateDirectory(output);
        PathRules.EnsureNoLinkAncestors(output);
        var staged = Directory.CreateTempSubdirectory("orbis-classics-");
        try
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var areas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notes = new List<string>();
            foreach (var path in Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories))
            {
                cancellation.ThrowIfCancellationRequested();
                string target = TargetPath(runtime, path);
                if (target.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase) && IsGeneratedSystemFile(target))
                    continue;
                if (!files.TryAdd(target, path))
                    throw new InvalidDataException($"Duplicate target in emulator template: {target}");
            }
            foreach (var directory in Directory.EnumerateDirectories(runtime, "*", SearchOption.AllDirectories))
                areas.Add(TargetPath(runtime, directory));
            CheckArtwork(options.Icon, "sce_sys/icon0.png");
            CheckArtwork(options.Background, "sce_sys/pic0.png");
            var suffix = request.Platform.ToString().ToUpperInvariant() + "FPKG";
            var contentId = $"UP9000-{titleId}_00-{titleId}{suffix}";
            Add("sce_sys/param.sfo", MakeSfo(contentId, titleId, title));

            var master = discs[0];
            Report("Prepare Classics project", 12, $"Preparing {discs.Count} disc(s) and emulator settings.");
            var config = new List<string>();
            switch (request.Platform)
            {
                case ClassicPlatform.Ps1:
                    if (options.Ps1Scale is not (1 or 2 or 4 or 6))
                        throw new InvalidDataException("PS1 scale must be 1, 2, 4 or 6.");
                    config.AddRange(["--ps4-trophies=0", "--ps5-uds=0", "--trophies=0"]);
                    for (int i = 0; i < discs.Count; i++)
                    {
                        var cue = Ps1Cue.Open(discs[i].Path);
                        var name = $"disc{i + 1}";
                        files[$"data/{name}.bin"] = cue.ImagePath;
                        Add($"data/{name}.cue", Bytes(cue.WriteCue($"{name}.bin")));
                        Add($"data/{name}.toc", cue.WriteToc());
                        config.Add($"--image=\"data/{name}.bin\"");
                    }
                    var profiles = discs.Select(disc => (disc.Serial, Value: resources.LibCrypt(disc.Serial)))
                        .Where(item => item.Value is not null).ToArray();
                    foreach (var profile in profiles)
                        notes.Add($"LibCrypt profile detected for {profile.Serial}.");
                    if (options.ApplyLibCryptProfile && profiles.Length > 0)
                    {
                        var keys = profiles.Select(profile => profile.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (keys.Length > 1)
                            throw new NotSupportedException("Selected discs have different LibCrypt profiles. Build them in separate packages.");
                        config.Add($"--libcrypt={keys[0]}");
                        notes.Add("The matching LibCrypt emulator profile was applied.");
                    }
                    if (options.LuaConfig is { Length: > 0 } lua)
                    {
                        config.Add($"--ps1-title-id={titleId}");
                        Add($"scripts/{titleId}.lua", ClassicResources.ReadFile(lua, 8 * 1024 * 1024));
                    }
                    config.Add($"--scale={options.Ps1Scale}");
                    if (options.SkipBootLogo) config.Add("--bios-hide-sce-osd=1");
                    if (options.AnalogSticks) config.Add("--sim-analog-pad=0x2020");
                    if (options.Force60Hz) config.Add("--gpu-scanout-fps-override=60");
                    if (options.GunCon) config.Add("--guncon");
                    WriteConfig("config-title.txt", config, options.TextConfig);
                    break;
                case ClassicPlatform.Ps2:
                    PreparePs2(master, config);
                    break;
                case ClassicPlatform.Psp:
                    var image = master.Path;
                    if (options.ConvertPspEboot)
                        image = await PreparePspImage(image, staged.FullName, options.PspDecryptPath ?? resources.PspDecrypt, notes, cancellation);
                    files["data/USER_L0.IMG"] = image;
                    config.AddRange(["--ps4-trophies=0", "--ps5-uds=0", "--trophies=0",
                        "--image=\"data/USER_L0.IMG\"", "--antialias=SSAA4x", "--multisaves=true", "--notrophies=true"]);
                    WriteConfig("config-title.txt", config, options.TextConfig);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(request.Platform));
            }

            var project = Path.Combine(staged.FullName, "classics.gp4");
            WriteProject(project, contentId, title, titleId, files, areas);
            var row = new BatchRow(project, true) { CompressInnerImage = options.CompressPackage };
            await new BatchQueue(new OrbisBackend()).RunAsync([row], output, retry: false,
                changed => Report(row.Phase, 20 + row.Progress * 80 / 100, row.Message), cancellation);
            if (row.Status != JobStatus.Complete)
                cancellation.ThrowIfCancellationRequested();
            if (row is not { Status: JobStatus.Complete, PkgPath: { } pathToPkg })
                throw new InvalidDataException($"{row.Phase}: {row.ErrorDetails ?? row.Message}");
            return new(pathToPkg, notes);

            void Add(string target, byte[] bytes)
            {
                var file = Path.Combine(staged.FullName, $"asset-{Guid.NewGuid():N}");
                File.WriteAllBytes(file, bytes);
                files[target] = file;
            }

            void CheckArtwork(string? path, string target)
            {
                if (string.IsNullOrEmpty(path))
                    return;
                byte[] bytes = ClassicResources.ReadFile(path, 32 * 1024 * 1024);
                if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                    !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
                    throw new InvalidDataException($"Artwork must be a PNG file: {path}");
                var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
                var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20));
                if (width is 0 or > 4096 || height is 0 or > 4096)
                    throw new InvalidDataException($"Artwork dimensions are unsupported: {path}");
                Add(target, bytes);
            }

            void WriteConfig(string target, List<string> settings, string? customPath, byte[]? database = null)
            {
                var lines = new List<string>();
                string? additional = !string.IsNullOrEmpty(customPath) ? ClassicResources.ReadConfig(customPath) :
                    database is not null ? ClassicResources.Decode(database) : null;
                if (additional is not null)
                    settings.AddRange(additional.Replace("\r\n", "\n").Split('\n'));
                if (files.TryGetValue(target, out var templatePath))
                {
                    var controlled = settings.Select(ConfigKey).Where(key => key.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    lines.AddRange(ClassicResources.ReadConfig(templatePath).Replace("\r\n", "\n").Split('\n')
                        .Where(line => !controlled.Contains(ConfigKey(line))));
                }
                lines.AddRange(settings);
                Add(target, Bytes(string.Join("\r\n", lines) + "\r\n"));
            }

            void PreparePs2(ClassicDiscInfo game, List<string> settings)
            {
                for (int i = 0; i < discs.Count; i++)
                    files[$"image/disc{i + 1:D2}.iso"] = discs[i].Path;
                string serial = game.Serial.Length == 0 ? titleId : game.Serial;
                string gameId = $"{serial[..4]}-{serial[4..]}";
                areas.Add("feature_data/" + gameId);
                settings.AddRange([
                    "--path-vmc=\"/tmp/vmc\"", "--config-local-lua=\"\"", $"--ps2-title-id={gameId}",
                    $"--max-disc-num={discs.Count}", $"--gs-uprender={(options.Uprender2x2 ? "2x2" : "none")}",
                    $"--gs-upscale={options.Upscale.ToString().ToLowerInvariant()}", "--host-audio=1",
                    "--verbose-cdvd-reads=0", $"--host-display-mode={DisplayMode(options.Display)}",
                    $"--switch-disc-reset={(options.RestartOnDiscChange ? 1 : 0)}"
                ]);
                if (options.Multitap is Ps2Multitap.Port1 or Ps2Multitap.Both) settings.Add("--mtap1=always");
                if (options.Multitap is Ps2Multitap.Port2 or Ps2Multitap.Both) settings.Add("--mtap2=always");
                if (options.FixGraphics)
                {
                    foreach (var unit in new[] { "fpu", "vu0", "vu1", "cop2" })
                        settings.AddRange([$"--{unit}-no-clamping=0", $"--{unit}-clamp-results=1"]);
                }
                if (options.ImproveSpeed)
                {
                    settings.AddRange(["--vu0-opt-flags=1", "--vu1-opt-flags=1", "--cop2-opt-flags=1",
                        "--vu0-const-prop=0", "--vu1-const-prop=0"]);
                    foreach (var unit in new[] { "vu0", "vu1" })
                        settings.AddRange([$"--{unit}-jr-cache-policy=newprog", $"--{unit}-jalr-cache-policy=newprog"]);
                }
                if (options.DisableMtvu) settings.Add("--vu1=jit-sync");
                if (options.DisableInstantVif1) settings.Add("--vif1-instant-xfer=0");

                string[] aliases = game.Serial.Length == 0 ? [] : [game.Ps2DatabaseId, game.DashedSerial, game.Serial];
                var text = options.AutoTextConfig && string.IsNullOrEmpty(options.TextConfig)
                    ? resources.Ps2Profile("txt", "configs_txt.dat", aliases.Concat(aliases.Select(name => name + ".txt"))) : null;
                var lua = !string.IsNullOrEmpty(options.LuaConfig)
                    ? ClassicResources.ReadFile(options.LuaConfig, 8 * 1024 * 1024)
                    : options.AutoLuaConfig ? resources.Ps2Profile("lua", "configs_lua.dat", aliases.Concat(aliases.Select(name => name + ".lua"))) : null;
                var ps3 = options.AutoPs3Config
                    ? resources.Ps2Profile("ps3", "configs_ps3.dat", aliases.Select(name => name + ".CONFIG")) : null;
                if (text is not null) notes.Add($"Applied a PS2 text profile for {gameId}.");
                if (lua is not null)
                {
                    Add($"patches/{gameId}_config.lua", lua);
                    settings.Add("--path-patches=\"/app0/patches\"");
                    notes.Add($"Included a PS2 Lua configuration for {gameId}.");
                }
                if (ps3 is not null)
                {
                    Add($"patches/{gameId}/{gameId}_lopnor.cfgbin", ps3);
                    settings.AddRange(["--lopnor-config=1", "--path-patches=\"/app0/patches\""]);
                    notes.Add($"Included a PS3 compatibility profile for {gameId}.");
                }
                if (options.WidescreenPatch)
                {
                    var crc = game.ElfCrc ?? throw new InvalidDataException("Widescreen requires a detectable PS2 ELF CRC.");
                    var widescreen = resources.Ps2Profile("widescreen", "widescreen.dat",
                        [$"{crc}.lua", $"{crc.TrimStart('0')}.lua"])
                        ?? throw new FileNotFoundException($"No widescreen profile was found for PS2 ELF CRC {crc}.");
                    Add($"trophy_data/{gameId}_trophies.lua", widescreen);
                    settings.Add("--path-trophydata=\"/app0/trophy_data\"");
                    notes.Add($"Included the widescreen profile for ELF CRC {crc}.");
                }
                if (resources.LuaIncludes is { } includes)
                {
                    PathRules.EnsureNoLinks(includes);
                    foreach (string file in Directory.EnumerateFiles(includes, "*", SearchOption.AllDirectories))
                        files[$"lua_include/{TargetPath(includes, file)}"] = file;
                }
                if (options.MemoryCard is { Length: > 0 } card)
                {
                    long size = new FileInfo(card).Length;
                    if (size is not (8388608 or 8650752))
                        throw new InvalidDataException("The PS2 memory card must be an 8 MiB data or raw image.");
                    files[$"feature_data/{gameId}/custom.card"] = Path.GetFullPath(card);
                }
                WriteConfig("config-emu-ps4.txt", settings, options.TextConfig, text);
            }
        }
        finally
        {
            try { staged.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Report(string phase, int percent, string message) => progress?.Invoke(new(phase, percent, message));
    }

    private static string TargetPath(string root, string source) => Path.GetRelativePath(root, source).Replace('\\', '/');
    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static bool IsGeneratedSystemFile(string path) => path.Equals("sce_sys/param.sfo", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("sce_sys/playgo-", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("sce_sys/app/playgo-", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).ToLowerInvariant() is "license.dat" or "license.info" or "psreserved.dat";

    private static string ConfigKey(string line)
    {
        var value = line.TrimStart();
        return value.StartsWith("--", StringComparison.Ordinal) ? value.Split(['=', ' ', '\t'], 2)[0] : "";
    }

    private static string DisplayMode(Ps2Display value) => value switch
    {
        Ps2Display.Full => "full",
        Ps2Display.Ratio4By3 => "4:3",
        Ps2Display.Ratio16By9 => "16:9",
        _ => "normal"
    };

    private static byte[] MakeSfo(string contentId, string titleId, string title)
    {
        var sfo = new ParamSfo { Values = [.. ParamSfo.DefaultGD.Values] };
        sfo["APP_TYPE"] = new IntegerValue("APP_TYPE", 1);
        sfo["ATTRIBUTE"] = new IntegerValue("ATTRIBUTE", 0);
        sfo["SYSTEM_VER"] = new IntegerValue("SYSTEM_VER", 0);
        sfo["PARENTAL_LEVEL"] = new IntegerValue("PARENTAL_LEVEL", 5);
        sfo["CONTENT_ID"] = new Utf8Value("CONTENT_ID", contentId, 48);
        sfo["TITLE_ID"] = new Utf8Value("TITLE_ID", titleId, 12);
        sfo["TITLE"] = new Utf8Value("TITLE", title, 128);
        sfo["FORMAT"] = new Utf8Value("FORMAT", "obs", 4);
        return sfo.Serialize();
    }

    private static void WriteProject(string path, string contentId, string title, string titleId,
        Dictionary<string, string> files, IEnumerable<string> directories)
    {
        var entries = files.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(item => new XElement("file", new XAttribute("targ_path", item.Key),
                new XAttribute("orig_path", Path.GetFullPath(item.Value))));
        var folders = directories.Order(StringComparer.OrdinalIgnoreCase).Select(directory =>
            new XElement("file", new XAttribute("targ_path", directory + "/")));
        var volume = new XElement("volume", new XElement("volume_type", "pkg_ps4_app"),
            new XElement("volume_id", "PS4VOLUME"),
            new XElement("volume_ts", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement("package", new XAttribute("content_id", contentId), new XAttribute("title", title),
                new XAttribute("title_id", titleId), new XAttribute("app_version", "01.00"),
                new XAttribute("version", "01.00"), new XAttribute("storage_type", "digital50"),
                new XAttribute("app_type", "full"), new XAttribute("passcode", ProjectFile.DefaultPasscode)));
        new XDocument(new XElement("psproject", new XAttribute("fmt", "gp4"), new XAttribute("version", "1000"),
            volume, new XElement("files", new XAttribute("img_no", "0"), entries, folders))).Save(path);
    }

    private static async Task<string> PreparePspImage(string image, string staging, string? executable,
        List<string> notes, CancellationToken cancellation)
    {
        using var iso = new DiscFilesystem(image);
        if (iso.Find("PSP_GAME/SYSDIR/EBOOT.BIN") is not { Directory: false } entry)
        {
            notes.Add("No PSP EBOOT.BIN was present. The original ISO was used.");
            return image;
        }
        var original = iso.Read(entry, 64 * 1024 * 1024);
        if (original.AsSpan().StartsWith("\u007fELF"u8))
        {
            notes.Add("The PSP EBOOT is already an ELF. The original ISO was used.");
            return image;
        }
        if (!original.AsSpan().StartsWith("~PSP"u8))
            throw new InvalidDataException("PSP EBOOT.BIN is neither a PSP container nor an ELF.");
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new FileNotFoundException("PSP EBOOT conversion needs a local pspdecrypt executable selected in Setup.");
        var input = Path.Combine(staging, "eboot.bin");
        await File.WriteAllBytesAsync(input, original, cancellation);
        var start = new ProcessStartInfo(Path.GetFullPath(executable))
        {
            WorkingDirectory = staging,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(input);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start pspdecrypt.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync(cancellation); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        var diagnostics = (await stderr + "\n" + await stdout).Trim();
        if (process.ExitCode != 0 || !File.Exists(input + ".dec"))
            throw new InvalidDataException($"pspdecrypt did not produce eboot.bin.dec (exit {process.ExitCode}). {diagnostics[..Math.Min(diagnostics.Length, 1200)]}");
        var decoded = ClassicResources.ReadFile(input + ".dec", 64 * 1024 * 1024);
        if (!decoded.AsSpan().StartsWith("\u007fELF"u8) || decoded.Length > original.Length)
            throw new InvalidDataException("Converted EBOOT is not a valid ELF or does not fit its original disc extent.");

        var target = Path.Combine(staging, "psp-image.iso");
        await using var source = File.OpenRead(image);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite);
        await source.CopyToAsync(output, cancellation);
        output.Position = iso.Offset(entry);
        await output.WriteAsync(decoded, cancellation);
        byte[] zeros = new byte[8192];
        for (int remaining = original.Length - decoded.Length; remaining > 0;)
        {
            int length = Math.Min(remaining, zeros.Length);
            await output.WriteAsync(zeros.AsMemory(0, length), cancellation);
            remaining -= length;
        }
        notes.Add("The PSP EBOOT was converted in a private copy of the ISO.");
        return target;
    }
}
