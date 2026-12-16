# Third-party notices

DiscDock provides the desktop application, queue and integration around the following projects. The published Linux package contains two upstream engines as separate, replaceable managed assemblies.

| Project | Role | License and revision |
|---|---|---|
| OrbisPkgTool, by pearlxcore and contributors | GP4 generation, standalone patch builds, PKG reading, structural validation, extraction, merge and format tools | [MIT license](https://github.com/pearlxcore/OrbisPkgTool/blob/3de6da849b64a8ad0d5ba00dd4e8919934b868b0/LICENSE) · [Pinned source revision](https://github.com/pearlxcore/OrbisPkgTool/commit/3de6da849b64a8ad0d5ba00dd4e8919934b868b0) |
| LibOrbisPkg, by Maxton and contributors | Base and data add-on builds, including PlayGo chunk data and block hashes for base packages | [GNU LGPL v3](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LICENSE.txt) · [Pinned source revision](https://github.com/maxton/LibOrbisPkg/commit/643477263b2644e0803e0f58b8726ea4e3f3b7d4) |
| PS4PKGTool, by pearlxcore and contributors | Reference for package inspection workflows and optional external Windows viewer | [GPL-3.0 license](https://github.com/pearlxcore/PS4PKGTool/blob/bac26c627585c8a0d5f0e135dd2604a3526de454/LICENSE) · [Pinned reference revision](https://github.com/pearlxcore/PS4PKGTool/commit/bac26c627585c8a0d5f0e135dd2604a3526de454) |
| Itemzflow, by LightningMods and contributors | Reference for dump workflows | [GPL-3.0 license](https://github.com/LightningMods/Itemzflow/blob/c7e2156c39005adcc403e671cb3d614027a8a751/LICENSE) · [Pinned reference revision](https://github.com/LightningMods/Itemzflow/commit/c7e2156c39005adcc403e671cb3d614027a8a751) |
| PS Classics fPKG Builder, by SvenGDK | Reference for Classics disc layouts and emulator options | [Pinned reference revision](https://github.com/SvenGDK/PS-Classics-fPKG-Builder/commit/4ced2fad3e79f4aab76779663eedf904a7dc2bec) |
| Cue2toc, by Goatman13 and contributors | Reference for the PS1 CDDA TOC layout | [Cue2toc](https://github.com/Goatman13/Cue2toc) |
| PS2 Game ELF CRC, by asahui | Reference for PS2 compatibility profile lookup | [Algorithm reference](https://gist.github.com/asahui/a6af64606a9476a40442274335f5feaf) |
| pspdecrypt, by John-K and contributors | Optional external tool for PSP EBOOT conversion | [GPL-3.0 license](https://github.com/John-K/pspdecrypt/blob/master/LICENSE.TXT) |

PS4PKGTool and Itemzflow are external references. The Linux app uses the system [GTK 3 library](https://www.gtk.org/) and [.NET 10 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The Windows source frontend uses [Avalonia](https://github.com/AvaloniaUI/Avalonia/tree/11.3.12) under the MIT license. No Windows binary is included in this release.

The Linux archive includes the engines' copyright notices and license texts. The accompanying engine-source archive contains their pinned sources, SDK project wrappers and generated adaptations. The OrbisPkgTool writer stores raw PFSC blocks. The LibOrbisPkg adapter exposes the inner PFS file to the optional Classics compressor. The upstream checkouts are left unchanged.

The Classics workspace uses emulator templates, optional BIOS files, artwork, compatibility databases and a PSP conversion executable from folders selected by the user. These resources and SvenGDK's application are external to DiscDock. Any notices and licenses supplied with those assets remain applicable.

To rebuild the included LGPL library, extract the engine-source archive and run `dotnet build src/OrbisBatch.Upstream.AddOns -c Release`. With DiscDock closed, you can replace the release's `LibOrbisPkg.dll` with that interface-compatible build. The library's LGPL terms apply independently. GNU GPL v3 is included alongside the LGPL text in the release and the engine-source archive.

The homebrew packages used in interoperability tests are external samples. Thanks to shanerm420 and the OpenOrbis contributors for the [Hello World sample](https://github.com/shanerm420/OpenOrbis-ARM64-Kit/releases/tag/v0.1.0) and to apexlions16 and the OrbisShelf contributors for [OrbisShelf v0.2.0](https://github.com/apexlions16/OrbisShelf/releases/tag/v0.2.0). The samples are not bundled in the release.
