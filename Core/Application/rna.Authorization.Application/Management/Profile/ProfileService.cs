using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.Model.Constants;
using rna.Notifications.Email;
using rna.Notifications.Sms;

namespace rna.Authorization.Application.Management.Profile;

public class ProfileModel
{
    public string Id { get; set; } = "";
    public string? UserName { get; set; }
    public string FullName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Gender { get; set; } = "";
    public bool IsPerson { get; set; }
    public string? Email { get; set; }
    public bool EmailConfirmed { get; set; }
    public string? PhoneNumber { get; set; }
    public bool PhoneConfirmed { get; set; }
    public string ZipCode { get; set; } = "";
    /// <summary>A web address, or a path under the API's app route (ProfileAction/photo/…).</summary>
    public string? PhotoUrl { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    /// <summary>When the person last signed out of all devices.</summary>
    public DateTime? SignedOutEverywhereAt { get; set; }
    public bool PasswordChangeRequired { get; set; }
    public string? AppName { get; set; }
    /// <summary>The sections the signed-in app shows, in page order.</summary>
    public List<string> Sections { get; set; } = [];
}

public class SaveProfileDetailsModel
{
    public string FirstName { get; set; } = "";
    public string? MiddleName { get; set; }
    public string? LastName { get; set; }
    public string? Gender { get; set; }
}

public class SaveProfilePhotoModel
{
    /// <summary>data:image/jpeg;base64,… or data:image/png;base64,… (the apps crop and shrink it first).</summary>
    public string DataUrl { get; set; } = "";
}

public class ContactCodeRequestModel
{
    /// <summary>email or phone.</summary>
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
    public string? ZipCode { get; set; }
}

public class ContactCodeConfirmModel
{
    public string Kind { get; set; } = "";
    public string Code { get; set; } = "";
}

public class ContactCodeSentModel
{
    public string Kind { get; set; } = "";
    public string SentTo { get; set; } = "";
    public int ExpiresInSeconds { get; set; }
}

public class ChangeProfilePasswordModel
{
    public string CurrentPassword { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public class ProfileAccessModel
{
    public int ScopeClaimId { get; set; }
    public int AppId { get; set; }
    public string? AppName { get; set; }
    public string? GroupName { get; set; }
    public string? DepartmentName { get; set; }
    public string? RoleName { get; set; }
    public bool IsActive { get; set; }
    public bool IsCurrentApp { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public class ProfileSignInModel
{
    public DateTime When { get; set; }
    public string Action { get; set; } = "";
    public string? AppName { get; set; }
    public string? Device { get; set; }
    public string? IpAddress { get; set; }
    public bool Succeeded { get; set; }
    public string? Message { get; set; }
}

public class ProfileActivityModel
{
    public int Days { get; set; }
    public int SignIns { get; set; }
    public int Failed { get; set; }
    public List<ProfileSignInModel> Items { get; set; } = [];
}

/// <summary>
/// My profile: the signed-in person's own account, the same in every app. Each app shows the sections Authorization →
/// Settings allows it (ProfileSettingsService); the endpoints refuse a section the signed-in app hides.
/// </summary>
public sealed class ProfileService(
    AdminScope scope,
    AuthorizationAdminContext admin,
    UserManager<User> users,
    ProfileSettingsService settings,
    IServiceProvider services,
    IHttpContextAccessor http)
{
    public const string PhotoRoute = "ProfileAction/photo/";
    /// <summary>Same as SessionRevocation.ClaimType in the rna package (0.10.113): keep the two in step.</summary>
    public const string SessionsRevokedClaim = Accounts.SessionSignOut.Claim;
    private const int MaxPhotoBytes = 512 * 1024;
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private const int MaxCodeAttempts = 5;
    private static readonly Regex SafeId = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled);

    private DbContext Db => scope.Db;

    // Profile ------------------------------------------------------------------------------------------------

    public async Task<ProfileModel> GetAsync()
    {
        var user = await MeAsync().ConfigureAwait(false);
        var appId = scope.SelectedAppId;
        var appName = appId is { } id ? Db.Set<App>().AsNoTracking().Where(a => a.Id == id).Select(a => a.Name).FirstOrDefault() : null;
        return new ProfileModel
        {
            Id = user.Id,
            UserName = user.UserName,
            FullName = user.FullName ?? "",
            FirstName = user.FirstName ?? "",
            MiddleName = user.MiddleName ?? "",
            LastName = user.LastName ?? "",
            Gender = user.Gender ?? "",
            IsPerson = user.IsPerson,
            Email = user.Email,
            EmailConfirmed = user.EmailConfirmed,
            PhoneNumber = user.PhoneNumber,
            PhoneConfirmed = user.PhoneNumberConfirmed,
            ZipCode = user.ZipCode ?? "",
            PhotoUrl = string.IsNullOrWhiteSpace(user.PictureUrl) ? null : user.PictureUrl,
            PasswordChangedAt = PasswordChangedAt(user.Id),
            SignedOutEverywhereAt = await SignedOutEverywhereAtAsync(user).ConfigureAwait(false),
            PasswordChangeRequired = user.NextLoginChangePassword,
            AppName = appName,
            Sections = settings.Visible(appId),
        };
    }

    public async Task<ProfileModel> SaveDetailsAsync(SaveProfileDetailsModel model)
    {
        Require(ProfileSettingsService.Details);
        var user = await MeAsync().ConfigureAwait(false);
        var first = Text(model.FirstName, 100, user.IsPerson ? "first name" : "name");
        if (first is null) this.ThrowException(user.IsPerson ? "Enter your first name" : "Enter the name");
        user.FirstName = first!;
        if (user.IsPerson)
        {
            user.MiddleName = Text(model.MiddleName, 100, "middle name") ?? "";
            user.LastName = Text(model.LastName, 100, "last name") ?? "";
            user.Gender = Text(model.Gender, 20, "gender") ?? "";
            user.FullName = string.Join(' ', new[] { user.FirstName, user.MiddleName, user.LastName }.Where(p => !string.IsNullOrWhiteSpace(p)));
        }
        else user.FullName = user.FirstName;
        await SaveAsync(user).ConfigureAwait(false);
        return await GetAsync().ConfigureAwait(false);
    }

    // Photo --------------------------------------------------------------------------------------------------

    public async Task<ProfileModel> SavePhotoAsync(SaveProfilePhotoModel model)
    {
        Require(ProfileSettingsService.Photo);
        var user = await MeAsync().ConfigureAwait(false);
        var match = Regex.Match(model.DataUrl ?? "", "^data:image/(jpeg|png|webp);base64,(.+)$", RegexOptions.Singleline);
        if (!match.Success) this.ThrowException("Choose a JPEG, PNG or WebP picture");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(match.Groups[2].Value); }
        catch (FormatException) { this.ThrowException("The picture could not be read"); return null!; }
        if (bytes.Length > MaxPhotoBytes) this.ThrowException("The picture is too large; choose a smaller one");
        var extension = Sniff(bytes);
        if (extension is null) this.ThrowException("The file is not a JPEG, PNG or WebP picture");

        var folder = PhotoFolder();
        Directory.CreateDirectory(folder);
        DeletePhotoFiles(folder, user.Id);
        await File.WriteAllBytesAsync(Path.Combine(folder, user.Id + extension), bytes).ConfigureAwait(false);

        user.PictureUrl = $"{PhotoRoute}{user.Id}?v={DateTime.UtcNow.Ticks}";
        await SaveAsync(user).ConfigureAwait(false);
        return await GetAsync().ConfigureAwait(false);
    }

    public async Task<ProfileModel> RemovePhotoAsync()
    {
        Require(ProfileSettingsService.Photo);
        var user = await MeAsync().ConfigureAwait(false);
        DeletePhotoFiles(PhotoFolder(), user.Id);
        user.PictureUrl = null;
        await SaveAsync(user).ConfigureAwait(false);
        return await GetAsync().ConfigureAwait(false);
    }

    /// <summary>The picture file of a user, for the anonymous photo endpoint (an img tag sends no token).</summary>
    public (string Path, string ContentType)? PhotoFile(string userId)
    {
        if (!SafeId.IsMatch(userId ?? "")) return null;
        var folder = PhotoFolder();
        foreach (var (ext, type) in new[] { (".jpg", "image/jpeg"), (".png", "image/png"), (".webp", "image/webp") })
        {
            var path = Path.Combine(folder, userId + ext);
            if (File.Exists(path)) return (path, type);
        }
        return null;
    }

    // Contact ------------------------------------------------------------------------------------------------

    private sealed class PendingContact
    {
        public string Kind { get; set; } = "";
        public string Value { get; set; } = "";
        public string SendTo { get; set; } = "";
        public string ZipCode { get; set; } = "";
        public string Hash { get; set; } = "";
        public int Attempts { get; set; }
        public DateTime SentAt { get; set; }
    }

    public async Task<ContactCodeSentModel> SendContactCodeAsync(ContactCodeRequestModel model)
    {
        Require(ProfileSettingsService.Contact);
        var user = await MeAsync().ConfigureAwait(false);
        var kind = Kind(model.Kind);
        var raw = (model.Value ?? "").Trim();
        string value, zip = "";

        if (kind == "email")
        {
            if (raw.Length > 256 || !IsEmail(raw)) this.ThrowException("Enter a valid email address");
            value = raw;
            if (string.Equals(value, user.Email, StringComparison.OrdinalIgnoreCase) && user.EmailConfirmed)
                this.ThrowException("This is already your email address");
            var other = await users.FindByEmailAsync(value).ConfigureAwait(false);
            if (other is not null && other.Id != user.Id) this.ThrowException("Another account already uses this email address");
        }
        else
        {
            var digits = new string(raw.Where(char.IsDigit).ToArray());
            long number = 0;
            if (digits.Length < 6 || digits.Length > 15 || !long.TryParse(digits, out number)) this.ThrowException("Enter a valid phone number");
            // Stored as the sign-in by phone looks it up: the number without its leading zeros, with the zip code apart.
            value = number.ToString();
            zip = (model.ZipCode ?? user.ZipCode ?? "").Trim().TrimStart('+');
            if (zip == "" || !int.TryParse(zip, out var z) || z <= 0) this.ThrowException("Choose the country code of the phone number");
            if (value == user.PhoneNumber && zip == user.ZipCode && user.PhoneNumberConfirmed)
                this.ThrowException("This is already your phone number");
            if (Db.Set<User>().Any(u => u.PhoneNumber == value && u.Id != user.Id))
                this.ThrowException("Another account already uses this phone number");
        }

        var cache = Cache();
        var key = CacheKey(user.Id, kind);
        if (Read(cache, key) is { } previous && DateTime.UtcNow - previous.SentAt < TimeSpan.FromSeconds(45))
            this.ThrowException("A code was just sent. Wait a minute before asking for another one.");

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var pending = new PendingContact { Kind = kind, Value = value, SendTo = raw, ZipCode = zip, Hash = Hash(user.Id, code), SentAt = DateTime.UtcNow };
        await cache.SetStringAsync(key, JsonSerializer.Serialize(pending), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CodeLifetime }).ConfigureAwait(false);

        var appName = (await GetAppNameAsync().ConfigureAwait(false)) ?? "your account";
        try
        {
            if (kind == "email")
            {
                await services.GetRequiredService<Accounts.Mailer>().SendAsync(value, "Confirm your email address",
                    $"Your code to confirm this email address for {appName} is {code}. It expires in {CodeLifetime.TotalMinutes:0} minutes. If you did not ask for it, you can ignore this email.").ConfigureAwait(false);
            }
            else
            {
                var sms = services.GetService<ISmsService>() ?? throw new InvalidOperationException("SMS is not set up on this server");
                var sent = await sms.SendAsync<string>(new RnaSmsRequest
                {
                    Body = new { recipients = new[] { raw }, msg = $"Your code to confirm this phone number for {appName}: {code}. It expires in {CodeLifetime.TotalMinutes:0} minutes." },
                }).ConfigureAwait(false);
                if (sent?.HttpResponseMessage is { IsSuccessStatusCode: false }) throw new InvalidOperationException("The SMS could not be sent");
            }
        }
        catch (Exception ex)
        {
            await cache.RemoveAsync(key).ConfigureAwait(false);
            this.ThrowException($"The code could not be sent. {ex.Message}");
        }

        return new ContactCodeSentModel { Kind = kind, SentTo = Mask(kind, raw), ExpiresInSeconds = (int)CodeLifetime.TotalSeconds };
    }

    /// <summary>A code sent for this kind of contact that can still be entered ("I have a code"); null when there is none.</summary>
    public async Task<ContactCodeSentModel?> PendingContactAsync(string? kind)
    {
        Require(ProfileSettingsService.Contact);
        var user = await MeAsync().ConfigureAwait(false);
        var k = Kind(kind);
        if (Read(Cache(), CacheKey(user.Id, k)) is not { } pending) return null;
        var left = CodeLifetime - (DateTime.UtcNow - pending.SentAt);
        if (left <= TimeSpan.Zero) return null;
        return new ContactCodeSentModel { Kind = k, SentTo = Mask(k, pending.SendTo), ExpiresInSeconds = (int)left.TotalSeconds };
    }

    public async Task<ProfileModel> ConfirmContactAsync(ContactCodeConfirmModel model)
    {
        Require(ProfileSettingsService.Contact);
        var user = await MeAsync().ConfigureAwait(false);
        var kind = Kind(model.Kind);
        var cache = Cache();
        var key = CacheKey(user.Id, kind);
        var pending = Read(cache, key);
        if (pending is null) this.ThrowException("The code has expired. Ask for a new one.");

        var code = new string((model.Code ?? "").Where(char.IsDigit).ToArray());
        var expected = Encoding.UTF8.GetBytes(pending!.Hash);
        var given = Encoding.UTF8.GetBytes(Hash(user.Id, code));
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
        {
            pending.Attempts++;
            if (pending.Attempts >= MaxCodeAttempts)
            {
                await cache.RemoveAsync(key).ConfigureAwait(false);
                this.ThrowException("Too many wrong codes. Ask for a new one.");
            }
            await cache.SetStringAsync(key, JsonSerializer.Serialize(pending), new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = CodeLifetime - (DateTime.UtcNow - pending.SentAt) is { } left && left > TimeSpan.Zero ? left : TimeSpan.FromSeconds(1),
            }).ConfigureAwait(false);
            this.ThrowException("The code is not right. Check it and try again.");
        }

        if (kind == "email")
        {
            var other = await users.FindByEmailAsync(pending.Value).ConfigureAwait(false);
            if (other is not null && other.Id != user.Id) this.ThrowException("Another account already uses this email address");
            user.Email = pending.Value;
            user.NormalizedEmail = users.NormalizeEmail(pending.Value);
            user.EmailConfirmed = true;
        }
        else
        {
            if (Db.Set<User>().Any(u => u.PhoneNumber == pending.Value && u.Id != user.Id)) this.ThrowException("Another account already uses this phone number");
            user.PhoneNumber = pending.Value;
            user.PhoneNumberConfirmed = true;
            user.ZipCode = pending.ZipCode;
        }
        await SaveAsync(user).ConfigureAwait(false);
        await cache.RemoveAsync(key).ConfigureAwait(false);
        return await GetAsync().ConfigureAwait(false);
    }

    // Security -----------------------------------------------------------------------------------------------

    /// <summary>Also used by AccountAction/change-password, so every change of one's own password is recorded.</summary>
    public async Task ChangePasswordAsync(string currentPassword, string newPassword, bool checkSection = true)
    {
        if (checkSection) Require(ProfileSettingsService.Security);
        var started = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(newPassword)) this.ThrowException("Enter a new password");
        if (newPassword == currentPassword) this.ThrowException("Choose a password different from the current one");
        var user = await MeAsync().ConfigureAwait(false);

        var result = await users.ChangePasswordAsync(user, currentPassword ?? "", newPassword).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));

        if (user.NextLoginChangePassword)
        {
            user.NextLoginChangePassword = false;
            await users.UpdateAsync(user).ConfigureAwait(false);
        }

        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.PasswordChanged, true, user.Id, user.UserName, null, null, started,
                await GetAppNameAsync().ConfigureAwait(false), "ChangeOwnPassword").ConfigureAwait(false);
    }

    /// <summary>
    /// Signs the person out everywhere, here too: the APIs refuse every token issued before now (from rna package
    /// 0.10.113, within half a minute). Kept as an identity user claim so every API can read it.
    /// </summary>
    public async Task SignOutEverywhereAsync()
    {
        Require(ProfileSettingsService.Security);
        var started = DateTime.UtcNow;
        var user = await MeAsync().ConfigureAwait(false);
        try
        {
            await Accounts.SessionSignOut.RevokeAsync(users, user).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            this.ThrowException(ex.Message);
        }

        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, SignInAudit.SignedOutEverywhere, true, user.Id, user.UserName, null, null, started,
                await GetAppNameAsync().ConfigureAwait(false), "SignOutEverywhere").ConfigureAwait(false);
    }

    private async Task<DateTime?> SignedOutEverywhereAtAsync(User user)
    {
        var value = (await users.GetClaimsAsync(user).ConfigureAwait(false)).FirstOrDefault(c => c.Type == SessionsRevokedClaim)?.Value;
        return long.TryParse(value, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
    }

    // Access and activity ------------------------------------------------------------------------------------

    public List<ProfileAccessModel> Access()
    {
        Require(ProfileSettingsService.Access);
        var me = scope.UserId;
        var current = scope.SelectedAppId;
        var rows = Db.Set<ScopeClaim>().AsNoTracking().Where(c => c.UserId == me)
            .Select(c => new ProfileAccessModel
            {
                ScopeClaimId = c.Id,
                AppId = c.AppId,
                AppName = c.App.Name,
                GroupName = c.Group.Name,
                DepartmentName = c.Department.Name,
                RoleName = c.RoleClaim.Role!.Name,
                IsActive = c.IsAtive,
            }).ToList();
        var ids = rows.Select(r => r.ScopeClaimId).ToList();
        var terms = ManagementTables.Read(() => admin.ScopeClaimTerms.AsNoTracking().Where(t => ids.Contains(t.ScopeClaimId)).ToDictionary(t => t.ScopeClaimId, t => t.ExpiresAt), new Dictionary<int, DateTime?>());
        foreach (var r in rows)
        {
            r.IsCurrentApp = r.AppId == current;
            r.ExpiresAt = terms.GetValueOrDefault(r.ScopeClaimId);
        }
        return rows.OrderByDescending(r => r.IsCurrentApp).ThenBy(r => r.AppName).ThenBy(r => r.GroupName).ThenBy(r => r.DepartmentName).ToList();
    }

    public ProfileActivityModel Activity(int? days)
    {
        Require(ProfileSettingsService.Activity);
        var span = Math.Clamp(days ?? 30, 1, 365);
        var since = DateTime.UtcNow.AddDays(-span);
        var me = scope.UserId;
        return ManagementTables.Read(() =>
        {
            var entries = admin.AuditEntries.AsNoTracking().Where(e => e.UserId == me && e.EntityName == SignInAudit.EntityName && e.StartTime >= since);
            var model = new ProfileActivityModel
            {
                Days = span,
                SignIns = entries.Count(e => e.Succeeded && e.RequestAction == SignInAudit.SignedIn),
                Failed = entries.Count(e => !e.Succeeded),
            };
            model.Items = entries.OrderByDescending(e => e.StartTime).Take(30).ToList().Select(e => new ProfileSignInModel
            {
                When = DateTime.SpecifyKind(e.StartTime, DateTimeKind.Utc),
                Action = e.RequestAction ?? "",
                AppName = AppOf(e.MetaData),
                Device = ActivityService.DeviceName(e.OtherAddressDetails),
                IpAddress = e.IpAddress,
                Succeeded = e.Succeeded,
                Message = e.Succeeded ? null : e.ErrorMessage,
            }).ToList();
            return model;
        }, new ProfileActivityModel { Days = span });
    }

    // ---- Two-step sign-in (Security) ----

    /// <summary>The authenticator app, recovery codes, and how this app asks them to sign in.</summary>
    public async Task<SignIn.TwoStepStatus> TwoStepAsync()
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        var rule = services.GetRequiredService<SignIn.SignInRuleService>().Resolve(user.Id, await GetAppNameAsync().ConfigureAwait(false));
        return await TwoStep.StatusAsync(user, rule).ConfigureAwait(false);
    }

    /// <summary>Options for adding a passkey (navigator.credentials.create), as JSON.</summary>
    public async Task<string> StartPasskeyAsync()
    {
        Require(ProfileSettingsService.Security);
        return services.GetRequiredService<SignIn.PasskeyService>().BeginRegistration(await MeAsync().ConfigureAwait(false));
    }

    public async Task<SignIn.TwoStepStatus> AddPasskeyAsync(string? name, string? credential)
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        var added = await services.GetRequiredService<SignIn.PasskeyService>().FinishRegistrationAsync(user, name, credential).ConfigureAwait(false);
        await AuditAsync(user, "Added a passkey", DateTime.UtcNow).ConfigureAwait(false);
        return await TwoStepAsync().ConfigureAwait(false);
    }

    public async Task<SignIn.TwoStepStatus> RenamePasskeyAsync(int id, string? name)
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        services.GetRequiredService<SignIn.PasskeyService>().Rename(user.Id, id, name);
        return await TwoStepAsync().ConfigureAwait(false);
    }

    public async Task<SignIn.TwoStepStatus> RemovePasskeyAsync(int id)
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        services.GetRequiredService<SignIn.PasskeyService>().Remove(user.Id, id);
        await AuditAsync(user, "Removed a passkey", DateTime.UtcNow).ConfigureAwait(false);
        return await TwoStepAsync().ConfigureAwait(false);
    }

    /// <summary>Unlinks their Microsoft account from signing in here.</summary>
    public async Task<SignIn.TwoStepStatus> UnlinkMicrosoftAsync()
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        await services.GetRequiredService<SignIn.MicrosoftSignInService>().UnlinkAsync(user).ConfigureAwait(false);
        await AuditAsync(user, "Unlinked the Microsoft account", DateTime.UtcNow).ConfigureAwait(false);
        return await TwoStepAsync().ConfigureAwait(false);
    }

    public async Task<SignIn.AuthenticatorSetup> StartAuthenticatorAsync()
    {
        Require(ProfileSettingsService.Security);
        var user = await MeAsync().ConfigureAwait(false);
        return await TwoStep.StartAsync(user, await GetAppNameAsync().ConfigureAwait(false)).ConfigureAwait(false);
    }

    public async Task<List<string>> ConfirmAuthenticatorAsync(string? code)
    {
        Require(ProfileSettingsService.Security);
        var started = DateTime.UtcNow;
        var user = await MeAsync().ConfigureAwait(false);
        var codes = await TwoStep.ConfirmAsync(user, code).ConfigureAwait(false);
        await AuditAsync(user, "Set up an authenticator app", started).ConfigureAwait(false);
        return codes;
    }

    /// <summary>Needs their password (or Windows password), so an unattended screen cannot turn it off.</summary>
    public async Task RemoveAuthenticatorAsync(string? password)
    {
        Require(ProfileSettingsService.Security);
        var started = DateTime.UtcNow;
        var user = await MeAsync().ConfigureAwait(false);
        await ConfirmPasswordAsync(user, password).ConfigureAwait(false);
        await TwoStep.RemoveAsync(user).ConfigureAwait(false);
        await AuditAsync(user, "Removed the authenticator app", started).ConfigureAwait(false);
    }

    public async Task<List<string>> NewRecoveryCodesAsync(string? password)
    {
        Require(ProfileSettingsService.Security);
        var started = DateTime.UtcNow;
        var user = await MeAsync().ConfigureAwait(false);
        await ConfirmPasswordAsync(user, password).ConfigureAwait(false);
        var codes = await TwoStep.NewRecoveryCodesAsync(user).ConfigureAwait(false);
        await AuditAsync(user, "Made new recovery codes", started).ConfigureAwait(false);
        return codes;
    }

    private SignIn.TwoStepService TwoStep => services.GetRequiredService<SignIn.TwoStepService>();

    private async Task ConfirmPasswordAsync(User user, string? password)
    {
        if (string.IsNullOrEmpty(password)) this.ThrowException("Enter your password");
        if (await users.IsLockedOutAsync(user).ConfigureAwait(false)) this.ThrowException("Your account is locked after too many wrong passwords. Try again later.");
        if (await users.CheckPasswordAsync(user, password!).ConfigureAwait(false)) return;
        var directory = services.GetRequiredService<SignIn.DirectoryService>();
        if (directory.IsReady() && (await directory.VerifyAsync(user, password!).ConfigureAwait(false)).Ok) return;
        await users.AccessFailedAsync(user).ConfigureAwait(false);
        this.ThrowException("The password is not right");
    }

    private async Task AuditAsync(User user, string what, DateTime started)
    {
        if (http.HttpContext is { } context)
            await SignInAudit.RecordAsync(admin, context, what, true, user.Id, user.UserName, null, null, started,
                await GetAppNameAsync().ConfigureAwait(false), "TwoStep").ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------

    private async Task<User> MeAsync()
    {
        var id = scope.UserId;
        var user = string.IsNullOrEmpty(id) ? null : await users.FindByIdAsync(id).ConfigureAwait(false);
        if (user is null || user.IsDeleted) this.ThrowException("Sign in again");
        return user!;
    }

    private async Task SaveAsync(User user)
    {
        var result = await users.UpdateAsync(user).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private void Require(string section)
    {
        if (!settings.Visible(scope.SelectedAppId).Contains(section))
            this.ThrowException("This app does not allow that change. Ask an administrator, or use the app where your profile can be edited.");
    }

    private Task<string?> GetAppNameAsync()
    {
        var id = scope.SelectedAppId;
        return Task.FromResult(id is null ? null : Db.Set<App>().AsNoTracking().Where(a => a.Id == id).Select(a => a.Name).FirstOrDefault());
    }

    private DateTime? PasswordChangedAt(string userId) => ManagementTables.Read(() => admin.AuditEntries.AsNoTracking()
        .Where(e => e.UserId == userId && e.EntityName == SignInAudit.EntityName && e.Succeeded
            && (e.RequestAction == SignInAudit.PasswordChanged || e.RequestAction == SignInAudit.RequiredPasswordChanged))
        .OrderByDescending(e => e.StartTime).Select(e => (DateTime?)e.StartTime).FirstOrDefault(), null) is { } at
        ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;

    private string PhotoFolder()
    {
        var root = services.GetService<IWebHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory;
        return Path.Combine(root, Constant.ImagesDirectory, "Profile");
    }

    private static void DeletePhotoFiles(string folder, string userId)
    {
        foreach (var ext in new[] { ".jpg", ".png", ".webp" })
        {
            var path = Path.Combine(folder, userId + ext);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static string? Sniff(byte[] b)
    {
        if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
        if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
        if (b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return ".webp";
        return null;
    }

    private IDistributedCache Cache() => services.GetService<IDistributedCache>()
        ?? throw new InvalidOperationException("No distributed cache is registered on this server");

    private static string CacheKey(string userId, string kind) => $"rna:profile-contact:{kind}:{userId}";

    private static PendingContact? Read(IDistributedCache cache, string key)
    {
        var json = cache.GetString(key);
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<PendingContact>(json); } catch (JsonException) { return null; }
    }

    private static string Hash(string userId, string code) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}:{code}")));

    private string Kind(string? kind)
    {
        var k = kind?.Trim().ToLowerInvariant();
        if (k is not ("email" or "phone")) this.ThrowException("Choose email or phone");
        return k!;
    }

    private static bool IsEmail(string value)
    {
        try { return new System.Net.Mail.MailAddress(value).Address == value && value.Contains('.'); }
        catch (FormatException) { return false; }
    }

    private static string Mask(string kind, string value)
    {
        if (kind == "email")
        {
            var at = value.IndexOf('@');
            if (at <= 1) return value;
            return value[0] + new string('•', Math.Min(at - 1, 6)) + value[at..];
        }
        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.Length <= 4 ? value : new string('•', digits.Length - 4) + digits[^4..];
    }

    private static string? AppOf(string? meta)
    {
        if (string.IsNullOrEmpty(meta)) return null;
        var m = Regex.Match(meta, "App: '([^']*)'");
        return m.Success && m.Groups[1].Value != "" ? m.Groups[1].Value : null;
    }

    private string? Text(string? value, int max, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.Length > max) this.ThrowException($"The {what} can be at most {max} characters");
        return v;
    }
}
