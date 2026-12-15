using System.Reflection;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Customers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;
namespace KameronSushi.Tests;
public sealed class CustomerOrderReceiptTests
{
    private static (CustomerOrderingController Controller, ReceiptStoreProxy Proxy) Create(string? bearer="valid")
    {
        var store=DispatchProxy.Create<ICustomerAppStore,ReceiptStoreProxy>();
        var proxy=(ReceiptStoreProxy)(object)store;
        var controller=new CustomerOrderingController(null!,store,null!) { ControllerContext=new ControllerContext { HttpContext=new DefaultHttpContext() } };
        if(bearer is not null) controller.Request.Headers.Authorization="Bearer "+bearer;
        return (controller,proxy);
    }
    [Theory] [InlineData(null)] [InlineData("expired")]
    public async Task RequiresAnActiveCustomerSession(string? token)
    {
        var (controller,proxy)=Create(token);
        Assert.IsType<UnauthorizedResult>((await controller.GetOrderReceipt(500,CancellationToken.None)).Result);
        Assert.Equal(0,proxy.ReceiptCalls);
    }
    [Fact] public async Task ReadsByTechnicalIdAndAuthenticatedOwnerNotDisplayedOrderNumber()
    {
        var (controller,proxy)=Create();
        var result=await controller.GetOrderReceipt(500,CancellationToken.None);
        var receipt=Assert.IsType<CustomerOrderReceipt>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(42,proxy.CustomerId); Assert.Equal(500,proxy.OrderId);
        Assert.Equal(3,receipt.OrderNumber); Assert.Single(receipt.Items);
        Assert.Contains("Panko",receipt.Items[0].Details);
    }
    [Fact] public async Task NonOwnedOrMissingOrderReturns404()
    {
        var (controller,proxy)=Create(); proxy.Found=false;
        Assert.IsType<NotFoundResult>((await controller.GetOrderReceipt(501,CancellationToken.None)).Result);
        Assert.Equal(42,proxy.CustomerId);
    }
    [Fact] public async Task InvalidOrderIdIsRejectedBeforeReadingDetails()
    {
        var (controller,proxy)=Create();
        Assert.IsType<BadRequestResult>((await controller.GetOrderReceipt(0,CancellationToken.None)).Result);
        Assert.Equal(0,proxy.ReceiptCalls);
    }
}
public class ReceiptStoreProxy:DispatchProxy
{
    public int ReceiptCalls; public long CustomerId; public long OrderId; public bool Found=true;
    protected override object? Invoke(MethodInfo? method,object?[]? args)
    {
        if(method!.Name==nameof(ICustomerAppStore.GetSessionCustomerAsync))
            return Task.FromResult<CustomerProfile?>((string)args![0]! == "valid" ? new(42,"Cliente","56912345678",null,0) : null);
        if(method.Name==nameof(ICustomerAppStore.GetOrderReceiptAsync)) {
            ReceiptCalls++; CustomerId=(long)args![0]!; OrderId=(long)args[1]!;
            return Task.FromResult<CustomerOrderReceipt?>(Found ? new(3,"listo",DateTimeOffset.UtcNow,"retiro","efectivo",4000,0,0,4000,
                [new("Roll",1,4000,4000,"Pollo. Panko",0)]) : null);
        }
        throw new NotSupportedException(method.Name);
    }
}
