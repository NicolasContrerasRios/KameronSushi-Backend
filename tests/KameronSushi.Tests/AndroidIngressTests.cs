using System.Text.Json;
using KameronSushi.Api.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace KameronSushi.Tests;
public sealed class AndroidIngressTests
{
    private static async Task<(DefaultHttpContext Context,int Calls)> Invoke(string path,string method,bool enabled=false)
    {
        var context=new DefaultHttpContext();context.Request.Path=path;context.Request.Method=method;context.Response.Body=new MemoryStream();var calls=0;
        var middleware=new AndroidIngressMiddleware(_=>{calls++;return Task.CompletedTask;},Options.Create(new MobileChannelOptions{AndroidEnabled=enabled}));
        await middleware.InvokeAsync(context);context.Response.Body.Position=0;return(context,calls);
    }
    [Theory]
    [InlineData("/api/customer/orders","POST")]
    [InlineData("/api/customer/preparation-requests","POST")]
    [InlineData("/api/customer/auth/google","POST")]
    [InlineData("/api/customer/notifications/devices","PUT")]
    [InlineData("/api/customer/payments/mercadopago/checkout","POST")]
    [InlineData("/api/customer/payments/mercadopago/00000000-0000-0000-0000-000000000001","GET")]
    [InlineData("/api/demo/payments/mercadopago/checkout","POST")]
    public async Task RejectsMobileBeforeAnyControllerOrStoreRuns(string path,string method)
    {
        var (context,calls)=await Invoke(path,method);Assert.Equal(0,calls);Assert.Equal(503,context.Response.StatusCode);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);Assert.Equal("ANDROID_CHANNEL_DISABLED",json.RootElement.GetProperty("code").GetString());
    }
    [Fact] public async Task ReportsMobileClosedWithoutReadingTheDatabase()
    {
        var (context,calls)=await Invoke("/api/customer/availability","GET");Assert.Equal(0,calls);Assert.Equal(200,context.Response.StatusCode);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);Assert.False(json.RootElement.GetProperty("isOpen").GetBoolean());
    }
    [Theory][InlineData("/api/pos/orders","POST")][InlineData("/api/auth/login","POST")][InlineData("/api/admin/products","GET")][InlineData("/api/kitchen/orders","GET")][InlineData("/hubs/desktop-updates","GET")][InlineData("/api/webhooks/mercadopago","POST")]
    public async Task PreservesDesktopAndExistingPaymentReconciliation(string path,string method)
    {var (_,calls)=await Invoke(path,method);Assert.Equal(1,calls);}
    [Fact] public async Task CanBeReenabledExplicitly()
    {var (_,calls)=await Invoke("/api/customer/orders","POST",true);Assert.Equal(1,calls);}
}
