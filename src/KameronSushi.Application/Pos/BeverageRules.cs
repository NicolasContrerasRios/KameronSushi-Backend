namespace KameronSushi.Shared;

public static class BeverageRules
{
    public static bool IsBeverage(string name,string category) =>
        category.Trim().Equals("Bebidas",StringComparison.OrdinalIgnoreCase) &&
        !new[]{"Wasabi","Jengibre","Teriyaki","Salsa"}.Any(x=>name.Contains(x,StringComparison.OrdinalIgnoreCase));

    public static string ValidateName(string? name)
    {
        var value=name?.Trim()??"";
        if(value.Length is <1 or >80 || value.Any(char.IsControl))throw new ArgumentException("Escribe el nombre de la bebida o sabor, de 1 a 80 caracteres.");
        return value;
    }

    public static string? Describe(bool requiresChoice,long? optionId,string? optionName)
    {
        if(!requiresChoice && optionId is null)return null;
        if(!requiresChoice || optionId is null || string.IsNullOrWhiteSpace(optionName))
            throw new ArgumentException("Elige una opción de bebida disponible. Puede haberse agotado; actualiza el catálogo.");
        return "Bebida: "+optionName;
    }
}
