using KameronSushi.Shared;
using Xunit;

namespace KameronSushi.Tests;

public sealed class CondimentRulesTests
{
    [Theory]
    [InlineData("Completo italiano", "Completos", true)]
    [InlineData("Chacarero", "Churrascos", true)]
    [InlineData("Papas fritas grandes", "Sushi y entradas", true)]
    [InlineData("Papas", "Otros", true)]
    [InlineData("Chorrillana con papas", "Chorrillanas", false)]
    [InlineData("Rolls de pollo", "Rolls", false)]
    public void TargetsOnlyTheRequestedProducts(string name, string category, bool expected) =>
        Assert.Equal(expected, CondimentRules.AppliesTo(name, category));

    [Fact]
    public void PreservesLegacyClientsAndDistinguishesExplicitlyNoCondiments()
    {
        Assert.Null(CondimentRules.Describe("Completo", "Completos", null));
        Assert.Equal("Aderezos: sin aderezos", CondimentRules.Describe("Completo", "Completos", []));
    }

    [Fact]
    public void CanonicalSelectionIsAppendedToTheKitchenDetails()
    {
        var details = CondimentRules.Describe("Completo", "Completos", [" mayo ", "KETCHUP"]);
        Assert.Equal("Tomate y palta\nAderezos: Ketchup, Mayo", CondimentRules.Append("Tomate y palta", details!));
    }

    [Theory]
    [InlineData("Mayonesa extra")]
    [InlineData("<script>")]
    public void RejectsUnlistedCondiments(string value) =>
        Assert.Throws<ArgumentException>(() => CondimentRules.Describe("Papas", "Otros", [value]));

    [Fact]
    public void RejectsDuplicatesAndCondimentsOnOtherProducts()
    {
        Assert.Throws<ArgumentException>(() => CondimentRules.Describe("Papas", "Otros", ["Mayo", "mayo"]));
        Assert.Throws<ArgumentException>(() => CondimentRules.Describe("Roll", "Rolls", ["Mayo"]));
    }
}
