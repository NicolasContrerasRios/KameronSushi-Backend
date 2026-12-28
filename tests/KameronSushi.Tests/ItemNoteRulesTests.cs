using System.Text.Json;
using KameronSushi.Application.Pos;
using Xunit;

namespace KameronSushi.Tests;

public sealed class ItemNoteRulesTests
{
    [Fact]
    public void EnforcesLimitAndKeepsPrinterControlCharactersOut()
    {
        Assert.Equal(new string('a', 100), ItemNoteRules.Normalize(new string('a', 100)));
        Assert.Throws<ArgumentException>(() => ItemNoteRules.Normalize(new string('a', 101)));
        Assert.Equal("sin palta sin tomate", ItemNoteRules.Normalize(" sin\tpalta\n\u001bsin tomate "));
        Assert.Null(ItemNoteRules.Normalize(" \r\n\t"));
    }

    [Fact]
    public void AddsSeparateNoteWithoutLosingRollSauceOrCondiments()
    {
        var details = "N.º 3 · Pollo · Envoltura: Panko · Salsa: Soya\nAderezos: Mayo";
        Assert.Equal(details + "\nNota: sin palta", ItemNoteRules.Append(details, "sin palta"));
        Assert.Equal("Nota: sin tomate", ItemNoteRules.Append(null, "sin tomate"));
        Assert.Equal(details, ItemNoteRules.Append(details, null));
    }

    [Fact]
    public void OptionalFieldPreservesLegacyRequestSerializationAndChangesTheQuoteWhenEdited()
    {
        var item = new CreateLocalOrderItem(1, null, null, null);
        Assert.DoesNotContain("note", JsonSerializer.Serialize(item, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var order = new CreateCustomerOrder(Guid.NewGuid(), "retiro", "efectivo", new("Cliente", "56912345678"), null, [item]);
        Assert.NotEqual(PreparationRules.Fingerprint(order), PreparationRules.Fingerprint(order with { Items = [item with { Note = "sin palta" }] }));
    }
}
