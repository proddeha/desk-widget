using System.Text.Json;

namespace Desk.Core;

public sealed record DeskMemory(string Name, int Mm);

/// <summary>Οι μνήμες με τα ονόματά τους, σε ένα αρχείο JSON.</summary>
public sealed class MemoryStore
{
    public const int MaxCount = 20, MaxName = 20, MinMm = 400, MaxMm = 2000;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly string _path;
    readonly List<DeskMemory> _items = [];

    public MemoryStore(string path) { _path = path; Load(); }

    public IReadOnlyList<DeskMemory> Items => _items;

    /// <summary>Null αν αποθηκεύτηκε, αλλιώς τι πρέπει να διορθώσει ο χρήστης.</summary>
    public string? Add(string? name, int mm)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0) return "Γράψε πρώτα ένα όνομα";
        if (name.Length > MaxName) return $"Το όνομα χωράει ως {MaxName} γράμματα";
        if (_items.Any(m => string.Equals(m.Name, name, StringComparison.CurrentCultureIgnoreCase))) return "Υπάρχει ήδη αυτό το όνομα";
        if (_items.Count >= MaxCount) return $"Χωράνε ως {MaxCount} μνήμες";
        if (mm is < MinMm or > MaxMm) return "Το ύψος δεν μοιάζει σωστό";
        _items.Add(new DeskMemory(name, mm));
        if (Save()) return null;
        _items.RemoveAt(_items.Count - 1);
        return "Δεν μπόρεσα να αποθηκεύσω";
    }

    public bool Remove(DeskMemory memory)
    {
        var i = _items.IndexOf(memory);
        if (i < 0) return false;
        _items.RemoveAt(i);
        if (Save()) return true;
        _items.Insert(i, memory);
        return false;
    }

    void Load()
    {
        List<DeskMemory?>? saved;
        try
        {
            if (!File.Exists(_path)) return;
            saved = JsonSerializer.Deserialize<List<DeskMemory?>>(File.ReadAllText(_path));
        }
        catch (JsonException)
        {
            try { File.Move(_path, _path + ".bad", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var m in saved ?? [])
            if (m is { Name: { } n, Mm: >= MinMm and <= MaxMm } && n.Trim().Length is > 0 and <= MaxName
                && _items.Count < MaxCount && _items.All(x => !string.Equals(x.Name, n.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                _items.Add(m with { Name = n.Trim() });
    }

    bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";                      // πρώτα ολόκληρο δίπλα, μετά αντικατάσταση
            File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
