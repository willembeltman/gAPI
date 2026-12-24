using gAPI.Core.Server.Interfaces;
using GapiStarter.Api.Data.Entities;
using GapiStarter.Api.Data.Entities.Application;
using Microsoft.EntityFrameworkCore;

namespace GapiStarter.Api.Data.UseCases;

public class WeatherStationsUseCase(
    IAuthenticationService<User, GapiStarter.Shared.Public.Dtos.State> authenticationService)
    : IUseCase<ApplicationDbContext, WeatherStation, GapiStarter.Shared.Public.Dtos.WeatherStation, int>
{
    public async Task<bool> IsAllowedAsync(ApplicationDbContext db, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanListAsync(ApplicationDbContext db, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanCreateAsync(ApplicationDbContext db, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanCreateAsync(ApplicationDbContext db, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanReadAsync(ApplicationDbContext db, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanUpdateAsync(ApplicationDbContext db, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct) => authenticationService.State.User != null;
    public async Task<bool> CanDeleteAsync(ApplicationDbContext db, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct) => authenticationService.State.User != null;

    public async Task<WeatherStation?> FindByMatchAsync(ApplicationDbContext db, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct) 
        => await db.WeatherStations // Add your filter query
            .FirstOrDefaultAsync(a => 
                a.Name == dto.Name, ct);

    public async Task<WeatherStation?> FindByIdAsync(ApplicationDbContext db, int id, CancellationToken ct) 
        => await db.WeatherStations // Add your filter query
            .FirstOrDefaultAsync(a => a.Id == id, ct);

    public IQueryable<WeatherStation> ListAll(ApplicationDbContext db)
        => db.WeatherStations; // Add your filter query, no need for includes here

    public async Task<bool> AddAsync(ApplicationDbContext db, WeatherStation entityToAdd, CancellationToken ct) 
    {
        await db.WeatherStations.AddAsync(entityToAdd, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> UpdateAsync(ApplicationDbContext db, WeatherStation updatedEntity, GapiStarter.Shared.Public.Dtos.WeatherStation dto, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> RemoveAsync(ApplicationDbContext db, WeatherStation entity, CancellationToken ct)
    {
        db.WeatherStations.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
