using System.Reflection;
using System.Security.Claims;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using KameronSushi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;
public sealed class DeferredPaymentTests
{
    [Theory][InlineData(7500,8000,8000)][InlineData(7500,7500,0)][InlineData(7500,8000,1000)]
    public void SupportsExactElectronicPaymentOrChangeCoveredByCash(decimal total,decimal paid,decimal cash) =>
        DeferredPaymentRules.ValidateAmounts(total,paid,cash);
    [Theory][InlineData(7500,7000,7000)][InlineData(7500,8000,0)][InlineData(7500,8000,499)][InlineData(0,1000,1000)]
    public void RejectsIncompleteOrInvalidChange(decimal total,decimal paid,decimal cash) =>
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ValidateAmounts(total,paid,cash));
    [Theory][InlineData("en_preparacion")][InlineData("listo")][InlineData("en_reparto")][InlineData("entregado")]
    public void PreparationAndDeliveryStatusDoNotPreventCollectingAnUnpaidLocalOrder(string state) =>
        Assert.True(DeferredPaymentRules.ShouldCollect(true,null,Guid.NewGuid(),"local",state));
    [Theory][InlineData("en_preparacion")][InlineData("listo")][InlineData("en_reparto")][InlineData("entregado")]
    public void AndroidManualOrdersCanBeCollectedRegardlessOfPreparationState(string state) =>
        Assert.True(DeferredPaymentRules.ShouldCollect(true,null,Guid.NewGuid(),"web",state));
    [Theory][InlineData(5000,false,true)][InlineData(5000,true,false)][InlineData(0,false,false)]
    public void OnlyPositiveManualCustomerOrdersArePayLater(decimal total,bool online,bool expected) =>
        Assert.Equal(expected,DeferredPaymentRules.IsCustomerPaymentPending(total,online));
    [Fact] public void RetryingSameCollectionIsAReadButAnotherBoxCannotChargeAgain()
    {
        var request=Guid.NewGuid();
        Assert.False(DeferredPaymentRules.ShouldCollect(false,request,request,"local","listo"));
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ShouldCollect(false,request,Guid.NewGuid(),"local","listo"));
        Assert.False(DeferredPaymentRules.ShouldCollect(false,request,request,"web","entregado",hasApprovedPayment:true));
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ShouldCollect(false,request,Guid.NewGuid(),"web","entregado",hasApprovedPayment:true));
    }
    [Theory][InlineData("otro","listo")][InlineData("web","cancelado")][InlineData("web","pendiente_pago")][InlineData("local","cancelado")][InlineData("local","pendiente_pago")]
    public void DoesNotCollectCancelledOrdersOrBypassOnlineCheckout(string channel,string state) =>
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ShouldCollect(true,null,Guid.NewGuid(),channel,state));
    [Fact] public void OnlineCheckoutsAndPreviouslyApprovedPaymentsCannotBeChargedAsManualPending()
    {
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ShouldCollect(true,null,Guid.NewGuid(),"web","listo",hasOnlinePayment:true));
        Assert.Throws<ArgumentException>(()=>DeferredPaymentRules.ShouldCollect(true,null,Guid.NewGuid(),"web","listo",hasApprovedPayment:true));
    }
    [Fact] public async Task DeferralCannotIncludePaymentsOrBeQueuedAsAnOfflineSale()
    {
        var store=new PostgresPosStore(null!);
        var command=new CreateLocalOrder([new(1,null,null,null)],[],ClientOrderId:Guid.NewGuid(),PayLater:true);
        await Assert.ThrowsAsync<ArgumentException>(()=>store.CreateLocalOrderAsync(command with {Payments=[new("efectivo",1000)]},1,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>store.CreateLocalOrderAsync(command with {IsOfflineSale=true},1,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>store.CreateLocalOrderAsync(command with {ClientOrderId=null},1,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>store.CollectLocalOrderAsync(1,new(Guid.Empty,[new("efectivo",1000)]),1,default));
        await Assert.ThrowsAsync<ArgumentException>(()=>store.CollectLocalOrderAsync(1,new(Guid.NewGuid(),[]),1,default));
    }
    [Fact] public async Task CollectionEndpointUsesTheSavedOrderIdAndAuthenticatedCashier()
    {
        var store=DispatchProxy.Create<IPosStore,DeferredStoreProxy>();var proxy=(DeferredStoreProxy)(object)store;
        var controller=new PosController(store,null!){ControllerContext=new(){HttpContext=new DefaultHttpContext()}};
        controller.HttpContext.User=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"9")],"test"));
        var request=new CollectLocalOrder(Guid.NewGuid(),[new("tarjeta",5000)]);
        Assert.IsType<OkObjectResult>((await controller.CollectOrder(77,request,default)).Result);
        Assert.Equal(77L,proxy.Arguments![0]);Assert.Same(request,proxy.Arguments[1]);Assert.Equal(9L,proxy.Arguments[2]);
    }
    [Fact] public async Task PrinterClaimsCanBeRestrictedToDeferredOrders()
    {
        var store=DispatchProxy.Create<IPosStore,DeferredStoreProxy>();var proxy=(DeferredStoreProxy)(object)store;
        var controller=new KitchenPrintController(store);
        await controller.Claim(new("worker",OnlyDeferred:true),default);
        Assert.Equal(true,proxy.Arguments![2]);
    }
    public class DeferredStoreProxy:DispatchProxy
    {
        public object?[]? Arguments;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            Arguments=args;
            return method!.Name switch {
                "CollectLocalOrderAsync"=>Task.FromResult(new CreatedOrder(77,5000,5000,0,DateTimeOffset.Now,null,7)),
                "ClaimKitchenPrintJobAsync"=>Task.FromResult<KitchenPrintJob?>(null),
                _=>throw new InvalidOperationException(method.Name)};
        }
    }
}
