using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Storage.Core;
using gAPI.Storage.Core.Dtos;
using gAPI.Storage.Core.Dtos.Requests;
using gAPI.Storage.Core.Dtos.Responses;
using gAPI.Storage.Core.Enums;
using gAPI.Storage.Server.Config;
using gAPI.Storage.Server.Data;
using gAPI.Storage.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Security.Cryptography;

namespace gAPI.Storage.Server.Services;

public class StorageServiceBus(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    LocalStorageServerConfig config)
    : IStorageServiceBus
    , IHostedBusService
{
    private const string BaseFolder = "Content";
    private const int ChunkSize = 256 * 1024;

    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct) => Task.CompletedTask;

    public async Task<GetStorageFileInfoResponse> GetStorageFileUrl(GetStorageFileInfoRequest model, CancellationToken ct)
    {
        if (ValidateKey(model.StorageKey) is { } error)
            return new() { ErrorMessage = error };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var file = await db.StorageFiles.AsNoTracking().FirstOrDefaultAsync(a => a.Key == model.StorageKey, ct);
        if (file is null)
            return new() { ErrorMessage = ErrorMessagesEnum.FileDoesntExists };

        return await CreateFileUrlAsync(db, file, ct);
    }

    public async Task<SaveResponse> SaveStorageFile(SaveRequest model, IAsyncEnumerable<ReadOnlyMemory<byte>> inputStream, CancellationToken ct)
    {
        var result = await WriteFileAsync(model.StorageKey, model.FileName, model.MimeType, inputStream, append: false, ct);
        return new() { Success = result.Success, ErrorMessage = result.ErrorMessage, Url = result.Url, FileInfo = result.FileInfo };
    }

    public async Task<AppendResponse> AppendStorageFile(AppendRequest model, IAsyncEnumerable<ReadOnlyMemory<byte>> inputStream, CancellationToken ct)
    {
        var result = await WriteFileAsync(model.StorageKey, model.FileName, model.MimeType, inputStream, append: true, ct);
        return new() { Success = result.Success, ErrorMessage = result.ErrorMessage, Url = result.Url, FileInfo = result.FileInfo };
    }

    public async Task<DeleteResponse> DeleteStorageFile(DeleteRequest model, CancellationToken ct)
    {
        if (ValidateKey(model.StorageKey) is { } error)
            return new() { ErrorMessage = error };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var deleted = await db.StorageFiles.Where(a => a.Key == model.StorageKey).ExecuteDeleteAsync(ct);
        return deleted == 0
            ? new() { ErrorMessage = ErrorMessagesEnum.FileDoesntExists }
            : new() { Success = true, Deleted = true };
    }

    private async Task<GetStorageFileInfoResponse> WriteFileAsync(string key, string fileName, string mimeType, IAsyncEnumerable<ReadOnlyMemory<byte>> inputStream, bool append, CancellationToken ct)
    {
        if (ValidateKey(key) is { } error)
            return new() { ErrorMessage = error };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var file = await db.StorageFiles.FirstOrDefaultAsync(a => a.Key == key, ct);
        if (file is null)
        {
            if (append)
                return new() { ErrorMessage = ErrorMessagesEnum.FileDoesntExists };
            file = new StorageFile { Key = key };
            db.StorageFiles.Add(file);
            await db.SaveChangesAsync(ct);
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        long sequence = 0;
        if (append)
        {
            await foreach (var chunk in db.StorageFileChunks.AsNoTracking()
                .Where(a => a.StorageFileId == file.Id).OrderBy(a => a.Sequence).AsAsyncEnumerable().WithCancellation(ct))
            {
                hasher.AppendData(chunk.Data);
                length += chunk.Data.Length;
                sequence = chunk.Sequence + 1;
            }
        }
        else
        {
            await db.StorageFileChunks.Where(a => a.StorageFileId == file.Id).ExecuteDeleteAsync(ct);
        }

        var buffer = new byte[ChunkSize];
        var buffered = 0;
        await foreach (var item in inputStream.WithCancellation(ct))
        {
            var remaining = item;
            while (!remaining.IsEmpty)
            {
                var size = Math.Min(ChunkSize - buffered, remaining.Length);
                remaining[..size].CopyTo(buffer.AsMemory(buffered));
                buffered += size;
                remaining = remaining[size..];
                if (buffered == ChunkSize)
                {
                    await AddChunkAsync(db, file.Id, sequence++, buffer, ct);
                    hasher.AppendData(buffer);
                    length += buffered;
                    buffered = 0;
                }
            }
        }
        if (buffered > 0)
        {
            var last = buffer.AsSpan(0, buffered).ToArray();
            await AddChunkAsync(db, file.Id, sequence, last, ct);
            hasher.AppendData(last);
            length += buffered;
        }

        file.FileName = fileName;
        file.MimeType = mimeType;
        file.Length = length;
        file.Hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        var result = await CreateFileUrlAsync(db, file, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static async Task AddChunkAsync(ApplicationDbContext db, long fileId, long sequence, byte[] data, CancellationToken ct)
    {
        var chunk = new StorageFileChunk { StorageFileId = fileId, Sequence = sequence, Data = data };
        db.StorageFileChunks.Add(chunk);
        await db.SaveChangesAsync(ct);
        db.Entry(chunk).State = EntityState.Detached;
    }

    private async Task<GetStorageFileInfoResponse> CreateFileUrlAsync(ApplicationDbContext db, StorageFile file, CancellationToken ct)
    {
        var expires = DateTime.UtcNow.AddMinutes(-15);
        await db.StorageFileTokens.Where(a => a.DateTime < expires).ExecuteDeleteAsync(ct);
        var token = new StorageFileToken { StorageFileId = file.Id };
        db.StorageFileTokens.Add(token);
        await db.SaveChangesAsync(ct);

        return new()
        {
            Success = true,
            BaseUrl = config.BaseUrl,
            BaseFolder = BaseFolder,
            FileInfo = new StorageFileInfo
            {
                Key = file.Key,
                FileName = file.FileName,
                MimeType = file.MimeType,
                Length = file.Length
            },
            Token = token.Token
        };
    }

    private static ErrorMessagesEnum? ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return ErrorMessagesEnum.KeyIsEmpty;
        if (key.Contains('\\') || key.Split('/').Any(a => a is "" or "." or ".."))
            return ErrorMessagesEnum.DoNotHack;
        return null;
    }
}
