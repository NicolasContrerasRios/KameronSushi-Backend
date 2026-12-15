using System.Security.Claims;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KameronSushi.Api.Controllers;

[ApiController, AllowAnonymous, Route("api/customer/preparation-requests")]
public sealed class CustomerPreparationRequestsController(IPreparationRequestStore requests,ICustomerAppStore customers):ControllerBase
{
    private async Task<long?> Owner(CancellationToken ct)
    {
        var auth=Request.Headers.Authorization.ToString();
        if(!auth.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase))return null;
        return (await customers.GetSessionCustomerAsync(auth[7..].Trim(),ct))?.CustomerId;
    }
    [HttpPost, EnableRateLimiting("customer-orders")]
    public async Task<IActionResult> Create(CreateCustomerOrder request,CancellationToken ct)
    {
        var owner=await Owner(ct);if(owner is null)return Unauthorized();
        try{return Ok(await requests.CreatePreparationRequestAsync(request,owner.Value,ct));}
        catch(ArgumentException ex) when(ex.Message.StartsWith("LOCAL_CLOSED:",StringComparison.Ordinal))
        {return Problem(statusCode:409,title:"Local cerrado",detail:ex.Message["LOCAL_CLOSED:".Length..].Trim());}
        catch(ArgumentException ex){return Problem(statusCode:400,title:"Solicitud inválida",detail:ex.Message);}
    }
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id,CancellationToken ct)
    {
        var owner=await Owner(ct);if(owner is null)return Unauthorized();
        var value=await requests.GetPreparationRequestAsync(id,owner.Value,ct);return value is null?NotFound():Ok(value);
    }
    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decide(Guid id,DecidePreparationRequest decision,CancellationToken ct)
    {
        var owner=await Owner(ct);if(owner is null)return Unauthorized();
        try{var value=await requests.DecidePreparationRequestAsync(id,decision,owner.Value,ct);return value is null?NotFound():Ok(value);}
        catch(ArgumentException ex){return Problem(statusCode:409,title:"Solicitud actualizada",detail:ex.Message);}
    }
}

[ApiController, Authorize(Roles="administrador,caja"), Route("api/pos/preparation-requests")]
public sealed class StaffPreparationRequestsController(IPreparationRequestStore requests,IPushNotificationService notifications):ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)=>Ok(await requests.GetPreparationRequestsAsync(ct));
    [HttpPost("{id:guid}/answer")]
    public async Task<IActionResult> Answer(Guid id,AnswerPreparationRequest answer,CancellationToken ct)
    {
        if(!long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var userId))return Unauthorized();
        try{var value=await requests.AnswerPreparationRequestAsync(id,answer,userId,ct);if(value is null)return NotFound();
            try{await notifications.NotifyPreparationRequestAsync(value,ct);}catch(Exception){ /* The saved response remains valid if push is unavailable. */ }
            return Ok(value);}
        catch(ArgumentException ex){return Problem(statusCode:409,title:"No se pudo responder",detail:ex.Message);}
    }
}
