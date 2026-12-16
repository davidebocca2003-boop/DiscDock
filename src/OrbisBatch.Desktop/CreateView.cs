using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OrbisBatch.Core;

namespace OrbisBatch.Desktop;

internal sealed class CreateView : UserControl
{
    private static readonly IBrush Surface = Brush.Parse("#151E2B");
    private static readonly IBrush Outline = Brush.Parse("#34455A");
    private static readonly IBrush Text = Brush.Parse("#ECF1F8");
    private static readonly IBrush Muted = Brush.Parse("#A7B7CD");
    private static readonly IBrush Accent = Brush.Parse("#85DCC2");
    private const string Columns = "100,1.3*,2*,1.1*,82,1.25*";
    private readonly ObservableCollection<RowView> rows = [];
    private readonly ListBox list = new() { Background = Brushes.Transparent };
    private readonly TextBlock outputLabel = Label("", muted: true);
    private readonly TextBlock summary = Label("0 items", muted: true);
    private readonly TextBlock notice = Label("");
    private readonly TextBox details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 108 };
    private readonly List<Button> controls = [];
    private readonly Button generate;
    private readonly Button retry;
    private readonly Button root;
    private readonly Button setBase;
    private readonly Button clearBase;
    private readonly Button remove;
    private readonly Button openFolder;
    private readonly Button openViewer;
    private readonly Button openProject;
    private readonly TextBlock empty = Label("The queue is empty.", muted: true);
    private string? outputDirectory;
    private string? viewer = Environment.GetEnvironmentVariable("PS4PKG_TOOL");
    private bool busy;

    internal CreateView()
    {
        if (OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(viewer))
            viewer = FindTool("PS4 PKG Tool");

        var browseOutput = ActionButton("Choose Output", async () =>
        {
            outputDirectory = await PickFolder("Choose the output folder") ?? outputDirectory;
        });
        var browseViewer = ActionButton("Set PS4PKGTool Location", async () =>
        {
            viewer = (await PickFiles("Select PS4 PKG Tool.exe", false, "*.exe")).FirstOrDefault() ?? viewer;
        });
        var addGp4 = ActionButton("Add GP4 Files", async () =>
            await AddAsync(await PickFiles("Select GP4 projects", true, "*.gp4")));
        var addFolders = ActionButton("Add Folders", async () =>
        {
            var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            var folders = await storage.OpenFolderPickerAsync(new() { Title = "Select dump folders", AllowMultiple = true });
            await AddAsync(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
        });

        generate = ActionButton("Generate PKG", () => RunAsync(false));
        generate.Background = Accent;
        generate.Foreground = Brush.Parse("#10261F");
        generate.FontWeight = FontWeight.SemiBold;
        retry = ActionButton("Retry Failed", () => RunAsync(true));
        root = ActionButton("Change GP4 Root", async () =>
        {
            var row = Selected?.Job;
            if (row is not null && await PickFolder("Choose the GP4 source root") is { } folder)
            {
                row.SetRoot(folder);
                await RunBusyAsync(() => Task.Run(() => new BatchQueue(new OrbisBackend()).Preview(row)));
                Selected?.Refresh();
            }
        });
        setBase = ActionButton("Select Base PKG", async () =>
        {
            var row = Selected?.Job;
            if (row is not null && (await PickFiles("Select the base PKG for this patch", false, "*.pkg"))
                .FirstOrDefault() is { } path)
                row.SetBase(path);
        });
        clearBase = CommandButton("Clear Base", () => Selected?.Job.SetBase(null));
        remove = CommandButton("Remove Item", () =>
        {
            if (Selected is { } selected)
                rows.Remove(selected);
        });
        openFolder = CommandButton("Open Output Folder", () =>
        {
            if (Directory.Exists(outputDirectory))
                Process.Start(new ProcessStartInfo(outputDirectory!) { UseShellExecute = true })?.Dispose();
        });
        openViewer = CommandButton("Open in PS4PKGTool", () =>
        {
            if (Selected?.Job.PkgPath is { } pkg && viewer is not null)
            {
                var info = new ProcessStartInfo(viewer) { UseShellExecute = false };
                info.ArgumentList.Add(pkg);
                Process.Start(info)?.Dispose();
            }
        });
        openProject = CommandButton("Open GP4 Folder", () =>
        {
            if (Selected?.Job.Gp4Path is { } gp4)
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(gp4)!) { UseShellExecute = true })?.Dispose();
        });

        var heading = Label("DiscDock");
        heading.FontSize = 35;
        heading.FontWeight = FontWeight.Bold;
        var subtitle = Label("Build PKGs from PS4 dumps and GP4 projects", muted: true);
        var drop = Card(new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Label("Drop folders and GP4 files here"), Buttons(addFolders, addGp4) }
        });
        drop.Padding = new Thickness(18);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            if (!busy && e.DataTransfer.TryGetFiles() is { } files)
                await GuardAsync(() => AddAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>()));
        });

        var settings = Card(new StackPanel
        {
            Spacing = 7,
            Children =
            {
                Buttons(browseOutput, outputLabel),
            }
        });
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 0) };
        string[] labels = ["Type", "Title", "Content ID", "Stage", "Progress", "Result"];
        for (var i = 0; i < labels.Length; i++)
        {
            var label = Label(labels[i], muted: true);
            Grid.SetColumn(label, i);
            header.Children.Add(label);
        }

        list.ItemsSource = rows;
        list.SelectionChanged += (_, _) => RefreshControls();
        list.ItemTemplate = new FuncDataTemplate<RowView>((_, _) =>
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(4) };
            string[] properties = [nameof(RowView.Kind), nameof(RowView.Title), nameof(RowView.ContentId),
                nameof(RowView.Phase), nameof(RowView.Progress), nameof(RowView.Status)];
            for (var i = 0; i < properties.Length; i++)
            {
                var label = Label("", muted: i is 2 or 4);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.Margin = new Thickness(0, 0, 10, 0);
                label.Bind(TextBlock.TextProperty, new Binding(properties[i]));
                Grid.SetColumn(label, i);
                grid.Children.Add(label);
            }
            return grid;
        });
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        var table = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
        table.Children.Add(header);
        var body = new Panel { Children = { list, empty } };
        Grid.SetRow(body, 1);
        table.Children.Add(body);

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto"), RowSpacing = 12,
            Background = Brush.Parse("#0B111B"), Margin = new Thickness(0)
        };
        var top = new StackPanel { Children = { heading, subtitle } };
        var inspector = new StackPanel
        {
            Spacing = 6,
            Children = { details, Buttons(root, setBase, clearBase, remove, openProject) }
        };
        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 5 };
        foreach (var control in new Control[] { generate, retry, openFolder, openViewer })
            toolbar.Children.Add(control);
        if (OperatingSystem.IsWindows())
            toolbar.Children.Add(browseViewer);
        var footer = new StackPanel { Spacing = 5, Children = { toolbar, summary, notice } };
        Control[] sections = [top, drop, settings, Card(table), inspector, footer];
        for (int i = 0; i < sections.Length; i++)
        {
            Grid.SetRow(sections[i], i);
            layout.Children.Add(sections[i]);
        }
        Content = new Border { Background = layout.Background, Padding = new Thickness(22, 12), Child = layout };
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
                window.Closing += (_, e) => { if (busy) e.Cancel = true; };
        };
        RefreshControls();
    }

    private RowView? Selected => list.SelectedItem as RowView;

    private async Task AddAsync(IEnumerable<string> paths)
    {
        if (busy)
            return;
        var inputs = paths.ToArray();
        if (inputs.Length == 0)
            return;
        var duplicates = 0;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        await RunBusyAsync(async () =>
        {
            var jobs = await Task.Run(() =>
            {
                var discovered = BatchQueue.Discover(inputs);
                var queue = new BatchQueue(new OrbisBackend());
                foreach (var job in discovered)
                    queue.Preview(job);
                return discovered;
            });
            foreach (var job in jobs)
            {
                if (rows.Any(r => comparer.Equals(r.Job.Source, job.Source)))
                    duplicates++;
                else
                    rows.Add(new RowView(job));
            }
            if (Selected is null && rows.Count > 0)
                list.SelectedIndex = 0;
            notice.Text = duplicates == 0 ? "" : $"Sources already queued: {duplicates}.";
        });
    }

    private async Task RunAsync(bool failed)
    {
        if (outputDirectory is not { } output)
            return;
        var jobs = rows.Select(r => r.Job).ToArray();
        var byJob = rows.ToDictionary(r => r.Job);
        var queue = new BatchQueue(new OrbisBackend());
        await RunBusyAsync(() => queue.RunAsync(jobs, output, failed, row =>
            Dispatcher.UIThread.Post(() =>
            {
                byJob[row].Refresh();
                RefreshControls();
            })));
        foreach (var row in rows)
            row.Refresh();
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        notice.Text = "";
        RefreshControls();
        try { await action(); }
        finally
        {
            busy = false;
            RefreshControls();
        }
    }

    private void RefreshControls()
    {
        var job = Selected?.Job;
        foreach (var button in controls)
            button.IsEnabled = !busy;
        generate.IsEnabled = !busy && outputDirectory is not null && rows.Any(r => r.Job.Status == JobStatus.Pending);
        retry.IsEnabled = !busy && outputDirectory is not null && rows.Any(r => r.Job.Status == JobStatus.Failed);
        root.IsEnabled = !busy && job is { IsProject: true, Status: JobStatus.Pending or JobStatus.Failed };
        setBase.IsEnabled = !busy && job?.Metadata?.Kind == PackageKind.Patch &&
            job?.Status is JobStatus.Pending or JobStatus.Failed;
        clearBase.IsEnabled = setBase.IsEnabled && job?.BaseOverride is not null;
        remove.IsEnabled = !busy && job is not null;
        openFolder.IsEnabled = Directory.Exists(outputDirectory);
        openViewer.IsVisible = OperatingSystem.IsWindows() && File.Exists(viewer);
        openViewer.IsEnabled = openViewer.IsVisible && File.Exists(job?.PkgPath);
        openProject.IsEnabled = File.Exists(job?.Gp4Path);
        empty.IsVisible = rows.Count == 0;
        outputLabel.Text = outputDirectory ?? "Choose an output folder.";
        summary.Text = $"{rows.Count} items    ·    {rows.Count(r => r.Job.Status == JobStatus.Complete)} completed    ·    " +
            $"{rows.Count(r => r.Job.Status == JobStatus.Failed)} failed    ·    {rows.Count(r => r.Job.Status == JobStatus.Unsupported)} unsupported";
        string?[] lines = job is null ? [] :
        [
            job.Source, job.RootOverride is null ? null : $"Root: {job.RootOverride}",
            job.BaseOverride is null ? null : $"Base: {job.BaseOverride}", job.Message,
            job.BuildSucceeded ? $"Build succeeded · structural validation {(job.StructureValidated ? "passed" : "pending or failed")}" : null,
            job.PkgPath, job.Gp4Path
        ];
        var description = string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrWhiteSpace(l)));
        if (details.Text != description)
            details.Text = description;
        details.Watermark = "Select an item to see its paths and result.";
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { notice.Text = error.Message; }
        RefreshControls();
    }

    private Button ActionButton(string title, Func<Task> action)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 8) };
        controls.Add(button);
        button.Click += async (_, _) => await GuardAsync(action);
        return button;
    }

    private Button CommandButton(string title, Action action) =>
        ActionButton(title, () => { action(); return Task.CompletedTask; });

    private async Task<string?> PickFolder(string title)
    {
        var result = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = title });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string[]> PickFiles(string title, bool multi, params string[] patterns)
    {
        var result = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = title,
            AllowMultiple = multi,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = patterns }, FilePickerFileTypes.All]
        });
        return result.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
    }

    private static string? FindTool(string executable)
    {
        string filename = executable + (OperatingSystem.IsWindows() ? ".exe" : "");
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Prepend(AppContext.BaseDirectory).Where(p => Path.IsPathFullyQualified(p));
        return paths.Select(p => Path.Combine(p, filename)).FirstOrDefault(File.Exists);
    }

    private static Border Card(Control child) => new()
    {
        Background = Surface, BorderBrush = Outline, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = child
    };

    private static TextBlock Label(string text, bool muted = false) => new()
    {
        Text = text, Foreground = muted ? Muted : Text, VerticalAlignment = VerticalAlignment.Center
    };

    private static WrapPanel Buttons(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 7, LineSpacing = 5 };
        foreach (var control in controls)
            panel.Children.Add(control);
        return panel;
    }

    private sealed class RowView(BatchRow job) : INotifyPropertyChanged
    {
        public BatchRow Job { get; } = job;
        public string Kind => Job.Metadata?.Kind switch
        {
            PackageKind.Base => "Base", PackageKind.Patch => "Patch", PackageKind.AddOn => "Add-on with data",
            PackageKind.AddOnNoData => "Add-on", _ => "—"
        };
        public string Title => Job.Metadata?.Title is { Length: > 0 } title ? title : Path.GetFileName(Job.Source);
        public string ContentId => Job.Metadata?.ContentId ?? "—";
        public string Phase => Job.Phase;
        public string Progress => Job.Status == JobStatus.Pending ? "—" : $"{Job.Progress}%";
        public string Status => Job.Status switch
        {
            JobStatus.Complete => "PKG validated",
            JobStatus.Failed => "Failed",
            JobStatus.Unsupported => "Unsupported",
            JobStatus.Running => "Running",
            _ => "Queued"
        };
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
