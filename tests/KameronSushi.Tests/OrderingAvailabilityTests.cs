using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Ordering;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;
namespace KameronSushi.Tests;
public sealed class OrderingAvailabilityTests
{
    [Fact] public async Task AvailabilityUsesReceptionPolicyRatherThanOnlyAnOpenCashShift()
    {
        var controller=new CustomerOrderingController(null!,null!,new ClosedOrderingStore());
        var response=await controller.GetAvailability(CancellationToken.None);
        var availability=Assert.IsType<CustomerOrderingAvailability>(Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.False(availability.IsOpen);
    }
    [Fact] public void ScheduleAndExtensionsRequireAdministrator()
    {
        var attribute=Assert.Single(typeof(OrderingAdminController).GetCustomAttributes(typeof(AuthorizeAttribute),true).Cast<AuthorizeAttribute>());
        Assert.Equal("administrador",attribute.Roles);
    }
    private sealed class ClosedOrderingStore:IOrderingStore
    {
        public Task<OrderingConfiguration> GetAsync(CancellationToken token)=>Task.FromResult(new OrderingConfiguration(OrderingPolicy.Default,
            new(false,"Corte alcanzado",null,null,false,false,null,null)));
        public Task<OrderingConfiguration> SaveAsync(OrderingSchedule schedule,CancellationToken token)=>throw new NotSupportedException();
        public Task<OrderingConfiguration> ControlAsync(OrderingControl control,CancellationToken token)=>throw new NotSupportedException();
    }
}
