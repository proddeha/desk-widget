using System.Text.Json;

namespace Desk.Core;

/// <summary>Ό,τι απαντάει το ESP32 σε κάθε εντολή.</summary>
/// <param name="Mm">Ύψος σε mm. Λείπει (null) αν το ESP32 έχει παλιότερο κώδικα, χωρίς την εντολή goto.</param>
/// <param name="ShortHeight">Στρογγυλεμένο ύψος, όπως το δείχνει η οθόνη του γραφείου.</param>
public sealed record DeskStatus(
    int? Mm, string ShortHeight, bool Inches, bool Homed, int Error, bool Hot, bool Locked, bool Moving,
    int LowMm, int HighMm, string Ip)
{
    public const int ErrorCollision = 5;
    public const int ErrorStall = 15;

    /// <summary>Null όταν η απάντηση δεν είναι από το γραφείο (άλλη συσκευή, μισή απάντηση κ.λπ.).</summary>
    public static DeskStatus? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (!TryBool(r, "homed", out var homed) || !TryBool(r, "moving", out var moving)) return null;

            TryBool(r, "inch", out var inches);
            TryBool(r, "hot", out var hot);
            TryBool(r, "locked", out var locked);
            return new DeskStatus(
                Int(r, "mm"), Text(r, "h"), inches, homed, Int(r, "err") ?? 0, hot, locked, moving,
                Int(r, "lo") ?? 0, Int(r, "hi") ?? 0, Text(r, "ip"));
        }
        catch (JsonException) { return null; }
    }

    static bool TryBool(JsonElement r, string name, out bool value)
    {
        value = false;
        if (!r.TryGetProperty(name, out var e) || e.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = e.GetBoolean();
        return true;
    }
    static int? Int(JsonElement r, string name) =>
        r.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) ? v : null;
    static string Text(JsonElement r, string name) =>
        r.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
}
