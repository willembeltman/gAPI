using gAPI.Core.Attributes;
using gAPI.Core.Server.Entities;

namespace GapiStarter.Api.Data.Entities.Application;

// Authentication uses this user entity. Do not generate unrestricted user CRUD.
[IsHidden]
public class User : AuthUser
{
}
