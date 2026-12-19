using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Exceptions.Extensions;

namespace rna.Authorization.Application.Management.Accounts;

public class RequiredPasswordChangeModel
{
    /// <summary>User name, email or phone, as typed on the sign-in page.</summary>
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string NewPassword { get; set; } = "";
    public string? AppName { get; set; }
}

/// <summary>
/// The new password an administrator asked for, chosen on a sign-in page before any token is given.
/// Anonymous, so it checks everything a sign-in checks: the account exists, is not turned off or locked, and the
/// current password is right (a wrong one counts towards the lockout). It works only when a new password was asked for.
/// </summary>
public sealed class RequiredPasswordChange(UserManager<User> users, AuthorizationAdminContext admin, IHttpContextAccessor http)
{
    private const string Incorrect = "The User Name or Password is incorrect";

    public async Task ChangeAsync(RequiredPasswordChangeModel model)
    {
        var started = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(model.User) || string.IsNullOrEmpty(model.Password)) this.ThrowException(Incorrect);
        if (string.IsNullOrWhiteSpace(model.NewPassword)) this.ThrowException("Enter a new password");
        if (model.NewPassword == model.Password) this.ThrowException("Choose a password different from the old one");

        var user = await SignInGuardAttribute.FindAsync(users, model.User.Trim()).ConfigureAwait(false);
        if (user is null || user.IsDeleted) this.ThrowException(Incorrect);

        bool disabled;
        try { disabled = AccountService.SignInHold(admin, user!.Id).Disabled; } catch { disabled = false; }
        if (disabled) this.ThrowException(SignInGuardAttribute.DisabledMessage);

        if (await users.IsLockedOutAsync(user!).ConfigureAwait(false))
            this.ThrowException("This account is locked after too many wrong passwords. Try again later, or ask your administrator to unlock it.");

        if (!await users.CheckPasswordAsync(user!, model.Password).ConfigureAwait(false))
        {
            await users.AccessFailedAsync(user!).ConfigureAwait(false);
            this.ThrowException(Incorrect);
        }

        if (!user!.NextLoginChangePassword) this.ThrowException("No new password was asked for. Sign in as usual.");

        var result = await users.ChangePasswordAsync(user, model.Password, model.NewPassword).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));

        user.NextLoginChangePassword = false;
        await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
        var saved = await users.UpdateAsync(user).ConfigureAwait(false);
        if (!saved.Succeeded) this.ThrowException(string.Join(" ", saved.Errors.Select(e => e.Description)));

        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.RequiredPasswordChanged, true, user.Id, user.UserName, model.User,
                null, started, model.AppName, "ChangeRequiredPassword").ConfigureAwait(false);
    }
}
