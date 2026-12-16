# Integration and verification

## Pinned sources

| Project | Revision | Use |
|---|---|---|
| OrbisPkgTool | [`3de6da849b64a8ad0d5ba00dd4e8919934b868b0`](https://github.com/pearlxcore/OrbisPkgTool/commit/3de6da849b64a8ad0d5ba00dd4e8919934b868b0) | In-process GP4 generator, standalone patch builder, structural validator and package reader |
| LibOrbisPkg | [`643477263b2644e0803e0f58b8726ea4e3f3b7d4`](https://github.com/maxton/LibOrbisPkg/commit/643477263b2644e0803e0f58b8726ea4e3f3b7d4) | In-process builder for base packages and add-ons with data |
| PS4PKGTool | [`bac26c627585c8a0d5f0e135dd2604a3526de454`](https://github.com/pearlxcore/PS4PKGTool/commit/bac26c627585c8a0d5f0e135dd2604a3526de454) | Optional Windows package viewer |
| Itemzflow | [`c7e2156c39005adcc403e671cb3d614027a8a751`](https://github.com/LightningMods/Itemzflow/commit/c7e2156c39005adcc403e671cb3d614027a8a751) | Reference for dump workflows |

## Integration points

| Operation | Integration |
|---|---|
| Read SFO | The queue's bounded PSF reader decodes the identity fields and rejects malformed offsets. The OrbisPkgTool generator also reads the SFO through [`ParamSfo.Parse`](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Sfo/ParamSfo.cs#L59-L101). LibOrbisPkg reads the source SFO for base packages and data add-ons. |
| Parse GP4 | Queue preflight retains the XML and verifies the type, IDs, target duplicates, references, optional root replacement and `app_path`. Engines parse their working GP4 copies using [`Gp4Project.Parse`](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Gp4/Gp4Project.cs#L69-L115) or [`Gp4Project.ReadFrom`](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/GP4/Gp4Project.cs#L44-L81). |
| Generate GP4 | The app calls [`Gp4Project.FromFolder`](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Gp4/Gp4Project.cs#L222-L263) for base and patch. The app writes `pkg_ps4_ac_data`, source entries and the directory tree for data add-ons. It retains the generated GP4 after validating the type and references. |
| Build PKG | The standalone patch path uses [`PkgBuilder.Build`](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgBuilder.cs#L27-L85). This engine synthesizes a fallback SFO and also scans the project root for Sc0 entries, which can replace that fallback. The app passes explicit title, title ID and version fields to avoid losses from [GP4 serialization](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Gp4/Gp4Project.cs#L127-L145). The base and data add-on paths use [`PkgProperties.FromGp4`](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/PKG/PkgProperties.cs#L48-L81) and [`PkgBuilder.Write`](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/PKG/PkgBuilder.cs#L68-L84). |
| Validate PKG | [`PkgValidator.ValidatePkgFile`](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgValidator.cs#L57-L148) checks the structure. The queue checks the header type, SFO category, IDs and version, and compares the Image0 file inventory and file bytes with the project. Publication follows successful validation. |
| Launch the external viewer | The app passes the selected package as an argument to [PS4PKGTool's Windows entry point](https://github.com/pearlxcore/PS4PKGTool/blob/bac26c627585c8a0d5f0e135dd2604a3526de454/PS4PKGTool/Program.cs#L85-L124). PS4PKGTool Core itself uses OrbisPkgTool and targets Windows. [Build documentation](https://github.com/pearlxcore/PS4PKGTool/blob/bac26c627585c8a0d5f0e135dd2604a3526de454/BUILDING.md#L19-L36) |
| Dump input | [Itemzflow's dumper documentation](https://github.com/LightningMods/Itemzflow/blob/c7e2156c39005adcc403e671cb3d614027a8a751/README.md#L42-L60) covers base and patch exports. The app detects roots and categories from metadata. |

## Upstream capability assessment

| Package type | Pinned OrbisPkgTool generator | Pinned OrbisPkgTool builder |
|---|---|---|
| Base | Emits `pkg_ps4_app`. | Emits type `0x1A` and SFO category `gd`. |
| Patch | Emits `pkg_ps4_patch` when the patch flag is set. | Emits type `0x1E` and SFO category `gp`. The GP4 parser drops `app_path`; the native patch does not incorporate a base dependency. |
| Add-on with data | Recognizes the GP4 volume in the parser. Folder generation only selects app or patch. | Uses type `0x1B`. Its synthesized SFO uses `CATEGORY=gd`; a real `sce_sys/param.sfo` from the project root can replace it, retaining `CATEGORY=ac`. The parser drops `entitlement_key` and the builder has no data add-on entitlement path. |

The header type and the SFO category are separate fields. The synthetic probe builds an add-on with the native engine and reads the actual SFO entry. Its `ac` category comes from the source Sc0 override. The bundled LibOrbisPkg path uses the add-on volume type, consumes the entitlement key, and reads the actual source SFO. The publication gate requires type `0x1B`, category `ac`, matching Content ID, matching payload bytes and a passing structural validator. [OrbisPkgTool header](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgBuilder.cs#L587-L593) · [OrbisPkgTool streaming SFO](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgBuilder.cs#L796-L817) · [OrbisPkgTool in-memory SFO](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgBuilder.cs#L1012-L1033) · [LibOrbisPkg add-on assembly](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/PKG/PkgBuilder.cs#L306-L345)

## Observed results

The initial backend comparison generated SFOs and independent GP4s for base, patch and data add-on. The original CLI was unavailable, so each attempted `gp4gen` and `build` failed at process launch. The English log repeats those probes. [Upstream probe](upstream-probe.log)

The Linux distribution uses the system GTK 3 library and the installed .NET 10 runtime. When the original 4 KiB-window compressor is unavailable, the build prepares a copy of the OrbisPkgTool PFSC writer that stores the data blocks uncompressed. The pinned checkout remains unchanged. This removes the SharpZipLib restore requirement for the Linux build while avoiding blocks with a larger history window than declared.

| Check | Result in this workspace |
|---|---|
| Synthetic SFO and GP4 fixture generation | Passed |
| Native engine data add-on probe | Folder generator emitted the base volume. The separately authored data add-on GP4 built with header `0x1B` and source SFO category `ac` |
| Linux GTK publication | Produced a framework-dependent Linux x64 executable with both engines |
| Bundled C# mixed batch | Passed for the base, patch, data add-on and ready GP4 |
| Structural validation and extracted payload | Passed for all four packages. The extracted payload matched the original bytes |
| Missing file and root replacement | The missing GP4 reference failed with its filename. Other jobs completed and retry succeeded with the corrected root |
| Source integrity | SHA-256 snapshots matched after both runs |
| GTK window startup in the agent sandbox | Passed with a local Wayland test display. Physical desktop interaction remains a separate check |
| Opening a produced package in PS4PKGTool | Not exercised |
| Console installation and launch | The user reported successful installation and launch of the two LibOrbisPkg homebrew test rebuilds and the OrbisShelf rebuild from the development build. |

[Batch test](../tests/Program.cs)

## PlayGo installation check

The user reproduced PS4 error `CE-36237-1` with the early test rebuilds of the OpenOrbis ARM64 Kit Hello World sample and OrbisShelf v0.2.0. The original homebrew packages installed using the same console. Both failed rebuilds passed the PC structural check and preserved Image0. Each carried a 16-byte `playgo-chunk.dat` without the `plgo` signature and a 4-byte all-zero hash entry. Both originals carried a 416-byte chunk table and a 404-byte hash entry. [Hello World release](https://github.com/shanerm420/OpenOrbis-ARM64-Kit/releases/tag/v0.1.0) · [OrbisShelf release](https://github.com/apexlions16/OrbisShelf/releases/tag/v0.2.0) · [OrbisPkgTool placeholder](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/OrbisPkgTool/Pkg/PkgBuilder.cs#L1296-L1307)

A separate test harness rebuilt both samples using the pinned LibOrbisPkg builder. It checked the source download hashes, rebuilt structure and digests, package identity and every Image0 file. The user then confirmed the two test rebuilds installed and worked on their PS4. The **Create** and **Rebuild PKG** paths use that engine for base packages and require PlayGo chunk data and nonempty block hashes before publishing. The regression probe checks both a base folder and an imported GP4. Console checks covered those two homebrew test builds. Standalone patches, data add-ons and merged packages have PC-side coverage. [LibOrbisPkg PlayGo assembly and digests](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/PKG/PkgBuilder.cs#L68-L84)

The development build was then tested with OrbisShelf v0.2.0. On PC, the original and the new rebuild passed structural validation and entry digest verification. The extracted `eboot.bin` matched the source, and the rebuilt package retained the Title ID `ORBS00001`, version `0.20` and all six Image0 files byte for byte. The rebuilt PKG had SHA-256 `d625e86247c0d37eb7c4a154beed063a0b5dd4ee1b5c3f80ecfbcee4234ea6b3`. The user confirmed that this rebuilt PKG installed and launched on their PS4.

## Linux Tools

| Upstream workflow | Current coverage |
|---|---|
| PS4PKGTool package viewer | Open or drop a PKG into Tools. Inspect its identity and SFO, search and preview its entries, extract one file or the whole package, rename it and open its folder. |
| OrbisPkgTool local package workflow | Generate/build, split dump import, cancellation with resume, deep validation, entry digest checks, base/patch merge, validated PKG rebuild, and PFSC profile export. |
| Metadata and media | Inspect and edit existing SFO text fields, inspect/build/unpack TRP archives, and convert ATRAC9 to WAV. |
| Official patches | On-demand PSN manifest lookup for the selected Title ID. |
| Other upstream features | Package installation on a console, shadPS4 management, FFPFSC conversion, compatibility databases, asset previews and low-level diagnostics are not exposed in these tabs. |

The extended synthetic test checks direct package inspection, file listing, deep validation, entry digests, full and single-entry extraction, rename, PFSC export, SFO inspection and separate-file editing, and a TRP round trip. It verifies the merge by opening the result as a base PKG at the patch version and comparing its extracted payload with the distinct patch bytes. The latest Linux regression suite also covers migration and persistence of the output folder, package browsing and SFO preview, batch cancellation and resume, a split Image0/Sc0 rebuild, and preservation of the original data add-on entitlement during rebuild. The GTK dashboard was exercised on an isolated Wayland test display. The live PSN query and audio conversion were not exercised in this test.

The Tools service checks were repeated with the published Hello World and OrbisShelf PKGs. Both passed metadata display, SFO preview, file listing, structural and digest validation, selected and full extraction, and rebuild. The rebuilt packages preserved Image0 byte for byte and the two downloaded originals retained their published SHA-256 digests.

## Classics integration probe

The same build and validation path now handles Classics GP4s generated from local templates. Synthetic fixtures cover PS1 CDDA TOC and disc order, PS2 compatibility data, memory card and PFSC compression, and PSP metadata and EBOOT conversion with a stand-in executable. Each output passes the structural and identity checks, and extracted files are compared to the expected bytes. The probe verifies that the sources remain unchanged. Actual emulator assets and console launch are separate interoperability checks. [Classics probe](../tests/ClassicsProbe.cs)

## GTK dashboard

The GTK app ran on an isolated local Wayland test display. The test supplied paths as startup arguments and used pointer input to activate **Generate PKG**, **Build Classics**, **Advanced** and **Diagnostics**. The mixed batch generated and validated four PKGs, selected the failed GP4 and displayed the missing filename. The two-disc PS2 build used the synthetic emulator template. A repeated build left the first output intact and published a second file. The inspector displayed package metadata at 800 × 620, and both disc rows and the advanced options were visible at 1440 × 1080. The installed launcher passed `--smoke-test` at 1024 × 700. The [batch](screenshots/create.png) and [Classics](screenshots/tools.png) captures show these fixtures.

The tests cover the shared input handler. Native file chooser interaction, physical drag and drop, clipboard integration, the user's actual desktop theme and console execution still require separate checks.

## Linux Debian package preview

The amd64 package targets Ubuntu 24.04. It installs the framework-dependent application in `/usr/lib/discdock`, the `discdock` command and a compatibility link for `orbis-batch`, a desktop entry, a scalable icon and license notices. There are no package maintainer scripts. APT resolves the system runtime, GTK and desktop utility dependencies.

| Verification | Result |
|---|---|
| PKG batch integration suite | Passed, including structure and payload checks, cancellation, retry, merge and rebuild |
| Debian archive metadata and ownership | Passed. The release archive records root ownership and package file checksums |
| APT installation simulation | Passed |
| dpkg install, upgrade, remove and purge | Passed in a disposable package database. The test repacked the same payload with unprivileged ownership, and used the Orbis Batch development package as the upgrade fixture |
| Installed launcher and desktop file | `--version` and `--help` passed. `desktop-file-validate` accepted the installed menu entry |
| User settings | The isolated catalog remained after removal and purge |

The packaging check does not exercise the GTK window on a physical desktop. Run `python3 tests/verify_deb.py release/v0.1.0/discdock_0.1.0-1_amd64.deb` on Linux to repeat the isolated installation checks.

## Validation and payload lookup

The bundled OrbisPkgTool adapter keeps the pinned checkout intact. `tools/build.py` prepares a validator copy that opens the inner PFS tables through a seekable PFSC stream. The original validator's full PFSC decompression with checksum verification, PFS structure checks, digests, signatures and filesystem walk remain active. The old stage-four copy of the entire decompressed image is eliminated. This also lets Tools validation run without a writable scratch directory.

The payload comparator indexes the exact Image0 path and reuses the inode resolved by the upstream directory walk. It still opens each source and compares the bytes in bounded buffers. The synthetic tests cover the eight validation stages with an unusable scratch path, digest tampering, and an Image0 directory with 1,200 sibling files. The engine-source release archive includes the generated validator and the pinned inputs.
