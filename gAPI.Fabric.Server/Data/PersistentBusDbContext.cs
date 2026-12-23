using gAPI.Fabric.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Fabric.Server.Data;

internal sealed class PersistentBusDbContext(DbContextOptions<PersistentBusDbContext> options) : DbContext(options)
{
    public DbSet<PersistentBusMessage> Messages => Set<PersistentBusMessage>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<PersistentBusMessage>().HasKey(x => x.RequestId);
        builder.Entity<PersistentBusMessage>().HasIndex(x => new { x.ServiceId, x.NextAttemptUtc, x.CreatedUtc });
    }
}
