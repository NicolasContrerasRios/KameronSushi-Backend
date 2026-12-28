using System.Text.Json;
using KameronSushi.Shared;

namespace KameronSushi.Application.Admin;

public sealed record AdminCondimentOption(string Name, bool Available = true);
public sealed record AdminProductCondiments(long ProductId, bool Enabled, IReadOnlyList<AdminCondimentOption> Options);
public sealed record SaveProductCondiments(bool Enabled, IReadOnlyList<AdminCondimentOption> Options);

public static class ProductCondimentRules
{
    public static SaveProductCondiments Normalize(SaveProductCondiments value)
    {
        if (value.Options is null || value.Options.Count > 12)
            throw new ArgumentException("Configura como máximo 12 aderezos por producto.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = value.Options.Select(option => {
            if (option is null) throw new ArgumentException("El aderezo no es válido.");
            var name = CondimentRules.ValidateName(option.Name);
            if (!names.Add(name)) throw new ArgumentException("No repitas el mismo aderezo en un producto.");
            return option with { Name = name };
        }).ToArray();
        return value with { Options = options };
    }

    public static IReadOnlyList<AdminCondimentOption> Parse(string json) =>
        JsonSerializer.Deserialize<List<AdminCondimentOption>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new InvalidOperationException("La configuración de aderezos no es válida.");

    public static string[] Available(bool enabled, string json) => enabled
        ? Parse(json).Where(option => option.Available).Select(option => option.Name).ToArray() : [];
}
