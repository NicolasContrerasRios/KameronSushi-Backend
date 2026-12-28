namespace KameronSushi.Shared;

public static class CondimentRules
{
    public static IReadOnlyList<string> Choices { get; } = Array.AsReadOnly(new[] { "Ketchup", "Mostaza", "Mayo" });

    public static bool AppliesTo(string name, string category)
    {
        var group = category.Trim();
        var product = name.Trim();
        return group.Equals("Completos", StringComparison.OrdinalIgnoreCase)
            || group.Equals("Churrascos", StringComparison.OrdinalIgnoreCase)
            || group.Equals("Papas", StringComparison.OrdinalIgnoreCase)
            || group.Equals("Papas fritas", StringComparison.OrdinalIgnoreCase)
            || product.Equals("Papas", StringComparison.OrdinalIgnoreCase)
            || product.StartsWith("Papas ", StringComparison.OrdinalIgnoreCase);
    }

    // null preserves orders submitted by older clients. An empty list explicitly means none.
    public static IReadOnlyList<string> EffectiveChoices(string name, string category, IReadOnlyList<string>? configured = null) =>
        configured ?? (AppliesTo(name, category) ? Choices : Array.Empty<string>());

    public static string ValidateName(string? name)
    {
        var value = name?.Trim() ?? "";
        if (value.Length is < 1 or > 40 || value.Any(char.IsControl))
            throw new ArgumentException("El nombre del aderezo debe tener entre 1 y 40 caracteres, sin saltos de línea.");
        return string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string? Describe(string name, string category, IReadOnlyList<string>? selection, IReadOnlyList<string>? configured = null)
    {
        if (selection is null) return null;
        var available = EffectiveChoices(name, category, configured);
        if (available.Count == 0 && selection.Count == 0 && configured is not null) return null;
        if (available.Count == 0)
            throw new ArgumentException($"El producto {name} no admite selección de aderezos.");
        if (selection.Count > available.Count || selection.Count > 12)
            throw new ArgumentException("Elige solo los aderezos disponibles para este producto.");
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in selection)
        {
            var choice = available.FirstOrDefault(x => x.Equals(value?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (choice is null || !normalized.Add(choice))
                throw new ArgumentException("La selección de aderezos contiene una opción inválida o repetida.");
        }
        return normalized.Count == 0 ? "Aderezos: sin aderezos"
            : "Aderezos: " + string.Join(", ", available.Where(normalized.Contains));
    }

    public static string Append(string? details, string selection) =>
        string.IsNullOrWhiteSpace(details) ? selection : details + "\n" + selection;
}
