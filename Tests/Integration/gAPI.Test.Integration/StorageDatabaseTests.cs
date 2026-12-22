using gAPI.Storage.Core.Dtos.Requests;
using gAPI.Storage.Server.Config;
using gAPI.Storage.Server.Controllers;
using gAPI.Storage.Server.Data;
using gAPI.Storage.Server.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.Integration;

public class StorageDatabaseTests
{
    [Fact]
    public async Task Save_append_overwrite_download_and_delete_are_database_backed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();

        var service = new StorageServiceBus(factory, new LocalStorageServerConfig("http://localhost"));
        const string key = "User/storage-test";
        var first = Enumerable.Range(0, 620000).Select(i => (byte)(i % 251)).ToArray();
        byte[] extra = [11, 22, 33];
        var save = new SaveRequest { StorageKey = key, FileName = "test.dat", MimeType = "application/octet-stream" };
        Assert.True((await service.SaveStorageFile(save, Stream(first), default)).Success);
        Assert.True((await service.AppendStorageFile(new AppendRequest
        {
            StorageKey = key,
            FileName = save.FileName,
            MimeType = save.MimeType
        }, Stream(extra), default)).Success);

        var info = await service.GetStorageFileUrl(new() { StorageKey = key }, default);
        Assert.Equal(first.Length + extra.Length, info.FileInfo!.Length);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(4, await db.StorageFileChunks.CountAsync());
            var controller = new ContentController(db) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            await using var output = new MemoryStream();
            controller.Response.Body = output;
            Assert.IsType<EmptyResult>(await controller.GetFile(key, info.Token!, default));
            Assert.Equal(first.Concat(extra).ToArray(), output.ToArray());
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.SaveStorageFile(save, InterruptedStream(first), default));
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(first.Length + extra.Length, (await db.StorageFiles.SingleAsync()).Length);
            Assert.Equal(4, await db.StorageFileChunks.CountAsync());
        }

        Assert.True((await service.SaveStorageFile(save, Stream(extra), default)).Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(extra.Length, (await db.StorageFiles.SingleAsync()).Length);
            Assert.Equal(extra, (await db.StorageFileChunks.SingleAsync()).Data);
            var token = await db.StorageFileTokens.FirstAsync();
            token.DateTime = DateTime.UtcNow.AddMinutes(-16);
            await db.SaveChangesAsync();
            var controller = new ContentController(db) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            Assert.IsType<UnauthorizedResult>(await controller.GetFile(key, token.Token, default));
        }

        Assert.True((await service.DeleteStorageFile(new() { StorageKey = key }, default)).Success);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Empty(await db.StorageFiles.ToListAsync());
            Assert.Empty(await db.StorageFileTokens.ToListAsync());
            Assert.Empty(await db.StorageFileChunks.ToListAsync());
        }
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Stream(byte[] data)
    {
        await Task.Yield();
        yield return data;
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> InterruptedStream(byte[] data)
    {
        await Task.Yield();
        yield return data;
        throw new OperationCanceledException();
    }
}
