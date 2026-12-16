# DiscDock

A local desktop app for building PS4 packages from dump folders and existing GP4 projects. On Linux, **PS4 Batch** uses the bundled C# package engines. **Classics** creates packages from PS1, PS2 and PSP discs using local emulator templates. The Windows Create frontend can open validated packages in PS4PKGTool when the viewer is installed.

## Build and launch

On Ubuntu 24.04, building requires Git, Python 3, the .NET 10 SDK and the system GTK 3 library. The Linux app uses GTK 3 directly and restores no NuGet packages. The first build fetches the two pinned engines from GitHub. See [Third-party notices](../THIRD_PARTY_NOTICES.md) for upstream authors, source revisions, licenses and links to the relevant repositories.

```sh
python3 tools/build.py --test --publish
./dist/linux-x64/DiscDock
```

The Linux publish directory includes both package engines and uses the installed .NET runtime. The Windows target uses Avalonia and requires NuGet access to build. On Windows, use `py -3` in place of `python3` if needed and launch `dist/win-x64/DiscDock.exe` after publication. Keep the published files together. Use `--rid win-x64` or `--rid linux-x64` to select the target. For a development build, omit `--publish`.

[Integration and verification](integration-and-verification.md) records the status of each verification step.

## Build PS4 packages

On Linux, DiscDock opens maximized. Double-click the title bar to restore the normal window size. The inspector stacks vertically in a narrow window. The output controls stay visible as you scroll. Use **Add Folders** or **Add Files** as an alternative to drag and drop.

1. Drag folders and GP4 files into the app. A parent folder can contain several dumps. A dump root can contain `sce_sys` alongside its payload or separate `Image0` and `Sc0` directories.
2. Choose an output folder outside the dumps and press **Generate PKG**. On Linux, the app remembers the folder for next time.
3. Follow the stage and progress percentage in each row. Select an item to see its errors, inputs and artifacts. If a GP4 file points to an old source location, use **Change GP4 Root**. Press **Retry Failed** after correcting the source. Independent jobs continue after an error. On Linux, **Cancel Batch** stops at a safe point and lets you resume unfinished rows.
4. Open the output folder to find validated packages and generated GP4s. On Linux, **Inspect PKG** opens the selected output in **PKG Inspector**. On Windows, use **Set PS4PKGTool Location** once per launch if the viewer is outside the app directory and the system PATH, then select **Open in PS4PKGTool** on a completed item. You can also set `PS4PKG_TOOL` to the viewer executable.

The queue compares GP4 and SFO metadata, checks referenced files and flags duplicate package identities. A base and its patch can share a Content ID. An audio pack with add-on metadata and payload is processed as its own package. For patches with `app_path`, the queue checks the declared base, a completed matching base job, or a base selected with **Select Base PKG**. The supplied native patch engine does not consume that dependency, so the app reports the limitation and keeps the project available. Projects without that requirement use the native patch path.

The app keeps the original files and writes a working GP4 into the output workspace. Generated GP4s use absolute source references, so keep the sources accessible. The app publishes a PKG only after structural validation and checks of its declared identity and a streaming byte comparison of the Image0 payload. The add-on builder reads the original SFO and entitlement metadata from the normalized GP4. Generated data add-on projects use the zero passcode convention. The entitlement is read from a matching extracted `license.info` when present and defaults to zero for a fresh dump with no license metadata. [LibOrbisPkg GP4 defaults](https://github.com/maxton/LibOrbisPkg/blob/643477263b2644e0803e0f58b8726ea4e3f3b7d4/LibOrbisPkg/GP4/Gp4Project.cs#L256-L263)

The split dump workflow references the extracted files directly and leaves the dump in place. Add-ons without data are reported as unsupported. Build and validation results describe the PC-side artifacts. The synthetic packages contain placeholder data and are for testing the build pipeline.

### Export a batch report on Linux

Select **Export Report** while the queue is idle. DiscDock saves a new `discdock-report-*.json` file in the chosen output folder. The report includes the current queue, so export before removing rows if you want to keep their results. It contains absolute file paths and error messages. Review it before sharing.

For each row, `buildSucceeded` records whether the builder produced a PKG. `structureValidated` records whether the structural check passed. A `publishedPkg` path records the file placed in the output folder after identity and payload checks. For console and external viewer results, see the [verification report](integration-and-verification.md).

## Build Classics packages

In **Classics**, add your disc images, choose an output folder and review the title ID. The initial setup needs the local emulator resources. Additional emulator, artwork and profile settings are under **Advanced**. [Classics setup and features](classics.md)

## Tools on Linux

Select **Open PKG** or drop a PKG onto the window. The inspector opens one PKG at a time. Use **Close** in the inspector to return to the selected input. The opened file is visible at the top. Use **View SFO**, **Validate** or **Verify Digests** to inspect it. **Browse Files** supports search, preview of supported entries and extraction of the selected file. **Extract All** writes the complete package to a new folder. Use **Open Folder** to locate the source or **Rename PKG** to rename it.

Under **Package operations**, **Rebuild PKG**, **Export PFSC Profile** and **Check Official Update** use the opened file. The optional passcode applies to the package operations and is kept for the current session. Use **Merge Base + Patch** to choose a matching pair. Merge applies the entered passcode to both inputs. Under **Tools**, the metadata and media buttons can inspect or edit SFO files, inspect or pack and unpack TRP archives, and convert ATRAC9 audio to WAV.

The remembered output folder is stored under `OrbisBatch/settings.json` in the XDG configuration directory. This location retains compatibility with earlier releases. The app can reuse the output folder from the former `catalog.json`. [Verification report](integration-and-verification.md#linux-tools)

## Diagnose failures on Linux

Select **Diagnostics** in the header for the last 100 errors and limitations recorded during this session. Each entry identifies the action, its phase when applicable, the path when available, and the reason. The queue retains only the current result for each row, so the diagnostics panel is where you can review a failed attempt after a retry.

Use **Copy Diagnostics** to keep the details before closing the app. Review any local paths before sharing the text. If the desktop cannot start, run `discdock` from a terminal to see startup errors such as a missing GTK library or an unavailable display.

## Tests

`python3 tools/build.py --test` runs the fixture generator, the same queue the GUI uses, and the desktop build. The batch covers a base dump, patch dump, data add-on, ready GP4, and GP4 with a missing file. It checks structure, extracted payload bytes, failure isolation, retry with a corrected root, and unchanged source files. It also checks cancellation and resume, output folder migration, extraction, merge, split dumps, and the rebuild of base, patch and data add-on packages.

To repeat the upstream-only comparison with an independently built OrbisPkgTool CLI, run `python3 tests/probe.py ./new-fixture --backend /path/to/OrbisPkgTool.dll`. The chosen fixture directory must be new.

## Project layout

- `src/OrbisBatch.Linux` contains the single-window GTK 3 dashboard. `src/OrbisBatch.Desktop` contains the Avalonia Create frontend for Windows.
- `src/OrbisBatch.Core` contains SFO handling, GP4 checks, batch orchestration, package engine adapters, and artifact validation.
- `src/OrbisBatch.Upstream.*` targets the pinned upstream builds at .NET 10 and keeps their libraries replaceable in the published application directory. Upstream license files accompany the app. `tools/build.py` specifies the exact corresponding source revisions.
