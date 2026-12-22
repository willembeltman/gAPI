using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Test.Integration;

internal sealed class AuthenticationTestDbContextFactory(DbContextOptions? options = null) : IDbContextFactory<AuthenticationDbContext<AuthUser>>
{
    private readonly DbContextOptions Options = options ?? new DbContextOptionsBuilder()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;
    private int Count;
    private int Lookups;
    private int TokenLookups;
    public int ContextCount => Volatile.Read(ref Count);
    public int LookupCount => Volatile.Read(ref Lookups);
    public int TokenLookupCount => Volatile.Read(ref TokenLookups);

    public AuthenticationDbContext<AuthUser> CreateDbContext()
    {
        Interlocked.Increment(ref Count);
        return new AuthenticationTestDbContext(Options, () => Interlocked.Increment(ref Lookups), () => Interlocked.Increment(ref TokenLookups));
    }
}
