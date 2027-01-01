namespace Desk.Core;

/// <summary>Ελληνικά ή αγγλικά. Κάθε κείμενο γράφεται μία φορά, με τις δύο γλώσσες δίπλα δίπλα.</summary>
public static class Lang
{
    public static bool Greek { get; set; }
    public static string T(string el, string en) => Greek ? el : en;
}
