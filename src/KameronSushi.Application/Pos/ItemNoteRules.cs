namespace KameronSushi.Application.Pos;

public static class ItemNoteRules
{
    public const int MaxLength = 100;

    public static string? Normalize(string? value)
    {
        if (value is null) return null;
        if (value.Length > MaxLength)
            throw new ArgumentException("La nota del producto admite hasta 100 caracteres.");
        var plain = new string(value.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? ' ' : c).ToArray());
        var normalized = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length == 0 ? null : normalized;
    }

    public static string? Append(string? details, string? note)
    {
        var normalized = Normalize(note);
        if (normalized is null) return details;
        return string.IsNullOrWhiteSpace(details) ? "Nota: " + normalized : details + "\nNota: " + normalized;
    }
}
