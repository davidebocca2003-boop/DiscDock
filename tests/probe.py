"""Generate clean-room SFO/GP4 fixtures, optionally probe a supplied OrbisPkgTool CLI."""
import argparse
from pathlib import Path
import struct
import subprocess
import xml.etree.ElementTree as ET

ZERO = "0" * 32
BASE = "EP0000-CUSA90001_00-SYNTHETICBASE001"
ADDON = "EP0000-CUSA90001_00-SYNTHETICAUDIO01"
IMPORTED = "EP0000-CUSA90002_00-SYNTHETICBASE002"
MISSING = "EP0000-CUSA90003_00-SYNTHETICBASE003"


def sfo(path, cid, category, version, title, extra=None):
    values = {"APP_VER": version, "CATEGORY": category, "CONTENT_ID": cid,
              "TITLE": title, "TITLE_ID": cid[7:16], "VERSION": "01.00"}
    values.update(extra or {})
    keys, data, records = bytearray(), bytearray(), bytearray()
    for key, value in values.items():
        raw = value.encode() + b"\0"
        padded = (len(raw) + 3) & ~3
        records += struct.pack("<HHIII", len(keys), 0x0204, len(raw), padded, len(data))
        keys += key.encode() + b"\0"
        data += raw.ljust(padded, b"\0")
    path.parent.mkdir(parents=True, exist_ok=True)
    data_at = (20 + len(records) + len(keys) + 3) & ~3
    keys = keys.ljust(data_at - 20 - len(records), b"\0")
    path.write_bytes(struct.pack("<4sIIII", b"\0PSF", 0x101, 20 + len(records),
                                 data_at, len(values)) + records + keys + data)


def gp4(path, root, kind, cid, files, version="01.00"):
    project = ET.Element("psproject", fmt="gp4", version="1000")
    volume = ET.SubElement(project, "volume")
    ET.SubElement(volume, "volume_type").text = kind
    ET.SubElement(volume, "volume_id").text = "PS4VOLUME"
    ET.SubElement(volume, "volume_ts").text = "2026-01-01 00:00:00"
    package = ET.SubElement(volume, "package", content_id=cid, passcode=ZERO,
                            version="01.00", app_version=version)
    ET.SubElement(package, "title_id").text = cid[7:16]
    ET.SubElement(package, "title").text = root.name
    if kind == "pkg_ps4_ac_data":
        package.set("entitlement_key", ZERO)
    else:
        package.set("storage_type", "digital50")
        package.set("app_type", "full")
    listing = ET.SubElement(project, "files", img_no="0")
    for name in files:
        ET.SubElement(listing, "file", targ_path=name, orig_path=name)
    ET.SubElement(ET.SubElement(project, "rootdir"), "dir", targ_name="sce_sys")
    ET.ElementTree(project).write(path, encoding="utf-8", xml_declaration=True)


def fixtures(work):
    dumps = work / "mixed dumps"
    specs = [("base", BASE, "gd", "01.00", "eboot.bin"),
             ("patch", BASE, "gp", "01.01", "eboot.bin"),
             ("audio pack", ADDON, "ac", "01.00", "audio.dat"),
             ("ready", IMPORTED, "gd", "01.00", "eboot.bin"),
             ("missing", MISSING, "gd", "01.00", "missing.bin")]
    result = []
    for name, cid, category, version, payload in specs:
        root = (dumps if name in ("base", "patch", "audio pack") else work) / name
        sfo(root / "sce_sys" / "param.sfo", cid, category, version, name)
        if name != "missing":
            (root / payload).write_bytes((bytes(reversed(range(256))) if name == "patch" else bytes(range(256))) * 32)
        kind = {"gd": "pkg_ps4_app", "gp": "pkg_ps4_patch", "ac": "pkg_ps4_ac_data"}[category]
        project = work / f"probe-{name}.gp4" if root.parent == dumps else root / "project.gp4"
        gp4(project, root, kind, cid, ["sce_sys/param.sfo", payload], version)
        result.append((name, root, project, cid, category))
    classics(work / "classics")
    return result


def disc_image(tree):
    """Create the ISO 9660 records used by the synthetic Classics probe."""
    block_size = 2048
    blocks = [bytearray(block_size) for _ in range(18)]

    def both(value, width):
        return value.to_bytes(width, "little") + value.to_bytes(width, "big")

    def record(sector, size, name, directory=False):
        length = 33 + len(name) + (len(name) % 2 == 0)
        item = bytearray(length)
        item[0] = length
        item[2:10] = both(sector, 4)
        item[10:18] = both(size, 4)
        item[25] = 2 if directory else 0
        item[28:32] = both(1, 2)
        item[32] = len(name)
        item[33:33 + len(name)] = name
        return item

    def directory(entries, parent=None):
        sector = len(blocks)
        blocks.append(bytearray(block_size))
        data = record(sector, block_size, b"\x00", True) + record(parent or sector, block_size, b"\x01", True)
        for name, value in entries.items():
            if isinstance(value, dict):
                child = directory(value, sector)
                data += record(child, block_size, name.encode(), True)
            else:
                child = len(blocks)
                for offset in range(0, len(value), block_size):
                    blocks.append(value[offset:offset + block_size].ljust(block_size, b"\0"))
                data += record(child, len(value), (name + ";1").encode())
        assert len(data) < block_size
        blocks[sector][:len(data)] = data
        return sector

    root = directory(tree)
    primary = blocks[16]
    primary[:7] = b"\x01CD001\x01"
    primary[80:88] = both(len(blocks), 4)
    primary[120:124] = primary[124:128] = both(1, 2)
    primary[128:132] = both(block_size, 2)
    primary[156:190] = record(root, block_size, b"\x00", True)
    blocks[17][:7] = b"\xffCD001\x01"
    return b"".join(blocks)


def classics(work):
    tools = work / "Resources" / "Tools"
    for template in ("ps1hd", "Jak v2", "Rogue v1", "psphd"):
        root = tools / "PS4" / "emus" / template
        root.mkdir(parents=True)
        (root / "eboot.bin").write_bytes(b"synthetic emulator placeholder " + template.encode())
        (root / "config-emu-ps4.txt").write_text("--rom=fixture-bios\n", encoding="utf-8")
    (tools / "ps1ids.txt").write_text("SLUS12345;Synthetic PS1\n", encoding="utf-8")
    (tools / "libcrypt.txt").write_text("SLUS12345 0x4BCD\n", encoding="utf-8")
    patch_data = tools / "PS4" / "ps2-configs"
    patch_data.mkdir()
    (patch_data / "configs_txt.dat").write_bytes(disc_image({"SLUS_765.43": b"--fixture-db=1\r\n"}))
    (patch_data / "configs_lua.dat").write_bytes(disc_image({"SLUS_765.43": b"-- demo Lua\n"}))
    (patch_data / "configs_ps3.dat").write_bytes(disc_image({"SLUS_765.43.CONFIG": b"demo PS3 profile"}))
    elf = b"\x7fELF" + bytes(range(28))
    crc = 0
    for (word,) in struct.iter_unpack("<I", elf):
        crc ^= word
    (patch_data / "widescreen.dat").write_bytes(disc_image({f"{crc:08X}.LUA": b"-- demo widescreen\n"}))
    (work / "card.ps2").write_bytes(bytes(8 * 1024 * 1024))

    ps1 = disc_image({"SYSTEM.CNF": b"BOOT = cdrom:\\SLUS_123.45;1\r\n"})
    raw = b"\0" + b"\xff" * 10 + b"\0\0\0\0\x02" + b"\0" * 8
    raw = b"".join(raw + ps1[i:i + 2048] + bytes(280) for i in range(0, len(ps1), 2048))
    frames = len(raw) // 2352
    (work / "CD audio.bin").write_bytes(raw + bytes([0xcd]) * (8 * 2352))
    (work / "CD audio.cue").write_text(
        'FILE "CD audio.bin" BINARY\n'
        '  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00\n'
        f'  TRACK 02 AUDIO\n    INDEX 00 00:00:{frames:02d}\n    INDEX 01 00:00:{frames + 2:02d}\n',
        encoding="utf-8",
    )
    (work / "Disc 2.bin").write_bytes(raw)
    for index in (1, 2):
        (work / f"PS2 {index}.iso").write_bytes(disc_image({
            "SYSTEM.CNF": b"BOOT2 = cdrom0:\\SLUS_765.43;1\r\n",
            "SLUS_765.43": elf, "ORDER.TXT": str(index).encode(),
        }))
    param = work / "psp.sfo"
    sfo(param, IMPORTED, "UG", "01.00", "Synthetic PSP", {"DISC_ID": "ULUS77777"})
    (work / "PSP.iso").write_bytes(disc_image({
        "UMD_DATA.BIN": b"ULUS-77777|fixture",
        "PSP_GAME": {"PARAM.SFO": param.read_bytes(), "SYSDIR": {"EBOOT.BIN": b"~PSP" + bytes(64)}},
    }))
    converter = tools / "pspdecrypt"
    converter.write_text("#!/bin/sh\nprintf '\\177ELFsynthetic' > \"$1.dec\"\n", encoding="utf-8")
    converter.chmod(0o700)


def metadata(pkg):
    with pkg.open("rb") as stream:
        header = stream.read(0x78)
        assert header[:4] == b"\x7fCNT"
        count = struct.unpack_from(">I", header, 0x10)[0]
        stream.seek(struct.unpack_from(">I", header, 0x18)[0])
        for _ in range(count):
            entry_id, _, _, _, offset, size, _, _ = struct.unpack(">8I", stream.read(32))
            if entry_id != 0x1000:
                continue
            stream.seek(offset)
            data = stream.read(size)
            _, _, keys, values, n = struct.unpack_from("<4sIIII", data)
            strings = {}
            for i in range(n):
                key, fmt, length, _, value = struct.unpack_from("<HHIII", data, 20 + i * 16)
                if fmt == 0x0204:
                    name = data[keys + key:].split(b"\0", 1)[0].decode()
                    strings[name] = data[values + value:values + value + length].rstrip(b"\0").decode()
            return strings["CONTENT_ID"], strings["CATEGORY"]
    raise ValueError("PKG has no param.sfo")


def probe(work, inputs, backend):
    exe = Path(backend)
    command = ["dotnet", str(exe)] if exe.suffix.lower() == ".dll" else [backend]

    def run(*args):
        invocation = [*command, *map(str, args)]
        print(subprocess.list2cmdline(invocation), flush=True)
        try:
            result = subprocess.run(invocation, cwd=work, check=False)
            print(f"exit={result.returncode}", flush=True)
            return result.returncode
        except OSError as error:
            print(f"Process could not start: {error}", flush=True)
            return None

    for name, root, project, cid, category in inputs[:3]:
        generated = work / f"{name}-upstream.gp4"
        args = ["--patch"] if name == "patch" else []
        generated_status = run("gp4gen", root, *args, "--out", generated)
        if generated_status == 0 and generated.exists():
            print("Generated volume_type =", ET.parse(generated).findtext("volume/volume_type"))
            if name != "audio pack":
                project = generated
        out = work / f"{name}.pkg"
        build_status = run("build", project, root, "--out", out)
        print(f"{name}: build={build_status}, PKG exists={out.exists()}")
        if build_status == 0 and out.exists():
            validation = run("validate", out)
            try:
                actual = metadata(out)
                print(f"{name}: validation={validation}, metadata={actual}, expected={(cid, category)}")
            except (OSError, ValueError, AssertionError, KeyError, struct.error) as error:
                print(f"{name}: validation={validation}, metadata could not be read: {error}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("work", type=Path, help="new directory for fixtures and results")
    parser.add_argument("--backend", help="OrbisPkgTool executable or DLL path")
    args = parser.parse_args()
    args.work = args.work.resolve()
    args.work.mkdir(parents=True, exist_ok=False)
    inputs = fixtures(args.work)
    print("Fixtures created:", args.work, flush=True)
    if args.backend:
        backend = str(Path(args.backend).resolve()) if (Path(args.backend).suffix or "/" in args.backend) else args.backend
        probe(args.work, inputs, backend)
