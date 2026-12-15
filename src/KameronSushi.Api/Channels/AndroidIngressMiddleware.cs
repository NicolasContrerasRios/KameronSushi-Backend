using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Customers;
using Microsoft.Extensions.Options;

namespace KameronSushi.Api.Channels;

public sealed class MobileChannelOptions
{
    // Enables real mobile writes only when explicitly authorized by the owner.
    public bool AndroidEnabled { get; set; }
}

public sealed class AndroidIngressMiddleware(RequestDelegate next, IOptions<MobileChannelOptions> options,
    MobilePreviewSessions sessions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var mobile = path.StartsWithSegments("/api/customer", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/demo", StringComparison.OrdinalIgnoreCase);
        if (options.Value.AndroidEnabled || !mobile) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        var token = context.Request.Headers.Authorization.ToString();
        token = token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token[7..].Trim() : "";
        var session = sessions.Find(token);
        bool Is(string value) => path.Equals(value, StringComparison.OrdinalIgnoreCase);
        if (HttpMethods.IsPost(context.Request.Method) && Is("/api/customer/auth/google"))
        {
            LoginCustomerWithGoogle? request;
            try { request = await context.Request.ReadFromJsonAsync<LoginCustomerWithGoogle>(ct); }
            catch (System.Text.Json.JsonException) { context.Response.StatusCode = 400; return; }
            if (request is null || string.IsNullOrWhiteSpace(request.IdToken)
                || !System.Text.RegularExpressions.Regex.IsMatch(request.Phone ?? "", @"^569[0-9]{8}$"))
            { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { detail = "Ingresa los 8 dígitos de tu teléfono, sin el 9." }, ct); return; }
            var identity = await context.RequestServices.GetRequiredService<IGoogleTokenValidator>().ValidateAsync(request.IdToken, ct);
            if (identity is null) { context.Response.StatusCode = 401; return; }
            await context.Response.WriteAsJsonAsync(sessions.Create(identity, request.Phone!), ct);
            return;
        }
        if (HttpMethods.IsGet(context.Request.Method))
        {
            if (Is("/api/customer/home"))
            {
                var store = context.RequestServices.GetRequiredService<ICustomerAppStore>();
                var home = await store.GetHomeAsync(null, ct);
                await context.Response.WriteAsJsonAsync(home with { Customer = session?.Customer }, ct);
                return;
            }
            if (Is("/api/customer/account") && session is not null)
            { await context.Response.WriteAsJsonAsync(session.Customer, ct); return; }
            if (Is("/api/customer/orders"))
            { await context.Response.WriteAsJsonAsync(Array.Empty<object>(), ct); return; }
            if (Is("/api/customer/catalog") || Is("/api/customer/complements") || Is("/api/customer/account")
                || Is("/api/customer/availability"))
            { await next(context); return; }
        }
        if (HttpMethods.IsPost(context.Request.Method) && Is("/api/customer/auth/logout"))
        { sessions.Remove(token); context.Response.StatusCode = 204; return; }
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
