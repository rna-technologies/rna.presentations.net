using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.Model;
using rna.Authorization.Application.Management.SignIn;
using rna.Core.Infrastructure.Services.Authorization;

namespace rna.Authorization.Application.Management.Accounts;

/// <summary>
/// On the sign-in actions: stops users whose account an administrator turned off, and records each attempt
/// (signed in, failed, locked out, blocked) in the activity log. When an administrator asked for a new password
/// ("Ask for a new password at the next sign-in"), a password sign-in with the right password gets no token:
/// it is answered 400 with <see cref="PasswordChangeCode"/>, and the sign-in page asks for the new password
/// (LocalAccount/ChangeRequiredPassword), then signs in with it. This is the same for every app, because they all
/// sign in here. The sign-in itself is unchanged; if the
/// management tables do not exist yet, sign-in works as before and nothing is recorded.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class SignInGuardAttribute : Attribute, IAsyncActionFilter
{
    public const string DisabledMessage = "This account has been turned off. Contact your administrator.";
    public const string PasswordChangeCode = "password-change-required";
    public const string PasswordChangeMessage = "Your administrator asked you to choose a new password before you sign in.";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var started = DateTime.UtcNow;
        var services = context.HttpContext.RequestServices;
        var settings = services.GetService<IOptions<ManagementSettings>>()?.Value ?? new ManagementSettings();
        var admin = services.GetRequiredService<AuthorizationAdminContext>();
        var users = services.GetRequiredService<UserManager<User>>();
        var method = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : null;
        var (credential, appName) = Credential(context.ActionArguments.Values);
        var password = Password(context.ActionArguments.Values);
        var withPassword = password is not null;
        appName ??= context.RouteData.Values["appName"] as string;

        async Task Record(string action, bool succeeded, User? who, string? message, string? how = null)
        {
            if (settings.RecordSignIns)
                await SignInAudit.RecordAsync(admin, context.HttpContext, action, succeeded, who?.Id, who?.UserName, credential,
                    message, started, appName, how ?? method).ConfigureAwait(false);
        }

        User? user = null;
        try { user = await FindAsync(users, credential).ConfigureAwait(false); } catch { /* sign-in decides */ }

        if (user is not null)
        {
            bool disabled;
            try { disabled = AccountService.SignInHold(admin, user.Id).Disabled; }
            catch { disabled = false; } // tables not created yet
            if (disabled)
            {
                await Record(SignInAudit.Blocked, false, user, DisabledMessage).ConfigureAwait(false);
                context.Result = new BadRequestObjectResult(new BadRequestModel { error = DisabledMessage });
                return;
            }
        }

        // The sign-in rule (Authorization → Settings, or the person's own): nothing set means as before.
        var rule = SignInRuleModel.Default();
        if (user is not null)
        {
            try { rule = services.GetRequiredService<SignInRuleService>().Resolve(user.Id, appName, ForApp(context.ActionArguments.Values)); }
            catch { /* sign in as before */ }
        }
        var firstStep = withPassword ? SignInSteps.Password : SignInSteps.Code;

        if (user is not null && !withPassword && !rule.Allows(SignInSteps.Code))
        {
            const string message = "Signing in with a one-time code is turned off for your account. Sign in with your password.";
            await Record(SignInAudit.NotAllowed, false, user, message).ConfigureAwait(false);
            context.Result = new BadRequestObjectResult(new BadRequestModel { error = message });
            return;
        }

        // Windows (Active Directory) password: checked here; the package's password check is skipped when it is right.
        TokenResult? directoryToken = null;
        if (user is not null && withPassword && rule.Allows(SignInSteps.Directory))
        {
            var allowsPassword = rule.Allows(SignInSteps.Password);
            if (await users.IsLockedOutAsync(user).ConfigureAwait(false) && !allowsPassword)
            {
                const string message = "This account is locked after too many wrong passwords. Try again later, or ask your administrator to unlock it.";
                await Record(SignInAudit.LockedOut, false, user, message).ConfigureAwait(false);
                context.Result = new BadRequestObjectResult(new BadRequestModel { error = message });
                return;
            }
            var check = await services.GetRequiredService<DirectoryService>().VerifyAsync(user, password!).ConfigureAwait(false);
            if (check.Ok)
            {
                try
                {
                    var login = context.ActionArguments.Values.OfType<rna.Core.Infrastructure.Logics.Users.SignIns.PasswordSignIn.Models.LoginViewModel>().FirstOrDefault();
                    directoryToken = TokenIssuer.Issue(services, user, login?.AppName ?? appName, login?.ValidateAppAcess ?? false);
                    firstStep = SignInSteps.Directory;
                    await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await Record(SignInAudit.Failed, false, user, ex.Message, TwoStepService.Label(SignInSteps.Directory)).ConfigureAwait(false);
                    throw;
                }
            }
            else if (!allowsPassword)
            {
                if (check.WrongPassword) await users.AccessFailedAsync(user).ConfigureAwait(false);
                var message = check.Problem ?? "The User Name or Password is incorrect";
                var locked = (await users.FindByIdAsync(user.Id).ConfigureAwait(false))?.LockoutEnd > DateTimeOffset.UtcNow;
                await Record(locked ? SignInAudit.LockedOut : SignInAudit.Failed, false, user, message, TwoStepService.Label(SignInSteps.Directory)).ConfigureAwait(false);
                context.Result = new BadRequestObjectResult(new BadRequestModel { error = message });
                return;
            }
        }
        else if (user is not null && withPassword && !rule.Allows(SignInSteps.Password))
        {
            const string message = "Signing in with a password is turned off for your account. Ask your administrator how to sign in.";
            await Record(SignInAudit.NotAllowed, false, user, message).ConfigureAwait(false);
            context.Result = new BadRequestObjectResult(new BadRequestModel { error = message });
            return;
        }

        ActionExecutedContext? executed = null;
        IActionResult? result;
        bool failed;
        if (directoryToken is not null)
        {
            result = new OkObjectResult(directoryToken);
            failed = false;
        }
        else
        {
            executed = await next().ConfigureAwait(false);
            result = executed.Result;
            failed = executed.Exception is not null && !executed.ExceptionHandled
                || executed.Result is ObjectResult { StatusCode: >= 400 } || executed.Result is StatusCodeResult { StatusCode: >= 400 };
        }
        void Answer(IActionResult answer)
        {
            if (executed is not null) executed.Result = answer;
            else context.Result = answer;
        }

        // Right password, new one required: the token is not sent.
        if (!failed && firstStep == SignInSteps.Password && user is not null)
        {
            var required = false;
            try { required = (await users.FindByIdAsync(user.Id).ConfigureAwait(false))?.NextLoginChangePassword == true; }
            catch { /* sign in as usual */ }
            if (required)
            {
                Answer(new BadRequestObjectResult(new { error = PasswordChangeMessage, code = PasswordChangeCode }));
                await Record(SignInAudit.PasswordRequired, false, user, PasswordChangeMessage).ConfigureAwait(false);
                return;
            }
        }

        // Second step: the token is kept until the code is right (LocalAccount/SecondStepVerify).
        if (!failed && user is not null && result is ObjectResult { Value: TokenResult token })
        {
            var (challenge, refusal) = await services.GetRequiredService<TwoStepService>()
                .ChallengeAsync(user, rule, token, rule.AppName ?? appName, credential, firstStep).ConfigureAwait(false);
            if (refusal is not null)
            {
                Answer(new BadRequestObjectResult(new BadRequestModel { error = refusal }));
                await Record(SignInAudit.Blocked, false, user, refusal, TwoStepService.Label(firstStep)).ConfigureAwait(false);
                return;
            }
            if (challenge is not null)
            {
                Answer(new BadRequestObjectResult(challenge));
                await Record(SignInAudit.SecondStepAsked, false, user, null, TwoStepService.Label(firstStep)).ConfigureAwait(false);
                return;
            }
        }

        if (directoryToken is not null) Answer(result!);
        if (!settings.RecordSignIns) return;
        var action = SignInAudit.SignedIn;
        string? failure = null;
        if (failed)
        {
            action = SignInAudit.Failed;
            failure = executed?.Exception?.InnerException?.Message ?? executed?.Exception?.Message ?? "The sign-in failed.";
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
        await Record(action, !failed, user, failure, firstStep == SignInSteps.Directory ? TwoStepService.Label(SignInSteps.Directory) : null).ConfigureAwait(false);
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

    /// <summary>Whether the sign-in is for one app (it asks to check access to it: ValidateAppAcess / ValidateAppAccess).</summary>
    private static bool ForApp(IEnumerable<object?> arguments) => arguments
        .Where(a => a is not null and not string)
        .Any(a => (a!.GetType().GetProperty("ValidateAppAcess") ?? a.GetType().GetProperty("ValidateAppAccess"))?.GetValue(a) is true);

    /// <summary>The password of a password sign-in; null for a code sign-in.</summary>
    private static string? Password(IEnumerable<object?> arguments) => arguments
        .Where(a => a is not null and not string)
        .Select(a => a!.GetType().GetProperty("Password")?.GetValue(a) as string)
        .FirstOrDefault(p => !string.IsNullOrEmpty(p));

    internal static async Task<User?> FindAsync(UserManager<User> users, string? credential)
    {
        if (string.IsNullOrWhiteSpace(credential)) return null;
        return await users.FindByNameAsync(credential).ConfigureAwait(false)
            ?? await users.FindByEmailAsync(credential).ConfigureAwait(false)
            ?? await users.FindByIdAsync(credential).ConfigureAwait(false)
            ?? users.Users.FirstOrDefault(u => u.PhoneNumber == credential);
    }
}
