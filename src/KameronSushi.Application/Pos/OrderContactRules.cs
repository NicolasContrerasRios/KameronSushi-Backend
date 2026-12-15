namespace KameronSushi.Application.Pos;

public static class OrderContactRules
{
    public static string? NormalizePhone(string? value, bool allowShortReference = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsDigit).ToArray());
        var minimum = allowShortReference ? 4 : 8;
        if (digits.Length < minimum || digits.Length > 15)
            throw new ArgumentException($"El teléfono de contacto debe contener entre {minimum} y 15 dígitos.");
        return digits.Length == 9 && digits.StartsWith('9') ? $"56{digits}" : digits;
    }

    public static string? NormalizeName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Length > 150 || name.Any(char.IsControl))
            throw new ArgumentException("El nombre del cliente debe tener hasta 150 caracteres y no contener saltos de línea.");
        return name;
    }
}
