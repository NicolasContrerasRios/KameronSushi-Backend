using System.Reflection;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Admin;
using KameronSushi.Shared;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace KameronSushi.Tests;

public sealed class ProductCondimentTests
{
    [Fact]
    public void EachProductCanOverrideTheLegacyChoicesIncludingExplicitlyNone()
    {
        Assert.Equal(new[] { "Ketchup", "Mostaza", "Mayo" }, CondimentRules.EffectiveChoices("Completo", "Completos"));
        Assert.Empty(CondimentRules.EffectiveChoices("Taco", "Tacos"));
        Assert.Equal(new[] { "Mayo de ajo" }, CondimentRules.EffectiveChoices("Taco", "Tacos", ["Mayo de ajo"]));
        Assert.Empty(CondimentRules.EffectiveChoices("Completo", "Completos", []));
        Assert.Equal("Aderezos: Mayo de ajo", CondimentRules.Describe("Taco", "Tacos", ["mayo de ajo"], ["Mayo de ajo"]));
        Assert.Throws<ArgumentException>(() => CondimentRules.Describe("Completo", "Completos", ["Mostaza"], ["Mayo"]));
        Assert.Null(CondimentRules.Describe("Completo", "Completos", [], []));
        Assert.Null(CondimentRules.Describe("Completo", "Completos", null, []));
    }

    [Fact]
    public void DisabledEntriesRemainEditableButNeverBecomeCustomerChoices()
    {
        const string json = """[{"name":"Mayo de ajo","available":true},{"name":"Mostaza","available":false}]""";
        Assert.Equal(2, ProductCondimentRules.Parse(json).Count);
        Assert.Equal(new[] { "Mayo de ajo" }, ProductCondimentRules.Available(true, json));
        Assert.Empty(ProductCondimentRules.Available(false, json));
        var settings = ProductCondimentRules.Normalize(new(true, [new(" Mayo   de ajo "), new("Mostaza", false)]));
        Assert.Equal("Mayo de ajo", settings.Options[0].Name);
        Assert.False(settings.Options[1].Available);
    }

    [Fact]
    public void RejectsInvalidNamesDuplicatesAndUnboundedLists()
    {
        foreach (var name in new[] { "", " ", new string('a', 41), "Mayo\nExtra", "Mayo\u001b" })
            Assert.Throws<ArgumentException>(() => ProductCondimentRules.Normalize(new(true, [new(name)])));
        Assert.Throws<ArgumentException>(() => ProductCondimentRules.Normalize(new(true, [new("Mayo"), new(" mayo ")])));
        Assert.Throws<ArgumentException>(() => ProductCondimentRules.Normalize(new(true, Enumerable.Range(1,13).Select(i => new AdminCondimentOption("Aderezo " + i)).ToList())));
        Assert.Empty(ProductCondimentRules.Normalize(new(true, [])).Options);
    }

    [Fact]
    public void AdministrationRemainsRestrictedAndMigrationIsPackaged()
    {
        Assert.Equal("administrador", typeof(ProductCondimentsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        using var migration = typeof(KameronSushi.Infrastructure.DatabaseMigrations).Assembly.GetManifestResourceStream("KameronSushi.Infrastructure.Database.036_product_condiments.sql");
        Assert.NotNull(migration);
    }
}
