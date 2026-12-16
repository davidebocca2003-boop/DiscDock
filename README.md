# DiscDock

DiscDock is a Linux desktop app for building, inspecting and validating PS4 packages. It handles PS4 dumps and GP4 projects, and can package PS1, PS2 and PSP discs using local emulator templates.

![DiscDock 0.1.0 with a mixed PS4 batch queue](docs/screenshots/create.png)

## Install

Download the Debian package for **Ubuntu 24.04 on x86-64**. It requires GTK 3 and the .NET 10 runtime. A portable build and SHA-256 checksums are also available. [DiscDock 0.1.0 release](https://github.com/davidebocca2003-boop/DiscDock/releases/tag/v0.1.0)

```bash
sudo apt install ./discdock_0.1.0-1_amd64.deb
```

Open **DiscDock** from the app menu or run `discdock`.

## Use DiscDock

- **PS4 Batch** accepts dump folders and GP4 projects. Choose an output folder and select **Generate PKG**. Each row shows its result. Fix failed inputs and select **Retry Failed**.
- **Classics** accepts PS1 BIN/CUE and PS2 or PSP ISO images. Choose your local emulator templates under **Setup**, review the disc order, then select **Build Classics**. [Classics setup guide](docs/classics.md)
- **PKG Inspector** opens existing packages to view metadata, browse and extract files, verify digests or rebuild. Open **Diagnostics** for error details.

![DiscDock 0.1.0 with Classics and the PKG Inspector open](docs/screenshots/tools.png)

[User guide](docs/user-guide.md) · [Verification and known limits](docs/integration-and-verification.md)

## Build from source

Install Git, Python 3, the .NET 10 SDK and GTK 3. The first build fetches the pinned package engines.

```sh
python3 tools/build.py --test --publish
./dist/linux-x64/DiscDock
```

## Credits and license

DiscDock uses **OrbisPkgTool** by pearlxcore and contributors and **LibOrbisPkg** by Maxton and contributors. **PS4PKGTool**, **Itemzflow** and **PS Classics fPKG Builder** informed the workflows. OpenAI Codex assisted with development and documentation. [Full credits and upstream licenses](THIRD_PARTY_NOTICES.md)

DiscDock is licensed under the [MIT License](LICENSE).
