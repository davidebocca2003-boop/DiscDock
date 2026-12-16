using System.Text.Json;

namespace OrbisBatch.Core;

public sealed class OutputFolderSettings(string directory)
{
    private readonly string file = Path.Combine(directory, "settings.json");
    private readonly string formerCatalog = Path.Combine(directory, "catalog.json");

    public string? Read() => Load().OutputDirectory;

    public (string? Resources, string? PspDecrypt) ReadClassics()
    {
        var saved = Load();
        return (saved.ClassicsResources, saved.PspDecrypt);
    }

    private Settings Load()
    {
        string source = File.Exists(file) ? file : formerCatalog;
        if (!File.Exists(source))
            return new(null);
        using var stream = File.OpenRead(source);
        if (stream.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("The saved settings exceed 32 MiB.");
        return JsonSerializer.Deserialize<Settings>(stream) ?? new(null);
    }

    public void Save(string outputFolder) => SaveSettings(Load() with { OutputDirectory = outputFolder });

    public void SaveClassics(string? resources, string? pspDecrypt) =>
        SaveSettings(Load() with { ClassicsResources = resources, PspDecrypt = pspDecrypt });

    private void SaveSettings(Settings value)
    {
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private sealed record Settings(string? OutputDirectory, string? ClassicsResources = null, string? PspDecrypt = null);
}
