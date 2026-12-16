using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private const int DiagnosticCapacity = 100;
    private readonly Queue<string> diagnosticEntries = new();
    private bool diagnosticsOpen;
    private nint diagnosticPanel, diagnosticButton, diagnosticBuffer, diagnosticStatus, copyDiagnostics;
    private string diagnosticText = "";

    private void BuildDiagnostics(nint header, nint shell)
    {
        diagnosticButton = gtk_button_new_with_label("Diagnostics");
        Pack(header, diagnosticButton);
        diagnosticPanel = Styled(gtk_box_new(1, 5), "panel-pad");
        Pack(shell, diagnosticPanel);
        Connect(diagnosticButton, "clicked", new Signal((_, _) =>
        {
            diagnosticsOpen = !diagnosticsOpen;
            gtk_widget_set_visible(diagnosticPanel, diagnosticsOpen ? 1 : 0);
            UpdateDiagnosticButton();
        }));
        var actions = Bar(diagnosticPanel);
        copyDiagnostics = gtk_button_new_with_label("Copy Diagnostics");
        Pack(actions, copyDiagnostics);
        Enable(copyDiagnostics, false);
        diagnosticStatus = Styled(Label("No issues reported in this session."), "muted");
        Pack(actions, diagnosticStatus, expand: true);
        diagnosticBuffer = AddDetails(diagnosticPanel, expand: false, height: 104);
        Connect(copyDiagnostics, "clicked", new Signal((_, _) =>
        {
            var clipboard = gtk_clipboard_get(gdk_atom_intern_static_string("CLIPBOARD"));
            if (clipboard == 0)
            {
                RecordIssue("Copy Diagnostics", "The desktop clipboard is unavailable.");
                return;
            }
            gtk_clipboard_set_text(clipboard, diagnosticText, -1);
            SetCell(diagnosticStatus, "Copied to the clipboard.");
        }));
    }

    private void UpdateDiagnosticButton()
    {
        var count = diagnosticEntries.Count;
        var title = diagnosticsOpen ? "Hide Diagnostics" : "Diagnostics";
        gtk_button_set_label(diagnosticButton, count == 0 ? title : $"{title}  ·  {count}");
        if (count > 0)
            Styled(diagnosticButton, "has-issues");
    }

    private void RecordIssue(string operation, string detail, string? source = null)
    {
        if (diagnosticEntries.Count == DiagnosticCapacity)
            diagnosticEntries.Dequeue();
        var entry = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {operation}";
        if (!string.IsNullOrEmpty(source))
            entry += $"\nPath: {source}";
        diagnosticEntries.Enqueue($"{entry}\n{detail}");
        diagnosticText = $"DiscDock {AppVersion}\n\n" + string.Join("\n\n", diagnosticEntries.Reverse());
        gtk_text_buffer_set_text(diagnosticBuffer, diagnosticText, -1);
        SetCell(diagnosticStatus, $"Issues in this session: {diagnosticEntries.Count}");
        Enable(copyDiagnostics, true);
        UpdateDiagnosticButton();
    }
}
