using KameronSushi.Application.Pos;
using Xunit;
namespace KameronSushi.Tests;
public sealed class PreparationRulesTests
{
    private static CreateCustomerOrder Order()=>new(Guid.NewGuid(),"retiro","efectivo",new("Cliente","56912345678"),null,[new(1,null,null,null)]);
    [Fact] public void PaymentChoiceDoesNotInvalidateEstimateButCartAndDeliveryDo()
    {
        var order=Order();var hash=PreparationRules.Fingerprint(order);
        Assert.Equal(hash,PreparationRules.Fingerprint(order with {PaymentMethod="mercadopago",PreparationRequestId=order.ClientOrderId}));
        Assert.NotEqual(hash,PreparationRules.Fingerprint(order with {Items=[new(1,null,null,null,2)]}));
        Assert.NotEqual(hash,PreparationRules.Fingerprint(order with {DeliveryType="delivery",Delivery=new("Calle","10","La Serena",Zone:"Centro de La Serena")}));
        Assert.NotEqual(hash,PreparationRules.Fingerprint(order with {Items=[new(1,null,null,null,Condiments:["Mayo"])]}));
    }
    [Theory][InlineData(0,15)][InlineData(30,20)][InlineData(20,241)]
    public void RejectsInvalidRanges(int min,int max)=>Assert.Throws<ArgumentException>(()=>PreparationRules.ValidateAnswer(new(1,min,max)));
    [Fact] public void AcceptsSingleMinuteAndValidIntervals()
    {
        PreparationRules.ValidateAnswer(new(1,1,1));PreparationRules.ValidateAnswer(new(1,15,20));PreparationRules.ValidateAnswer(new(1,0,0,true));
    }
    [Theory][InlineData("pendiente")][InlineData("respondida")][InlineData("rechazada")][InlineData("cancelada")][InlineData("convertida")]
    public void OnlyAnAcceptedQuoteCanBecomeAnOrder(string state)
    {
        var now=DateTimeOffset.UtcNow;var request=new PreparationRequest(Guid.NewGuid(),42,"Cliente","retiro","Handroll",4000,state,15,20,2,now,now.AddMinutes(10));
        Assert.Throws<ArgumentException>(()=>PreparationRules.EnsureAccepted(request,42,"hash","hash",4000,now));
    }
    [Fact] public void GuardsOwnerExpirationSnapshotAndPrice()
    {
        var now=DateTimeOffset.UtcNow;var request=new PreparationRequest(Guid.NewGuid(),42,"Cliente","retiro","Handroll",4000,"aceptada",15,20,3,now,now.AddMinutes(10));
        PreparationRules.EnsureAccepted(request,42,"hash","hash",4000,now);
        Assert.Throws<ArgumentException>(()=>PreparationRules.EnsureAccepted(request,43,"hash","hash",4000,now));
        Assert.Throws<ArgumentException>(()=>PreparationRules.EnsureAccepted(request,42,"hash","other",4000,now));
        Assert.Throws<ArgumentException>(()=>PreparationRules.EnsureAccepted(request,42,"hash","hash",4500,now));
        Assert.Throws<ArgumentException>(()=>PreparationRules.EnsureAccepted(request,42,"hash","hash",4000,now.AddMinutes(10)));
    }
}
