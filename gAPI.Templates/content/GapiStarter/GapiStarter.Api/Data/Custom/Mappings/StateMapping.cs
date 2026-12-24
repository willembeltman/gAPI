using gAPI.Core.Server.Authentication;
using GapiStarter.Api.Data.Entities.Application;
using GapiStarter.Shared.Public.Dtos;

namespace GapiStarter.Api.Data.Custom.Mappings;

public class StateMapping
    : AuthenticationStateMapping<GapiStarter.Api.Data.Entities.Application.User, GapiStarter.Shared.Public.Dtos.State>
{
}