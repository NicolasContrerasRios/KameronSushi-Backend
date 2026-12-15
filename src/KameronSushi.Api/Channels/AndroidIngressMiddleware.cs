using Microsoft.Extensions.Options;

namespace KameronSushi.Api.Channels;

public sealed class MobileChannelOptions
{
    // Customer accounts remain enabled; this flag controls real mobile ordering.
    public bool AndroidEnabled { get; set; }
}

public sealed class AndroidIngressMiddleware(RequestDelegate next, IOptions<MobileChannelOptions> options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var mobile = path.StartsWithSegments("/api/customer", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/demo", StringComparison.OrdinalIgnoreCase);
        if (options.Value.AndroidEnabled || !mobile) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        bool Is(string value) => path.Equals(value, StringComparison.OrdinalIgnoreCase);
        // Use the existing validated Google/account flow and persistent customer sessions.
        if (HttpMethods.IsPost(context.Request.Method) && (Is("/api/customer/auth/google") || Is("/api/customer/auth/logout"))
            || HttpMethods.IsDelete(context.Request.Method) && Is("/api/customer/account"))
        { await next(context); return; }
        if (HttpMethods.IsGet(context.Request.Method))
        {
            if (Is("/api/customer/orders"))
            { await context.Response.WriteAsJsonAsync(Array.Empty<object>(), ct); return; }
            if (Is("/api/customer/catalog") || Is("/api/customer/complements") || Is("/api/customer/account")
                || Is("/api/customer/home") || Is("/api/customer/availability"))
            { await next(context); return; }
        }
        if (path.StartsWithSegments("/api/customer/notifications/devices"))
        { context.Response.StatusCode = 204; return; }
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails {
            Status = 503, Title = "Pedidos desde la app suspendidos",
            Detail = "Puedes explorar la app y armar tu carrito. Los pedidos están suspendidos temporalmente: no se guardó ninguna compra, no se envió al local y no se realizó ningún cobro.",
            Extensions = { ["code"] = "ANDROID_CHANNEL_DISABLED" }
        }, ct);
    }
}
