using System.Net;
using gAPI.Core.Ids;
using gAPI.Core.Server.Authentication;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class AuthenticationHeadersTests
{
    [Fact]
    public void RemovingCookieAlsoClearsRequestAuthenticationHash()
    {
        var headers = new AuthenticationHeaders("/AccountServiceApi/LogoffAsync", default,
            IPAddress.Loopback, "synthetic-cookie", null, SessionId.New());

        Assert.NotNull(headers.CookieHash);
        headers.RemoveCookie();

        Assert.Null(headers.CookieData);
        Assert.Null(headers.CookieHash);
        Assert.True(headers.UpdateCookie);
    }
}
