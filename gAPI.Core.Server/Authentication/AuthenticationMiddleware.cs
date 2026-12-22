using gAPI.Core.Server.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using System.Net;

namespace gAPI.Core.Server.Authentication;

public class AuthenticationMiddleware
{
    private readonly RequestDelegate _next;

    public AuthenticationMiddleware(RequestDelegate next) => _next = next;

    public async Task Invoke(
        HttpContext ctx,
        IServerAuthenticationService authentication,
        IHostEnvironment hostEnvironment)
    {
        if (ctx.Request.Path.ToString().ToLower() == "/~" ||
            ctx.Request.Path.ToString().ToLower() == "/fabricr" ||
            ctx.Request.Path.ToString().ToLower().StartsWith("/scalar") ||
            ctx.Request.Path.ToString().ToLower().StartsWith("/openapi"))
        {
            await _next(ctx);
            return;
        }

        IPAddress? forwardedIp = ctx.Connection.RemoteIpAddress;
        if (ctx.Request.Headers.TryGetValue("X-Forwarded-For", out var ipHeader))
        {
            var firstIp = ipHeader.ToString().Split(',')[0].Trim();
            if (IPAddress.TryParse(firstIp, out var parsedIp))
                forwardedIp = parsedIp;
        }

        var path = ctx.Request.Path;
        var queryString = ctx.Request.QueryString;
        var handshakePath = new PathString("/__state");

        // The forwarded URI describes the client's page, not the actual handshake endpoint.
        if (!path.Equals(handshakePath, StringComparison.OrdinalIgnoreCase) &&
            ctx.Request.Headers.TryGetValue("X-Forwarded-Uri", out var uriHeader))
        {
            if (Uri.TryCreate(new Uri("http://dummy"), uriHeader.ToString(), out var uri) &&
                !new PathString(uri.AbsolutePath).Equals(handshakePath, StringComparison.OrdinalIgnoreCase))
            {
                path = uri.AbsolutePath;
                queryString = new QueryString(uri.Query);
            }
        }

        var initResult = await authentication.InitializeAsync(
            path,
            queryString,
            forwardedIp,
            ctx.Request.Cookies["AuthenticationToken"],
            ctx.Request.Headers["X-SessionId"],
            ctx.Request.Headers["X-StateData"],
            ctx.RequestAborted, AnalyticsRequestMetadata.ClientPath(ctx), AnalyticsRequestMetadata.HttpMethod(ctx));

        if (initResult.Forbidden)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            var response = (hostEnvironment.IsDevelopment()
                ? initResult.ForbiddenReason ?? $"Forbidden"
                : $"Forbidden") + " HOI";
            await ctx.Response.WriteAsync(response, ctx.RequestAborted);
            return;
        }

        ctx.Response.OnStarting(async () =>
        {
            if (authentication.Initialized == false)
                return;

            var sessionId = authentication.SessionId.ToStringValues();
            var stateData = authentication.GetStateData();
            var cookieUpdate = authentication.IsCookieDataChanged();
            var cookieData = authentication.GetCookieData();

            ctx.Response.Headers["X-SessionId"] = sessionId;
            ctx.Response.Headers["X-StateData"] = stateData;

            if (!cookieUpdate)
                return;

            if (ctx.Request.Cookies.TryGetValue("AuthenticationToken", out var _))
                ctx.Response.Cookies.Delete("AuthenticationToken");

            if (cookieData == null)
                return;

            ctx.Response.Cookies.Append(
                "AuthenticationToken",
                cookieData,
                new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = hostEnvironment.IsDevelopment() ? SameSiteMode.Lax : SameSiteMode.None,
                    Secure = !hostEnvironment.IsDevelopment(),
                    Expires = DateTimeOffset.UtcNow.AddDays(7)
                });
        });

        await _next(ctx);
    }
}