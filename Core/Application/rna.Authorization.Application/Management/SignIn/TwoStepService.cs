using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using QRCoder;
using rna.Authorization.Application.Management.Accounts;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Infrastructure.Services.Authorization;
using rna.Notifications.Sms;

namespace rna.Authorization.Application.Management.SignIn;

/// <summary>What the sign-in answers (400, code second-factor-required) when a second step is needed.</summary>
public class SecondStepChallenge
{
    public string Error { get; set; } = "";
    public string Code { get; set; } = TwoStepService.ChallengeCode;
    public string Challenge { get; set; } = "";
    /// <summary>The ways the person can do it now: authenticator, passkey, email, sms (in that order).</summary>
    public List<string> Methods { get; set; } = [];
    /// <summary>No way is set up yet, but an authenticator app may be set up now (SecondStepSetup).</summary>
    public bool Setup { get; set; }
    /// <summary>Recovery codes can stand in for the authenticator.</summary>
    public bool Recovery { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public int ExpiresInSeconds { get; set; }
}

public class SecondStepRequest
{
    public string Challenge { get; set; } = "";
    /// <summary>authenticator, recovery, email, sms (or "setup" once a new authenticator is confirmed).</summary>
    public string Method { get; set; } = "";
    public string? Code { get; set; }
    /// <summary>Method passkey: the browser's answer to navigator.credentials.get, as JSON.</summary>
    public string? Credential { get; set; }
}

public class AuthenticatorSetup
{
    /// <summary>The secret, in groups of four, for typing in by hand.</summary>
    public string Key { get; set; } = "";
    public string Uri { get; set; } = "";
    /// <summary>The QR code as an SVG data URL.</summary>
    public string Qr { get; set; } = "";
}

public class TwoStepStatus
{
    public bool Authenticator { get; set; }
    public DateTime? AuthenticatorSince { get; set; }
    public int RecoveryCodesLeft { get; set; }
    /// <summary>The rule for this person in the app they are signed in to.</summary>
    public SignInRuleModel Rule { get; set; } = SignInRuleModel.Default();
    public bool HasEmail { get; set; }
    public bool HasPhone { get; set; }
    /// <summary>Passkeys are turned on (Authorization → Settings), so they can add one.</summary>
    public bool PasskeysEnabled { get; set; }
    public List<PasskeyModel> Passkeys { get; set; } = [];
    /// <summary>Sign-in with Microsoft is set up.</summary>
    public bool MicrosoftEnabled { get; set; }
    /// <summary>Their account is linked to a Microsoft account.</summary>
    public bool MicrosoftLinked { get; set; }
}

/// <summary>
/// The second step of signing in, and setting up an authenticator app. A sign-in that needs a second step gets no
/// token: the token is kept here (in memory, for <see cref="ChallengeLifetime"/>) and given once the code is right.
/// Authenticator apps use the standard TOTP codes of ASP.NET Identity (Microsoft and Google Authenticator, Authy …);
/// setup is recorded in the identity user claim <see cref="AuthenticatorClaim"/> rather than TwoFactorEnabled, which
/// would make the package's password sign-in refuse the person.
/// </summary>
public sealed class TwoStepService(
    UserManager<User> users,
    IMemoryCache cache,
    AuthorizationAdminContext admin,
    IHttpContextAccessor http,
    IServiceProvider services,
    ILogger<TwoStepService> logger)
{
    public const string ChallengeCode = "second-factor-required";
    public const string AuthenticatorClaim = "rna:authenticator";
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);
    private const int MaxAttempts = 5;
    private static readonly TimeSpan Resend = TimeSpan.FromSeconds(30);

    private sealed class Pending
    {
        public required string UserId { get; init; }
        public required TokenResult Token { get; init; }
        public string? AppName { get; init; }
        public string? Credential { get; init; }
        public required string FirstStep { get; init; }
        public required List<string> Methods { get; init; }
        public bool Setup { get; init; }
        public DateTime Expires { get; init; }
        public string? CodeMethod { get; set; }
        public string? CodeHash { get; set; }
        public DateTime? CodeSentAt { get; set; }
        public int Attempts { get; set; }
        /// <summary>A new authenticator was confirmed during sign-in: the token may be given.</summary>
        public bool SetupDone { get; set; }
        /// <summary>The passkey ceremony started for this sign-in (PasskeyService).</summary>
        public string? PasskeyAssertion { get; set; }
    }

    // ---- Sign-in ----

    /// <summary>
    /// After a right first step: null when no second step is needed; otherwise the answer to send instead of the token,
    /// or a refusal (no way to do the second step).
    /// </summary>
    public async Task<(SecondStepChallenge? Challenge, string? Refusal)> ChallengeAsync(User user, SignInRuleModel rule, TokenResult token, string? appName, string? credential, string firstStep)
    {
        // A passkey first step already needed the device's PIN or fingerprint: it counts as both steps.
        if (rule.SecondStep == SignInSteps.None || firstStep == SignInSteps.Passkey) return (null, null);
        var enrolled = await HasAuthenticatorAsync(user).ConfigureAwait(false);
        var passkeys = rule.SecondSteps.Contains(SignInSteps.Passkey) && services.GetRequiredService<PasskeyService>().Count(user.Id) > 0;
        if (rule.SecondStep == SignInSteps.Optional && !enrolled && !passkeys) return (null, null);

        var methods = new List<string>();
        if (rule.SecondSteps.Contains(SignInSteps.Authenticator) && enrolled) methods.Add(SignInSteps.Authenticator);
        if (passkeys) methods.Add(SignInSteps.Passkey);
        if (rule.SecondSteps.Contains(SignInSteps.Email) && !string.IsNullOrWhiteSpace(user.Email)) methods.Add(SignInSteps.Email);
        if (rule.SecondSteps.Contains(SignInSteps.Sms) && PasswordResetNotifier.Recipient(user) is not null) methods.Add(SignInSteps.Sms);
        var setup = methods.Count == 0 && rule.SecondSteps.Contains(SignInSteps.Authenticator);
        if (methods.Count == 0 && !setup)
            return (null, "Your sign-in needs a second step, but no email address or phone number is saved for you. Contact your administrator.");

        var id = WebEncoders(RandomNumberGenerator.GetBytes(32));
        var pending = new Pending
        {
            UserId = user.Id, Token = token, AppName = appName, Credential = credential, FirstStep = firstStep,
            Methods = setup ? [SignInSteps.Authenticator] : methods, Setup = setup, Expires = DateTime.UtcNow + ChallengeLifetime,
        };
        cache.Set(Key(id), pending, ChallengeLifetime);
        return (new SecondStepChallenge
        {
            Error = setup ? "Set up an authenticator app to finish signing in." : "Enter the code from your second step to finish signing in.",
            Challenge = id,
            Methods = pending.Methods,
            Setup = setup,
            Recovery = methods.Contains(SignInSteps.Authenticator) && await users.CountRecoveryCodesAsync(user).ConfigureAwait(false) > 0,
            Email = methods.Contains(SignInSteps.Email) ? MaskEmail(user.Email!) : null,
            Phone = methods.Contains(SignInSteps.Sms) ? MaskPhone(PasswordResetNotifier.Recipient(user)!) : null,
            ExpiresInSeconds = (int)ChallengeLifetime.TotalSeconds,
        }, null);
    }

    /// <summary>Sends a sign-in code by email or SMS.</summary>
    public async Task<object> SendAsync(SecondStepRequest request)
    {
        var (pending, user) = await OpenAsync(request.Challenge).ConfigureAwait(false);
        var method = (request.Method ?? "").Trim().ToLowerInvariant();
        if (method is not (SignInSteps.Email or SignInSteps.Sms) || !pending.Methods.Contains(method)) this.ThrowException("That way of getting a code is not available");
        if (pending.CodeSentAt is { } sent && DateTime.UtcNow - sent < Resend && pending.CodeMethod == method)
            this.ThrowException("A code was just sent. Wait a moment before asking for another one.");

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var app = string.IsNullOrWhiteSpace(pending.AppName) ? "your account" : pending.AppName;
        string sentTo;
        try
        {
            if (method == SignInSteps.Email)
            {
                sentTo = MaskEmail(user.Email!);
                await services.GetRequiredService<Mailer>().SendAsync(user.Email!, "Your sign-in code",
                    $"Your code to sign in to {app} is {code}. It expires in {ChallengeLifetime.TotalMinutes:0} minutes.\n\nIf you did not try to sign in, change your password: someone may know it.").ConfigureAwait(false);
            }
            else
            {
                var phone = PasswordResetNotifier.Recipient(user)!;
                sentTo = MaskPhone(phone);
                var sms = services.GetService<ISmsService>() ?? throw new InvalidOperationException("SMS is not set up on the server");
                var result = await sms.SendAsync<string>(new RnaSmsRequest
                {
                    Body = new { recipients = new[] { phone }, msg = $"Your code to sign in to {app}: {code}. It expires in {ChallengeLifetime.TotalMinutes:0} minutes." },
                }).ConfigureAwait(false);
                if (result?.HttpResponseMessage is { IsSuccessStatusCode: false } r) throw new InvalidOperationException($"the SMS provider answered {(int)r.StatusCode}");
            }
        }
        catch (Exception ex) when (ex is not Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            logger.LogWarning(ex, "Sign-in code by {Method} could not be sent", method);
            this.ThrowException($"The code could not be sent: {ex.Message}");
            throw;
        }
        pending.CodeMethod = method;
        pending.CodeHash = Hash(pending.UserId, code);
        pending.CodeSentAt = DateTime.UtcNow;
        return new { sentTo, method };
    }

    /// <summary>Second step with a passkey: the options for navigator.credentials.get (the person's passkeys only).</summary>
    public async Task<string> PasskeyOptionsAsync(SecondStepRequest request)
    {
        var (pending, user) = await OpenAsync(request.Challenge).ConfigureAwait(false);
        if (!pending.Methods.Contains(SignInSteps.Passkey)) this.ThrowException("A passkey cannot be used here");
        var (id, options) = services.GetRequiredService<PasskeyService>().BeginAssertion(user.Id);
        pending.PasskeyAssertion = id;
        return options;
    }

    /// <summary>During sign-in, when no second step is set up yet: a new authenticator key and its QR code.</summary>
    public async Task<AuthenticatorSetup> SetupAsync(SecondStepRequest request)
    {
        var (pending, user) = await OpenAsync(request.Challenge).ConfigureAwait(false);
        if (!pending.Setup) this.ThrowException("An authenticator app cannot be set up here");
        return await NewKeyAsync(user, pending.AppName).ConfigureAwait(false);
    }

    /// <summary>During sign-in: the first code from the new authenticator. Gives the recovery codes; then Verify with method "setup".</summary>
    public async Task<List<string>> ConfirmSetupAsync(SecondStepRequest request)
    {
        var (pending, user) = await OpenAsync(request.Challenge).ConfigureAwait(false);
        if (!pending.Setup) this.ThrowException("An authenticator app cannot be set up here");
        if (!await CheckAuthenticatorCodeAsync(user, request.Code).ConfigureAwait(false))
        {
            await FailAsync(request.Challenge, pending, user).ConfigureAwait(false);
            this.ThrowException("That code is not right. Check the time on your phone, and use the newest code.");
        }
        var codes = await EnableAuthenticatorAsync(user).ConfigureAwait(false);
        pending.SetupDone = true;
        return codes;
    }

    /// <summary>Checks the second step and gives the token kept since the first.</summary>
    public async Task<TokenResult> VerifyAsync(SecondStepRequest request)
    {
        var (pending, user) = await OpenAsync(request.Challenge).ConfigureAwait(false);
        var method = (request.Method ?? "").Trim().ToLowerInvariant();
        var code = (request.Code ?? "").Replace(" ", "").Replace("-", "").Trim();
        bool ok;
        switch (method)
        {
            case "setup":
                ok = pending.SetupDone;
                if (!ok) this.ThrowException("Finish setting up the authenticator app first");
                break;
            case SignInSteps.Authenticator when pending.Methods.Contains(SignInSteps.Authenticator) && !pending.Setup:
                ok = await CheckAuthenticatorCodeAsync(user, code).ConfigureAwait(false);
                break;
            case "recovery" when pending.Methods.Contains(SignInSteps.Authenticator) && !pending.Setup:
                ok = code.Length > 0 && (await users.RedeemTwoFactorRecoveryCodeAsync(user, (request.Code ?? "").Trim()).ConfigureAwait(false)).Succeeded;
                break;
            case SignInSteps.Passkey when pending.Methods.Contains(SignInSteps.Passkey):
                try
                {
                    await services.GetRequiredService<PasskeyService>().FinishAssertionAsync(pending.PasskeyAssertion, request.Credential, pending.UserId).ConfigureAwait(false);
                    ok = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await FailAsync(request.Challenge, pending, user).ConfigureAwait(false);
                    throw;
                }
                break;
            case SignInSteps.Email or SignInSteps.Sms when pending.Methods.Contains(method):
                if (pending.CodeMethod != method || pending.CodeHash is null) this.ThrowException("Ask for a code first");
                ok = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pending.CodeHash!), Encoding.ASCII.GetBytes(Hash(pending.UserId, code)));
                break;
            default:
                this.ThrowException("That way of doing the second step is not available");
                return null!;
        }
        if (!ok)
        {
            await FailAsync(request.Challenge, pending, user).ConfigureAwait(false);
            this.ThrowException(method == "recovery" ? "That recovery code is not right, or it was used already." : "That code is not right.");
        }

        cache.Remove(Key(request.Challenge));
        await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.SignedIn, true, user.Id, user.UserName, pending.Credential, null,
                DateTime.UtcNow, pending.AppName, $"{Label(pending.FirstStep)} + {Label(method == "setup" ? SignInSteps.Authenticator : method)}").ConfigureAwait(false);
        return pending.Token;
    }

    // ---- My profile ----

    public async Task<TwoStepStatus> StatusAsync(User user, SignInRuleModel rule) => new()
    {
        Authenticator = await HasAuthenticatorAsync(user).ConfigureAwait(false),
        AuthenticatorSince = await AuthenticatorSinceAsync(user).ConfigureAwait(false),
        RecoveryCodesLeft = await users.CountRecoveryCodesAsync(user).ConfigureAwait(false),
        Rule = rule,
        HasEmail = !string.IsNullOrWhiteSpace(user.Email),
        HasPhone = PasswordResetNotifier.Recipient(user) is not null,
        PasskeysEnabled = services.GetRequiredService<SignInProviderService>().PasskeysOn(),
        Passkeys = services.GetRequiredService<PasskeyService>().List(user.Id),
        MicrosoftEnabled = services.GetRequiredService<SignInProviderService>().Microsoft() is not null,
        MicrosoftLinked = await services.GetRequiredService<MicrosoftSignInService>().LinkAsync(user).ConfigureAwait(false) is not null,
    };

    /// <summary>Starts setting up an authenticator app (My profile). Refused while one is set up: remove it first.</summary>
    public async Task<AuthenticatorSetup> StartAsync(User user, string? appName)
    {
        if (await HasAuthenticatorAsync(user).ConfigureAwait(false)) this.ThrowException("An authenticator app is already set up. Remove it first to set up another.");
        return await NewKeyAsync(user, appName).ConfigureAwait(false);
    }

    /// <summary>The first code from the new authenticator (My profile): turns it on and gives the recovery codes.</summary>
    public async Task<List<string>> ConfirmAsync(User user, string? code)
    {
        if (await HasAuthenticatorAsync(user).ConfigureAwait(false)) this.ThrowException("An authenticator app is already set up.");
        if (!await CheckAuthenticatorCodeAsync(user, code).ConfigureAwait(false))
            this.ThrowException("That code is not right. Check the time on your phone, and use the newest code.");
        return await EnableAuthenticatorAsync(user).ConfigureAwait(false);
    }

    /// <summary>Removes the authenticator (My profile, or an administrator for a lost phone).</summary>
    public async Task RemoveAsync(User user)
    {
        var claims = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Where(c => c.Type == AuthenticatorClaim).ToList();
        if (claims.Count > 0) await users.RemoveClaimsAsync(user, claims).ConfigureAwait(false);
        await users.ResetAuthenticatorKeyAsync(user).ConfigureAwait(false); // the old phone's codes stop working
        await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0).ConfigureAwait(false);
    }

    public async Task<List<string>> NewRecoveryCodesAsync(User user)
    {
        if (!await HasAuthenticatorAsync(user).ConfigureAwait(false)) this.ThrowException("Set up an authenticator app first.");
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).ConfigureAwait(false))?.ToList() ?? [];
    }

    public async Task<bool> HasAuthenticatorAsync(User user) => await AuthenticatorSinceAsync(user).ConfigureAwait(false) is not null;

    private async Task<DateTime?> AuthenticatorSinceAsync(User user)
    {
        var value = (await users.GetClaimsAsync(user).ConfigureAwait(false)).FirstOrDefault(c => c.Type == AuthenticatorClaim)?.Value;
        return long.TryParse(value, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
    }

    // ---- Helpers ----

    private async Task<AuthenticatorSetup> NewKeyAsync(User user, string? appName)
    {
        await users.ResetAuthenticatorKeyAsync(user).ConfigureAwait(false);
        var key = await users.GetAuthenticatorKeyAsync(user).ConfigureAwait(false) ?? "";
        var issuer = string.IsNullOrWhiteSpace(appName) ? "Sign-in" : appName.Trim();
        var account = user.Email ?? user.UserName ?? user.Id;
        var uri = $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}?secret={key}&issuer={Uri.EscapeDataString(issuer)}&digits=6";
        using var data = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(6);
        return new AuthenticatorSetup
        {
            Key = string.Join(' ', Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)))).ToLowerInvariant(),
            Uri = uri,
            Qr = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)),
        };
    }

    private async Task<bool> CheckAuthenticatorCodeAsync(User user, string? code)
    {
        code = (code ?? "").Replace(" ", "").Replace("-", "").Trim();
        if (code.Length != 6 || !code.All(char.IsDigit)) return false;
        return await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code).ConfigureAwait(false);
    }

    private async Task<List<string>> EnableAuthenticatorAsync(User user)
    {
        var old = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Where(c => c.Type == AuthenticatorClaim).ToList();
        if (old.Count > 0) await users.RemoveClaimsAsync(user, old).ConfigureAwait(false);
        await users.AddClaimAsync(user, new System.Security.Claims.Claim(AuthenticatorClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString())).ConfigureAwait(false);
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).ConfigureAwait(false))?.ToList() ?? [];
    }

    private async Task<(Pending Pending, User User)> OpenAsync(string? challenge)
    {
        if (string.IsNullOrWhiteSpace(challenge) || !cache.TryGetValue(Key(challenge), out Pending? pending) || pending is null || pending.Expires < DateTime.UtcNow)
        {
            this.ThrowException("This sign-in has expired. Sign in again.");
            throw null!;
        }
        var user = await users.FindByIdAsync(pending.UserId).ConfigureAwait(false);
        if (user is null || user.IsDeleted) this.ThrowException("This sign-in has expired. Sign in again.");
        if (await users.IsLockedOutAsync(user!).ConfigureAwait(false))
            this.ThrowException("This account is locked after too many wrong attempts. Try again later, or ask your administrator to unlock it.");
        return (pending, user!);
    }

    private async Task FailAsync(string challenge, Pending pending, User user)
    {
        pending.Attempts++;
        await users.AccessFailedAsync(user).ConfigureAwait(false);
        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.SecondStepFailed, false, user.Id, user.UserName, pending.Credential,
                "Wrong second-step code", DateTime.UtcNow, pending.AppName, Label(pending.FirstStep)).ConfigureAwait(false);
        if (pending.Attempts >= MaxAttempts)
        {
            cache.Remove(Key(challenge));
            this.ThrowException("Too many wrong codes. Sign in again.");
        }
    }

    public static string Label(string step) => step switch
    {
        SignInSteps.Password => "Password",
        SignInSteps.Directory => "Windows password",
        SignInSteps.Code => "One-time code",
        SignInSteps.Authenticator => "Authenticator app",
        SignInSteps.Email => "Code by email",
        SignInSteps.Sms => "Code by SMS",
        SignInSteps.Passkey => "Passkey",
        SignInSteps.Microsoft => "Microsoft account",
        "recovery" => "Recovery code",
        _ => step,
    };

    private static string Key(string id) => "rna:two-step:" + id;

    private static string Hash(string userId, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId + ":" + code)));

    private static string WebEncoders(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 1) return email;
        return email[0] + new string('•', Math.Min(at - 1, 6)) + email[at..];
    }

    public static string MaskPhone(string phone) => phone.Length <= 4 ? phone : new string('•', Math.Min(phone.Length - 4, 6)) + phone[^4..];
}
