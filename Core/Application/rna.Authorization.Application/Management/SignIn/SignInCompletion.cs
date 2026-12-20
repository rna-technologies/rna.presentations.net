using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using rna.Authorization.Application.Management.Accounts;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.Model;

namespace rna.Authorization.Application.Management.SignIn;

/// <summary>
/// The end of a sign-in that did not go through a password form (a passkey, Microsoft): the same checks as
/// <see cref="SignInGuardAttribute"/> (sign-in turned off, locked, the sign-in rule, app access), then the token, or the
/// second step when the rule asks for one (never after a passkey, which already needed the device's PIN or fingerprint).
/// </summary>
public sealed class SignInCompletion(IServiceProvider services, UserManager<User> users, AuthorizationAdminContext admin, IHttpContextAccessor http)
{
    public async Task<IActionResult> CompleteAsync(User user, string firstStep, string? appName, bool forApp, string? credential)
    {
        var started = DateTime.UtcNow;
        var settings = services.GetService<IOptions<ManagementSettings>>()?.Value ?? new ManagementSettings();
        var how = TwoStepService.Label(firstStep);

        async Task Record(string action, bool ok, string? message)
        {
            if (settings.RecordSignIns && http.HttpContext is { } context)
                await SignInAudit.RecordAsync(admin, context, action, ok, user.Id, user.UserName, credential, message, started, appName, how).ConfigureAwait(false);
        }
        async Task<IActionResult> Refuse(string action, string message)
        {
            await Record(action, false, message).ConfigureAwait(false);
            return new BadRequestObjectResult(new BadRequestModel { error = message });
        }

        bool disabled;
        try { disabled = AccountService.SignInHold(admin, user.Id).Disabled; } catch { disabled = false; }
        if (disabled) return await Refuse(SignInAudit.Blocked, SignInGuardAttribute.DisabledMessage).ConfigureAwait(false);
        if (await users.IsLockedOutAsync(user).ConfigureAwait(false))
            return await Refuse(SignInAudit.LockedOut, "This account is locked after too many wrong attempts. Try again later, or ask your administrator to unlock it.").ConfigureAwait(false);

        var rule = SignInRuleModel.Default();
        try { rule = services.GetRequiredService<SignInRuleService>().Resolve(user.Id, appName, forApp); } catch { /* default */ }
        if (!rule.Allows(firstStep))
            return await Refuse(SignInAudit.NotAllowed, $"Signing in with {how.ToLowerInvariant()} is turned off for your account. Sign in another way.").ConfigureAwait(false);

        rna.Core.Infrastructure.Services.Authorization.TokenResult token;
        try
        {
            token = TokenIssuer.Issue(services, user, appName, forApp);
        }
        catch (Exception ex)
        {
            await Record(SignInAudit.Failed, false, ex.Message).ConfigureAwait(false);
            throw;
        }

        var (challenge, refusal) = await services.GetRequiredService<TwoStepService>()
            .ChallengeAsync(user, rule, token, rule.AppName ?? appName, credential, firstStep).ConfigureAwait(false);
        if (refusal is not null) return await Refuse(SignInAudit.Blocked, refusal).ConfigureAwait(false);
        if (challenge is not null)
        {
            await Record(SignInAudit.SecondStepAsked, false, null).ConfigureAwait(false);
            return new BadRequestObjectResult(challenge);
        }

        await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
        await Record(SignInAudit.SignedIn, true, null).ConfigureAwait(false);
        return new OkObjectResult(token);
    }
}
