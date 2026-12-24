using GapiStarter.Api.Data.Entities.Application;
using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;

namespace GapiStarter.Api.Data.Entities;

public class ApplicationDbContext(DbContextOptions options)
    : AuthenticationDbContext<User>(options)
{
    public DbSet<WeatherStation> WeatherStations { get; set; } = default!;
}
