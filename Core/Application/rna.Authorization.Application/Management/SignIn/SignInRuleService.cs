using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Data;
using rna.Core.Identity.Infrastructure.Services;

namespace rna.Authorization.Application.Management.SignIn;

/// <summary>The ways to sign in that a rule can allow.</summary>
public static class SignInSteps
{
    // First step
    public const string Password = "password";
    /// <summary>The Windows (Active Directory) password, checked against the domain (Authorization → Settings → Active Directory).</summary>
    public const string Directory = "directory";
    /// <summary>A one-time code sent by email or SMS instead of a password (LocalAccount/UserCodeSignIn).</summary>
    public const string Code = "code";
    /// <summary>A passkey (Windows Hello, Touch ID, a phone, a security key). As a first step it needs the device's PIN or
    /// fingerprint, so it is both steps: no second step follows it.</summary>
    public const string Passkey = "passkey";
    /// <summary>Their Microsoft work account (Microsoft Entra ID); Microsoft applies its own MFA rules.</summary>
    public const string Microsoft = "microsoft";

    // Second step
    /// <summary>A code from an authenticator app (Microsoft Authenticator, Google Authenticator, Authy …: TOTP).</summary>
    public const string Authenticator = "authenticator";
    public const string Email = "email";
    public const string Sms = "sms";

    public static readonly string[] First = [Password, Directory, Code, Passkey, Microsoft];
    public static readonly string[] Second = [Authenticator, Passkey, Email, Sms];

    // When the second step is asked
    public const string None = "none";
    /// <summary>Only of people who set up an authenticator app themselves (My profile → Security).</summary>
    public const string Optional = "optional";
    public const string Required = "required";
    public static readonly string[] Modes = [None, Optional, Required];
}

public class SignInRuleModel
{
    public List<string> FirstSteps { get; set; } = [];
    public List<string> SecondSteps { get; set; } = [];
    public string SecondStep { get; set; } = SignInSteps.None;
    /// <summary>Where the rule comes from: default (nothing set), app or user.</summary>
    public string Source { get; set; } = "default";
    public DateTime? UpdatedAt { get; set; }
    /// <summary>The app whose rule this is (when it is an app's), for the wording of codes and authenticator entries.</summary>
    public string? AppName { get; set; }

    /// <summary>Nothing set: as before this feature (password or one-time code, no second step).</summary>
    public static SignInRuleModel Default() => new()
    {
        FirstSteps = [SignInSteps.Password, SignInSteps.Code],
        SecondSteps = [.. SignInSteps.Second],
        SecondStep = SignInSteps.None,
    };

    public bool Allows(string firstStep) => FirstSteps.Contains(firstStep);
}

public class AppSignInRuleModel
{
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    /// <summary>The app's rule, or the default when it has none (Source says which).</summary>
    public SignInRuleModel Rule { get; set; } = SignInRuleModel.Default();
}

/// <summary>A person's Sign-in &amp; security page: their own rule, Windows account and authenticator.</summary>
public class UserSignInModel
{
    /// <summary>Their own rule; null when the rule of each app applies.</summary>
    public SignInRuleModel? Rule { get; set; }
    /// <summary>The Windows account an administrator set; null when it is their user name.</summary>
    public string? DirectoryAccount { get; set; }
    public string? UserName { get; set; }
    public bool DirectoryReady { get; set; }
    public bool Authenticator { get; set; }
    public int RecoveryCodesLeft { get; set; }
    public int Passkeys { get; set; }
    /// <summary>"tenant:object" of the linked Microsoft account; null when not linked.</summary>
    public string? MicrosoftAccount { get; set; }
    /// <summary>Passkeys / Microsoft sign-in can be chosen in a rule (Settings → Passkeys and Microsoft).</summary>
    public bool PasskeysReady { get; set; }
    public bool MicrosoftReady { get; set; }
}

/// <summary>A person with a sign-in rule of their own: it wins over the rule of every app.</summary>
public class PersonSignInRuleModel
{
    public string UserId { get; set; } = "";
    public string? UserName { get; set; }
    public string? FullName { get; set; }
    public SignInRuleModel Rule { get; set; } = SignInRuleModel.Default();
}

public class SaveSignInRuleModel
{
    public List<string> FirstSteps { get; set; } = [];
    public List<string> SecondSteps { get; set; } = [];
    public string SecondStep { get; set; } = SignInSteps.None;
}

/// <summary>
/// Which ways of signing in each app allows (Authorization → Settings), and a person's own rule (their Sign-in &amp;
/// security page), which wins in every app. Read on every sign-in by <see cref="Accounts.SignInGuardAttribute"/>.
/// While the table does not exist, or nothing is set, sign-in works as before.
/// </summary>
public sealed class SignInRuleService(IIdentityService identity, AuthorizationAdminContext admin, IServiceProvider services)
{
    public static string AppKey(int appId) => $"app:{appId}";
    public static string UserKey(string userId) => $"user:{userId}";

    /// <summary>
    /// The rule for a person signing in: theirs, else the app's, else the default. A sign-in that is not for one app
    /// (<paramref name="forApp"/> false, or a name that is no registered app: the Inventory/Accounting suite signs in
    /// once as "Authentication", then opens any of its apps) gets the strictest rule of the apps the person can open.
    /// </summary>
    public SignInRuleModel Resolve(string userId, string? appName, bool forApp = true)
    {
        var own = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().FirstOrDefault(r => r.Key == UserKey(userId)), null);
        if (own is not null) return ToModel(own);

        App? app = null;
        if (!string.IsNullOrWhiteSpace(appName))
        {
            var name = appName.Trim().ToLower();
            app = identity.Set<App>().AsNoTracking().FirstOrDefault(a => a.Name.ToLower().Trim() == name);
        }
        if (app is not null && forApp)
        {
            var row = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().FirstOrDefault(r => r.Key == AppKey(app.Id)), null);
            return row is null ? SignInRuleModel.Default() : ToModel(row, app.Name);
        }

        // Not for one app: the strictest rule of the apps they can open (and of the named app, if any).
        var appIds = identity.Set<ScopeClaim>().AsNoTracking().Where(c => c.UserId == userId && c.IsAtive).Select(c => c.AppId).Distinct().ToList();
        if (app is not null) appIds.Add(app.Id);
        var keys = appIds.Distinct().Select(AppKey).ToList();
        var rows = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().Where(r => keys.Contains(r.Key)).ToList(), []);
        var strictest = rows
            .OrderByDescending(r => Array.IndexOf(SignInSteps.Modes, r.SecondStep))
            .ThenBy(r => Split(r.FirstSteps).Count)
            .FirstOrDefault();
        if (strictest is null) return SignInRuleModel.Default();
        var id = int.Parse(strictest.Key["app:".Length..]);
        var strictName = identity.Set<App>().AsNoTracking().Where(a => a.Id == id).Select(a => a.Name).FirstOrDefault();
        return ToModel(strictest, strictName);
    }

    /// <summary>The app's own rule (Source app), or the default.</summary>
    public SignInRuleModel ForApp(int appId)
    {
        var row = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().FirstOrDefault(r => r.Key == AppKey(appId)), null);
        return row is null ? SignInRuleModel.Default() : ToModel(row);
    }

    /// <summary>The person's own rule, if they have one.</summary>
    public SignInRuleModel? ForUser(string userId)
    {
        var row = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().FirstOrDefault(r => r.Key == UserKey(userId)), null);
        return row is null ? null : ToModel(row);
    }

    // ---- Authorization → Settings (apps the administrator manages) ----

    public List<AppSignInRuleModel> Apps()
    {
        var scope = Scope;
        var apps = scope.Apps().OrderBy(a => a.Name).Select(a => new { a.Id, a.Name }).ToList();
        var keys = apps.Select(a => AppKey(a.Id)).ToList();
        var rows = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().Where(r => keys.Contains(r.Key)).ToList(), []).ToDictionary(r => r.Key);
        return apps.Select(a => new AppSignInRuleModel
        {
            AppId = a.Id,
            AppName = a.Name,
            Rule = rows.TryGetValue(AppKey(a.Id), out var row) ? ToModel(row) : SignInRuleModel.Default(),
        }).ToList();
    }

    /// <summary>The people with a rule of their own (Settings warns that it wins over the app rules).</summary>
    public List<PersonSignInRuleModel> People()
    {
        _ = Scope.Apps();
        var rows = ManagementTables.Read(() => admin.SignInRules.AsNoTracking().Where(r => r.Key.StartsWith("user:")).ToList(), []);
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Key["user:".Length..]).ToList();
        var people = identity.Set<User>().AsNoTracking().Where(u => ids.Contains(u.Id) && !u.IsDeleted)
            .Select(u => new { u.Id, u.UserName, u.FullName }).ToList().ToDictionary(u => u.Id);
        return rows.Where(r => people.ContainsKey(r.Key["user:".Length..])).Select(r =>
        {
            var p = people[r.Key["user:".Length..]];
            return new PersonSignInRuleModel { UserId = p.Id, UserName = p.UserName, FullName = p.FullName, Rule = ToModel(r) };
        }).OrderBy(p => p.FullName ?? p.UserName).ToList();
    }

    public AppSignInRuleModel SaveApp(int appId, SaveSignInRuleModel model)
    {
        var app = EnsureApp(appId);
        var row = Save(AppKey(app.Id), model);
        return new AppSignInRuleModel { AppId = app.Id, AppName = app.Name, Rule = ToModel(row) };
    }

    public void ResetApp(int appId)
    {
        EnsureApp(appId);
        Remove(AppKey(appId));
    }

    // ---- A person's own rule (their Sign-in & security page) ----

    public SignInRuleModel SaveUser(string userId, SaveSignInRuleModel model)
    {
        var user = Scope.EnsureCanManageAccount(userId);
        return ToModel(Save(UserKey(user.Id), model));
    }

    public void ResetUser(string userId)
    {
        var user = Scope.EnsureCanManageAccount(userId);
        Remove(UserKey(user.Id));
    }

    public async Task<UserSignInModel> UserAsync(string userId)
    {
        var id = Scope.EnsureCanManageUser(userId).Id;
        var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
        var user = await users.FindByIdAsync(id).ConfigureAwait(false);
        if (user is null) this.ThrowException("The user could not be found");
        var claims = await users.GetClaimsAsync(user!).ConfigureAwait(false);
        var two = services.GetRequiredService<TwoStepService>();
        return new UserSignInModel
        {
            Rule = ForUser(id),
            DirectoryAccount = claims.FirstOrDefault(c => c.Type == DirectoryService.AccountClaim)?.Value,
            UserName = user!.UserName,
            DirectoryReady = services.GetRequiredService<DirectoryService>().IsReady(),
            Authenticator = await two.HasAuthenticatorAsync(user).ConfigureAwait(false),
            RecoveryCodesLeft = await users.CountRecoveryCodesAsync(user).ConfigureAwait(false),
            Passkeys = services.GetRequiredService<PasskeyService>().Count(id),
            MicrosoftAccount = await services.GetRequiredService<MicrosoftSignInService>().LinkAsync(user).ConfigureAwait(false),
            PasskeysReady = services.GetRequiredService<SignInProviderService>().PasskeysOn(),
            MicrosoftReady = services.GetRequiredService<SignInProviderService>().Microsoft() is not null,
        };
    }

    /// <summary>Lost or stolen device: removes all their passkeys.</summary>
    public async Task<UserSignInModel> RemovePasskeysAsync(string userId)
    {
        var id = Scope.EnsureCanManageAccount(userId).Id;
        services.GetRequiredService<PasskeyService>().Remove(id);
        return await UserAsync(id).ConfigureAwait(false);
    }

    /// <summary>Unlinks their Microsoft account (it links again by email at the next Microsoft sign-in, when allowed).</summary>
    public async Task<UserSignInModel> UnlinkMicrosoftAsync(string userId)
    {
        var id = Scope.EnsureCanManageAccount(userId).Id;
        var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
        var user = await users.FindByIdAsync(id).ConfigureAwait(false);
        if (user is null) this.ThrowException("The user could not be found");
        await services.GetRequiredService<MicrosoftSignInService>().UnlinkAsync(user!).ConfigureAwait(false);
        return await UserAsync(id).ConfigureAwait(false);
    }

    public async Task<UserSignInModel> SetDirectoryAccountAsync(string userId, string? account)
    {
        var id = Scope.EnsureCanManageAccount(userId).Id;
        var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
        var user = await users.FindByIdAsync(id).ConfigureAwait(false);
        if (user is null) this.ThrowException("The user could not be found");
        account = account?.Trim();
        if (account is { Length: > 256 }) this.ThrowException("The Windows account is too long");
        await services.GetRequiredService<DirectoryService>().SetAccountAsync(user!, string.Equals(account, user!.UserName, StringComparison.OrdinalIgnoreCase) ? null : account).ConfigureAwait(false);
        return await UserAsync(id).ConfigureAwait(false);
    }

    /// <summary>A lost or replaced phone: removes their authenticator; they set up a new one (at sign-in, if it is required).</summary>
    public async Task<UserSignInModel> RemoveAuthenticatorAsync(string userId)
    {
        var id = Scope.EnsureCanManageAccount(userId).Id;
        var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
        var user = await users.FindByIdAsync(id).ConfigureAwait(false);
        if (user is null) this.ThrowException("The user could not be found");
        await services.GetRequiredService<TwoStepService>().RemoveAsync(user!).ConfigureAwait(false);
        return await UserAsync(id).ConfigureAwait(false);
    }

    private AdminScope Scope => services.GetRequiredService<AdminScope>();

    private App EnsureApp(int appId)
    {
        var scope = Scope;
        var app = scope.Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == appId);
        if (app is null) this.ThrowException("The app could not be found");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == appId)) this.ThrowException("You do not manage this app");
        return app!;
    }

    private SignInRule Save(string key, SaveSignInRuleModel model)
    {
        var first = Clean(model.FirstSteps, SignInSteps.First, "first step");
        var second = Clean(model.SecondSteps, SignInSteps.Second, "second step");
        var mode = (model.SecondStep ?? SignInSteps.None).Trim().ToLowerInvariant();
        if (!SignInSteps.Modes.Contains(mode)) this.ThrowException($"Unknown second-step setting: {mode}");
        if (first.Count == 0) this.ThrowException("Allow at least one way to sign in");
        if (mode != SignInSteps.None && second.Count == 0) this.ThrowException("Choose at least one way to do the second step, or turn the second step off");
        if (mode == SignInSteps.Optional && !second.Contains(SignInSteps.Authenticator) && !second.Contains(SignInSteps.Passkey))
            this.ThrowException("An optional second step is for people who set up an authenticator app or a passkey: allow one of them, or make the second step required");
        if (first.Contains(SignInSteps.Directory) && !services.GetRequiredService<DirectoryService>().IsReady())
            this.ThrowException("Set up the Active Directory connection first (Settings → Active Directory)");
        var providers = services.GetRequiredService<SignInProviderService>().Get();
        if ((first.Contains(SignInSteps.Passkey) || (mode != SignInSteps.None && second.Contains(SignInSteps.Passkey))) && !providers.PasskeysEnabled)
            this.ThrowException("Turn passkeys on first (Settings → Passkeys and Microsoft)");
        if (first.Contains(SignInSteps.Microsoft) && !providers.MicrosoftReady)
            this.ThrowException("Set up Microsoft Entra ID first (Settings → Passkeys and Microsoft)");

        if (!ManagementTables.Read(() => { _ = admin.SignInRules.Any(); return true; }, false))
            admin.ThrowException("The sign-in rules table has not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");

        var row = admin.SignInRules.FirstOrDefault(r => r.Key == key);
        if (row is null) admin.SignInRules.Add(row = new SignInRule { Key = key });
        row.FirstSteps = string.Join(',', first);
        row.SecondSteps = string.Join(',', second);
        row.SecondStep = mode;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = Scope.UserId;
        admin.SaveChanges();
        return row;
    }

    private void Remove(string key)
    {
        var row = ManagementTables.Read(() => admin.SignInRules.FirstOrDefault(r => r.Key == key), null);
        if (row is null) return;
        admin.SignInRules.Remove(row);
        admin.SaveChanges();
    }

    private List<string> Clean(IEnumerable<string>? values, string[] known, string what)
    {
        var list = (values ?? []).Select(v => v?.Trim().ToLowerInvariant() ?? "").Where(v => v != "").Distinct().ToList();
        var unknown = list.FirstOrDefault(v => !known.Contains(v));
        if (unknown is not null) this.ThrowException($"Unknown {what}: {unknown}");
        return known.Where(list.Contains).ToList();
    }

    private static List<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static SignInRuleModel ToModel(SignInRule row, string? appName = null) => new()
    {
        AppName = appName,
        FirstSteps = Split(row.FirstSteps),
        SecondSteps = Split(row.SecondSteps),
        SecondStep = SignInSteps.Modes.Contains(row.SecondStep) ? row.SecondStep : SignInSteps.None,
        Source = row.Key.StartsWith("user:") ? "user" : "app",
        UpdatedAt = row.UpdatedAt,
    };
}
