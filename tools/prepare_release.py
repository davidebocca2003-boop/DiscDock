"""Build and package the DiscDock Linux preview and corresponding engine sources."""
import gzip
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile

from build import ROOT, UPSTREAMS, run
from deb_package import make_deb

VERSION = "0.1.0"
TAG = f"v{VERSION}"
PREFIX = f"DiscDock-{TAG}"
RELEASE_DIR = ROOT / "release" / TAG
DEB_VERSION = f"{VERSION}-1"
DEB_NAME = f"discdock_{DEB_VERSION}_amd64.deb"
PORTABLE_NAME = f"{PREFIX}-linux-x64.tar.gz"
SOURCE_NAME = f"{PREFIX}-engine-sources.tar.gz"
ASSET_NAMES = (DEB_NAME, PORTABLE_NAME, SOURCE_NAME)


def archive(source, destination):
    with destination.open("wb") as file, gzip.GzipFile(filename="", mode="wb", fileobj=file, mtime=0) as compressed:
        with tarfile.open(fileobj=compressed, mode="w") as tar:
            def normalize(info):
                info.uid = info.gid = info.mtime = 0
                info.uname = info.gname = ""
                return info

            tar.add(source, arcname=source.name, filter=normalize)


def prepare():
    if not shutil.which("dpkg-deb"):
        raise RuntimeError("Install dpkg-deb to prepare Linux release packages.")
    epoch = int(os.environ.get("SOURCE_DATE_EPOCH") or run("git", "show", "-s", "--format=%ct", capture=True).stdout)
    run(sys.executable, str(ROOT / "tools/build.py"), "--test", "--publish", "--rid", "linux-x64")
    RELEASE_DIR.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="prepare-", dir=RELEASE_DIR) as temporary:
        work = Path(temporary)
        linux = work / f"{PREFIX}-linux-x64"
        shutil.copytree(ROOT / "dist/linux-x64", linux, ignore=shutil.ignore_patterns(
            "*.pdb", "OrbisBatch", "OrbisBatch.dll", "OrbisBatch.deps.json", "OrbisBatch.runtimeconfig.json"))
        shutil.copy2(ROOT / "LICENSE", linux / "LICENSE")
        shutil.copy2(ROOT / "THIRD_PARTY_NOTICES.md", linux)
        shutil.copy2(ROOT / "licenses/GPL-3.0.txt", linux / "licenses")
        archive(linux, work / PORTABLE_NAME)
        make_deb(linux, work / DEB_NAME, DEB_VERSION, epoch)

        sources = work / f"{PREFIX}-engine-sources"
        sources.mkdir()
        for engine, (_, revision) in UPSTREAMS.items():
            dest = sources / "upstream" / engine
            dest.mkdir(parents=True)
            tar_path = work / f"{engine}.tar"
            run("git", "archive", "--format=tar", "-o", str(tar_path), revision, cwd=ROOT / "upstream" / engine)
            with tarfile.open(tar_path) as tar:
                tar.extractall(dest, filter="data")
        generated = sources / "upstream/generated"
        generated.mkdir()
        for file in ("PFSCWriter.cs", "PkgValidator.cs", "LibOrbisPkgPkgProperties.cs",
                     "LibOrbisPkgPfsProperties.cs", "LibOrbisPkgFSTree.cs"):
            shutil.copy2(ROOT / "upstream/generated" / file, generated)
        for directory in ("OrbisBatch.Upstream.Orbis", "OrbisBatch.Upstream.AddOns"):
            target = sources / "src" / directory
            target.mkdir(parents=True)
            shutil.copy2(ROOT / "src" / directory / f"{directory}.csproj", target)
        (sources / "tools").mkdir()
        shutil.copy2(ROOT / "tools/build.py", sources / "tools")
        shutil.copy2(ROOT / "THIRD_PARTY_NOTICES.md", sources)
        shutil.copy2(ROOT / "LICENSE", sources)
        shutil.copytree(ROOT / "licenses", sources / "licenses")
        (sources / "README.md").write_text(
            "# DiscDock engine sources\n\n"
            "These are the pinned engine sources and build wrappers used by the Linux preview.\n\n"
            "```sh\n"
            "dotnet build src/OrbisBatch.Upstream.Orbis -c Release\n"
            "dotnet build src/OrbisBatch.Upstream.AddOns -c Release\n"
            "```\n\n"
            "The prepared OrbisPkgTool writer and validator and the LibOrbisPkg adapter are in `upstream/generated/`. "
            "See [third-party notices](THIRD_PARTY_NOTICES.md) for attribution and licensing.\n",
            encoding="utf-8",
        )
        archive(sources, work / SOURCE_NAME)
        sums = []
        for name in ASSET_NAMES:
            with (work / name).open("rb") as file:
                sums.append(f"{hashlib.file_digest(file, 'sha256').hexdigest()}  {name}\n")
        (work / "SHA256SUMS").write_text("".join(sums), encoding="utf-8")
        for name in (*ASSET_NAMES, "SHA256SUMS"):
            (work / name).replace(RELEASE_DIR / name)
    print(f"Release assets: {RELEASE_DIR}")


if __name__ == "__main__":
    try:
        prepare()
    except (OSError, RuntimeError, subprocess.CalledProcessError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
