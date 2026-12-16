using System.Security.Cryptography;
using System.Text;
using OrbisBatch.Core;
using OrbisBatch.Core.Classics;
using OrbisPkgTool;

internal static class ClassicsProbe
{
    internal static async Task Run(string root, Action<bool, string> require)
    {
        string resources = Path.Combine(root, "Resources");
        string output = Path.Combine(root, "output");
        string cue = Path.Combine(root, "CD audio.cue");
        string ps1Bin = Path.Combine(root, "CD audio.bin");
        string ps1Disc2 = Path.Combine(root, "Disc 2.bin");
        string ps2Disc1 = Path.Combine(root, "PS2 1.iso");
        string ps2Disc2 = Path.Combine(root, "PS2 2.iso");
        string pspIso = Path.Combine(root, "PSP.iso");
        var originals = new[] { cue, ps1Bin, ps1Disc2, ps2Disc1, ps2Disc2, pspIso };
        var hashes = originals.ToDictionary(path => path, Hash);
        var ps1 = ClassicDisc.Inspect(cue);
        var ps2 = ClassicDisc.Inspect(ps2Disc1);
        var psp = ClassicDisc.Inspect(pspIso);
        require(ps1 is { Platform: ClassicPlatform.Ps1, Serial: "SLUS12345", AudioTracks: 1 } &&
            new ClassicResources(resources).FindTitle(ps1) == "Synthetic PS1",
            "Classics reads the PS1 raw data track, CDDA count and local title database");
        require(ps2 is { Platform: ClassicPlatform.Ps2, Serial: "SLUS76543", ElfCrc.Length: 8 } &&
            psp is { Platform: ClassicPlatform.Psp, Serial: "ULUS77777", Title: "Synthetic PSP" },
            "Classics reads the PS2 executable CRC and PSP PARAM.SFO metadata");

        var builder = new ClassicPackageBuilder();
        ClassicBuildRequest Ps1Request() => new(ClassicPlatform.Ps1, [cue, ps1Disc2], "Fixture PS1", "SLUS12345",
            resources, output, new ClassicOptions { Force60Hz = true, Ps1Scale = 4 });
        var ps1Result = await builder.BuildAsync(Ps1Request());
        using (var pkg = new PkgReader(ps1Result.PackagePath))
        {
            var toc = pkg.ExtractEntryBytes("Image0/data/disc1.toc");
            string peripheralConfig = Text(pkg, "config-title.txt");
            require(toc.Length == 50 && toc[17] == 2 && toc[42] == 2 &&
                Text(pkg, "data/disc1.cue").Contains("FILE \"disc1.bin\"") &&
                peripheralConfig.Contains("--libcrypt=0x4BCD") && peripheralConfig.Contains("--scale=4") &&
                peripheralConfig.Contains("--image=\"data/disc2.bin\""),
                "The PS1 PKG contains generated CDDA TOC and CUE plus the selected emulator profile");
            require(BytesMatch(pkg, "data/disc1.bin", ps1Bin) && BytesMatch(pkg, "data/disc2.bin", ps1Disc2),
                "The PS1 package preserves both disc payloads");
        }

        string icon = Path.Combine(root, "artwork.png");
        File.WriteAllBytes(icon, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jMQAAAABJRU5ErkJggg=="));
        string card = Path.Combine(root, "card.ps2");
        var ps2Request = new ClassicBuildRequest(ClassicPlatform.Ps2, [ps2Disc2, ps2Disc1], "Fixture PS2", "SLUS76543",
            resources, output, new ClassicOptions
            {
                Ps2Runtime = Ps2Runtime.RogueV1, WidescreenPatch = true, Multitap = Ps2Multitap.Both,
                RestartOnDiscChange = true, MemoryCard = card, Icon = icon
            });
        var ps2Result = await builder.BuildAsync(ps2Request);
        using (var pkg = new PkgReader(ps2Result.PackagePath))
        {
            string config = Text(pkg, "config-emu-ps4.txt");
            require(config.Contains("--max-disc-num=2") && config.Contains("--rom=fixture-bios") &&
                config.Contains("--fixture-db=1") && config.Contains("--mtap2=always") &&
                config.Contains("--switch-disc-reset=1") &&
                Text(pkg, "patches/SLUS-76543_config.lua").Contains("demo Lua") &&
                Text(pkg, "patches/SLUS-76543/SLUS-76543_lopnor.cfgbin").Contains("demo PS3") &&
                Text(pkg, "trophy_data/SLUS-76543_trophies.lua").Contains("demo widescreen"),
                "The PS2 package combines runtime defaults, database profiles, graphics and controller options");
            require(BytesMatch(pkg, "image/disc01.iso", ps2Disc2) && BytesMatch(pkg, "image/disc02.iso", ps2Disc1) &&
                BytesMatch(pkg, "feature_data/SLUS-76543/custom.card", card) &&
                pkg.ExtractEntryBytes("Sc0/icon0.png").SequenceEqual(File.ReadAllBytes(icon)) &&
                Text(pkg, "eboot.bin").EndsWith("Rogue v1"),
                "PS2 disc order, memory card, artwork and selected runtime are preserved in the PKG");
        }
        var compressed = await builder.BuildAsync(ps2Request with { Options = ps2Request.Options with { CompressPackage = true } });
        using (var pkg = new PkgReader(compressed.PackagePath))
            require(new FileInfo(compressed.PackagePath).Length < new FileInfo(ps2Result.PackagePath).Length &&
                BytesMatch(pkg, "image/disc01.iso", ps2Disc2) && BytesMatch(pkg, "feature_data/SLUS-76543/custom.card", card),
                "PS2 PFSC compression reduces package size and keeps the disc and memory card byte-exact");

        string configPath = Path.Combine(root, "psp-config.txt");
        await File.WriteAllTextAsync(configPath, "--fixture-psp=1\n");
        var pspRequest = new ClassicBuildRequest(ClassicPlatform.Psp, [pspIso], "Fixture PSP", "ULUS77777",
            resources, output, new ClassicOptions { TextConfig = configPath });
        var pspResult = await builder.BuildAsync(pspRequest);
        using (var pkg = new PkgReader(pspResult.PackagePath))
            require(BytesMatch(pkg, "data/USER_L0.IMG", pspIso) && Text(pkg, "config-title.txt").Contains("--fixture-psp=1"),
                "The PSP package preserves the ISO and includes the custom configuration");
        if (OperatingSystem.IsLinux())
        {
            var result = await builder.BuildAsync(pspRequest with { Options = pspRequest.Options with { ConvertPspEboot = true } });
            using var pkg = new PkgReader(result.PackagePath);
            byte[] updated = pkg.ExtractEntryBytes("Image0/data/USER_L0.IMG");
            byte[] original = File.ReadAllBytes(pspIso);
            int offset = original.AsSpan().IndexOf("~PSP"u8);
            require(offset >= 0 && updated.Length == original.Length &&
                updated.AsSpan(0, offset).SequenceEqual(original.AsSpan(0, offset)) &&
                updated.AsSpan(offset).StartsWith("\u007fELFsynthetic"u8) &&
                updated.AsSpan(offset + 68).SequenceEqual(original.AsSpan(offset + 68)) &&
                result.PackagePath != pspResult.PackagePath,
                "PSP conversion replaces only the embedded extent in a private ISO copy and does not overwrite existing output");
        }

        var bad = Ps1Request() with { ResourceDirectory = Path.Combine(root, "missing resources") };
        try
        {
            await builder.BuildAsync(bad);
            require(false, "Classics should reject missing templates");
        }
        catch (DirectoryNotFoundException error)
        {
            require(error.Message.Contains("Classics resources"), "Missing emulator resources produce a specific diagnostic");
        }
        try
        {
            await builder.BuildAsync(Ps1Request() with { Discs = [cue, ps1Bin] });
            require(false, "Classics should reject a repeated disc");
        }
        catch (InvalidDataException error)
        {
            require(error.Message.Contains("Duplicate disc image"), "CUE and BIN for one image cannot be added twice");
        }
        require(hashes.All(pair => pair.Value == Hash(pair.Key)), "The Classics builds leave the source disc images and CUE bytes unchanged");
    }

    private static string Text(PkgReader pkg, string target) =>
        Encoding.UTF8.GetString(pkg.ExtractEntryBytes("Image0/" + target));

    private static bool BytesMatch(PkgReader pkg, string target, string source) =>
        pkg.ExtractEntryBytes("Image0/" + target).SequenceEqual(File.ReadAllBytes(source));

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
