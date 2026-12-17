using System.Text.Json;

namespace Crypto.Widget;

public record WidgetSettings(int X = -1, int Y = -1, int Width = 340, int Height = 520, bool Pinned = true)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptoPulse", "widget.json");

    public static WidgetSettings Load()
    {
        try { return JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(FilePath), Json.Options) ?? new(); }
        catch { return new(); } // missing or corrupt file: start with defaults
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json.Options));
        }
        catch { /* position is a nicety; never block closing */ }
    }
}
