using gAPI.Core.Client.Extensions;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Interfaces;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using gAPI.Test.NativeAuthentication.Client;
using gAPI.Test.NativeAuthentication.Shared;

if (args is ["handler-tests"])
{
    await HandlerTests.RunAsync();
    return;
}

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The encrypted cross-process test uses Windows CurrentUser DPAPI.");

var phase = Environment.GetEnvironmentVariable("TestPhase") ?? throw new InvalidOperationException("TestPhase missing.");
var directory = Environment.GetEnvironmentVariable("TestStoreDirectory") ?? throw new InvalidOperationException("TestStoreDirectory missing.");
var store = new ProtectedTestStore(directory);
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Services.AddAuthenticationCookieStore(store.GetAsync, store.SetAsync, store.Remove);
builder.Services.AddAutoAuthClient(builder.Configuration);
#if USE_WSS
builder.Services.AddAutoWssClient(builder.Configuration);
#else
builder.Services.AddAutoApiClient(builder.Configuration);
#endif

using var app = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var ct = timeout.Token;
var account = app.Services.GetRequiredService<IAccountServiceApi>();
const string password = "Local-persistence-test!42";

if (phase == "register")
{
    var registration = await account.RegisterAsync("persistence-test", "persistence@example.test", password, password, ct);
    Check(registration.Success, "Registration failed.");
}
else if (phase == "login")
{
    var login = await account.LoginAsync("persistence@example.test", password, ct);
    Check(login.Success, "Login failed.");
}

await app.StartAsync(ct);
try
{
#if USE_WSS
    await app.Services.GetRequiredService<IWssClientConnection>().WaitForConnectionAsync(ct);
#endif
    var authenticatedClient = app.Services.GetRequiredService<IClientAuthenticatedHttpClient>();
    var api = app.Services.GetRequiredService<ISessionApi>();
    if (phase is "anonymous" or "expired")
    {
        Check(await authenticatedClient.IsAuthenticatedAsync(ct) == false, "Unexpected authenticated state.");
        Check(!Directory.EnumerateFiles(directory).Any(), "Stale authentication cookie was not removed.");
    }
    else
    {
        Check(await authenticatedClient.IsAuthenticatedAsync(ct) == true, "Authentication was not restored.");
        Check(!string.IsNullOrWhiteSpace(await api.WhoAmI(ct)), "Authorized API call failed.");
        Check(Directory.EnumerateFiles(directory).Count() == 1, "Expected exactly one protected cookie.");
        if (phase == "expire-server-token")
            await api.ExpireToken(ct);
        if (phase == "logout")
        {
            var logout = await account.LogoffAsync(ct);
            Check(logout.Success, "Logout failed.");
            Check(!Directory.EnumerateFiles(directory).Any(), "Logout did not remove the protected cookie.");
        }
    }

    Console.WriteLine("PASS " + phase);
}
finally
{
    await app.StopAsync(CancellationToken.None);
}

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}
