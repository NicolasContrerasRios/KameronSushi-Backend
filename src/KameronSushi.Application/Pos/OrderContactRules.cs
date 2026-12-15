namespace KameronSushi.Application.Pos;

public static class OrderContactRules
{
    public static string? NormalizeName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Length > 150 || name.Any(char.IsControl))
            throw new ArgumentException("El nombre del cliente debe tener hasta 150 caracteres y no contener saltos de línea.");
        return name;
    }
}
