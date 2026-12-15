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
    public static string? Describe(string name, string category, IReadOnlyList<string>? selection)
    {
        if (selection is null) return null;
        if (!AppliesTo(name, category))
            throw new ArgumentException($"El producto {name} no admite selección de aderezos.");
        if (selection.Count > Choices.Count)
            throw new ArgumentException("Elige como máximo los tres aderezos disponibles.");
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in selection)
        {
            var choice = Choices.FirstOrDefault(x => x.Equals(value?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (choice is null || !normalized.Add(choice))
                throw new ArgumentException("La selección de aderezos contiene una opción inválida o repetida.");
        }
        return normalized.Count == 0 ? "Aderezos: sin aderezos"
            : "Aderezos: " + string.Join(", ", Choices.Where(normalized.Contains));
    }

    public static string Append(string? details, string selection) =>
        string.IsNullOrWhiteSpace(details) ? selection : details + "\n" + selection;
}
