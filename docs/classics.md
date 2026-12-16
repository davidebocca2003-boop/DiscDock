# Build a Classics package on Linux

1. In **Classics**, choose the local resources folder in **Setup**. Use an extracted folder containing `Tools/PS4/emus`, the `Tools` folder itself, or a `PS4` resources folder with `emus`. The emulator templates need an `eboot.bin` and their supporting files.
2. Select **Add Discs** or drop the disc images on the window. DiscDock detects the platform. For multiple discs, use **Move Up** and **Move Down** to set their order. A package contains discs for one platform.
3. Review the title and nine-character Title ID. Choose an output folder outside the resources directory. Expand **Advanced** if you want to customize the package.
4. Select **Build Classics**. When the package passes structure, identity and payload checks, select **Inspect PKG** to open it in **PKG Inspector**. The original discs and emulator files stay in place. **Build details** and **Diagnostics** show what failed and why.

## Supported inputs and options

| Platform | Discs | Emulator template | Options |
|---|---|---|---|
| PS1 | Up to four BIN/CUE discs | `emus/ps1hd` | CDDA TOC, optional LibCrypt profile from `Tools/libcrypt.txt`, custom TXT and Lua, scale, boot logo, analog sticks, 60 Hz and GunCon |
| PS2 | Up to five ISO discs | `emus/Jak v2` or `emus/Rogue v1` | Upscale, render resolution, aspect ratio, multitap, disc-change restart, graphics and speed fixes, MTVU and VIF1, memory card, optional PFSC compression and compatibility profiles |
| PSP | One ISO | `emus/psphd` | Automatic title and game ID, custom TXT and optional EBOOT conversion using a local `pspdecrypt` |

Supply a single BIN per PS1 disc. A CUE can describe multiple tracks in that BIN, including audio. If a BIN has no companion CUE, the app assumes a single data track. Convert CUE sets with separate BINs or virtual pregaps before importing them.

Icon and background overrides are PNG files. PS2 memory cards can be standard 8 MiB data images or raw images with spare bytes. Custom TXT or Lua replaces the corresponding profile picked from the local database. Use custom Lua when the selected emulator template supports a game-specific shader.

PS2 profile lookup uses the disc serial for TXT, Lua and PS3 compatibility data, and the main ELF CRC for widescreen. The app accepts the `PS4/ps2-configs` directories or their ISO 9660 DAT archives in the resources. PS1 and PS2 titles can be recovered from `Tools/ps1ids.txt` and `Tools/ps2ids.txt` when present.

PSP EBOOT conversion uses the selected local executable or `Tools/pspdecrypt` when present. It writes the resulting ELF only to a private copy of the EBOOT extent. If the EBOOT is already an ELF, it keeps the original ISO. Use the **Convert PSP EBOOT** checkbox to control the conversion.

Compression works on the inner filesystem and keeps blocks raw when compression would increase their size. It uses temporary disk space during the build. The PS4 Batch path retains its existing default.

## Scope of verification

The integration probe builds packages from synthetic PS1, PS2 and PSP disc images and test emulator templates. It verifies the package structure and compares extracted payload bytes, generated configuration, disc ordering and the PS1 CUE and TOC entries. It also checks PS2 compression and exercises PSP EBOOT conversion with a fixture utility. Console installation and launch with actual emulator templates require separate testing.

The feature set is based on [PS Classics fPKG Builder by SvenGDK](https://github.com/SvenGDK/PS-Classics-fPKG-Builder/tree/4ced2fad3e79f4aab76779663eedf904a7dc2bec). See [third-party notices](../THIRD_PARTY_NOTICES.md) for the other references and asset boundaries.
