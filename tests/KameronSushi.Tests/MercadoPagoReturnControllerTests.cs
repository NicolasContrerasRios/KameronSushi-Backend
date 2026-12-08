using KameronSushi.Api.Controllers;
using KameronSushi.Infrastructure.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace KameronSushi.Tests;

public sealed class MercadoPagoReturnControllerTests
{
    [Fact]
    public void SuccessReturn_RedirectsFromHttpsEndpointToAndroidDeepLink()
    {
        var operationId = Guid.Parse("4cdebe08-1d82-4e6f-a9da-e7fc37aa0dcb");
        var controller = new MercadoPagoReturnController(Options.Create(new MercadoPagoOptions
        {
            ReturnScheme = "kameronsushi"
        }));

        var result = Assert.IsType<RedirectResult>(controller.ReturnToApp("success", operationId, demo: true));

        Assert.Equal(
            $"kameronsushi://payment/success?operation_id={operationId:D}&demo=1",
            result.Url);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("approved")]
    public void UnknownReturnResult_IsRejected(string result)
    {
        var controller = new MercadoPagoReturnController(Options.Create(new MercadoPagoOptions()));

        Assert.IsType<NotFoundResult>(controller.ReturnToApp(result, Guid.NewGuid()));
    }
}
