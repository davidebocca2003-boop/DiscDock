"""Check a DiscDock .deb in a disposable, unprivileged dpkg database."""
import argparse
import os
from pathlib import Path
import subprocess
import tarfile
import tempfile


def run(*args, cwd=None, capture=False):
    return subprocess.run(args, cwd=cwd, check=True, text=True, capture_output=capture).stdout


def assert_archive_owners(package):
    with subprocess.Popen(("dpkg-deb", "--fsys-tarfile", str(package)), stdout=subprocess.PIPE) as process:
        with tarfile.open(fileobj=process.stdout, mode="r|") as archive:
            for entry in archive:
                assert (entry.uid, entry.gid) == (0, 0), (entry.name, entry.uid, entry.gid)
        assert not process.wait(), "Could not read the data archive"


def installable_copy(package, work):
    if os.geteuid() == 0:
        return package.resolve()
    # The published archive is root-owned. The sandbox test rewrites only
    # filesystem ownership so dpkg can exercise the same payload unprivileged.
    unpacked = work / package.stem
    run("dpkg-deb", "--raw-extract", str(package.resolve()), str(unpacked))
    for path in (unpacked, *unpacked.rglob("*")):
        os.chown(path, os.geteuid(), os.getegid(), follow_symlinks=False)
    copy = work / f"{package.stem}-unprivileged.deb"
    run("dpkg-deb", "--build", str(unpacked), str(copy))
    return copy


def verify(package, previous):
    package = package.resolve()
    name = run("dpkg-deb", "-f", str(package), "Package", capture=True).strip()
    version = run("dpkg-deb", "-f", str(package), "Version", capture=True).strip()
    architecture = run("dpkg-deb", "-f", str(package), "Architecture", capture=True).strip()
    assert name == "discdock" and architecture == "amd64", (name, architecture)
    assert_archive_owners(package)
    with tempfile.TemporaryDirectory(prefix="orbis-install-") as directory:
        work = Path(directory)
        root = work / "root"
        admin = root / "var/lib/dpkg"
        admin.mkdir(parents=True)
        (admin / "status").touch()
        config = root / "home/test/.config/OrbisBatch/catalog.json"
        config.parent.mkdir(parents=True)
        config.write_text('{"OutputDirectory":null,"Packages":[]}', encoding="utf-8")
        dpkg = (
            "dpkg", f"--root={root}", f"--log={admin / 'dpkg.log'}",
            "--force-not-root", "--force-depends", "--no-triggers",
        )
        if previous is not None:
            old_version = run("dpkg-deb", "-f", str(previous), "Version", capture=True).strip()
            run("dpkg", "--compare-versions", old_version, "lt", version)
            run(*dpkg, "--install", str(installable_copy(previous, work)))
        run(*dpkg, "--install", str(installable_copy(package, work)))
        installed = run("dpkg-query", f"--admindir={admin}", "-W",
                        "-f", "${Status} ${Version}", name, capture=True)
        assert installed == f"install ok installed {version}", installed
        launcher = root / "usr/bin/discdock"
        assert run(str(launcher), "--version", capture=True).strip() == f"DiscDock {version.rsplit('-', 1)[0]}"
        assert "Usage: discdock" in run(str(launcher), "--help", capture=True)
        assert (root / "usr/bin/orbis-batch").resolve() == launcher.resolve()
        assert not (root / "usr/share/applications/orbis-batch.desktop").exists()
        assert not (root / "usr/lib/orbis-batch/OrbisBatch").exists()
        run("desktop-file-validate", str(root / "usr/share/applications/discdock.desktop"))
        run("md5sum", "--quiet", "-c", str(admin / "info/discdock.md5sums"), cwd=root)
        assert (root / "usr/share/icons/hicolor/scalable/apps/discdock.svg").is_file()
        assert (root / "usr/share/doc/discdock/licenses/LibOrbisPkg.txt").is_file()
        run(*dpkg, "--remove", name)
        assert not launcher.exists() and not launcher.is_symlink()
        assert not (root / "usr/share/applications/discdock.desktop").exists()
        run(*dpkg, "--purge", name)
        assert config.read_text(encoding="utf-8") == '{"OutputDirectory":null,"Packages":[]}'
        print(f"PASS install{' / upgrade' if previous else ''} / launcher / desktop / package checksums / remove / purge ({version})")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("--previous", type=Path, help="optional older package to install first")
    args = parser.parse_args()
    verify(args.package, args.previous)
