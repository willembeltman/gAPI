using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace gAPI.Core.Server.Authentication;

public static class AnalyticsRequestMetadata
{
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 2048 || !path.StartsWith('/')) return "/";
        var end = path.IndexOfAny(['?', '#']);
        return end < 0 ? path : path[..end];
    }

    public static string? NormalizeMethod(string? method)
        => string.IsNullOrWhiteSpace(method) ? null : method.Length <= 1024 ? method : "unknown";

    public static string ClientPath(HttpContext context)
        => NormalizePath(context.Request.Headers.TryGetValue("X-Forwarded-Uri", out var uri) ? uri.ToString() : context.Request.Path.Value);

    public static string HttpMethod(HttpContext context)
        => "HTTP " + context.Request.Method + " " + (context.GetEndpoint() is RouteEndpoint endpoint ? endpoint.RoutePattern.RawText : context.Request.Path.Value);
}
