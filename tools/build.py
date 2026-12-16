"""Restore pinned upstream sources and build or publish DiscDock."""
import argparse
from pathlib import Path
import platform
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
UPSTREAMS = {
    "OrbisPkgTool": ("pearlxcore/OrbisPkgTool", "3de6da849b64a8ad0d5ba00dd4e8919934b868b0"),
    "LibOrbisPkg": ("maxton/LibOrbisPkg", "643477263b2644e0803e0f58b8726ea4e3f3b7d4"),
}
APP = ROOT / "src/OrbisBatch.Desktop/OrbisBatch.Desktop.csproj"


def run(*args, cwd=ROOT, capture=False):
    return subprocess.run(args, cwd=cwd, check=True, text=True, capture_output=capture)


def restore():
    for name, (repository, revision) in UPSTREAMS.items():
        dest = ROOT / "upstream" / name
        if not dest.exists():
            dest.mkdir(parents=True)
        if not (dest / ".git").exists():
            if any(dest.iterdir()):
                raise RuntimeError(f"Refusing to overwrite {dest}. Expected an empty directory or a Git checkout.")
            run("git", "init", cwd=dest)
        status = run("git", "status", "--porcelain", "--untracked-files=normal", cwd=dest, capture=True)
        if status.stdout:
            raise RuntimeError(f"{dest} contains local changes. Use a clean checkout of {revision}.")
        head = subprocess.run(("git", "rev-parse", "--verify", "HEAD"), cwd=dest, text=True, capture_output=True)
        if head.stdout.strip() != revision:
            available = subprocess.run(("git", "cat-file", "-e", f"{revision}^{{commit}}"), cwd=dest, capture_output=True)
            if available.returncode:
                run("git", "fetch", "--depth=1", f"https://github.com/{repository}.git", revision, cwd=dest)
            run("git", "checkout", "--detach", revision, cwd=dest)



def update_generated(name, contents):
    target = ROOT / "upstream/generated" / name
    target.parent.mkdir(parents=True, exist_ok=True)
    if not target.is_file() or target.read_text(encoding="utf-8") != contents:
        target.write_text(contents, encoding="utf-8")


def prepare_orbis():
    source = ROOT / "upstream/OrbisPkgTool/OrbisPkgTool"
    # Keep the pinned checkout intact and use lossless raw PFSC blocks wherever
    # the upstream 4 KiB-window compressor is unavailable.
    writer = (source / "Pfs/PFSCWriter.cs").read_text(encoding="utf-8-sig")
    start = writer.index("        var deflater = new ICSharpCode.SharpZipLib.")
    end = writer.index("\n    }", start)
    update_generated("PFSCWriter.cs", writer[:start] + "        return null; // Store this block raw." + writer[end:])

    # The preceding stage already decompresses every PFSC block and checks its
    # trailer. Validate the same inner PFS tables through a seekable PFSC stream.
    validator = (source / "Pkg/PkgValidator.cs").read_text(encoding="utf-8-sig")
    start = validator.index("        // The inner PFS can exceed 2 GB")
    end = validator.index("        // ---- Stage 5", start)
    update_generated("PkgValidator.cs", validator[:start] + """        using (var pfsc = OpenPfsImageDat(pkgPath, reader))
        using (var inner = new PFSCStream(pfsc))
        {
            var innerReader = PfsReader.Open(new BigEndianReader(inner), 0);
            ValidatePfsBlocks(innerReader, innerReader.Header, "inner PFS");
        }

""" + validator[end:])


def prepare_liborbis():
    source = ROOT / "upstream/LibOrbisPkg/LibOrbisPkg"
    properties = (source / "PKG/PkgProperties.cs").read_text(encoding="utf-8-sig")
    marker = "  public class PkgProperties"
    start = properties.index("{", properties.index(marker)) + 1
    update_generated("LibOrbisPkgPkgProperties.cs", properties[:start] + """
    public System.Func<PFS.PfsBuilder, PFS.FSFile> CreateInnerFile { get; set; }
""" + properties[start:])

    pfs = (source / "PFS/PfsProperties.cs").read_text(encoding="utf-8-sig")
    start = pfs.index("      root.Files.Add(new FSFile(innerPFS)")
    end = pfs.index("      return new PfsProperties()", start)
    update_generated("LibOrbisPkgPfsProperties.cs", pfs[:start] + """
      var innerFile = props.CreateInnerFile?.Invoke(innerPFS) ?? new FSFile(innerPFS);
      innerFile.Parent = root;
      root.Files.Add(innerFile);
""" + pfs[end:])

    tree = (source / "PFS/FSTree.cs").read_text(encoding="utf-8-sig")
    marker = "public FSFile(Action<Stream> writer, string name, long size)"
    start = tree.index(marker)
    end = tree.index("    private long _compressedSize;", start)
    update_generated("LibOrbisPkgFSTree.cs", tree[:start] + tree[start:end]
                     .replace(marker, "public FSFile(Action<Stream> writer, string name, long size, long? innerSize = null)")
                     .replace("_compressedSize = Size;", "_compressedSize = innerSize ?? Size;") + tree[end:])


def host_rid():
    system = {"Linux": "linux", "Windows": "win", "Darwin": "osx"}.get(platform.system())
    arch = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}.get(
        platform.machine().lower()
    )
    if system is None or arch is None:
        raise RuntimeError("Unknown desktop runtime. Specify --rid explicitly.")
    return f"{system}-{arch}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish", action="store_true", help="produce a runnable application directory")
    parser.add_argument("--rid", help="target runtime, for example linux-x64 or win-x64")
    parser.add_argument("--test", action="store_true", help="run the synthetic batch before publishing")
    args = parser.parse_args()
    for executable in ("git", "dotnet"):
        if shutil.which(executable) is None:
            raise RuntimeError(f"{executable} is required. Install Git and the .NET 10 SDK to build.")
    restore()
    prepare_orbis()
    prepare_liborbis()
    rid = args.rid or host_rid()
    linux = rid.startswith("linux-")
    app = ROOT / "src/OrbisBatch.Linux/OrbisBatch.Linux.csproj" if linux else APP
    build_options = ("-m:1", "-nr:false", "-p:UseSharedCompilation=false")
    if args.test:
        import tempfile
        with tempfile.TemporaryDirectory(prefix="discdock-") as work:
            fixture = str(Path(work) / "fixture")
            run(sys.executable, str(ROOT / "tests/probe.py"), fixture)
            run("dotnet", "build", str(ROOT / "tests/BatchProbe.csproj"), *build_options)
            run("dotnet", str(ROOT / "tests/bin/Debug/net10.0/BatchProbe.dll"), fixture)
    if args.publish:
        output = ROOT / "dist" / rid
        options = ["--self-contained", "false"] if linux else ["--self-contained", "true"]
        if not linux or rid != host_rid():
            options += ["-r", rid]
        run("dotnet", "publish", str(app), "-c", "Release", *options, *build_options,
            "-p:PublishTrimmed=false", "-o", str(output))
        print(f"Application directory: {output}")
    else:
        run("dotnet", "build", str(app), "-c", "Release", *build_options)


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError, subprocess.CalledProcessError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
