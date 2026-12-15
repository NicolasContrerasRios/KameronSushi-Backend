using System.Reflection;
using System.Text;
using System.Text.Json;
using KameronSushi.Api.Channels;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Customers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace KameronSushi.Tests;
public sealed class AndroidIngressTests
{
    private static async Task<(DefaultHttpContext Context,int Calls)> Invoke(string path,string method,bool enabled=false,
        MobilePreviewSessions? sessions=null, IServiceProvider? services=null,string? token=null,string? body=null)
    {
        var context=new DefaultHttpContext();context.Request.Path=path;context.Request.Method=method;context.Response.Body=new MemoryStream();var calls=0;
        if(services is not null)context.RequestServices=services;
        if(token is not null)context.Request.Headers.Authorization="Bearer "+token;
        if(body is not null){context.Request.ContentType="application/json";context.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(body));}
        using var ownSessions=sessions is null?new MobilePreviewSessions():null;
        var middleware=new AndroidIngressMiddleware(_=>{calls++;return Task.CompletedTask;},Options.Create(new MobileChannelOptions{AndroidEnabled=enabled}),sessions??ownSessions!);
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
    public async Task RejectsBusinessWritesBeforeAnyControllerOrStoreRuns(string path,string method)
    {
        var (context,calls)=await Invoke(path,method);Assert.Equal(0,calls);Assert.Equal(503,context.Response.StatusCode);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);Assert.Equal("ANDROID_CHANNEL_DISABLED",json.RootElement.GetProperty("code").GetString());
        Assert.Contains("no se guardó",json.RootElement.GetProperty("detail").GetString());
    }
    [Theory][InlineData("/api/customer/catalog")][InlineData("/api/customer/complements")][InlineData("/api/customer/availability")]
    public async Task AllowsBrowsingAndActualOpeningStatus(string path)
    {var (_,calls)=await Invoke(path,"GET");Assert.Equal(1,calls);}
    [Theory][InlineData("/api/pos/orders","POST")][InlineData("/api/auth/login","POST")][InlineData("/api/admin/products","GET")][InlineData("/api/kitchen/orders","GET")][InlineData("/hubs/desktop-updates","GET")][InlineData("/api/webhooks/mercadopago","POST")]
    public async Task PreservesDesktopAndExistingPaymentReconciliation(string path,string method)
    {var (_,calls)=await Invoke(path,method);Assert.Equal(1,calls);}
    [Fact] public async Task CanBeReenabledExplicitly()
    {var (_,calls)=await Invoke("/api/customer/orders","POST",true);Assert.Equal(1,calls);}
    [Fact] public async Task GoogleAccessUsesOnlyTemporaryMemoryAndLogoutRemovesIt()
    {
        using var sessions=new MobilePreviewSessions();
        using var services=new ServiceCollection().AddSingleton<IGoogleTokenValidator>(new GoogleValidator()).BuildServiceProvider();
        var (context,calls)=await Invoke("/api/customer/auth/google","POST",sessions:sessions,services:services,
            body:JsonSerializer.Serialize(new {idToken="valid",phone="56912345678"}));
        Assert.Equal(0,calls);Assert.Equal(200,context.Response.StatusCode);
        using var json=await JsonDocument.ParseAsync(context.Response.Body);var token=json.RootElement.GetProperty("token").GetString()!;
        Assert.StartsWith("preview_",token);Assert.NotNull(sessions.Find(token));
        var (account,accountCalls)=await Invoke("/api/customer/account","GET",sessions:sessions,token:token);
        Assert.Equal(0,accountCalls);using var profile=await JsonDocument.ParseAsync(account.Response.Body);
        Assert.Equal(-1,profile.RootElement.GetProperty("customerId").GetInt64());Assert.Equal(0,profile.RootElement.GetProperty("points").GetInt32());
        var (logout,logoutCalls)=await Invoke("/api/customer/auth/logout","POST",sessions:sessions,token:token);
        Assert.Equal(204,logout.Response.StatusCode);Assert.Equal(0,logoutCalls);Assert.Null(sessions.Find(token));
    }
    [Theory][InlineData("bad","56912345678",401)][InlineData("valid","123",400)]
    public async Task TemporaryGoogleAccessStillValidatesIdentityAndPhone(string identity,string phone,int status)
    {
        using var services=new ServiceCollection().AddSingleton<IGoogleTokenValidator>(new GoogleValidator()).BuildServiceProvider();
        var (context,calls)=await Invoke("/api/customer/auth/google","POST",services:services,body:JsonSerializer.Serialize(new {idToken=identity,phone}));
        Assert.Equal(status,context.Response.StatusCode);Assert.Equal(0,calls);
    }
    [Fact] public async Task PreviewHomeReadsCatalogDataWithoutLookingUpOrSavingACustomer()
    {
        using var sessions=new MobilePreviewSessions();var session=sessions.Create(new("subject","preview@example.invalid","Preview"),"56912345678");
        var store=DispatchProxy.Create<ICustomerAppStore,ReadOnlyHomeStore>();
        using var services=new ServiceCollection().AddSingleton(store).BuildServiceProvider();
        var (context,calls)=await Invoke("/api/customer/home","GET",sessions:sessions,services:services,token:session.Token);
        Assert.Equal(0,calls);using var json=await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("Preview",json.RootElement.GetProperty("customer").GetProperty("name").GetString());
        Assert.True(json.RootElement.GetProperty("isOpen").GetBoolean());
        var (history,_)=await Invoke("/api/customer/orders","GET",sessions:sessions,token:session.Token);
        using var orders=await JsonDocument.ParseAsync(history.Response.Body);Assert.Equal(0,orders.RootElement.GetArrayLength());
    }
    [Fact] public async Task DeviceRegistrationIsAcknowledgedWithoutPersistence()
    {var (context,calls)=await Invoke("/api/customer/notifications/devices","POST");Assert.Equal(204,context.Response.StatusCode);Assert.Equal(0,calls);}
    private sealed class GoogleValidator:IGoogleTokenValidator
    {
        public Task<VerifiedGoogleIdentity?> ValidateAsync(string token,CancellationToken ct)=>Task.FromResult<VerifiedGoogleIdentity?>(token=="valid"?new("subject","preview@example.invalid","Preview"):null);
    }
    public class ReadOnlyHomeStore:DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            Assert.Equal("GetHomeAsync",method!.Name);Assert.Null(args![0]);
            return Task.FromResult(new CustomerHome(true,null,[],[]));
        }
    }
}
