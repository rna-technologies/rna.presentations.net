using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using rna.Authorization.Application.Management.Accounts;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Notifications.Sms;

namespace rna.Authorization.Application.Management.SignIn;

public class PasswordResetStartModel
{
    /// <summary>User name, email or phone, as typed.</summary>
    public string User { get; set; } = "";
    /// <summary>email or sms.</summary>
    public string Method { get; set; } = SignInSteps.Email;
    public string? AppName { get; set; }
}

public class PasswordResetFinishModel
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public class SignUpStartModel
{
    public string FirstName { get; set; } = "";
    public string? MiddleName { get; set; }
    public string LastName { get; set; } = "";
    public string? Gender { get; set; }
    public string? Email { get; set; }
    /// <summary>Country code, e.g. +233.</summary>
    public string? ZipCode { get; set; }
    public string? PhoneNumber { get; set; }
    public string Password { get; set; } = "";
    /// <summary>Where the code goes: email or sms.</summary>
    public string Method { get; set; } = SignInSteps.Email;
    public string? AppName { get; set; }
}

public class SignUpFinishModel
{
    public string Id { get; set; } = "";
    public string Code { get; set; } = "";
}

/// <summary>What a self-service step answers: the id to send back with the code, and where the code went (masked).</summary>
public class SelfServiceTicket
{
    public string Id { get; set; } = "";
    public string? SentTo { get; set; }
    public int ExpiresInSeconds { get; set; }
}

/// <summary>
/// "Forgot password?" and "Create an account" on the sign-in pages (Authorization → Settings → Sign-in options).
/// Both prove the person owns the email address or phone number with a six-digit code (in memory, like the second
/// step). A reset answers the same whether or not the account exists, so the page cannot be used to find accounts.
/// A new account gets no access: an administrator gives it (the people are listed with their sign-up date).
/// </summary>
public sealed class SelfServiceService(
    UserManager<User> users,
    IMemoryCache cache,
    AuthorizationAdminContext admin,
    IHttpContextAccessor http,
    IServiceProvider services,
    ILogger<SelfServiceService> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int MaxAttempts = 5;
    private static readonly TimeSpan Resend = TimeSpan.FromSeconds(30);

    private sealed class Pending
    {
        public required string Kind { get; init; }
        public string? UserId { get; init; }
        public SignUpStartModel? SignUp { get; init; }
        public string? CodeHash { get; init; }
        public string? AppName { get; init; }
        public string? Attempted { get; init; }
        public DateTime Expires { get; init; }
        public int Attempts { get; set; }
    }

    private SignInProviderService Settings => services.GetRequiredService<SignInProviderService>();

    // ---- Forgot password ----

    public async Task<SelfServiceTicket> StartResetAsync(PasswordResetStartModel model)
    {
        if (!Settings.PasswordResetOn()) this.ThrowException("Resetting a password from the sign-in page is turned off. Ask your administrator.");
        var typed = model.User?.Trim() ?? "";
        if (typed == "") this.ThrowException("Enter your user name, email or phone number");
        var method = Method(model.Method);

        // Throttle per typed name, whether or not it is an account.
        var throttle = "rna:self-service:reset-sent:" + typed.ToLowerInvariant();
        if (cache.TryGetValue(throttle, out _)) this.ThrowException("A code was just sent. Wait a moment before asking for another one.");
        cache.Set(throttle, true, Resend);

        var id = NewId();
        var user = await SignInGuardAttribute.FindAsync(users, typed).ConfigureAwait(false);
        string? to = user is null || user.IsDeleted ? null : method == SignInSteps.Email ? (string.IsNullOrWhiteSpace(user.Email) ? null : user.Email) : PasswordResetNotifier.Recipient(user);
        var allowed = user is not null && to is not null && !Disabled(user)
            && services.GetRequiredService<SignInRuleService>().Resolve(user.Id, model.AppName, false).Allows(SignInSteps.Password);

        string? codeHash = null;
        if (allowed)
        {
            var code = NewCode();
            var app = string.IsNullOrWhiteSpace(model.AppName) ? "your account" : model.AppName;
            try
            {
                await SendAsync(method, to!, "Reset your password",
                    $"Your code to reset the password of {user!.UserName} for {app} is {code}. It expires in {Lifetime.TotalMinutes:0} minutes.\n\nIf you did not ask for this, ignore this message: your password stays the same.",
                    $"Your code to reset your {app} password: {code}. It expires in {Lifetime.TotalMinutes:0} minutes.").ConfigureAwait(false);
                codeHash = Hash(id, code);
            }
            catch (Exception ex)
            {
                // Same answer as for an unknown account; the reason is in the log.
                logger.LogWarning(ex, "Password reset code by {Method} could not be sent", method);
            }
        }
        cache.Set(Key(id), new Pending
        {
            Kind = "reset", UserId = user?.Id, CodeHash = codeHash, AppName = model.AppName, Attempted = typed, Expires = DateTime.UtcNow + Lifetime,
        }, Lifetime);
        return new SelfServiceTicket { Id = id, ExpiresInSeconds = (int)Lifetime.TotalSeconds };
    }

    public async Task<string> FinishResetAsync(PasswordResetFinishModel model)
    {
        var started = DateTime.UtcNow;
        var pending = Open(model.Id, "reset");
        if (string.IsNullOrEmpty(model.NewPassword)) this.ThrowException("Enter a new password");
        var user = pending.UserId is null ? null : await users.FindByIdAsync(pending.UserId).ConfigureAwait(false);
        if (pending.CodeHash is null || user is null || !Same(pending.CodeHash, Hash(model.Id, Digits(model.Code))))
        {
            Fail(model.Id, pending);
            throw null!;
        }
        if (Disabled(user)) this.ThrowException(SignInGuardAttribute.DisabledMessage);

        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, user, model.NewPassword).ConfigureAwait(false);
            if (!check.Succeeded) this.ThrowException(string.Join(" ", check.Errors.Select(e => e.Description)));
        }
        var token = await users.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false);
        var result = await users.ResetPasswordAsync(user, token, model.NewPassword).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));
        cache.Remove(Key(model.Id));

        user.NextLoginChangePassword = false;
        await users.UpdateAsync(user).ConfigureAwait(false);
        await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
        await users.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
        // Whoever knew the old password is signed out everywhere.
        try { await SessionSignOut.RevokeAsync(users, user).ConfigureAwait(false); }
        catch (Exception ex) { logger.LogWarning(ex, "Sessions could not be signed out after a password reset"); }

        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.PasswordResetByCode, true, user.Id, user.UserName, pending.Attempted,
                null, started, pending.AppName, "Forgot password").ConfigureAwait(false);
        return user.UserName ?? pending.Attempted ?? "";
    }

    // ---- Create an account ----

    public async Task<SelfServiceTicket> StartSignUpAsync(SignUpStartModel model)
    {
        if (!Settings.SignUpOn(model.AppName)) this.ThrowException("Creating an account here is turned off. Ask your administrator for an account.");
        model.FirstName = model.FirstName?.Trim() ?? "";
        model.LastName = model.LastName?.Trim() ?? "";
        model.MiddleName = model.MiddleName?.Trim();
        model.Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim();
        model.PhoneNumber = string.IsNullOrWhiteSpace(model.PhoneNumber) ? null : new string(model.PhoneNumber.Where(char.IsDigit).ToArray());
        model.ZipCode = string.IsNullOrWhiteSpace(model.ZipCode) ? null : "+" + new string(model.ZipCode.Where(char.IsDigit).ToArray());
        var method = Method(model.Method);

        if (model.FirstName == "" || model.LastName == "") this.ThrowException("Enter your first and last name");
        if (model.Email is not null && !System.Net.Mail.MailAddress.TryCreate(model.Email, out _)) this.ThrowException("That email address does not look right");
        if (model.PhoneNumber is not null && model.PhoneNumber.Length < 6) this.ThrowException("That phone number does not look right");
        if (method == SignInSteps.Email && model.Email is null) this.ThrowException("Enter your email address to get the code there");
        if (method == SignInSteps.Sms && model.PhoneNumber is null) this.ThrowException("Enter your phone number to get the code there");
        if (method == SignInSteps.Sms && model.ZipCode is null) this.ThrowException("Enter your country code, e.g. +233");
        if (string.IsNullOrEmpty(model.Password)) this.ThrowException("Choose a password");

        await EnsureFreeAsync(model).ConfigureAwait(false);
        var draft = Draft(model);
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, draft, model.Password).ConfigureAwait(false);
            if (!check.Succeeded) this.ThrowException(string.Join(" ", check.Errors.Select(e => e.Description)));
        }

        var to = method == SignInSteps.Email ? model.Email : PasswordResetNotifier.Recipient(draft);
        if (to is null) { this.ThrowException("That phone number does not look right"); throw null!; }
        var throttle = "rna:self-service:sign-up-sent:" + to;
        if (cache.TryGetValue(throttle, out _)) this.ThrowException("A code was just sent. Wait a moment before asking for another one.");

        var id = NewId();
        var code = NewCode();
        var app = string.IsNullOrWhiteSpace(model.AppName) ? "your new account" : model.AppName;
        try
        {
            await SendAsync(method, to, "Confirm your new account",
                $"Your code to create your {app} account is {code}. It expires in {Lifetime.TotalMinutes:0} minutes.\n\nIf you did not ask for an account, ignore this message.",
                $"Your code to create your {app} account: {code}. It expires in {Lifetime.TotalMinutes:0} minutes.").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Sign-up code by {Method} could not be sent", method);
            this.ThrowException($"The code could not be sent: {ex.Message}");
        }
        cache.Set(throttle, true, Resend);
        cache.Set(Key(id), new Pending
        {
            Kind = "sign-up", SignUp = model, CodeHash = Hash(id, code), AppName = model.AppName, Attempted = model.Email ?? model.PhoneNumber,
            Expires = DateTime.UtcNow + Lifetime,
        }, Lifetime);
        return new SelfServiceTicket
        {
            Id = id,
            SentTo = method == SignInSteps.Email ? TwoStepService.MaskEmail(to) : TwoStepService.MaskPhone(to),
            ExpiresInSeconds = (int)Lifetime.TotalSeconds,
        };
    }

    /// <summary>Creates the account; answers the user name to sign in with.</summary>
    public async Task<string> FinishSignUpAsync(SignUpFinishModel model)
    {
        var started = DateTime.UtcNow;
        var pending = Open(model.Id, "sign-up");
        if (!Same(pending.CodeHash!, Hash(model.Id, Digits(model.Code))))
        {
            Fail(model.Id, pending);
            throw null!;
        }
        var data = pending.SignUp!;
        await EnsureFreeAsync(data).ConfigureAwait(false);

        var user = Draft(data);
        user.Id = Guid.NewGuid().ToString();
        user.EmailConfirmed = data.Method == SignInSteps.Email;
        user.PhoneNumberConfirmed = data.Method == SignInSteps.Sms;
        var result = await users.CreateAsync(user, data.Password).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));
        cache.Remove(Key(model.Id));

        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.SignedUp, true, user.Id, user.UserName, pending.Attempted,
                null, started, pending.AppName, data.Method == SignInSteps.Email ? "Code by email" : "Code by SMS").ConfigureAwait(false);
        return user.UserName!;
    }

    // ---- Helpers ----

    private static User Draft(SignUpStartModel m)
    {
        var name = string.Join(' ', new[] { m.FirstName, m.MiddleName, m.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new User
        {
            UserName = m.Email ?? ((m.ZipCode ?? "").TrimStart('+') + m.PhoneNumber?.TrimStart('0')),
            Email = m.Email,
            PhoneNumber = m.PhoneNumber,
            ZipCode = m.ZipCode ?? "",
            FirstName = m.FirstName,
            MiddleName = m.MiddleName ?? "",
            LastName = m.LastName,
            FullName = name,
            Gender = m.Gender?.Trim() ?? "",
            IsPerson = true,
        };
    }

    private async Task EnsureFreeAsync(SignUpStartModel m)
    {
        const string taken = "An account with this {0} already exists. Sign in, or use “Forgot password?” on the sign-in page.";
        if (m.Email is not null && (await users.FindByEmailAsync(m.Email).ConfigureAwait(false) is not null || await users.FindByNameAsync(m.Email).ConfigureAwait(false) is not null))
            this.ThrowException(string.Format(taken, "email address"));
        if (m.PhoneNumber is not null)
        {
            var bare = m.PhoneNumber.TrimStart('0');
            if (users.Users.Any(u => u.PhoneNumber != null && u.PhoneNumber.EndsWith(bare) && !u.IsDeleted)) this.ThrowException(string.Format(taken, "phone number"));
        }
        var userName = Draft(m).UserName!;
        if (await users.FindByNameAsync(userName).ConfigureAwait(false) is not null) this.ThrowException(string.Format(taken, "user name"));
    }

    private async Task SendAsync(string method, string to, string subject, string emailText, string smsText)
    {
        if (method == SignInSteps.Email)
        {
            await services.GetRequiredService<Mailer>().SendAsync(to, subject, emailText).ConfigureAwait(false);
            return;
        }
        var sms = services.GetService<ISmsService>() ?? throw new InvalidOperationException("SMS is not set up on the server");
        var result = await sms.SendAsync<string>(new RnaSmsRequest { Body = new { recipients = new[] { to }, msg = smsText } }).ConfigureAwait(false);
        if (result?.HttpResponseMessage is { IsSuccessStatusCode: false } r) throw new InvalidOperationException($"the SMS provider answered {(int)r.StatusCode}");
    }

    private Pending Open(string? id, string kind)
    {
        if (string.IsNullOrWhiteSpace(id) || !cache.TryGetValue(Key(id), out Pending? pending) || pending is null || pending.Kind != kind || pending.Expires < DateTime.UtcNow)
        {
            this.ThrowException("This code has expired. Ask for a new one.");
            throw null!;
        }
        return pending;
    }

    private void Fail(string id, Pending pending)
    {
        pending.Attempts++;
        if (pending.Attempts >= MaxAttempts)
        {
            cache.Remove(Key(id));
            this.ThrowException("Too many wrong codes. Ask for a new one.");
        }
        this.ThrowException("That code is not right. Check it and try again.");
    }

    private bool Disabled(User user)
    {
        try { return AccountService.SignInHold(admin, user.Id).Disabled; } catch { return false; }
    }

    private string Method(string? method)
    {
        var m = (method ?? "").Trim().ToLowerInvariant();
        if (m is "phone" or "text") m = SignInSteps.Sms;
        if (m is not (SignInSteps.Email or SignInSteps.Sms)) this.ThrowException("Choose email or text message");
        return m;
    }

    private static string Digits(string? code) => new((code ?? "").Where(char.IsDigit).ToArray());
    private static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
    private static string NewId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Key(string id) => "rna:self-service:" + id;
    private static string Hash(string id, string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + ":" + code)));
    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
