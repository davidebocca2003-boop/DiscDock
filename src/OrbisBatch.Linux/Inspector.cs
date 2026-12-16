using System.Diagnostics;
using System.Runtime.InteropServices;
using OrbisBatch.Core;
using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private readonly List<nint> utilityButtons = [];
    private readonly List<nint> packageButtons = [];
    private nint toolkitStatus, toolkitDetails, passcode, packageLabel;
    private nint inspectorPanel, toolsHeading, inspectionActions, packageExpander, assetExpander, closeResult, queueDetails, metadataLabel;
    private bool showingTool;
    private string? lastPreview;
    private string? openedPackage;

    private static nint ActionRow(nint parent)
    {
        var row = Bar(parent);
        gtk_box_set_homogeneous(row, 1);
        return row;
    }

    private void BuildTools(nint parent)
    {
        var tools = inspectorPanel = Panel(parent, pad: true);
        gtk_widget_set_size_request(tools, 376, -1);
        var source = Bar(tools);
        metadataLabel = Styled(Label("Inspector"), "section-heading");
        Pack(source, metadataLabel, expand: true);
        closeResult = UtilityButton(source, "Close", () =>
        {
            openedPackage = null;
            showingTool = false;
            lastPreview = null;
            gtk_expander_set_expanded(assetExpander, 1);
            Refresh();
        });
        gtk_widget_set_tooltip_text(closeResult, "Close the tool result and follow the selected input");
        toolsHeading = UtilityButton(source, "Open PKG", () =>
        {
            if (Pick("Choose a PKG", extension: "pkg", startFolder: destination).FirstOrDefault() is { } path)
                OpenPackage(path);
        });
        packageLabel = Styled(Label("Open or drop a PKG to inspect it."), "value");
        Pack(tools, packageLabel);

        var toolCredentials = Bar(tools);
        Pack(toolCredentials, Label("PKG passcode"));
        passcode = gtk_entry_new();
        ConfigurePasscode(toolCredentials, passcode);

        inspectionActions = gtk_box_new(1, 6);
        Pack(tools, inspectionActions);
        var inspectActions = ActionRow(inspectionActions);
        PackageButton(inspectActions, "View SFO", () =>
            RunPackageAction("View SFO", (pkg, code, _) => PackageTools.Describe(pkg, code, false)));
        PackageButton(inspectActions, "Browse Files", BrowsePackage);
        inspectActions = ActionRow(inspectionActions);
        PackageButton(inspectActions, "Validate", () => RunPackageAction("Validate PKG", PackageTools.Validate));
        PackageButton(inspectActions, "Verify Digests", () =>
            RunPackageAction("Verify Digests", (pkg, code, _) => PackageTools.Verify(pkg, code)));
        inspectActions = ActionRow(inspectionActions);
        PackageButton(inspectActions, "Extract All", () => ExtractPackage(openedPackage!, EntryText(passcode)));

        PackageButton(inspectActions, "Open Folder", () => OpenFolder(Path.GetDirectoryName(openedPackage!)));

        toolkitStatus = Styled(Label("Open a package to see its metadata."), "muted");
        Pack(tools, toolkitStatus);
        toolkitDetails = AddDetails(Panel(tools, expand: true, pad: true), expand: true, height: 152);
        var packagePanel = ExpandablePanel(tools, "Package operations", out packageExpander);
        var fileActions = ActionRow(packagePanel);
        PackageButton(fileActions, "Rename PKG", RenamePackage);
        PackageButton(fileActions, "Check Official Update", () => RunPackageAction("Check Official Update", (pkg, code, _) =>
        {
            var titleId = PackageTools.Inspect(pkg, code).TitleId;
            return titleId.Length > 0 ? PackageTools.CheckOfficialUpdate(titleId) : "This PKG has no Title ID.";
        }));

        var packages = ActionRow(packagePanel);
        PackageButton(packages, "Rebuild PKG", () =>
        {
            var input = openedPackage!;
            if (ChooseToolsOutput("Choose the rebuilt PKG destination") is { } output)
            {
                var code = EntryText(passcode);
                RunToolAsync("Rebuild PKG", async () => $"Rebuilt and validated PKG\n{await PackageTools.RebuildAsync(input, code, output, ReportToolProgress)}", source: input);
            }
        });
        PackageButton(packages, "Export PFSC Profile", () =>
        {
            var input = openedPackage!;
            if (ChooseToolsOutput("Choose the profile destination") is { } output)
            {
                var code = EntryText(passcode);
                RunTool("Export PFSC Profile", () => PackageTools.Profile(input, code, output), source: input);
            }
        });
        var assetsPanel = ExpandablePanel(tools, "Tools  ·  Merge, metadata and media", out assetExpander);
        gtk_expander_set_expanded(assetExpander, 1);
        var extra = ActionRow(assetsPanel);
        UtilityButton(extra, "Merge Base + Patch", MergePackages);
        var assets = ActionRow(assetsPanel);
        UtilityButton(assets, "Inspect SFO / TRP", () =>
        {
            if (Pick("Choose a PARAM.SFO or TRP file").FirstOrDefault() is { } path)
                RunTool("Inspect SFO / TRP", () => PackageTools.InspectAsset(path), source: path);
        });
        UtilityButton(assets, "Convert AT9 to WAV", () =>
        {
            var input = Pick("Choose an ATRAC9 audio file").FirstOrDefault();
            if (input is not null && ChooseToolsOutput("Choose the WAV destination") is { } output)
                RunTool("Convert AT9 to WAV", () => $"WAV saved to\n{PackageTools.ConvertAudio(input, output)}", source: input);
        });
        var metadata = ActionRow(assetsPanel);
        UtilityButton(metadata, "Edit SFO Text", EditSfo);
        UtilityButton(metadata, "Pack TRP", () =>
        {
            var files = Pick("Choose files for the trophy archive", multi: true);
            if (files.Length > 0 && ChooseToolsOutput("Choose the TRP destination") is { } output)
                RunTool("Pack TRP", () => $"TRP saved to\n{PackageTools.PackTrophies(files, output)}", source: string.Join('\n', files));
        });
        UtilityButton(extra, "Unpack TRP", () =>
        {
            var input = Pick("Choose a trophy archive").FirstOrDefault();
            if (input is not null && ChooseToolsOutput("Choose the trophy extraction destination") is { } output)
                RunTool("Unpack TRP", () => $"Trophies extracted to\n{PackageTools.UnpackTrophies(input, output)}", source: input);
        });
    }

    private static void ConfigurePasscode(nint row, nint field)
    {
        gtk_entry_set_placeholder_text(field, "Default if empty");
        gtk_entry_set_visibility(field, 0);
        gtk_entry_set_width_chars(field, 10);
        Pack(row, field, expand: true);
    }

    private void EditSfo()
    {
        var input = Pick("Choose a PARAM.SFO file").FirstOrDefault();
        if (input is null || AskText("Edit SFO text", "Field name, for example TITLE", "Next") is not { Length: > 0 } key)
            return;
        var value = AskText("Edit SFO text", $"New value for {key}", "Next");
        if (value is not null && ChooseToolsOutput("Choose the edited SFO destination") is { } output)
            RunTool("Edit SFO Text", () => $"Edited SFO saved to\n{PackageTools.EditSfoText(input, key, value, output)}", source: input);
    }

    private static nint AddDetails(nint page, bool expand, int height = -1)
    {
        var text = gtk_text_view_new();
        gtk_text_view_set_editable(text, 0);
        gtk_text_view_set_wrap_mode(text, 3);
        Scroll(page, text, expand, height);
        return gtk_text_view_get_buffer(text);
    }

    private void OpenPackage(string path, int otherPackages = 0)
    {
        gtk_expander_set_expanded(assetExpander, 0);
        openedPackage = path;
        UpdatePackageLabel();
        gtk_widget_grab_focus(toolsHeading);
        RunPackageAction("Open PKG", (pkg, code, _) =>
        {
            var description = PackageTools.Describe(pkg, code, false);
            return otherPackages == 0 ? description :
                $"The inspector opens one PKG at a time. Use Open PKG to choose another file.\n\n{description}";
        });
    }

    private void UpdatePackageLabel()
    {
        gtk_label_set_text(packageLabel, Path.GetFileName(openedPackage!));
        gtk_widget_set_tooltip_text(packageLabel, openedPackage);
    }

    private void RenamePackage()
    {
        var path = openedPackage!;
        var name = AskText("Rename PKG", Path.GetFileName(path), "Rename");
        if (string.IsNullOrWhiteSpace(name))
            return;

        string? renamed = null;
        RunTool("Rename PKG", () =>
        {
            renamed = PackageTools.Rename(path, name);
            return $"Renamed PKG\n{renamed}";
        }, () =>
        {
            openedPackage = renamed;
            UpdatePackageLabel();
        }, path);
    }

    private static string DisplaySize(long size) => size switch
    {
        >= 1L << 30 => $"{size / (double)(1L << 30):0.0} GiB",
        >= 1L << 20 => $"{size / (double)(1L << 20):0.0} MiB",
        _ => $"{size / 1024d:0.0} KiB"
    };

    private void RunPackageAction(string operation, Func<string, string, Action<string>, string> action)
    {
        var path = openedPackage!;
        var code = EntryText(passcode);
        RunTool(operation, () => action(path, code, ReportToolProgress), source: path);
    }

    private void ExtractPackage(string path, string code, string? entry = null)
    {
        if (ChooseToolsOutput("Choose the extraction destination") is { } output)
            RunTool(entry is null ? "Extract All" : $"Extract {entry}",
                () => $"Extracted to\n{PackageTools.Extract(path, code, output, entry, ReportToolProgress)}", source: path);
    }

    private void BrowsePackage()
    {
        var path = openedPackage!;
        var code = EntryText(passcode);
        PackageDirectory? directory = null;
        RunTool("Browse Files", () =>
        {
            directory = PackageTools.Browse(path, code);
            return $"{directory.Entries.Count:N0} files in {Path.GetFileName(path)}.";
        }, () =>
        {
            if (ChoosePackageEntry(path, directory!) is { } action)
            {
                if (action.Preview)
                    Post(() => RunTool($"Preview {action.Path}", () => PackageTools.Preview(path, code, action.Path), source: path));
                else
                    Post(() => ExtractPackage(path, code, action.Path));
            }
        }, path);
    }

    private void MergePackages()
    {
        var baseFile = Pick("Choose the base game PKG").FirstOrDefault();
        if (baseFile is null)
            return;
        var patchFile = Pick("Choose the matching patch PKG").FirstOrDefault();
        if (patchFile is null || ChooseToolsOutput("Choose the merged PKG destination") is not { } output)
            return;
        var code = EntryText(passcode);
        RunTool("Merge Base + Patch", () => $"Merged and validated PKG\n{PackageTools.Merge(baseFile, patchFile, code, code, output, ReportToolProgress)}",
            source: $"{baseFile}\n{patchFile}");
    }

    private Stopwatch? progressTimer;
    private void ReportToolProgress(string message)
    {
        if (progressTimer is null || progressTimer.ElapsedMilliseconds < 150)
            return;
        progressTimer.Restart();
        Post(() => gtk_label_set_text(toolkitStatus, message));
    }

    private void RunTool(string operation, Func<string> work, Action? success = null, string? source = null) =>
        RunToolAsync(operation, () => Task.FromResult(work()), success, source);

    private async void RunToolAsync(string operation, Func<Task<string>> work, Action? success = null, string? source = null)
    {
        if (busy)
            return;
        showingTool = true;
        gtk_text_buffer_set_text(toolkitDetails, "", -1);
        busy = true;
        progressTimer = Stopwatch.StartNew();
        gtk_label_set_text(toolkitStatus, "Working…");
        Refresh();
        string result;
        Exception? failure = null;
        try
        {
            result = await Task.Run(work).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            result = error.Message;
            failure = error;
        }
        Post(() =>
        {
            busy = false;
            gtk_text_buffer_set_text(toolkitDetails, result, -1);
            SetCell(toolkitStatus, failure is null ? "Operation finished" : $"{operation} failed. See Diagnostics for details.");
            Refresh();
            if (failure is null)
                success?.Invoke();
            else
                RecordIssue(operation, ErrorDetails.Describe(failure), source);
        }, operation);
    }

    private string? ChooseToolsOutput(string title) => Pick(title, folder: true, startFolder: destination).FirstOrDefault();

    private string? AskText(string title, string prompt, string accept = "Extract")
    {
        var dialog = Styled(gtk_dialog_new(), "orbis-shell");
        gtk_window_set_title(dialog, title);
        gtk_window_set_transient_for(dialog, window);
        gtk_window_set_default_size(dialog, 480, 90);
        gtk_dialog_add_button(dialog, "Cancel", -6);
        gtk_dialog_add_button(dialog, accept, -3);
        var entry = gtk_entry_new();
        gtk_entry_set_placeholder_text(entry, prompt);
        Pack(gtk_dialog_get_content_area(dialog), entry);
        gtk_widget_show_all(dialog);
        try { return gtk_dialog_run(dialog) == -3 ? EntryText(entry) : null; }
        finally { gtk_widget_destroy(dialog); }
    }

    private nint UtilityButton(nint bar, string label, Action action)
    {
        var button = gtk_button_new_with_label(label);
        Connect(button, "clicked", new Signal((_, _) =>
        {
            if (busy)
                return;
            try { action(); }
            catch (Exception error)
            {
                RecordIssue(label, ErrorDetails.Describe(error));
                SetCell(toolkitStatus, error.Message);
            }
        }));
        Pack(bar, button);
        utilityButtons.Add(button);
        return button;
    }

    private void PackageButton(nint row, string label, Action action) =>
        packageButtons.Add(UtilityButton(row, label, action));

    private void ArrangeInspector()
    {
        gtk_box_reorder_child(layout, inspectorPanel, compact && showingTool ? 0 : 1);
        gtk_widget_set_visible(queueDetails, showingTool || compact ? 1 : 0);
    }

    private void ShowSelection(BatchRow? job, string description)
    {
        bool pkg = openedPackage is not null;
        gtk_widget_set_visible(closeResult, showingTool ? 1 : 0);
        gtk_widget_set_visible(packageLabel, pkg ? 1 : 0);
        gtk_widget_set_visible(inspectionActions, pkg ? 1 : 0);
        gtk_widget_set_visible(packageExpander, pkg ? 1 : 0);
        SetCell(metadataLabel, pkg ? "PKG Inspector" : showingTool ? "Tool result" : job is null ? "Inspector" : "Selected input");
        if (showingTool)
            return;
        string preview;
        if (job is null && classicDiscs.Count > 0)
        {
            SetCell(toolkitStatus, "Classics disc order");
            preview = string.Join("\n\n", classicDiscs.Select((disc, index) =>
                $"Disc {index + 1}   ·   {PlatformLabel(disc.Platform)}   ·   {disc.Serial}\n{disc.Path}"));
        }
        else if (job is null)
        {
            SetCell(toolkitStatus, "Drop a PKG here to inspect it.");
            preview = "PS4 packages\nBrowse files, verify digests, extract or rebuild an existing PKG.\n\nClassics\nAdd discs for one game and choose the emulator resources under Setup.\n\nBatch output\nSelect a folder outside the source dumps. Completed packages are checked before publication.";
        }
        else
        {
            var info = job.Metadata;
            SetCell(toolkitStatus, info?.Title is { Length: > 0 } title ? title : Path.GetFileName(job.Source));
            preview = info is null ? description :
                $"{info.TitleId}   ·   {info.Kind}   ·   {info.AppVersion}\n{info.ContentId}\n\n{description}";
        }
        if (lastPreview != preview)
        {
            gtk_text_buffer_set_text(toolkitDetails, preview, -1);
            lastPreview = preview;
        }
    }

    private void RefreshUtilityButtons()
    {
        foreach (var button in utilityButtons)
            Enable(button, !busy);
        foreach (var button in packageButtons)
            Enable(button, !busy && openedPackage is not null);
    }

    private static bool IsPkg(string file) => Path.GetExtension(file).Equals(".pkg", StringComparison.OrdinalIgnoreCase);
    private static string EntryText(nint field) => Marshal.PtrToStringUTF8(gtk_entry_get_text(field)) ?? "";
}
