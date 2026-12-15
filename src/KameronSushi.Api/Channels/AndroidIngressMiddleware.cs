using Microsoft.Extensions.Options;

namespace KameronSushi.Api.Channels;

public sealed class MobileChannelOptions
{
    // Desktop-only operation until the owner explicitly enables the mobile channel.
    public bool AndroidEnabled { get; set; }
}

public sealed class AndroidIngressMiddleware(RequestDelegate next,IOptions<MobileChannelOptions> options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var mobile=context.Request.Path.StartsWithSegments("/api/customer",StringComparison.OrdinalIgnoreCase)
            ||context.Request.Path.StartsWithSegments("/api/demo",StringComparison.OrdinalIgnoreCase);
        if(options.Value.AndroidEnabled||!mobile){await next(context);return;}
        if(HttpMethods.IsGet(context.Request.Method)&&context.Request.Path.Equals("/api/customer/availability",StringComparison.OrdinalIgnoreCase))
        {
            await context.Response.WriteAsJsonAsync(new {isOpen=false,androidEnabled=false,message="El local está atendiendo únicamente desde caja."},context.RequestAborted);
            return;
        }
        context.Response.StatusCode=StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl="no-store";
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails {
            Status=503,Title="Aplicación móvil deshabilitada temporalmente",
            Detail="El local está atendiendo únicamente desde caja. Los pedidos y registros desde la app no están disponibles por ahora.",
            Extensions={ ["code"]="ANDROID_CHANNEL_DISABLED" }
        },context.RequestAborted);
    }
}
