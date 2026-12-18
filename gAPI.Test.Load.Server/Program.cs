using gAPI.Generated;
using System.Security.Cryptography;

var builder = WebApplication.CreateBuilder(args);
var keyText = builder.Configuration["LoadTest:RunId"];
if (!Guid.TryParseExact(keyText, "N", out var key) || key == Guid.Empty)
    throw new InvalidOperationException("Set a nonempty random LoadTest__RunId.");
if (!builder.Configuration.GetValue<bool>("UseMemoryDatabase"))
    throw new InvalidOperationException("The load-test server requires an in-memory database.");

builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddAutoWssServer(builder.Configuration);
// The non-null name selects database-backed auth, with the EF in-memory provider.
builder.Services.AddAutoAuthServer(useMemoryDatabase: true, dbConnectionString: "LoadTestMemory",
    registerMaxAttempt: 25_000);
var app = builder.Build();

// This test-only handshake runs before gAPI auth; it gives no access to the regular endpoints.
app.Map("/_gapi_load/proof", proof => proof.Run(async context =>
{
    var path = context.Request.Path.Value;
    if (!HttpMethods.IsGet(context.Request.Method) || path is not { Length: 33 } ||
        !Guid.TryParseExact(path.AsSpan(1), "N", out var nonce))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var signature = Convert.ToHexString(HMACSHA256.HashData(key.ToByteArray(), nonce.ToByteArray()));
    context.Response.ContentType = "text/plain";
    await context.Response.WriteAsync(signature, context.RequestAborted);
}));

app.MapAutoWssServer();
app.MapAutoAuthServer();
app.Run();
