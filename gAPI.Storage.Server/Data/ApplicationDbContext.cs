using gAPI.Storage.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Storage.Server.Data;

public class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options)
    : DbContext(options)
{
    public DbSet<StorageFile> StorageFiles => Set<StorageFile>();
    public DbSet<StorageFileToken> StorageFileTokens => Set<StorageFileToken>();
    public DbSet<StorageFileChunk> StorageFileChunks => Set<StorageFileChunk>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StorageFile>().HasIndex(a => a.Key).IsUnique();
        modelBuilder.Entity<StorageFileToken>().HasIndex(a => a.Token).IsUnique();
        modelBuilder.Entity<StorageFileToken>().HasIndex(a => a.DateTime);
        modelBuilder.Entity<StorageFileToken>().HasOne<StorageFile>().WithMany()
            .HasForeignKey(a => a.StorageFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<StorageFileChunk>().HasKey(a => new { a.StorageFileId, a.Sequence });
        modelBuilder.Entity<StorageFileChunk>().HasOne<StorageFile>().WithMany()
            .HasForeignKey(a => a.StorageFileId).OnDelete(DeleteBehavior.Cascade);
    }
}
