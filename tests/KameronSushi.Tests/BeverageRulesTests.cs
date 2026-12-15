using KameronSushi.Shared;
using KameronSushi.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using System.Reflection;
using Xunit;
namespace KameronSushi.Tests;
public sealed class BeverageRulesTests
{
    [Theory][InlineData("Bebida en lata",true)][InlineData("Bebida 1,5 litros",true)][InlineData("Jugo 1,5 litros",true)][InlineData("Teriyaki en lata",false)][InlineData("Wasabi",false)][InlineData("Jengibre",false)]
    public void DoesNotTreatSushiAccompanimentsAsDrinks(string name,bool expected)=>Assert.Equal(expected,BeverageRules.IsBeverage(name,"Bebidas"));
    [Fact] public void RequiresAnAvailableChoiceBelongingToTheProduct()
    {
        Assert.Equal("Bebida: Coca-Cola",BeverageRules.Describe(true,10,"Coca-Cola"));
        Assert.Throws<ArgumentException>(()=>BeverageRules.Describe(true,null,null));
        Assert.Throws<ArgumentException>(()=>BeverageRules.Describe(true,10,null));
        Assert.Throws<ArgumentException>(()=>BeverageRules.Describe(false,10,"Pepsi"));
        Assert.Null(BeverageRules.Describe(false,null,null));
    }
    [Fact] public void TrimsNamesAndRejectsEmptyOrOverlongNames()
    {
        Assert.Equal("Pepsi Zero",BeverageRules.ValidateName("  Pepsi Zero  "));
        Assert.Throws<ArgumentException>(()=>BeverageRules.ValidateName(" "));
        Assert.Throws<ArgumentException>(()=>BeverageRules.ValidateName(new string('A',81)));
        Assert.Throws<ArgumentException>(()=>BeverageRules.ValidateName("Coca\nCola"));
    }
    [Fact] public void AdministrationIsRestrictedToAdministrators()=>Assert.Equal("administrador",typeof(BeverageOptionsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    [Fact] public void ABrandChangeInvalidatesTheAcceptedPreparationSnapshot()
    {
        var order=new KameronSushi.Application.Pos.CreateCustomerOrder(Guid.NewGuid(),"retiro","efectivo",new("Cliente","56912345678"),null,[new(1,null,null,null,BeverageOptionId:10)]);
        Assert.NotEqual(KameronSushi.Application.Pos.PreparationRules.Fingerprint(order),KameronSushi.Application.Pos.PreparationRules.Fingerprint(order with {Items=[new(1,null,null,null,BeverageOptionId:11)]}));
    }
}
