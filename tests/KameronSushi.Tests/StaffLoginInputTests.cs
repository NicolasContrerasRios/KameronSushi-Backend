using KameronSushi.Application.Abstractions;
using KameronSushi.Infrastructure.Configuration;
using KameronSushi.Infrastructure.Persistence;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace KameronSushi.Tests;

public sealed class StaffLoginInputTests
{
    public static IEnumerable<object[]> InvalidIdentifiers() =>
    [
        [null!], [""], ["   "], [new string('x', 151)],
        [new string('x', 255) + "@example.invalid"], ["caja\0admin"]
    ];

    [Theory]
    [MemberData(nameof(InvalidIdentifiers))]
    public async Task InvalidIdentifiersRejectBeforeOpeningDatabaseOrCheckingPassword(string identifier)
    {
        await using var dataSource = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=not_used;Username=not_used;Timeout=1");
        var store = new PostgresAuthStore(dataSource, new UnusedHasher(), Options.Create(new AuthOptions()));
        Assert.Null(await store.LoginAsync(identifier, "1234", null, CancellationToken.None));
    }

    private sealed class UnusedHasher : IPasswordHasher
    {
        public string Hash(string password) => throw new NotSupportedException();
        public bool Verify(string password, string encodedHash) => throw new NotSupportedException();
    }
}
