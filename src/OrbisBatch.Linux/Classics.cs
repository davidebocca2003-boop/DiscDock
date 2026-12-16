using OrbisBatch.Core;
using OrbisBatch.Core.Classics;
using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private sealed class FileChoice(nint label)
    {
        public nint Label { get; } = label;
        public string? Path { get; set; }
    }

    private readonly List<ClassicDiscInfo> classicDiscs = [];
    private readonly List<nint> classicFields = [];
    private nint discEditor, classicOptions;
    private nint classicTitle, classicId, classicList, classicSummary;
    private nint classicStatus, classicProgress, classicLog, classicStart, classicCancel, classicInspect;
    private nint classicSetup, classicDetails, classicReadyHint;
    private nint discUp, discDown, discRemove, ps1Panel, ps2Panel, pspPanel;
    private nint useTitles, libCrypt, ps1Scale, skipLogo, analog, force60, gunCon;
    private nint ps2Runtime, upscale, uprender, display, multitap, restartDisc, fixGraphics;
    private nint speed, disableMtvu, disableVif, autoText, autoLua, autoPs3, widescreen, compress, convertEboot;
    private FileChoice classicResources = null!, pspDecrypt = null!, classicIcon = null!, classicBackground = null!;
    private FileChoice classicTxt = null!, classicLua = null!, ps2Card = null!;
    private CancellationTokenSource? classicCancellation;
    private string? classicPackage;
    private bool renderingDiscs;

    private ClassicPlatform SelectedClassicPlatform => classicDiscs.Count == 0 ? ClassicPlatform.Ps1 : classicDiscs[0].Platform;

    private void BuildClassics(nint parent, nint actions)
    {
        var page = Panel(parent, pad: true, spacing: 5);
        var platformRow = Bar(page);
        Pack(platformRow, Styled(gtk_label_new("Classics"), "section-heading"));
        classicSummary = Styled(Label(""), "muted");
        Pack(platformRow, classicSummary, expand: true);
        ClassicButton(platformRow, "Add Discs", () =>
            AddClassicDiscs(Pick("Choose BIN, CUE or ISO disc images", multi: true, extensions: ["bin", "cue", "iso"])));
        discEditor = gtk_box_new(1, 6);
        Pack(page, discEditor);

        classicList = gtk_list_box_new();
        var order = Bar(discEditor);
        // The formats cap this list at five discs. Keep their order visible.
        Pack(order, classicList, expand: true);
        discUp = ClassicButton(order, "Move Up", () => MoveClassicDisc(-1));
        discDown = ClassicButton(order, "Move Down", () => MoveClassicDisc(1));
        discRemove = ClassicButton(order, "Remove Disc", () =>
        {
            int index = SelectedClassicDisc();
            if (index < 0)
                return;
            classicDiscs.RemoveAt(index);
            classicPackage = null;
            SetCell(classicStatus, classicDiscs.Count == 0 ? "Add a disc to begin." : "Review the title and disc order.");
            if (classicDiscs.Count == 0)
            {
                gtk_entry_set_text(classicTitle, "");
                gtk_entry_set_text(classicId, "");
                gtk_text_buffer_set_text(classicLog, "", -1);
                gtk_expander_set_expanded(classicDetails, 0);
            }
            RenderClassicDiscs(Math.Min(index, classicDiscs.Count - 1));
        });

        foreach (var button in new[] { discUp, discDown, discRemove })
            gtk_widget_set_valign(button, 3);

        var titleRow = Bar(discEditor);
        classicTitle = ClassicEntry(titleRow, "Title", "Package name");
        classicId = ClassicEntry(titleRow, "Title ID", "Four letters and five digits");
        var setupBody = ExpandablePanel(page, "Setup · emulator resources", out classicSetup);
        Pack(setupBody, Styled(Label("Choose the extracted Classics folder containing Tools/PS4/emus."), "muted"));
        classicResources = AddClassicFile(setupBody, "Resources folder", folder: true, changed: SaveClassicResources);
        pspDecrypt = AddClassicFile(setupBody, "PSP conversion tool", changed: SaveClassicResources);

        classicStart = Styled(ClassicButton(actions, "Build Classics", StartClassicsBuild), "suggested-action");
        classicCancel = ClassicButton(actions, "Cancel", () =>
        {
            classicCancellation?.Cancel();
            SetCell(classicStatus, "Stopping at the next safe point…");
            RefreshClassics();
        });
        classicInspect = ClassicButton(platformRow, "Inspect PKG", () =>
        {
            if (classicPackage is not null)
                OpenPackage(classicPackage);
        });
        classicProgress = gtk_progress_bar_new();
        Pack(page, classicProgress);
        classicStatus = Styled(Label("Add a disc to begin."), "queue-notice");
        Pack(page, classicStatus);
        classicReadyHint = Styled(Label(""), "muted");
        Pack(page, classicReadyHint);

        var options = ExpandablePanel(page, "Advanced · artwork and emulator settings", out classicOptions);
        classicIcon = AddClassicFile(options, "Icon", extension: "png");
        classicBackground = AddClassicFile(options, "Background", extension: "png");
        classicTxt = AddClassicFile(options, "Custom text configuration", extension: "txt");
        useTitles = ClassicCheck(Bar(options), "Look up titles in the local database", active: true);

        ps1Panel = gtk_box_new(1, 8);
        Pack(options, ps1Panel);
        var ps1Image = Bar(ps1Panel);
        ps1Scale = ClassicCombo(ps1Image, "Scale", ["1×", "2×", "4×", "6×"]);
        libCrypt = ClassicCheck(ps1Image, "Apply matching LibCrypt profile", active: true);
        var ps1Buttons = Bar(ps1Panel);
        skipLogo = ClassicCheck(ps1Buttons, "Skip boot logo");
        analog = ClassicCheck(ps1Buttons, "Analog sticks");
        force60 = ClassicCheck(ps1Buttons, "Force 60 Hz");
        gunCon = ClassicCheck(ps1Buttons, "GunCon");

        ps2Panel = gtk_box_new(1, 8);
        Pack(options, ps2Panel);
        var ps2Video = Bar(ps2Panel);
        ps2Runtime = ClassicCombo(ps2Video, "Emulator", ["Jak v2", "Rogue v1"]);
        upscale = ClassicCombo(ps2Video, "Upscale", ["None", "GPU", "Bilinear", "Edge smooth", "Point"]);
        uprender = ClassicCheck(ps2Video, "Render at 2×2");
        display = ClassicCombo(Bar(ps2Panel), "Display", ["Normal", "Full", "4:3", "16:9"]);
        var ps2Controllers = Bar(ps2Panel);
        multitap = ClassicCombo(ps2Controllers, "Multitap", ["Disabled", "Port 1", "Port 2", "Both"]);
        restartDisc = ClassicCheck(ps2Controllers, "Restart on disc change");
        widescreen = ClassicCheck(ps2Controllers, "Apply widescreen profile");
        var ps2Fixes = Bar(ps2Panel);
        fixGraphics = ClassicCheck(ps2Fixes, "Fix graphics", active: true);
        speed = ClassicCheck(ps2Fixes, "Improve speed");
        disableMtvu = ClassicCheck(ps2Fixes, "Disable MTVU");
        disableVif = ClassicCheck(Bar(ps2Panel), "Disable instant VIF1");
        var ps2Profiles = Bar(ps2Panel);
        autoText = ClassicCheck(ps2Profiles, "Automatic TXT", active: true);
        autoLua = ClassicCheck(ps2Profiles, "Automatic Lua", active: true);
        autoPs3 = ClassicCheck(ps2Profiles, "Automatic PS3 profile", active: true);
        compress = ClassicCheck(Bar(ps2Panel), "Compress PKG");
        ps2Card = AddClassicFile(ps2Panel, "Import PS2 memory card");
        classicLua = AddClassicFile(options, "Custom Lua configuration", extension: "lua");

        pspPanel = Bar(options);
        convertEboot = ClassicCheck(pspPanel, "Convert PSP EBOOT with local tool", active: true);

        var logBody = ExpandablePanel(page, "Build details", out classicDetails);
        classicLog = AddDetails(logBody, expand: false, height: 115);

        Connect(classicTitle, "changed", new Signal((_, _) => RefreshClassics()));
        Connect(classicId, "changed", new Signal((_, _) => RefreshClassics()));
        Connect(classicList, "selected-rows-changed", new Signal((_, _) => RefreshClassics()));
    }

    private nint ClassicCombo(nint parent, string title, string[] choices)
    {
        Pack(parent, Styled(Label(title), "section-title"));
        var combo = gtk_combo_box_text_new();
        foreach (var choice in choices)
            gtk_combo_box_text_append_text(combo, choice);
        gtk_combo_box_set_active(combo, 0);
        Pack(parent, combo);
        classicFields.Add(combo);
        return combo;
    }

    private nint ClassicCheck(nint parent, string title, bool active = false)
    {
        var check = gtk_check_button_new_with_label(title);
        gtk_toggle_button_set_active(check, active ? 1 : 0);
        Pack(parent, check);
        classicFields.Add(check);
        return check;
    }

    private nint ClassicEntry(nint parent, string title, string hint)
    {
        Pack(parent, Styled(Label(title), "section-title"));
        var entry = gtk_entry_new();
        gtk_entry_set_placeholder_text(entry, hint);
        gtk_entry_set_width_chars(entry, 11);
        Pack(parent, entry, expand: true);
        classicFields.Add(entry);
        return entry;
    }

    private FileChoice AddClassicFile(nint parent, string title, bool folder = false,
        string? extension = null, Action? changed = null)
    {
        var row = Bar(parent);
        NewColumn(row, title, 165, "section-title");
        var choice = new FileChoice(Label("Optional"));
        Pack(row, choice.Label, expand: true);
        ClassicButton(row, "Browse", () =>
        {
            if (Pick($"Choose {title.ToLowerInvariant()}", folder: folder, extension: extension).FirstOrDefault() is { } path)
            {
                choice.Path = path;
                changed?.Invoke();
                RefreshClassics();
            }
        });
        ClassicButton(row, "Clear", () =>
        {
            choice.Path = null;
            changed?.Invoke();
            RefreshClassics();
        });
        return choice;
    }

    private nint ClassicButton(nint parent, string title, Action run)
    {
        var button = gtk_button_new_with_label(title);
        Pack(parent, button);
        buttons.Add(button);
        Connect(button, "clicked", new Signal((_, _) =>
        {
            try { run(); }
            catch (Exception error) { ClassicFailure(title, error); }
        }));
        return button;
    }

    private void SaveClassicResources() => settings.SaveClassics(classicResources.Path, pspDecrypt.Path);

    private int SelectedClassicDisc()
    {
        var row = gtk_list_box_get_selected_row(classicList);
        return row == 0 ? -1 : gtk_list_box_row_get_index(row);
    }

    private void MoveClassicDisc(int direction)
    {
        int index = SelectedClassicDisc();
        int other = index + direction;
        if ((uint)index >= classicDiscs.Count || (uint)other >= classicDiscs.Count)
            return;
        (classicDiscs[index], classicDiscs[other]) = (classicDiscs[other], classicDiscs[index]);
        classicPackage = null;
        SetCell(classicStatus, "Disc order changed. Review the title and title ID.");
        RenderClassicDiscs(other);
    }

    private void RenderClassicDiscs(int selection)
    {
        renderingDiscs = true;
        try
        {
            while (gtk_list_box_get_row_at_index(classicList, 0) is var row && row != 0)
                gtk_widget_destroy(row);
            for (int i = 0; i < classicDiscs.Count; i++)
            {
                var disc = classicDiscs[i];
                var row = Styled(gtk_box_new(0, 8), "table-row");
                NewColumn(row, $"Disc {i + 1}", 42, "muted");
                var name = NewColumn(row, Path.GetFileName(disc.Path), -1, "value");
                gtk_widget_set_tooltip_text(name, disc.Path);
                NewColumn(row, disc.Serial.Length == 0 ? "—" : disc.Serial, 100, "identifier");
                var media = disc.AudioTracks > 0 ? $"{disc.AudioTracks} CDDA tracks" : "";
                if (media.Length > 0)
                    NewColumn(row, media, 99, "muted");
                gtk_container_add(classicList, row);
            }
            gtk_widget_show_all(classicList);
            if ((uint)selection < classicDiscs.Count)
                gtk_list_box_select_row(classicList, gtk_list_box_get_row_at_index(classicList, selection));
        }
        finally { renderingDiscs = false; }
        Refresh();
    }

    private async void AddClassicDiscs(string[] paths, Action? afterAdd = null)
    {
        if (busy || paths.Length == 0)
            return;
        var resources = classicResources.Path;
        bool lookup = gtk_toggle_button_get_active(useTitles) != 0;
        busy = true;
        SetCell(classicStatus, "Reading disc metadata…");
        Refresh();
        var results = await Task.Run(() =>
        {
            var inspected = new List<(string Source, ClassicDiscInfo? Disc, Exception? Failure)>();
            foreach (var source in paths)
            {
                try
                {
                    var disc = ClassicDisc.Inspect(source);
                    if (lookup && Directory.Exists(resources) && new ClassicResources(resources!).FindTitle(disc) is { } title)
                        disc = disc with { Title = title };
                    inspected.Add((source, disc, null));
                }
                catch (Exception error) { inspected.Add((source, null, error)); }
            }
            return inspected;
        }).ConfigureAwait(false);
        Post(() =>
        {
            busy = false;
            int added = 0, rejected = 0;
            foreach (var (source, disc, failure) in results)
            {
                if (failure is not null)
                {
                    RecordIssue("Inspect Classics disc", ErrorDetails.Describe(failure), source);
                    rejected++;
                    continue;
                }
                if (disc!.Platform != SelectedClassicPlatform && classicDiscs.Count > 0)
                {
                    RecordIssue("Add Classics disc", "Create one package per platform. Clear the current discs to switch.", source);
                    rejected++;
                    continue;
                }
                if (classicDiscs.Any(item => string.Equals(item.Path, disc.Path, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                    continue;
                if (classicDiscs.Count >= ClassicDisc.DiscLimit(disc.Platform))
                {
                    RecordIssue("Add Classics disc", $"This platform accepts up to {ClassicDisc.DiscLimit(disc.Platform)} discs.", source);
                    rejected++;
                    continue;
                }
                if (classicDiscs.Count == 0)
                {
                    gtk_entry_set_text(classicTitle, disc.Title);
                    gtk_entry_set_text(classicId, disc.Serial);
                }
                classicDiscs.Add(disc);
                added++;
            }
            if (added > 0)
            {
                classicPackage = null;
                if (!Directory.Exists(resources))
                    gtk_expander_set_expanded(classicSetup, 1);
            }
            RenderClassicDiscs(classicDiscs.Count - 1);
            if (added > 0)
                gtk_widget_grab_focus(classicTitle);
            SetCell(classicStatus, rejected > 0 ? $"Added {added}. Rejected {rejected}. See Diagnostics for details." :
                added > 0 ? "Review the disc order, title and output folder." : "These discs are already in the list.");
            Refresh();
            afterAdd?.Invoke();
        }, "Add Classics discs");
    }

    private void StartClassicsBuild()
    {
        if (busy || classicResources.Path is not { } resources || destination is not { } output)
            return;
        var request = new ClassicBuildRequest(SelectedClassicPlatform, classicDiscs.Select(disc => disc.Path).ToArray(),
            EntryText(classicTitle), EntryText(classicId), resources, output, new ClassicOptions
            {
                Icon = classicIcon.Path, Background = classicBackground.Path, TextConfig = classicTxt.Path,
                LuaConfig = classicLua.Path, MemoryCard = ps2Card.Path,
                ApplyLibCryptProfile = Checked(libCrypt), Ps1Scale = new[] { 1, 2, 4, 6 }[gtk_combo_box_get_active(ps1Scale)],
                SkipBootLogo = Checked(skipLogo), AnalogSticks = Checked(analog), Force60Hz = Checked(force60), GunCon = Checked(gunCon),
                Ps2Runtime = (Ps2Runtime)gtk_combo_box_get_active(ps2Runtime), Upscale = (Ps2Upscale)gtk_combo_box_get_active(upscale),
                Uprender2x2 = Checked(uprender), Display = (Ps2Display)gtk_combo_box_get_active(display),
                Multitap = (Ps2Multitap)gtk_combo_box_get_active(multitap), RestartOnDiscChange = Checked(restartDisc),
                FixGraphics = Checked(fixGraphics), ImproveSpeed = Checked(speed), DisableMtvu = Checked(disableMtvu),
                DisableInstantVif1 = Checked(disableVif), AutoTextConfig = Checked(autoText), AutoLuaConfig = Checked(autoLua),
                AutoPs3Config = Checked(autoPs3), WidescreenPatch = Checked(widescreen),
                CompressPackage = SelectedClassicPlatform == ClassicPlatform.Ps2 && Checked(compress),
                ConvertPspEboot = Checked(convertEboot), PspDecryptPath = pspDecrypt.Path
            });
        classicPackage = null;
        var cancellation = new CancellationTokenSource();
        classicCancellation = cancellation;
        busy = true;
        gtk_progress_bar_set_fraction(classicProgress, 0);
        gtk_text_buffer_set_text(classicLog, "", -1);
        SetCell(classicStatus, "Starting build…");
        Refresh();
        _ = RunClassicsBuild(request, cancellation);
    }

    private async Task RunClassicsBuild(ClassicBuildRequest request, CancellationTokenSource cancellation)
    {
        ClassicBuildResult? result = null;
        Exception? failure = null;
        bool cancelled = false;
        int previous = -1;
        string? phase = null;
        try
        {
            result = await new ClassicPackageBuilder().BuildAsync(request, update =>
            {
                if (update.Percent == previous && update.Phase == phase)
                    return;
                previous = update.Percent;
                phase = update.Phase;
                Post(() =>
                {
                    gtk_progress_bar_set_fraction(classicProgress, update.Percent / 100d);
                    if (!cancellation.IsCancellationRequested)
                        SetCell(classicStatus, $"{update.Percent}% · {update.Phase}");
                    gtk_text_buffer_set_text(classicLog, update.Message, -1);
                }, "Update Classics progress");
            }, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { cancelled = true; }
        catch (Exception error) { failure = error; }

        Post(() =>
        {
            busy = false;
            classicCancellation = null;
            cancellation.Dispose();
            if (result is not null)
            {
                classicPackage = result.PackagePath;
                SetCell(classicStatus, $"PKG validated · {Path.GetFileName(result.PackagePath)}");
                gtk_text_buffer_set_text(classicLog, string.Join('\n', result.Notes.Prepend(result.PackagePath)), -1);
            }
            else if (cancelled)
                SetCell(classicStatus, "Build cancelled.");
            else if (failure is not null)
                ClassicFailure($"Build {PlatformLabel(request.Platform)} package", failure, string.Join('\n', request.Discs));
            Refresh();
        }, "Finish Classics build");
    }

    private void ClassicFailure(string operation, Exception error, string? source = null)
    {
        var details = ErrorDetails.Describe(error);
        RecordIssue(operation, details, source);
        SetCell(classicStatus, $"{operation} failed. See Build details or Diagnostics.");
        gtk_text_buffer_set_text(classicLog, details, -1);
        gtk_expander_set_expanded(classicDetails, 1);
        RefreshClassics();
    }

    private static bool Checked(nint button) => gtk_toggle_button_get_active(button) != 0;

    private static string PlatformLabel(ClassicPlatform platform) => platform switch
    {
        ClassicPlatform.Ps1 => "PS1",
        ClassicPlatform.Ps2 => "PS2",
        _ => "PSP"
    };

    private void RefreshClassics()
    {
        if (classicStart == 0 || renderingDiscs)
            return;
        foreach (var field in classicFields)
            Enable(field, !busy);
        var platform = SelectedClassicPlatform;
        int selected = SelectedClassicDisc();
        Enable(discRemove, !busy && selected >= 0);
        Enable(discUp, !busy && selected > 0);
        Enable(discDown, !busy && selected >= 0 && selected < classicDiscs.Count - 1);
        string readiness = classicDiscs.Count == 0 ? "" :
            !Directory.Exists(classicResources.Path) ? "Select the emulator resources under Setup." :
            !Directory.Exists(destination) ? "Choose an output folder." :
            EntryText(classicTitle).Trim().Length == 0 || EntryText(classicId).Trim().Length == 0
                ? "Enter the package title and title ID." : "";
        Enable(classicStart, !busy && classicDiscs.Count > 0 && readiness.Length == 0);
        SetCell(classicReadyHint, readiness);
        gtk_widget_set_visible(classicReadyHint, !busy && readiness.Length > 0 ? 1 : 0);
        Enable(classicCancel, classicCancellation is { IsCancellationRequested: false });
        gtk_widget_set_visible(classicCancel, classicCancellation is not null ? 1 : 0);
        Enable(classicInspect, !busy && File.Exists(classicPackage));
        gtk_widget_set_visible(ps1Panel, platform == ClassicPlatform.Ps1 ? 1 : 0);
        gtk_widget_set_visible(ps2Panel, platform == ClassicPlatform.Ps2 ? 1 : 0);
        gtk_widget_set_visible(pspPanel, platform == ClassicPlatform.Psp ? 1 : 0);
        gtk_widget_set_visible(gtk_widget_get_parent(classicLua.Label), platform != ClassicPlatform.Psp ? 1 : 0);
        SetCell(classicSummary, classicDiscs.Count == 0 ? "PS1, PS2 and PSP" :
            $"{PlatformLabel(platform)}   ·   {classicDiscs.Count} of {ClassicDisc.DiscLimit(platform)}");
        bool loaded = classicDiscs.Count > 0;
        gtk_widget_set_visible(discEditor, loaded ? 1 : 0);
        gtk_widget_set_visible(classicOptions, loaded ? 1 : 0);
        gtk_widget_set_visible(discUp, classicDiscs.Count > 1 ? 1 : 0);
        gtk_widget_set_visible(discDown, classicDiscs.Count > 1 ? 1 : 0);
        gtk_widget_set_visible(classicStart, loaded && classicCancellation is null && activeBuild is null ? 1 : 0);
        gtk_widget_set_visible(classicInspect, classicPackage is null ? 0 : 1);
        gtk_widget_set_visible(classicStatus, loaded || gtk_expander_get_expanded(classicDetails) != 0 ? 1 : 0);
        gtk_widget_set_visible(classicDetails, classicCancellation is not null || classicPackage is not null || gtk_expander_get_expanded(classicDetails) != 0 ? 1 : 0);
        gtk_widget_set_visible(classicProgress, classicCancellation is null ? 0 : 1);
        SetCell(classicResources.Label, classicResources.Path ?? "Required before building");
        SetCell(pspDecrypt.Label, pspDecrypt.Path ?? "Optional · uses the tool in the resources folder when present");
        foreach (var asset in new[] { classicIcon, classicBackground, classicTxt, classicLua, ps2Card })
            SetCell(asset.Label, asset.Path ?? "Optional");
    }
}
