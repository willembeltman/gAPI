using gAPI.Storage.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using System.Data;
using System.Web;

namespace gAPI.Storage.Server.Controllers;

[ApiController]
[Route("[controller]")]
public class ContentController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet("{*path}")]
    public async Task<IActionResult> GetFile(string path, [FromQuery] string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
            return Unauthorized();
        if (string.IsNullOrWhiteSpace(path))
            return NotFound();

        path = HttpUtility.UrlDecode(path);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var file = await db.StorageFiles.AsNoTracking().FirstOrDefaultAsync(a => a.Key == path, ct);
        if (file is null)
            return NotFound();

        var expires = DateTime.UtcNow.AddMinutes(-15);
        if (!await db.StorageFileTokens.AnyAsync(a => a.Token == token && a.StorageFileId == file.Id && a.DateTime >= expires, ct))
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(file.FileName) || string.IsNullOrWhiteSpace(file.MimeType))
            return NotFound();

        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(file.FileName);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.ContentType = file.MimeType;
        Response.ContentLength = file.Length;

        await foreach (var chunk in db.StorageFileChunks.AsNoTracking()
            .Where(a => a.StorageFileId == file.Id).OrderBy(a => a.Sequence).AsAsyncEnumerable().WithCancellation(ct))
            await Response.Body.WriteAsync(chunk.Data, ct);

        await transaction.CommitAsync(ct);
        return new EmptyResult();
    }
}
