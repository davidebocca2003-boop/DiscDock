using System.Runtime.InteropServices;
using OrbisBatch.Core;
using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private sealed record EntryAction(string Path, bool Preview);

    private EntryAction? ChoosePackageEntry(string path, PackageDirectory directory)
    {
        const int pageSize = 100;
        var dialog = Styled(gtk_dialog_new(), "orbis-shell");
        gtk_window_set_title(dialog, Path.GetFileName(path));
        gtk_window_set_transient_for(dialog, window);
        gtk_window_set_default_size(dialog, 820, 540);
        gtk_dialog_add_button(dialog, "Close", -6);
        gtk_dialog_add_button(dialog, "Preview Text", -5);
        Styled(gtk_dialog_add_button(dialog, "Extract Selected", -3), "suggested-action");
        var page = gtk_box_new(1, 8);
        gtk_container_set_border_width(page, 16);
        Pack(gtk_dialog_get_content_area(dialog), page, expand: true);
        PageHeader(page, "Package files");
        if (directory.Warning is { Length: > 0 } warning)
            Pack(page, Styled(Label($"Image0: {warning}"), "warning"));
        var entrySearch = gtk_search_entry_new();
        gtk_entry_set_placeholder_text(entrySearch, "Search file paths");
        Pack(page, entrySearch);
        var listing = Panel(page, expand: true, spacing: 0);
        var columns = Styled(Bar(listing), "column-header");
        NewColumn(columns, "Path", -1, "column-title");
        NewColumn(columns, "Size", 100, "column-title");
        var entries = gtk_list_box_new();
        Scroll(listing, entries, expand: true);
        var navigation = Bar(page);
        var prev = gtk_button_new_with_label("Previous");
        var next = gtk_button_new_with_label("Next");
        var counter = Styled(Label(""), "muted");
        Pack(navigation, prev);
        Pack(navigation, next);
        Pack(navigation, counter, expand: true);
        var rendered = new List<nint>();
        PackageEntryInfo[] showing = [];
        int currentPage = 0;
        var callbacks = new List<Delegate>();
        Attach(entrySearch, "search-changed", new Signal((_, _) => { currentPage = 0; Render(); }));
        Attach(prev, "clicked", new Signal((_, _) => { currentPage--; Render(); }));
        Attach(next, "clicked", new Signal((_, _) => { currentPage++; Render(); }));
        Attach(entries, "selected-rows-changed", new Signal((_, _) => ApplySelection()));
        try
        {
            gtk_widget_show_all(dialog);
            Render();
            var response = gtk_dialog_run(dialog);
            if (response is not (-3 or -5))
                return null;
            return SelectedEntry() is { } entry ? new(entry.Path, response == -5) : null;
        }
        finally
        {
            gtk_widget_destroy(dialog);
            GC.KeepAlive(callbacks);
        }

        void Render()
        {
            foreach (var child in rendered)
                if (gtk_widget_get_parent(child) is var row && row != 0)
                    gtk_widget_destroy(row);
            rendered.Clear();
            var query = EntryText(entrySearch).Trim();
            var matches = query.Length == 0
                ? directory.Entries
                : directory.Entries.Where(file => file.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            currentPage = Math.Clamp(currentPage, 0, Math.Max(0, (matches.Count - 1) / pageSize));
            int start = currentPage * pageSize;
            showing = matches.Skip(start).Take(pageSize).ToArray();
            foreach (var file in showing)
            {
                var row = Styled(gtk_box_new(0, 8), "table-row");
                NewColumn(row, file.Path, -1, "identifier");
                NewColumn(row, DisplaySize(file.Size), 100);
                rendered.Add(row);
                gtk_container_add(entries, row);
            }
            gtk_widget_show_all(entries);
            ApplySelection();
            Enable(prev, currentPage > 0);
            Enable(next, start + showing.Length < matches.Count);
            gtk_label_set_text(counter, showing.Length == 0 ? "No matching files." :
                $"{start + 1:N0}–{start + showing.Length:N0} of {matches.Count:N0} files");
        }

        PackageEntryInfo? SelectedEntry()
        {
            var selected = gtk_list_box_get_selected_row(entries);
            int index = selected == 0 ? -1 : gtk_list_box_row_get_index(selected);
            return (uint)index < showing.Length ? showing[index] : null;
        }

        void ApplySelection()
        {
            var selection = SelectedEntry();
            gtk_dialog_set_response_sensitive(dialog, -3, selection is null ? 0 : 1);
            string? extension = selection is null ? null : Path.GetExtension(selection.Path).ToLowerInvariant();
            bool canPreview = selection is { Size: <= 512 * 1024 } &&
                extension is ".sfo" or ".txt" or ".xml" or ".json" or ".ini" or ".cfg" or ".csv" or ".log" or ".md";
            gtk_dialog_set_response_sensitive(dialog, -5, canPreview ? 1 : 0);
        }

        void Attach(nint widget, string signal, Delegate callback)
        {
            callbacks.Add(callback);
            g_signal_connect_data(widget, signal, Marshal.GetFunctionPointerForDelegate(callback), 0, 0, 0);
        }
    }
}
