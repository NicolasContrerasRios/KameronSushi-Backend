using System.Text.Json;
using KameronSushi.Application.Pos;
using Xunit;

namespace KameronSushi.Tests;
public sealed class OrderContactRulesTests
{
    [Theory][InlineData("1234","1234")][InlineData("0000","0000")][InlineData("912345678","56912345678")]
    public void PickupContactAcceptsFourDigitsAndPreservesFullPhoneNormalization(string input,string expected) =>
        Assert.Equal(expected,OrderContactRules.NormalizePhone(input,allowShortReference:true));
    [Fact] public void ShortReferencesApplyOnlyToPickupContacts()
    {
        Assert.Throws<ArgumentException>(()=>OrderContactRules.NormalizePhone("1234"));
        Assert.Throws<ArgumentException>(()=>OrderContactRules.NormalizePhone("123",allowShortReference:true));
        Assert.Throws<ArgumentException>(()=>OrderContactRules.NormalizePhone(new string('1',16),allowShortReference:true));
        Assert.Null(OrderContactRules.NormalizePhone(null,allowShortReference:true));
    }
    [Theory][InlineData(null,null)][InlineData("  ",null)][InlineData("  María José  ","María José")]
    public void NormalizesOptionalNamesWithoutChangingAccents(string? input,string? expected) =>
        Assert.Equal(expected,OrderContactRules.NormalizeName(input));
    [Fact] public void RejectsLongOrMultilineNames()
    {
        Assert.Throws<ArgumentException>(()=>OrderContactRules.NormalizeName(new string('a',151)));
        Assert.Throws<ArgumentException>(()=>OrderContactRules.NormalizeName("Nombre\nOtro"));
    }
    [Fact] public void OldPosPayloadsRemainValidAndNameRoundTripsWithoutCustomerAccount()
    {
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var old=JsonSerializer.Deserialize<CreateLocalOrder>("{\"items\":[],\"payments\":[]}",options)!;
        Assert.Null(old.ContactName);
        var contact=old with {ContactName="Cliente retiro",ContactPhone="56912345678"};
        var restored=JsonSerializer.Deserialize<CreateLocalOrder>(JsonSerializer.Serialize(contact,options),options)!;
        Assert.Equal("Cliente retiro",restored.ContactName);Assert.Null(restored.CustomerId);
    }
}
