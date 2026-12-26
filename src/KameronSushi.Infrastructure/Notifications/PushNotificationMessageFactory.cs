using System.Globalization;
using FirebaseAdmin.Messaging;

namespace KameronSushi.Infrastructure.Notifications;

public static class PushNotificationMessageFactory
{
    public static MulticastMessage Create(IReadOnlyList<string> installations, string title, string body,
        string eventType, long? orderId, Guid? requestId, DateTimeOffset eventTime)
    {
        var utc = eventTime.ToUniversalTime();
        var data = new Dictionary<string, string>
        {
            ["type"] = eventType,
            ["eventAt"] = utc.ToString("O", CultureInfo.InvariantCulture)
        };
        if (orderId is long id) data["orderId"] = id.ToString(CultureInfo.InvariantCulture);
        if (requestId is Guid request) data["requestId"] = request.ToString();
        return new MulticastMessage
        {
            Fids = installations,
            Notification = new Notification { Title = title, Body = body },
            Data = data,
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                TimeToLive = TimeSpan.FromMinutes(eventType == "tiempo_preparacion" ? 10 : eventType == "local_abierto" ? 30 : 60),
                Notification = new AndroidNotification
                {
                    ChannelId = eventType == "local_abierto" ? "local_updates" : "orders",
                    Sound = "default",
                    EventTimestamp = utc.UtcDateTime
                }
            }
        };
    }
}
