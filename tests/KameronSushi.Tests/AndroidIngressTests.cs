using System.Text.Json;
using KameronSushi.Api.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace KameronSushi.Tests;
public sealed class AndroidIngressTests
{
    private static async Task<(DefaultHttpContext Context,int Calls)> Invoke(string path,string method,bool enabled=false,string? token=null)
    {
        var context=new DefaultHttpContext();context.Request.Path=path;context.Request.Method=method;context.Response.Body=new MemoryStream();var calls=0;
        if(token is not null)context.Request.Headers.Authorization="Bearer "+token;
        var middleware=new AndroidIngressMiddleware(_=>{calls++;return Task.CompletedTask;},Options.Create(new MobileChannelOptions{AndroidEnabled=enabled}));
        await middleware.InvokeAsync(context);context.Response.Body.Position=0;return(context,calls);
    }
    [Theory]
    [InlineData("/api/customer/orders","POST")]
    [InlineData("/api/customer/preparation-requests","POST")]
    [InlineData("/api/customer/auth/register","POST")]
    [InlineData("/api/customer/payments/mercadopago/checkout","POST")]
    [InlineData("/api/customer/payments/mercadopago/00000000-0000-0000-0000-000000000001","GET")]
    [InlineData("/api/demo/payments/mercadopago/checkout","POST")]
    [InlineData("/api/customer/unknown-future-write","PUT")]
    public async Task RejectsOrderAndPaymentWritesEvenWithCustomerSession(string path,string method)
    {
        var (context,calls)=await Invoke(path,method,token:"customer-session");Assert.Equal(0,calls);Assert.Equal(503,context.Response.StatusCode);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);Assert.Equal("ANDROID_CHANNEL_DISABLED",json.RootElement.GetProperty("code").GetString());
        Assert.Contains("no se guardó",json.RootElement.GetProperty("detail").GetString());
    }
    [Theory][InlineData("/api/customer/catalog")][InlineData("/api/customer/complements")][InlineData("/api/customer/availability")]
    [InlineData("/api/customer/home")][InlineData("/api/customer/account")]
    public async Task AllowsBrowsingAndPersistentCustomerProfile(string path)
    {var (_,calls)=await Invoke(path,"GET",token:"customer-session");Assert.Equal(1,calls);}
    [Theory][InlineData("/api/customer/auth/google","POST")][InlineData("/api/customer/auth/logout","POST")][InlineData("/api/customer/account","DELETE")]
    public async Task RoutesGoogleAndAccountLifecycleThroughNormalValidatedControllers(string path,string method)
    {var (_,calls)=await Invoke(path,method);Assert.Equal(1,calls);}
    [Theory][InlineData("/api/pos/orders","POST")][InlineData("/api/auth/login","POST")][InlineData("/api/admin/products","GET")][InlineData("/api/kitchen/orders","GET")][InlineData("/hubs/desktop-updates","GET")][InlineData("/api/webhooks/mercadopago","POST")]
    public async Task PreservesDesktopAndExistingPaymentReconciliation(string path,string method)
    {var (_,calls)=await Invoke(path,method);Assert.Equal(1,calls);}
    [Fact] public async Task CanBeReenabledExplicitly()
    {var (_,calls)=await Invoke("/api/customer/orders","POST",true);Assert.Equal(1,calls);}
    [Fact] public async Task OrderHistoryIsEmptyWhileOrderingIsSuspended()
    {
        var (context,calls)=await Invoke("/api/customer/orders","GET",token:"customer-session");Assert.Equal(0,calls);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);Assert.Equal(0,json.RootElement.GetArrayLength());
    }
    [Fact] public async Task DeviceRegistrationIsAcknowledgedWithoutPersistence()
    {var (context,calls)=await Invoke("/api/customer/notifications/devices","POST");Assert.Equal(204,context.Response.StatusCode);Assert.Equal(0,calls);}
}
