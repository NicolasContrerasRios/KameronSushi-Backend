using System.Reflection;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Xunit;
namespace KameronSushi.Tests;
public sealed class PreparationRequestsControllerTests
{
    private static (CustomerPreparationRequestsController,PreparationStoreSpy) Create(string? token)
    {
        var customer=DispatchProxy.Create<ICustomerAppStore,ReceiptStoreProxy>();var store=new PreparationStoreSpy();
        var controller=new CustomerPreparationRequestsController(store,customer){ControllerContext=new(){HttpContext=new DefaultHttpContext()}};
        if(token is not null)controller.Request.Headers.Authorization="Bearer "+token;return(controller,store);
    }
    [Theory][InlineData(null)][InlineData("expired")]
    public async Task AllCustomerActionsRequireSession(string? token)
    {
        var (controller,spy)=Create(token);
        Assert.IsType<UnauthorizedResult>(await controller.Get(Guid.NewGuid(),default));
        Assert.IsType<UnauthorizedResult>(await controller.Decide(Guid.NewGuid(),new(1,true),default));
        Assert.IsType<UnauthorizedResult>(await controller.Create(new(Guid.NewGuid(),"retiro","efectivo",new("A","56912345678"),null,[]),default));
        Assert.Equal(0,spy.Calls);
    }
    [Fact] public async Task OwnershipComesFromSessionAndOtherCustomersReceive404()
    {
        var (controller,spy)=Create("valid");
        Assert.IsType<NotFoundResult>(await controller.Get(Guid.NewGuid(),default));Assert.Equal(42,spy.Owner);
        Assert.IsType<NotFoundResult>(await controller.Decide(Guid.NewGuid(),new(1,false),default));Assert.Equal(42,spy.Owner);
    }
    [Fact] public void StaffListAndAnswerRequireCashierOrAdministrator()=>
        Assert.Equal("administrador,caja",typeof(StaffPreparationRequestsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    [Fact] public async Task AReplyAlreadyTakenByAnotherCashierReturnsConflict()
    {
        var controller=new StaffPreparationRequestsController(new PreparationStoreSpy(),new NoPush()) {
            ControllerContext=new(){HttpContext=new DefaultHttpContext {User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"10")],"test"))}}
        };
        var response=Assert.IsType<ObjectResult>(await controller.Answer(Guid.NewGuid(),new(1,15,20),default));
        Assert.Equal(409,response.StatusCode);
    }
    private sealed class NoPush:IPushNotificationService
    {
        public Task NotifyLocalOpenedAsync(CancellationToken ct)=>Task.CompletedTask;
        public Task NotifyOrderReadyAsync(long id,CancellationToken ct)=>Task.CompletedTask;
        public Task NotifyOrderOutForDeliveryAsync(long id,CancellationToken ct)=>Task.CompletedTask;
    }
}
internal sealed class PreparationStoreSpy:IPreparationRequestStore
{
    public int Calls;public long Owner;
    public Task<PreparationRequest> CreatePreparationRequestAsync(CreateCustomerOrder request,long customerId,CancellationToken token){Calls++;Owner=customerId;throw new NotSupportedException();}
    public Task<PreparationRequest?> GetPreparationRequestAsync(Guid id,long customerId,CancellationToken token){Calls++;Owner=customerId;return Task.FromResult<PreparationRequest?>(null);}
    public Task<IReadOnlyList<PreparationRequest>> GetPreparationRequestsAsync(CancellationToken token)=>throw new NotSupportedException();
    public Task<PreparationRequest?> AnswerPreparationRequestAsync(Guid id,AnswerPreparationRequest answer,long userId,CancellationToken token)=>throw new ArgumentException("La solicitud ya fue respondida en otra caja.");
    public Task<PreparationRequest?> DecidePreparationRequestAsync(Guid id,DecidePreparationRequest decision,long customerId,CancellationToken token){Calls++;Owner=customerId;return Task.FromResult<PreparationRequest?>(null);}
}
