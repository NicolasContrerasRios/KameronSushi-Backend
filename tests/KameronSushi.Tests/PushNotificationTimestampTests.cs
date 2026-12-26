using System.Globalization;
using KameronSushi.Infrastructure.Notifications;
using Xunit;

namespace KameronSushi.Tests;

public sealed class PushNotificationTimestampTests
{
    [Fact]
    public void SystemTrayAndApplicationReceiveTheSameUtcInstantAcrossMidnight()
    {
        var local = new DateTimeOffset(2026, 12, 25, 23, 59, 30, TimeSpan.FromHours(-3));
        var request = Guid.NewGuid();
        var message = PushNotificationMessageFactory.Create(["test-installation"], "Title", "Body", "tiempo_preparacion", null, request, local);
        Assert.Equal(DateTimeKind.Utc, message.Android.Notification.EventTimestamp.Kind);
        Assert.Equal(local.UtcDateTime, message.Android.Notification.EventTimestamp);
        Assert.Equal(local.ToUnixTimeMilliseconds(), DateTimeOffset.Parse(message.Data["eventAt"], CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        Assert.Equal(26, message.Android.Notification.EventTimestamp.Day);
        Assert.Equal(request.ToString(), message.Data["requestId"]);
        Assert.Equal("orders", message.Android.Notification.ChannelId);
    }

    [Theory]
    [InlineData("tiempo_preparacion", 10)]
    [InlineData("local_abierto", 30)]
    [InlineData("pedido_listo", 60)]
    [InlineData("pedido_en_reparto", 60)]
    public void RealtimeAlertsExpireInsteadOfArrivingOnAnotherDay(string type, int minutes)
    {
        var message = PushNotificationMessageFactory.Create(["test-installation"], "Title", "Body", type, 7, null, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.FromMinutes(minutes), message.Android.TimeToLive);
        Assert.Equal("7", message.Data["orderId"]);
        Assert.Equal(type == "local_abierto" ? "local_updates" : "orders", message.Android.Notification.ChannelId);
    }
}
