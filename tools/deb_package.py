"""Assemble the DiscDock binary Debian package from a Linux build."""
import hashlib
import math
import os
from pathlib import Path
import shutil
import tempfile

from build import ROOT, run

NAME = "discdock"
MAINTAINER = "davidebocca2003-boop <295983078+davidebocca2003-boop@users.noreply.github.com>"
DEPS = "dotnet-runtime-10.0, libgtk-3-0t64 (>= 3.24) | libgtk-3-0 (>= 3.24), xdg-utils"
RUNTIME_FILES = (
    "DiscDock", "DiscDock.dll", "DiscDock.deps.json", "DiscDock.runtimeconfig.json",
    "OrbisBatch.Core.dll", "OrbisPkgTool.dll", "LibOrbisPkg.dll", "discdock.svg",
)


def make_deb(published, output, version, epoch):
    """Build an amd64 package, leaving root metadata to dpkg-deb."""
    published, output = Path(published), Path(output).resolve()
    apphost = published / "DiscDock"
    with apphost.open("rb") as source:
        elf = source.read(20)
    if elf[:6] != b"\x7fELF\x02\x01" or elf[18:20] != b"\x3e\x00":
        raise RuntimeError("The Debian package requires an x86-64 Linux ELF build.")
    assets = ROOT / "packaging/linux"
    with tempfile.TemporaryDirectory(prefix="orbis-deb-") as directory:
        root = Path(directory)
        root.chmod(0o755)
        apps = root / "usr/lib" / NAME
        apps.mkdir(parents=True)
        for file in RUNTIME_FILES:
            shutil.copyfile(published / file, apps / file)
        (apps / "DiscDock").chmod(0o755)
        bin_dir = root / "usr/bin"
        bin_dir.mkdir(parents=True)
        (bin_dir / NAME).symlink_to(f"../lib/{NAME}/DiscDock")

        (bin_dir / "orbis-batch").symlink_to(NAME)

        applications = root / "usr/share/applications"
        applications.mkdir(parents=True)
        shutil.copyfile(assets / f"{NAME}.desktop", applications / f"{NAME}.desktop")
        icons = root / "usr/share/icons/hicolor/scalable/apps"
        icons.mkdir(parents=True)
        shutil.copyfile(assets / f"{NAME}.svg", icons / f"{NAME}.svg")

        docs = root / "usr/share/doc" / NAME
        docs.mkdir(parents=True)
        shutil.copytree(published / "licenses", docs / "licenses")
        for file in ("LICENSE", "THIRD_PARTY_NOTICES.md"):
            shutil.copyfile(published / file, docs / file)
        shutil.copyfile(assets / "copyright", docs / "copyright")

        files = sorted(path for path in root.rglob("*") if path.is_file() and not path.is_symlink())
        installed_kib = math.ceil(sum(f.stat().st_size for f in files) / 1024)
        control = root / "DEBIAN"
        control.mkdir()
        (control / "control").write_text(
            f"Package: {NAME}\nVersion: {version}\nArchitecture: amd64\n"
            f"Maintainer: {MAINTAINER}\nInstalled-Size: {installed_kib}\nSection: utils\nPriority: optional\n"
            f"Depends: {DEPS}\nConflicts: orbis-batch\nReplaces: orbis-batch\n"
            "Description: desktop workspace for building and checking PS4 packages\n"
            " Build local PKG files from dumps or GP4 projects, inspect individual\n"
            " packages and create Classics packages with local PS1, PS2 or PSP templates.\n",
            encoding="utf-8",
        )
        with (control / "md5sums").open("w", encoding="utf-8") as manifest:
            for file in files:
                with file.open("rb") as stream:
                    digest = hashlib.file_digest(stream, lambda: hashlib.md5(usedforsecurity=False)).hexdigest()
                manifest.write(f"{digest}  {file.relative_to(root).as_posix()}\n")

        for item in (root, *root.rglob("*")):
            if not item.is_symlink():
                item.chmod(0o755 if item.is_dir() or item == apps / "DiscDock" else 0o644)
            os.utime(item, (epoch, epoch), follow_symlinks=False)
        run("dpkg-deb", "--build", "--root-owner-group", "-Zxz", str(root), str(output))
