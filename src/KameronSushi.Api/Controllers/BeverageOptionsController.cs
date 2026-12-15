using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace KameronSushi.Api.Controllers;
[ApiController,Authorize(Roles="administrador"),Route("api/admin/products/{productId:long}/beverage-options")]
public sealed class BeverageOptionsController(IBeverageOptionStore store):ControllerBase
{
    [HttpGet] public async Task<IActionResult> List(long productId,CancellationToken ct)
    {try{return Ok(await store.GetBeverageOptionsAsync(productId,ct));}catch(ArgumentException ex){return BadRequest(ex.Message);}}
    [HttpPost] public Task<IActionResult> Create(long productId,SaveBeverageOption value,CancellationToken ct)=>Save(productId,null,value,ct);
    [HttpPut("{optionId:long}")] public Task<IActionResult> Update(long productId,long optionId,SaveBeverageOption value,CancellationToken ct)=>Save(productId,optionId,value,ct);
    private async Task<IActionResult> Save(long productId,long? id,SaveBeverageOption value,CancellationToken ct)
    {try{return Ok(await store.SaveBeverageOptionAsync(productId,id,value,ct));}catch(ArgumentException ex){return Problem(statusCode:400,title:"Opción de bebida inválida",detail:ex.Message);}}
    public sealed record Availability(bool Available);
    [HttpPatch("{optionId:long}/availability")]
    public async Task<IActionResult> SetAvailability(long productId,long optionId,Availability value,CancellationToken ct)
    {try{var result=await store.SetBeverageOptionAvailabilityAsync(productId,optionId,value.Available,ct);return result is null?NotFound():Ok(result);}catch(ArgumentException ex){return BadRequest(ex.Message);}}
}
