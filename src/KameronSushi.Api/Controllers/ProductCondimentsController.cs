using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KameronSushi.Api.Controllers;

[ApiController, Authorize(Roles = "administrador"), Route("api/admin/products/{productId:long}/condiments")]
public sealed class ProductCondimentsController(IProductCondimentStore store) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(long productId, CancellationToken ct)
    {
        try { return Ok(await store.GetProductCondimentsAsync(productId, ct)); }
        catch (ArgumentException ex) { return Problem(statusCode: 400, title: "Producto no válido", detail: ex.Message); }
    }

    [HttpPut]
    public async Task<IActionResult> Save(long productId, SaveProductCondiments value, CancellationToken ct)
    {
        try { return Ok(await store.SaveProductCondimentsAsync(productId, value, ct)); }
        catch (ArgumentException ex) { return Problem(statusCode: 400, title: "Aderezos no válidos", detail: ex.Message); }
    }
}
