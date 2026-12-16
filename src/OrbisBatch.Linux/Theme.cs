using System.Runtime.InteropServices;
using static OrbisBatch.Linux.Gtk;

namespace OrbisBatch.Linux;

internal sealed partial class Program
{
    private static void InstallTheme()
    {
        const string css = """
            .orbis-shell * { transition: none; }
            .orbis-shell { background: #0c121c; color: #e8f0f7; }
            .orbis-shell .app-header {
                background: #121b29; border-bottom: 1px solid #283647; padding: 9px 16px;
            }
            .orbis-shell .footer {
                background: #121b29; border-top: 1px solid #283647; padding: 11px 16px;
            }
            .orbis-shell .app-title { font-size: 21px; font-weight: bold; color: #f2f7fc; }
            .orbis-shell .section-heading { color: #f3f8ff; font-size: 17px; font-weight: bold; }
            .orbis-shell .empty-queue { color: #bed4ec; padding: 18px; }
            .orbis-shell .app-header button.has-issues { background: #493627; color: #ffcd8b; border-color: #78522e; }
            .orbis-shell .import-panel button.accent { background: #76e4d1; color: #0c2822; border-color: #76e4d1; font-weight: bold; }
            .orbis-shell .import-panel button.accent:hover { background: #aff8ea; }
            .orbis-shell .page-title { color: #f2f7fc; font-size: 25px; font-weight: bold; }
            .orbis-shell .muted { color: #9fb3c8; font-size: 12px; }
            .orbis-shell .queue-notice { color: #cfe7f8; background: #1d2b3a; padding: 7px 10px; border-radius: 6px; }
            .orbis-shell .section-title { color: #d3e2ef; font-size: 12px; font-weight: bold; }
            .orbis-shell .import-panel {
                background-color: #132d34; border: 1px dashed #448d88; border-radius: 12px; padding: 14px; color: #a6f6ec;
            }
            .orbis-shell .drop-highlight { background-color: #21453f; border-color: #a4efcf; }
            .orbis-shell .panel {
                background-color: #151f2f; border: 1px solid #2b3b4e; border-radius: 9px;
            }
            .orbis-shell .panel-pad { padding: 11px 12px; }
            .orbis-shell expander > title:hover { background: #223247; }
            .orbis-shell expander > title { color: #d3e2ef; font-weight: bold; padding: 5px; }
            .orbis-shell checkbutton { color: #e8f0f7; padding: 3px 4px; }
            .orbis-shell .column-header { background-color: #1d2b3a; padding: 7px 10px; }
            .orbis-shell .column-title { color: #adbed1; font-size: 11px; font-weight: bold; }
            .orbis-shell list { background-color: #151f2f; color: #e8f0f7; }
            .orbis-shell .table-row { padding: 5px 10px; }
            .orbis-shell list > row { border-bottom: 1px solid #243141; }
            .orbis-shell list > row:hover { background-color: #1e2d3b; }
            .orbis-shell list > row:selected { background-color: #273f51; color: #f2f7fc; }
            .orbis-shell .identifier { font-family: monospace; font-size: 11px; color: #b7cde0; }
            .orbis-shell .value { font-weight: bold; }
            .orbis-shell .pill { font-size: 11px; font-weight: bold; border-radius: 12px; padding: 3px 6px; }
            .orbis-shell .neutral { color: #c1d3e7; background-color: #283d51; }
            .orbis-shell .working { color: #a6d9fc; background-color: #173c56; }
            .orbis-shell .success { color: #a4efcf; background-color: #21483e; }
            .orbis-shell .failure { color: #ffd0cd; background-color: #543038; }
            .orbis-shell .warning { color: #ffe2a6; background-color: #534225; }
            .orbis-shell button {
                background: #243444; border: 1px solid #3b5064; border-radius: 7px;
                color: #ecf5fb; box-shadow: none; text-shadow: none; padding: 5px 10px;
            }
            .orbis-shell button:hover { background: #32485b; }
            .orbis-shell button.suggested-action { background: #76e4d1; color: #102a24; border-color: #76e4d1; font-weight: bold; }
            .orbis-shell button.suggested-action:hover { background: #b0f4d7; }
            .orbis-shell button:disabled { background: #18222e; border-color: #263648; color: #78899b; }
            .orbis-shell button:focus, .orbis-shell entry:focus { outline: 1px solid #a4efcf; outline-offset: -2px; }
            .orbis-shell entry {
                background: #101923; color: #e8f0f7; border: 1px solid #3b5064; box-shadow: none;
            }
            .orbis-shell textview, .orbis-shell textview text { background-color: #151f2f; color: #d3e2ef; }
            .orbis-shell textview text selection { background-color: #305874; color: #ffffff; }
            .orbis-shell progressbar trough { background-color: #33475b; border: 0; min-width: 0; min-height: 5px; border-radius: 4px; }
            .orbis-shell progressbar { min-width: 0; min-height: 0; }
            .orbis-shell progressbar progress { background-color: #76e4d1; border: 0; min-height: 5px; border-radius: 4px; }
            """;
        var provider = gtk_css_provider_new();
        try
        {
            if (gtk_css_provider_load_from_data(provider, css, -1, out var error) == 0)
            {
                if (error != 0)
                {
                    var detail = Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message);
                    Console.Error.WriteLine($"DiscDock theme: {detail}");
                    g_error_free(error);
                }
                return;
            }
            gtk_style_context_add_provider_for_screen(gdk_screen_get_default(), provider, 600);
        }
        finally { g_object_unref(provider); }
    }

    private static nint Styled(nint widget, string style)
    {
        gtk_style_context_add_class(gtk_widget_get_style_context(widget), style);
        return widget;
    }

    private static nint PageHeader(nint page, string title, string? subtitle = null)
    {
        var heading = Styled(Label(title), "page-title");
        Pack(page, heading);
        if (subtitle is not null)
            Pack(page, Styled(Label(subtitle), "muted"));
        return heading;
    }

    private static nint Panel(nint parent, bool expand = false, bool pad = false, int spacing = 8)
    {
        var box = Styled(gtk_box_new(1, spacing), "panel");
        if (pad)
            Styled(box, "panel-pad");
        Pack(parent, box, expand);
        return box;
    }

    private static nint ExpandablePanel(nint parent, string title, out nint expander)
    {
        expander = gtk_expander_new(title);
        Pack(parent, expander);
        var body = Styled(Styled(gtk_box_new(1, 8), "panel"), "panel-pad");
        gtk_container_add(expander, body);
        return body;
    }

    private static nint NewColumn(nint row, string text, int width, string? style = null)
    {
        var element = Label(text);
        if (style is not null)
            Styled(element, style);
        gtk_widget_set_tooltip_text(element, text);
        gtk_widget_set_size_request(element, width, -1);
        Pack(row, element, expand: width < 0);
        return element;
    }

    private static void SetCell(nint label, string text)
    {
        gtk_label_set_text(label, text);
        gtk_widget_set_tooltip_text(label, text);
    }

    private static void SetPill(nint label, string text, string style)
    {
        var context = gtk_widget_get_style_context(label);
        foreach (var old in new[] { "neutral", "working", "success", "failure", "warning" })
            gtk_style_context_remove_class(context, old);
        gtk_style_context_add_class(context, style);
        SetCell(label, text);
    }
}
