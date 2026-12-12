using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Ordering;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace KameronSushi.Api.Controllers;
[ApiController]
[Authorize(Roles = "administrador")]
[Route("api/admin/ordering")]
public sealed class OrderingAdminController(IOrderingStore store) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OrderingConfiguration>> Get(CancellationToken token) => Ok(await store.GetAsync(token));
    [HttpPut]
    public async Task<ActionResult<OrderingConfiguration>> Save(OrderingSchedule schedule, CancellationToken token)
    {
        try { return Ok(await store.SaveAsync(schedule, token)); }
        catch (ArgumentException ex) { return BadRequest(new ProblemDetails { Title="Horario inválido", Detail=ex.Message }); }
    }
    [HttpPost("control")]
    public async Task<ActionResult<OrderingConfiguration>> Control(OrderingControl request, CancellationToken token)
    {
        try { return Ok(await store.ControlAsync(request, token)); }
        catch (ArgumentException ex) { return BadRequest(new ProblemDetails { Title="No se pudo cambiar la recepción", Detail=ex.Message }); }
    }
}

[ApiController]
[Authorize(Roles = "administrador,caja")]
[Route("api/pos/ordering-status")]
public sealed class OrderingStatusController(IOrderingStore store) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OrderingStatus>> Get(CancellationToken token) => Ok((await store.GetAsync(token)).Status);
}
