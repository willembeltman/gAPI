using gAPI.Core.Dtos;
using gAPI.Core.Enums;
using Microsoft.AspNetCore.Identity;
using gAPI.Core.Interfaces;
using gAPI.Core.Server.Entities;
using gAPI.Core.Server.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Core.Server.Authentication;

public class AccountServiceApi<TUser, TStateDto>(
    IDbContextFactory<AuthenticationDbContext<TUser>> dbFactory,
    IAuthenticationSecurity security,
    IAuthenticationService<TUser, TStateDto> authenticationService)
    : IAccountServiceApi
    where TUser : AuthUser, new()
    where TStateDto : AuthStateDto
{
    public virtual async Task<BaseResponse> ChangePasswordAsync(string oldPassword, string newPassword, string newPasswordRepeat, CancellationToken ct)
    {
        if (newPassword != newPasswordRepeat)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser
            };

        var allowedBefore = await security.BeforeChangePasswordAsync(ct);
        if (!allowedBefore)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorLockedOut
            };

        var userId = authenticationService.AuthenticationState.User?.Id;
        if (userId == null)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser
            };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var dbUser = await db.Users
            .FirstOrDefaultAsync(a => a.Id == userId, ct);
        if (dbUser == null)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser
            };

        if (StoredPassword<TUser>.Verify(dbUser, oldPassword) == PasswordVerificationResult.Failed)
        {
            await security.AfterUnSuccesfullChangePasswordAsync(ct);
            return new BaseResponse { Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser };
        }

        if (!await security.AfterSuccesfullChangePasswordAsync(ct))
            return new BaseResponse { Error = BaseResponseErrorEnum.ErrorLockedOut };

        dbUser.PasswordHash = StoredPassword<TUser>.Hash(dbUser, newPassword);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return new BaseResponse { Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser }; }

        // Return updated state
        return new BaseResponse()
        {
            Success = true,
            RedirectPath = "/"
        };
    }
    public virtual async Task<BaseResponse> LoginAsync(string email, string password, CancellationToken ct)
    {
        var allowedBefore = await security.BeforeLoginAsync(ct);
        if (!allowedBefore)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorLockedOut
            };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var dbUser = await db.Users
            .FirstOrDefaultAsync(a => a.Email == email, ct);
        var verification = dbUser == null ? PasswordVerificationResult.Failed : StoredPassword<TUser>.Verify(dbUser, password);
        if (dbUser == null || dbUser.LockedOut || verification == PasswordVerificationResult.Failed)
        {
            if (!await security.AfterUnSuccesfullLoginAsync(ct))
                return new BaseResponse { Error = BaseResponseErrorEnum.ErrorLockedOut };
            return new BaseResponse();
        }

        var allowedAfter = await security.AfterSuccesfullLoginAsync(ct);
        if (!allowedAfter)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorLockedOut
            };

        // Rehash legacy passwords without overwriting a concurrent password change.
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            dbUser.PasswordHash = StoredPassword<TUser>.Hash(dbUser, password);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return new BaseResponse(); }
        }

        var result = await authenticationService.AuthenticateUserAsync(dbUser.Id.ToString(), ct);
        if (result == false)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser
            };

        // Return updated state
        return new BaseResponse()
        {
            Success = true,
            RedirectPath = "/",
            ForceReload = true
        };
    }
    public virtual async Task<BaseResponse> LogoffAsync(CancellationToken ct)
    {
        var result = await authenticationService.LogoffAsync(ct);

        return new BaseResponse()
        {
            Success = result,
            RedirectPath = "/",
            ForceReload = true
        };
    }
    public virtual async Task<BaseResponse> RegisterAsync(string userName, string email, string password, string passwordRepeat, CancellationToken ct)
    {
        var usernameLower = userName?.ToLower();
        var emailLower = email?.ToLower();

        if (string.IsNullOrWhiteSpace(email))
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorEmailEmpty
            };

        if (string.IsNullOrWhiteSpace(userName))
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorUsernameEmpty
            };

        if (string.IsNullOrWhiteSpace(password))
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorPasswordEmpty
            };

        if (password != passwordRepeat)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorPasswordsDoNotMatch
            };

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Leuke feature totdat ze bugs introduceren
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons
        var usernameUser = await db.Users.FirstOrDefaultAsync(a => a.UserName.ToLower() == usernameLower, ct);
#pragma warning restore CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

        if (usernameUser != null)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorUsernameInUse
            };

        // Leuke feature totdat ze bugs introduceren
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons
        var emailUser = await db.Users.FirstOrDefaultAsync(a => a.Email.ToLower() == emailLower, ct);
#pragma warning restore CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

        if (emailUser != null)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorEmailInUse
            };

        var allowed = await security.BeforeRegisterAsync(ct);
        if (allowed == false)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorLockedOut
            };

        var dbUser = new TUser()
        {
            UserName = userName,
            Email = email
        };
        dbUser.PasswordHash = StoredPassword<TUser>.Hash(dbUser, password);
        await db.Users.AddAsync(dbUser, ct);
        await db.SaveChangesAsync(ct);

        var result = await authenticationService.AuthenticateUserAsync(dbUser.Id.ToString(), ct);
        if (result == false)
            return new BaseResponse()
            {
                Error = BaseResponseErrorEnum.ErrorCouldNotAuthenticateUser
            };

        return new BaseResponse()
        {
            Success = true,
            RedirectPath = "/",
            ForceReload = true
        };
    }
}