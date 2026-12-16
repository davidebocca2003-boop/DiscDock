using System.Diagnostics;
using System.Runtime.InteropServices;
using OrbisBatch.Core;
using OrbisBatch.Core.Classics;
using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private readonly List<Delegate> signals = [];
    private readonly List<BatchRow> jobs = [];
    private readonly List<QueueCells> queueCells = [];
    private readonly List<nint> buttons = [];
    private readonly BatchQueue queue = new(new OrbisBackend());
    private readonly OutputFolderSettings settings = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OrbisBatch"));
    private nint window, list, status, queueNotice, destinationLabel, details, emptyQueue, importPanel, persistenceNotice;
    private nint batchPanel, progressWidth, inspector, queueTable, activity, layout, footer;
    private bool compact, narrow;
    private nint generate, retry, root, basePkg, clearBase, remove, open, openProject, showPackage, cancelBuild, exportReport;
    private CancellationTokenSource? activeBuild;
    private sealed record QueueCells(nint Type, nint Title, nint ContentId, nint Stage, nint Progress, nint Percent, nint Result)
    {
        public QueuePresentation? Presentation { get; set; }
    }

    private sealed record QueuePresentation(string Type, string Title, string Id, string Phase, int Progress, JobStatus Status);

    private string? lastQueueDetails;
    private string? destination;
    private bool busy;
    private static string AppVersion => typeof(Program).Assembly.GetName().Version!.ToString(3);

    private static int Main(string[] args)
    {
        var version = AppVersion;
        if (args is ["--version"])
        {
            Console.WriteLine($"DiscDock {version}");
            return 0;
        }
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine($"DiscDock {version}\nUsage: discdock [dump folder, GP4, BIN, CUE, ISO or PKG ...]\n       discdock --version");
            return 0;
        }
        try
        {
            g_set_prgname("discdock");
            if (gtk_init_check(0, 0) == 0)
            {
                Console.Error.WriteLine("DiscDock could not connect to a graphical desktop session.");
                return 1;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"DiscDock could not load its GTK 3 system dependencies.\n{ErrorDetails.Describe(error)}");
            return 1;
        }
        gtk_window_set_default_icon_name("discdock");
        var app = new Program();
        app.BuildWindow();
        if (args is ["--smoke-test"])
            app.Post(gtk_main_quit);
        else if (args.Length > 0)
            app.Post(() => app.OpenInputs(args.Select(Path.GetFullPath).ToArray()), "Open startup inputs");
        gtk_main();
        g_object_unref(app.progressWidth);
        GC.KeepAlive(app);
        return 0;
    }

    private void BuildWindow()
    {
        InstallTheme();
        window = Styled(gtk_window_new(0), "orbis-shell");
        gtk_window_set_title(window, "DiscDock");
        gtk_window_set_default_size(window, 1160, 740);
        gtk_window_set_resizable(window, 1);
        gtk_window_maximize(window);
        var shell = gtk_box_new(1, 0);
        gtk_container_add(window, shell);
        var header = Styled(Bar(shell), "app-header");
        var logo = gdk_pixbuf_new_from_file_at_scale(Path.Combine(AppContext.BaseDirectory, "discdock.svg"), 38, 38, 1, 0);
        if (logo != 0)
        {
            Pack(header, gtk_image_new_from_pixbuf(logo));
            gtk_window_set_icon(window, logo);
            g_object_unref(logo);
        }
        Pack(header, Styled(gtk_label_new("DiscDock"), "app-title"));
        Pack(header, Styled(Label($"   /   Package workspace   ·   {AppVersion}"), "muted"), expand: true);
        activity = Styled(Label(""), "pill");
        gtk_widget_set_valign(activity, 3);
        Pack(header, activity);
        BuildDiagnostics(header, shell);
        persistenceNotice = Styled(Label(""), "warning");
        Pack(shell, persistenceNotice);
        queueNotice = Styled(Label(""), "queue-notice");
        Pack(shell, queueNotice);

        layout = gtk_box_new(0, 14);
        gtk_container_set_border_width(layout, 14);
        Scroll(shell, layout, expand: true);
        var builds = gtk_box_new(1, 12);
        Pack(layout, builds, expand: true);
        importPanel = Styled(Bar(builds), "import-panel");
        Pack(importPanel, gtk_image_new_from_icon_name("folder-download-symbolic", 3));
        var importText = gtk_box_new(1, 3);
        Pack(importText, Styled(Label("Drop folders or files anywhere"), "value"));
        Pack(importText, Styled(Label("PS4 dumps   ·   GP4   ·   BIN / CUE   ·   ISO   ·   PKG"), "muted"));
        Pack(importPanel, importText, expand: true);
        Button(importPanel, "Add Folders", () => OpenInputs(Pick("Choose dump folders", folder: true, multi: true)));
        Styled(Button(importPanel, "Add Files", () => OpenInputs(Pick("Choose projects, discs or packages",
            multi: true, extensions: ["gp4", "bin", "cue", "iso", "pkg"]))), "accent");

        var page = batchPanel = Panel(builds, expand: true, pad: true);
        var heading = Bar(page);
        Pack(heading, Styled(gtk_label_new("PS4 Batch"), "section-heading"));
        status = Styled(Label(""), "muted");
        Pack(heading, status, expand: true);
        exportReport = Button(heading, "Export Report", ExportReport);
        emptyQueue = Styled(gtk_box_new(1, 6), "empty-queue");
        gtk_widget_set_valign(emptyQueue, 3);
        Pack(emptyQueue, gtk_image_new_from_icon_name("view-list-symbolic", 5));
        Pack(emptyQueue, Styled(gtk_label_new("Your queue is empty"), "value"));
        Pack(emptyQueue, Styled(gtk_label_new("Add a dump folder or GP4 project to get started."), "muted"));
        Pack(page, emptyQueue, expand: true);
        queueTable = Panel(page, expand: true, spacing: 0);
        var columns = Styled(Bar(queueTable), "column-header");
        NewColumn(columns, "Type", 80, "column-title");
        NewColumn(columns, "Title  /  Content ID", -1, "column-title");
        progressWidth = gtk_size_group_new(1);
        gtk_size_group_add_widget(progressWidth, NewColumn(columns, "Stage  /  Progress", 146, "column-title"));
        NewColumn(columns, "Result", 90, "column-title");
        list = gtk_list_box_new();
        Scroll(queueTable, list, expand: true, height: 118);
        Connect(list, "selected-rows-changed", new Signal((_, _) => Refresh()));
        inspector = gtk_box_new(1, 5);
        Pack(page, inspector);
        queueDetails = gtk_box_new(1, 0);
        Pack(inspector, queueDetails);
        details = AddDetails(queueDetails, expand: false, height: 48);
        var corrections = Bar(inspector);
        root = Button(corrections, "Change GP4 Root", () =>
        {
            if (Selected() is { } job && Pick("Choose the GP4 source root", folder: true).FirstOrDefault() is { } path)
            {
                job.SetRoot(path);
                queue.Preview(job);
                if (job.ErrorDetails is { } problem)
                    RecordIssue("Check GP4 source root", problem, path);
                RefreshRows();
            }
        });
        basePkg = Button(corrections, "Select Base PKG", () =>
        {
            if (Selected() is { } job && Pick("Choose the base PKG", extension: "pkg").FirstOrDefault() is { } path)
            {
                job.SetBase(path);
                Refresh();
            }
        });
        clearBase = Button(corrections, "Clear Base", () => { Selected()?.SetBase(null); Refresh(); });
        remove = Button(corrections, "Remove Item", Remove);
        openProject = Button(corrections, "Show GP4 Folder", () => OpenFolder(Path.GetDirectoryName(Selected()!.Gp4Path!)));
        showPackage = Button(corrections, "Inspect PKG", () =>
        {
            if (Selected()?.PkgPath is { } path)
                OpenPackage(path);
        });

        footer = Styled(Bar(shell), "footer");
        var outputRow = gtk_box_new(0, 8);
        Pack(footer, outputRow, expand: true);
        // Both build paths publish to the same remembered destination.
        Pack(outputRow, Styled(gtk_label_new("Output"), "section-title"));
        destinationLabel = Label("");
        gtk_label_set_ellipsize(destinationLabel, 2);
        Pack(outputRow, destinationLabel, expand: true);
        Button(outputRow, "Choose Folder", ChooseOutput);
        open = Button(outputRow, "Open Folder", () => OpenFolder(destination));
        var actions = Bar(footer);
        retry = Button(actions, "Retry Failed", () => Start(retryFailed: true));
        generate = Styled(Button(actions, "Generate PKG", () => Start(retryFailed: false)), "suggested-action");
        cancelBuild = Button(actions, "Cancel Batch", () =>
        {
            activeBuild?.Cancel();
            Enable(cancelBuild, false);
            ShowQueueNotice("Stopping at the next safe point…");
        });
        BuildClassics(builds, actions);
        BuildTools(layout);
        Connect(window, "size-allocate", new AllocateSignal((_, allocation, _) =>
        {
            int width = Marshal.ReadInt32(allocation, 8);
            if (compact != (width < 1020))
            {
                compact = !compact;
                gtk_orientable_set_orientation(layout, compact ? 1 : 0);
                ArrangeInspector();
            }
            if (narrow != (width < 870))
            {
                narrow = !narrow;
                gtk_orientable_set_orientation(footer, narrow ? 1 : 0);
            }
        }));
        Connect(window, "delete-event", new CloseSignal((_, _, _) => busy ? 1 : 0));
        Connect(window, "destroy", new Signal((_, _) => gtk_main_quit()));
        gtk_drag_dest_set(window, 7, 0, 0, 2);
        gtk_drag_dest_add_uri_targets(window);
        Connect(window, "drag-data-received", new DropSignal(ReceiveDrop));
        Connect(window, "drag-motion", new DragMotionSignal((_, _, _, _, _, _) =>
        {
            if (!busy)
                Styled(importPanel, "drop-highlight");
            return 0;
        }));
        Connect(window, "drag-leave", new DragLeaveSignal((_, _, _, _) => ClearImportHighlight()));
        gtk_widget_show_all(window);
        gtk_widget_set_visible(diagnosticPanel, 0);
        gtk_widget_set_visible(persistenceNotice, 0);
        ShowQueueNotice();
        ApplySettings(() =>
        {
            var saved = settings.Read();
            destination = Directory.Exists(saved) ? saved : null;
            (classicResources.Path, pspDecrypt.Path) = settings.ReadClassics();
        });

        Refresh();
    }

    private void ChooseOutput()
    {
        if (Pick("Choose the output folder", folder: true, startFolder: destination).FirstOrDefault() is not { } path)
            return;
        destination = path;
        ShowQueueNotice();
        ApplySettings(() => settings.Save(path));
        Refresh();
    }

    private void ExportReport()
    {
        if (destination is not { } output)
            return;
        var report = BatchReport.Save(jobs, output, AppVersion);
        ShowQueueNotice($"Report saved: {Path.GetFileName(report)}");
    }

    private void ApplySettings(Action action)
    {
        string notice = "";
        try
        {
            action();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            notice = $"Could not load or save the output folder. {error.Message}";
            RecordIssue("Output folder settings", ErrorDetails.Describe(error), destination);
        }
        SetCell(persistenceNotice, notice);
        gtk_widget_set_visible(persistenceNotice, notice.Length > 0 ? 1 : 0);
    }

    private async void Add(string[] inputs, Action? afterAdd = null)
    {
        if (busy || inputs.Length == 0)
            return;
        busy = true;
        Refresh();
        ShowQueueNotice("Finding inputs…");
        IReadOnlyList<BatchRow> found = [];
        Exception? failure = null;
        try
        {
            found = await Task.Run(() =>
            {
                var discovered = BatchQueue.Discover(inputs);
                foreach (var job in discovered)
                    queue.Preview(job);
                return discovered;
            }).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; }

        Post(() =>
        {
            var added = 0;
            var known = jobs.Select(job => job.Source).ToHashSet(StringComparer.Ordinal);
            foreach (var job in found)
            {
                if (!known.Add(job.Source))
                    continue;
                jobs.Add(job);
                AddQueueRow();
                if (job.ErrorDetails is { } problem)
                    RecordIssue("Check input", problem, job.Source);
                added++;
            }
            if (added > 0)
                gtk_widget_show_all(list);
            busy = false;
            if (Selected() is null && jobs.Count > 0)
                gtk_list_box_select_row(list, gtk_list_box_get_row_at_index(list, 0));
            RefreshRows();
            if (failure is not null)
            {
                RecordIssue("Find inputs", ErrorDetails.Describe(failure), string.Join('\n', inputs));
                ShowQueueNotice(failure.Message);
            }
            else if (added == 0)
                ShowQueueNotice("All of these inputs are already queued.");
            else
                ShowQueueNotice();
            afterAdd?.Invoke();
        });
    }

    private void AddQueueRow()
    {
        var row = Styled(gtk_box_new(0, 8), "table-row");
        var type = NewColumn(row, "", 80, "muted");
        var identity = gtk_box_new(1, 2);
        Pack(row, identity, expand: true);
        var title = Styled(Label(""), "value");
        var contentId = Styled(Label(""), "identifier");
        Pack(identity, title);
        Pack(identity, contentId);
        var state = gtk_box_new(1, 1);
        gtk_size_group_add_widget(progressWidth, state);
        Pack(row, state);
        var stageLine = Bar(state);
        var stage = Label("");
        Pack(stageLine, stage, expand: true);
        var progress = gtk_progress_bar_new();
        gtk_widget_set_valign(progress, 3);
        Pack(state, progress);
        var percent = NewColumn(stageLine, "0%", 36, "identifier");
        gtk_label_set_xalign(percent, 1);
        var result = NewColumn(row, "", 90, "pill");
        gtk_widget_set_valign(result, 3);
        gtk_label_set_xalign(result, 0.5f);
        queueCells.Add(new(type, title, contentId, stage, progress, percent, result));
        gtk_container_add(list, row);
    }

    private void Remove()
    {
        var row = gtk_list_box_get_selected_row(list);
        if (row == 0)
            return;
        int index = gtk_list_box_row_get_index(row);
        jobs.RemoveAt(index);
        queueCells.RemoveAt(index);
        gtk_widget_destroy(row);
        if (jobs.Count > 0)
            gtk_list_box_select_row(list, gtk_list_box_get_row_at_index(list, Math.Min(index, jobs.Count - 1)));
        ShowQueueNotice();
        RefreshRows();
    }

    private void Start(bool retryFailed)
    {
        if (busy || destination is not { } output)
            return;
        var snapshot = jobs.ToArray();
        var cancellation = new CancellationTokenSource();
        activeBuild = cancellation;
        busy = true;
        ShowQueueNotice();
        Refresh();
        _ = Run();
        async Task Run()
        {
            Exception? error = null;
            var issues = new List<(string Phase, string Details, string Source)>();
            try
            {
                var timer = Stopwatch.StartNew();
                await queue.RunAsync(snapshot, output, retryFailed, row =>
                {
                    if (row.Status is JobStatus.Failed or JobStatus.Unsupported && row.ErrorDetails is { } detail)
                        issues.Add((row.Phase, detail, row.Source));
                    if (timer.ElapsedMilliseconds < 100)
                        return;
                    timer.Restart();
                    Post(RefreshRows);
                }, cancellation.Token);
            }
            catch (Exception ex) { error = ex; }
            Post(() =>
            {
                bool cancelled = cancellation.IsCancellationRequested;
                activeBuild = null;
                cancellation.Dispose();
                busy = false;
                RefreshRows();
                var operation = retryFailed ? "Retry Failed" : "Generate PKG";
                foreach (var issue in issues)
                    RecordIssue($"{operation} / {issue.Phase}", issue.Details, issue.Source);
                if (error is not null)
                    RecordIssue(operation, ErrorDetails.Describe(error), output);
                if (error is not null || cancelled)
                    ShowQueueNotice(error?.Message ?? "Batch stopped. Completed packages are ready and unfinished items can be resumed.");
                else if (jobs.Any(job => job.Status == JobStatus.Failed))
                {
                    int failed = jobs.FindIndex(job => job.Status == JobStatus.Failed);
                    var row = gtk_list_box_get_row_at_index(list, failed);
                    gtk_list_box_select_row(list, row);
                    gtk_widget_grab_focus(row);
                    ShowQueueNotice("Check the selected input. Use Retry Failed after correcting the source.");
                }
            });
        }
    }

    private void ReceiveDrop(nint widget, nint context, int x, int y, nint selection, uint info, uint time, nint data)
    {
        var uris = gtk_selection_data_get_uris(selection);
        var paths = new List<string>();
        bool accepted = false;
        try
        {
            if (!busy && uris != 0)
            {
                for (int i = 0; Marshal.ReadIntPtr(uris, i * IntPtr.Size) is var ptr && ptr != 0; i++)
                {
                    if (Uri.TryCreate(Marshal.PtrToStringUTF8(ptr), UriKind.Absolute, out var uri) && uri.IsFile)
                        paths.Add(uri.LocalPath);
                }
                OpenInputs(paths);
                accepted = paths.Count > 0;
            }
        }
        catch (Exception ex)
        {
            RecordIssue("Drop inputs", ErrorDetails.Describe(ex), string.Join('\n', paths));
            ShowQueueNotice(ex.Message);
        }
        finally
        {
            ClearImportHighlight();
            if (uris != 0)
                g_strfreev(uris);
            gtk_drag_finish(context, accepted ? 1 : 0, 0, time);
        }
    }

    private void OpenInputs(IReadOnlyCollection<string> paths)
    {
        if (busy || paths.Count == 0)
            return;
        var packages = paths.Where(path => !Directory.Exists(path) && IsPkg(path)).Distinct(StringComparer.Ordinal).ToArray();
        var classicInputs = paths.Where(path => !Directory.Exists(path) && ClassicDisc.IsImage(path)).ToArray();
        var creationInputs = paths.Except(packages, StringComparer.Ordinal).Except(classicInputs, StringComparer.Ordinal).ToArray();
        Action? inspect = packages.Length > 0 ? () => OpenPackage(packages[0], packages.Length - 1) : null;
        Action? next = classicInputs.Length > 0 ? () => AddClassicDiscs(classicInputs, inspect) : inspect;
        if (creationInputs.Length > 0)
        {
            Add(creationInputs, next);
        }
        else
            next?.Invoke();
    }

    private void ClearImportHighlight() =>
        gtk_style_context_remove_class(gtk_widget_get_style_context(importPanel), "drop-highlight");

    private BatchRow? Selected()
    {
        var row = gtk_list_box_get_selected_row(list);
        int index = row == 0 ? -1 : gtk_list_box_row_get_index(row);
        return (uint)index < jobs.Count ? jobs[index] : null;
    }

    private void RefreshRows()
    {
        for (int i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            var title = job.Metadata?.Title is { Length: > 0 } text ? text : Path.GetFileName(job.Source);
            var type = job.Metadata?.Kind switch { PackageKind.AddOn => "Data add-on", PackageKind.AddOnNoData => "Add-on", { } kind => kind.ToString(), _ => "—" };
            var cell = queueCells[i];
            bool needsReview = job.Status == JobStatus.Pending && job.ErrorDetails is not null;
            var display = new QueuePresentation(type, title, job.Metadata?.ContentId ?? "—",
                needsReview ? "Check input" : job.Phase, job.Progress, job.Status);
            if (cell.Presentation == display)
                continue;
            cell.Presentation = display;
            SetCell(cell.Type, display.Type);
            SetCell(cell.Title, display.Title);
            SetCell(cell.ContentId, display.Id);
            SetCell(cell.Stage, display.Phase);
            gtk_progress_bar_set_fraction(cell.Progress, Math.Clamp(display.Progress / 100d, 0, 1));
            SetCell(cell.Percent, $"{display.Progress}%");
            var (textResult, style) = display.Status switch
            {
                JobStatus.Complete => ("Validated", "success"),
                JobStatus.Running => ("Running", "working"),
                JobStatus.Failed => ("Failed", "failure"),
                JobStatus.Unsupported => ("Unsupported", "warning"),
                _ when needsReview => ("Review", "warning"),
                _ => ("Queued", "neutral")
            };
            SetPill(cell.Result, textResult, style);
        }
        Refresh();
    }

    private void Refresh()
    {
        var job = Selected();
        bool editable = job is { Status: JobStatus.Pending or JobStatus.Failed };
        foreach (var button in buttons)
            Enable(button, !busy);
        bool hasOutput = Directory.Exists(destination);
        bool hasFailures = jobs.Any(j => j.Status == JobStatus.Failed);
        bool pending = jobs.Any(j => j.Status == JobStatus.Pending);
        gtk_widget_set_visible(generate, activeBuild is null && classicCancellation is null &&
            (pending || jobs.Count == 0 && classicDiscs.Count == 0) ? 1 : 0);
        gtk_widget_set_visible(retry, !busy && hasFailures ? 1 : 0);
        gtk_widget_set_visible(exportReport, jobs.Count > 0 ? 1 : 0);
        gtk_widget_set_visible(inspector, job is null ? 0 : 1);
        gtk_widget_set_visible(queueTable, jobs.Count > 0 ? 1 : 0);
        ArrangeInspector();
        Enable(generate, !busy && hasOutput && pending);
        Enable(retry, !busy && hasOutput && hasFailures);
        Enable(exportReport, !busy && jobs.Count > 0 && hasOutput);
        Enable(root, !busy && editable && job!.IsProject);
        Enable(basePkg, !busy && editable && job!.Metadata?.Kind == PackageKind.Patch);
        Enable(clearBase, !busy && editable && job!.BaseOverride is not null);
        Enable(remove, !busy && job is not null);
        Enable(open, hasOutput);
        Enable(passcode, !busy);
        Enable(openProject, File.Exists(job?.Gp4Path));
        Enable(showPackage, !busy && File.Exists(job?.PkgPath));
        gtk_widget_set_visible(cancelBuild, activeBuild is not null ? 1 : 0);
        Enable(cancelBuild, activeBuild is { IsCancellationRequested: false });
        gtk_widget_set_visible(batchPanel, jobs.Count == 0 && classicDiscs.Count > 0 ? 0 : 1);
        gtk_widget_set_visible(emptyQueue, jobs.Count == 0 ? 1 : 0);
        gtk_widget_set_visible(root, editable && job!.IsProject ? 1 : 0);
        gtk_widget_set_visible(basePkg, editable && job!.Metadata?.Kind == PackageKind.Patch ? 1 : 0);
        gtk_widget_set_visible(clearBase, editable && job!.BaseOverride is not null ? 1 : 0);
        gtk_widget_set_visible(openProject, job?.Gp4Path is not null ? 1 : 0);
        gtk_widget_set_visible(showPackage, job?.PkgPath is not null ? 1 : 0);
        SetCell(destinationLabel, destination ?? "Choose a folder for validated packages");
        SetPill(activity, busy ? "Working" : "Idle", busy ? "working" : "success");
        SetCell(status, jobs.Count == 0 ? "Base, patch and data add-on" :
            string.Join("   ·   ", jobs.GroupBy(j => j.Status).OrderBy(g => g.Key)
                .Select(g => $"{g.Count()} {g.Key switch { JobStatus.Complete => "validated", JobStatus.Pending => "queued", _ => g.Key.ToString().ToLowerInvariant() }}")));
        var description = job is null ? "Select an item for details." : string.Join('\n', new[]
        {
            job.Message,
            $"Input: {job.Source}",
            job.RootOverride is { } sourceRoot ? $"Source root: {sourceRoot}" : null,
            job.BaseOverride is { } selectedBase ? $"Base PKG: {selectedBase}" : null,
            job.Gp4Path is { } projectPath ? $"Generated GP4: {projectPath}" : null,
            job.PkgPath is { } packagePath ? $"Output PKG: {packagePath}" : null
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (description != lastQueueDetails)
        {
            lastQueueDetails = description;
            gtk_text_buffer_set_text(details, description, -1);
        }
        RefreshUtilityButtons();
        ShowSelection(job, description);
        RefreshClassics();
    }

    private void ShowQueueNotice(string message = "")
    {
        SetCell(queueNotice, message);
        gtk_widget_set_visible(queueNotice, message.Length > 0 ? 1 : 0);
    }

    private string[] Pick(string title, bool folder = false, bool multi = false, string? extension = null,
        string? startFolder = null, string[]? extensions = null)
    {
        var dialog = gtk_file_chooser_native_new(title, window, folder ? 2 : 0, "Select", "Cancel");
        try
        {
            gtk_file_chooser_set_select_multiple(dialog, multi ? 1 : 0);
            if (startFolder is not null && Directory.Exists(startFolder))
                gtk_file_chooser_set_current_folder(dialog, startFolder);
            var supported = extensions ?? (extension is null ? [] : new[] { extension });
            if (!folder && supported.Length > 0)
            {
                var filter = gtk_file_filter_new();
                gtk_file_filter_set_name(filter, string.Join(", ", supported.Select(type => $"*.{type}")));
                foreach (var type in supported)
                {
                    gtk_file_filter_add_pattern(filter, $"*.{type}");
                    gtk_file_filter_add_pattern(filter, $"*.{type.ToUpperInvariant()}");
                }
                gtk_file_chooser_add_filter(dialog, filter);
            }
            if (gtk_native_dialog_run(dialog) != -3)
                return [];
            var list = gtk_file_chooser_get_filenames(dialog);
            var paths = new List<string>();
            try
            {
                for (var node = list; node != 0; node = Marshal.ReadIntPtr(node, IntPtr.Size))
                {
                    var path = Marshal.ReadIntPtr(node);
                    paths.Add(Marshal.PtrToStringUTF8(path)!);
                    g_free(path);
                }
            }
            finally { g_slist_free(list); }
            return paths.ToArray();
        }
        finally { g_object_unref(dialog); }
    }

    private async void OpenFolder(string? path)
    {
        if (path is null)
            return;
        try
        {
            if (!Directory.Exists(path))
                throw new DirectoryNotFoundException($"Folder is missing or inaccessible: {path}");
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false, RedirectStandardError = true };
            start.ArgumentList.Add(path);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start xdg-open.");
            var error = await child.StandardError.ReadToEndAsync().ConfigureAwait(false);
            await child.WaitForExitAsync().ConfigureAwait(false);
            if (child.ExitCode != 0)
                throw new IOException($"xdg-open exited with code {child.ExitCode}. {error.Trim()}");
        }
        catch (Exception error)
        {
            Post(() =>
            {
                RecordIssue("Open Folder", ErrorDetails.Describe(error), path);
                ShowQueueNotice("Open Folder failed. See Diagnostics for details.");
            }, "Open Folder");
        }
    }

    private nint Button(nint box, string name, Action action)
    {
        var button = gtk_button_new_with_label(name);
        Connect(button, "clicked", new Signal((_, _) =>
        {
            try { action(); }
            catch (Exception error)
            {
                RecordIssue(name, ErrorDetails.Describe(error));
                ShowQueueNotice(error.Message);
            }
        }));
        Pack(box, button);
        buttons.Add(button);
        return button;
    }

    private void Connect(nint widget, string name, Delegate callback)
    {
        signals.Add(callback);
        g_signal_connect_data(widget, name, Marshal.GetFunctionPointerForDelegate(callback), 0, 0, 0);
    }

    private static readonly IdleSignal OnIdle = data =>
    {
        var handle = GCHandle.FromIntPtr(data);
        var action = (Action)handle.Target!;
        handle.Free();
        action();
        return 0;
    };

    private void Post(Action action, string operation = "Update the desktop")
    {
        Action callback = () =>
        {
            try { action(); }
            catch (Exception error)
            {
                RecordIssue(operation, ErrorDetails.Describe(error));
                ShowQueueNotice(error.Message);
            }
        };
        g_idle_add(OnIdle, GCHandle.ToIntPtr(GCHandle.Alloc(callback)));
    }
    private static void Enable(nint button, bool enabled) => gtk_widget_set_sensitive(button, enabled ? 1 : 0);
    private static void Pack(nint box, nint element, bool expand = false) => gtk_box_pack_start(box, element, expand ? 1 : 0, 1, 0);
    private static nint Label(string text)
    {
        var label = gtk_label_new(text);
        gtk_label_set_xalign(label, 0);
        gtk_label_set_ellipsize(label, 3);
        return label;
    }

    private static nint Bar(nint parent)
    {
        var box = gtk_box_new(0, 8);
        Pack(parent, box);
        return box;
    }

    private static void Scroll(nint parent, nint child, bool expand = false, int height = -1)
    {
        var scroll = gtk_scrolled_window_new(0, 0);
        gtk_widget_set_size_request(scroll, -1, height);
        gtk_container_add(scroll, child);
        Pack(parent, scroll, expand);
    }
}
