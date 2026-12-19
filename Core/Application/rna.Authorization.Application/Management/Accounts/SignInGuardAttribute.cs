using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.Model;

namespace rna.Authorization.Application.Management.Accounts;

/// <summary>
/// On the sign-in actions: stops users whose account an administrator turned off, and records each attempt
/// (signed in, failed, locked out, blocked) in the activity log. The sign-in itself is unchanged; if the
/// management tables do not exist yet, sign-in works as before and nothing is recorded.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class SignInGuardAttribute : Attribute, IAsyncActionFilter
{
    public const string DisabledMessage = "This account has been turned off. Contact your administrator.";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var started = DateTime.UtcNow;
        var services = context.HttpContext.RequestServices;
        var settings = services.GetService<IOptions<ManagementSettings>>()?.Value ?? new ManagementSettings();
        var admin = services.GetRequiredService<AuthorizationAdminContext>();
        var users = services.GetRequiredService<UserManager<User>>();
        var method = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : null;
        var (credential, appName) = Credential(context.ActionArguments.Values);
        appName ??= context.RouteData.Values["appName"] as string;

        User? user = null;
        try { user = await FindAsync(users, credential).ConfigureAwait(false); } catch { /* sign-in decides */ }

        if (user is not null)
        {
            bool disabled;
            try { disabled = AccountService.SignInHold(admin, user.Id).Disabled; }
            catch { disabled = false; } // tables not created yet
            if (disabled)
            {
                if (settings.RecordSignIns)
                    await SignInAudit.RecordAsync(admin, context.HttpContext, SignInAudit.Blocked, false, user.Id, user.UserName, credential,
                        DisabledMessage, started, appName, method).ConfigureAwait(false);
                context.Result = new BadRequestObjectResult(new BadRequestModel { error = DisabledMessage });
                return;
            }
        }

        var executed = await next().ConfigureAwait(false);
        if (!settings.RecordSignIns) return;

        var failed = executed.Exception is not null && !executed.ExceptionHandled
            || executed.Result is ObjectResult { StatusCode: >= 400 } || executed.Result is StatusCodeResult { StatusCode: >= 400 };
        var action = SignInAudit.SignedIn;
        string? message = null;
        if (failed)
        {
            action = SignInAudit.Failed;
            message = executed.Exception?.InnerException?.Message ?? executed.Exception?.Message ?? "The sign-in failed.";
            if (user is not null)
            {
                try
                {
                    var fresh = await users.FindByIdAsync(user.Id).ConfigureAwait(false);
                    if (fresh?.LockoutEnd > DateTimeOffset.UtcNow) action = SignInAudit.LockedOut;
                }
                catch { /* keep "failed" */ }
            }
        }
        await SignInAudit.RecordAsync(admin, context.HttpContext, action, !failed, user?.Id, user?.UserName, credential, message,
            started, appName, method).ConfigureAwait(false);
    }

    /// <summary>The user name, email or phone typed in, and the app, from the sign-in model (any shape).</summary>
    private static (string? Credential, string? App) Credential(IEnumerable<object?> arguments)
    {
        foreach (var arg in arguments)
        {
            if (arg is null || arg is string) continue;
            var type = arg.GetType();
            string? Read(params string[] names) => names
                .Select(n => type.GetProperty(n)?.GetValue(arg) as string)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            var credential = Read("User", "UserName", "Email", "PhoneNumber", "Phone", "Contact", "UserIdKey", "UserId");
            if (credential is not null) return (credential.Trim(), Read("AppName"));
        }
        return (null, null);
    }

    private static async Task<User?> FindAsync(UserManager<User> users, string? credential)
    {
        if (string.IsNullOrWhiteSpace(credential)) return null;
        return await users.FindByNameAsync(credential).ConfigureAwait(false)
            ?? await users.FindByEmailAsync(credential).ConfigureAwait(false)
            ?? await users.FindByIdAsync(credential).ConfigureAwait(false)
            ?? users.Users.FirstOrDefault(u => u.PhoneNumber == credential);
    }
}
