using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Test.Integration;

internal sealed class AuthenticationTestDbContext(DbContextOptions options, Action count, Action countToken)
    : AuthenticationDbContext<AuthUser>(options)
{
    public override DbSet<UserToken> Tokens { get { countToken(); return base.Tokens; } set => base.Tokens = value; }
    public override DbSet<Session> Sessions { get { count(); return base.Sessions; } set => base.Sessions = value; }
    public override DbSet<Route> Routes { get { count(); return base.Routes; } set => base.Routes = value; }
    public override DbSet<UserIp> UserIps { get { count(); return base.UserIps; } set => base.UserIps = value; }
    public override DbSet<UserIpSession> UserIpSessions { get { count(); return base.UserIpSessions; } set => base.UserIpSessions = value; }
    public override DbSet<UserIpSessionToken> UserIpSessionTokens { get { count(); return base.UserIpSessionTokens; } set => base.UserIpSessionTokens = value; }
    public override DbSet<UserIpSessionTokenRoute> UserIpSessionTokenRoutes { get { count(); return base.UserIpSessionTokenRoutes; } set => base.UserIpSessionTokenRoutes = value; }
}
