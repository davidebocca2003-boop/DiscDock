namespace OrbisBatch.Core.Classics;

public enum Ps2Runtime { JakV2, RogueV1 }
public enum Ps2Upscale { None, Gpu, Bilinear, EdgeSmooth, Point }
public enum Ps2Display { Normal, Full, Ratio4By3, Ratio16By9 }
public enum Ps2Multitap { Disabled, Port1, Port2, Both }

public sealed record ClassicOptions
{
    public string? Icon { get; init; }
    public string? Background { get; init; }
    public string? TextConfig { get; init; }
    public string? LuaConfig { get; init; }
    public string? MemoryCard { get; init; }
    public bool ApplyLibCryptProfile { get; init; } = true;
    public int Ps1Scale { get; init; } = 1;
    public bool SkipBootLogo { get; init; }
    public bool AnalogSticks { get; init; }
    public bool Force60Hz { get; init; }
    public bool GunCon { get; init; }
    public Ps2Runtime Ps2Runtime { get; init; }
    public Ps2Upscale Upscale { get; init; }
    public bool Uprender2x2 { get; init; }
    public Ps2Display Display { get; init; }
    public Ps2Multitap Multitap { get; init; }
    public bool RestartOnDiscChange { get; init; }
    public bool FixGraphics { get; init; } = true;
    public bool ImproveSpeed { get; init; }
    public bool DisableMtvu { get; init; }
    public bool DisableInstantVif1 { get; init; }
    public bool AutoTextConfig { get; init; } = true;
    public bool AutoLuaConfig { get; init; } = true;
    public bool AutoPs3Config { get; init; } = true;
    public bool WidescreenPatch { get; init; }
    public bool CompressPackage { get; init; }
    public bool ConvertPspEboot { get; init; }
    public string? PspDecryptPath { get; init; }
}

public sealed record ClassicBuildRequest(ClassicPlatform Platform, IReadOnlyList<string> Discs,
    string Title, string TitleId, string ResourceDirectory, string OutputDirectory, ClassicOptions Options);

public sealed record ClassicBuildProgress(string Phase, int Percent, string Message);
public sealed record ClassicBuildResult(string PackagePath, IReadOnlyList<string> Notes);
