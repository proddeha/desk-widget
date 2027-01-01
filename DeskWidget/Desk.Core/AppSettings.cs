using System.Text.Json;

namespace Desk.Core;

/// <summary>Οι ρυθμίσεις του widget σε αυτή τη συσκευή.</summary>
public sealed class AppSettings
{
    public string Host { get; set; } = DeskClient.DefaultHost;
    public bool Hotkeys { get; set; } = true;
    /// <summary>"el", "en", ή null για όποια ταιριάζει στον υπολογιστή.</summary>
    public string? Language { get; set; }
    /// <summary>Μπάρα που μένει πάντα πάνω στην οθόνη. Αλλιώς το widget ζει μόνο στα εικονίδια δίπλα στο ρολόι.</summary>
    public bool Bar { get; set; }
    /// <summary>Θέση της μαζεμένης μπάρας σε pixel. Null = κάτω δεξιά.</summary>
    public int? X { get; set; }
    public int? Y { get; set; }

    public static AppSettings Load(string path)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
            File.Move(path + ".tmp", path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
