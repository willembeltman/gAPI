using System.Net;
using gAPI.Core.Client.Http;
using gAPI.Core.Client.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace gAPI.Test.NativeAuthentication.Client;

internal static class HandlerTests
{
    public static async Task RunAsync()
    {
        var store = new TestStore();
        var origin = new Uri("https://example.test");
        var otherOrigin = new Uri("https://example.test:444");
        const string token = "test-cookie-synthesized";
        var expires = DateTime.UtcNow.AddDays(1).ToString("R");

        using (var client = Create(origin, "endpoint-a", store, request =>
        {
            Check(!request.Headers.Contains("Cookie"), "Unexpected initial cookie.");
            return Response($"AuthenticationToken={token}; Path=/; HttpOnly; Secure; Expires={expires}",
                "OtherCookie=unrelated; Path=/; HttpOnly; Secure");
        }))
            await client.GetAsync("/login");

        Check(store.Values.Count == 1, "Cookie not persisted or unrelated cookies persisted.");
        var state = store.Values.Single();
        Check(!state.Value.Contains("unrelated"), "Unrelated cookie persisted.");

        using (var restarted = Create(origin, "endpoint-a", store, request =>
        {
            var uri = request.RequestUri!;
            if (uri.Port == 443)
                Check(request.Headers.GetValues("Cookie").Single() == $"AuthenticationToken={token}", "Restored cookie missing or wrong.");
            else
                Check(!request.Headers.Contains("Cookie"), "Cookie leaked across origin.");
            return Response();
        }))
        {
            await restarted.GetAsync("/state");
            await restarted.GetAsync(otherOrigin);
        }

        using (var other = Create(origin, "endpoint-b", store, request =>
        {
            Check(!request.Headers.Contains("Cookie"), "Cookie leaked across endpoint names.");
            return Response();
        }))
            await other.GetAsync("/state");

        using (var other = Create(otherOrigin, "endpoint-a", store, request =>
        {
            Check(!request.Headers.Contains("Cookie"), "Cookie leaked across ports.");
            return Response();
        }))
            await other.GetAsync("/state");

        using (var client = Create(origin, "endpoint-a", store, _ => Response(
            "AuthenticationToken=; Path=/; HttpOnly; Secure; Max-Age=0")))
            await client.GetAsync("/logout");

        Check(store.Values.Count == 0, "Deleted cookie persisted.");

        store.Values[state.Key] = "1|1|" + token;
        using (var client = Create(origin, "endpoint-a", store, request =>
        {
            Check(!request.Headers.Contains("Cookie"), "Expired cookie restored.");
            return Response();
        }))
            await client.GetAsync("/state");
        Check(store.Values.Count == 0, "Expired store entry not removed.");

        using (var client = Create(new Uri("http://example.test"), "endpoint-a", store,
            _ => Response($"AuthenticationToken={token}; Path=/; HttpOnly; Expires={expires}")))
            await client.GetAsync("/login");
        Check(store.Values.Count == 0, "Cookie persisted over remote HTTP.");

        using (var client = Create(origin, "endpoint-a", store,
            _ => Response($"AuthenticationToken={token}; Path=/; HttpOnly")))
            await client.GetAsync("/login");
        Check(store.Values.Count == 0, "Unexpiring session cookie persisted.");

        Console.WriteLine("PASS cookie handler: restore, endpoint/origin isolation, expiration, deletion, HTTPS policy");
    }

    private static HttpClient Create(Uri origin, string name, TestStore store, Func<HttpRequestMessage, HttpResponseMessage> respond)
        => new(new PersistentAuthenticationCookieHandler(origin, name, store, NullLogger<PersistentAuthenticationCookieHandler>.Instance)
        {
            InnerHandler = new ResponseHandler(respond)
        })
        {
            BaseAddress = origin
        };

    private static HttpResponseMessage Response(params string[] cookies)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        foreach (var cookie in cookies)
            response.Headers.TryAddWithoutValidation("Set-Cookie", cookie);
        return response;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }

    private sealed class TestStore : IAuthenticationCookieStore
    {
        public Dictionary<string, string> Values { get; } = new();
        public Task<string?> GetAsync(string key) => Task.FromResult(Values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
        public Task RemoveAsync(string key)
        {
            Values.Remove(key);
            return Task.CompletedTask;
        }
    }
}
