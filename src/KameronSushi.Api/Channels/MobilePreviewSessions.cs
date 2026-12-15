using System.Security.Cryptography;
using KameronSushi.Application.Customers;
using Microsoft.Extensions.Caching.Memory;

namespace KameronSushi.Api.Channels;

// Temporary access is never stored in PostgreSQL or exposed to desktop/customer lists.
public sealed class MobilePreviewSessions : IDisposable
{
    private readonly MemoryCache sessions = new(new MemoryCacheOptions { SizeLimit = 10000 });
    public CustomerSession Create(VerifiedGoogleIdentity identity, string phone)
    {
        var token = "preview_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = DateTimeOffset.UtcNow.AddHours(12);
        var session = new CustomerSession(token, expires, new CustomerProfile(-1, identity.Name, phone, identity.Email, 0));
        sessions.Set(token, session, new MemoryCacheEntryOptions { AbsoluteExpiration = expires, Size = 1 });
        return session;
    }
    public CustomerSession? Find(string token) => sessions.TryGetValue(token, out CustomerSession? value) ? value : null;
    public void Remove(string token) => sessions.Remove(token);
    public void Dispose() => sessions.Dispose();
}
