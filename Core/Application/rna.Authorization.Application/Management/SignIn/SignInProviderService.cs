using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.SignIn;

public class SignInProvidersModel
{
    public bool PasskeysEnabled { get; set; }
    public string? PasskeyDomain { get; set; }
    /// <summary>One address per entry, e.g. https://gazette.company.com.</summary>
    public List<string> AppOrigins { get; set; } = [];
    public bool MicrosoftEnabled { get; set; }
    public string? MicrosoftTenant { get; set; }
    public string? MicrosoftClientId { get; set; }
    /// <summary>Only sent in: never read back. Empty when saving keeps the saved one.</summary>
    public string? MicrosoftClientSecret { get; set; }
    public bool MicrosoftHasSecret { get; set; }
    public bool MicrosoftMatchByEmail { get; set; } = true;
    /// <summary>The address to register in Entra as the redirect URI (web platform).</summary>
    public string? MicrosoftRedirectUri { get; set; }
    public bool MicrosoftReady { get; set; }
    /// <summary>"Forgot password?" on the sign-in pages.</summary>
    public bool PasswordResetEnabled { get; set; } = true;
    /// <summary>Lower-case names of the apps offering "Create an account" (authentication: the Workplace Suite page).</summary>
    public List<string> SignUpApps { get; set; } = [];
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>What a sign-in page may offer (anonymous).</summary>
public class SignInOptionsModel
{
    public bool Passkeys { get; set; }
    public bool Microsoft { get; set; }
    public bool PasswordReset { get; set; }
    public bool SignUp { get; set; }
}

/// <summary>
/// Settings → Passkeys and Microsoft: whether passkeys can be used and on which domain, the addresses of the apps,
/// and the Microsoft Entra ID app registration (the secret is encrypted with ASP.NET Data Protection).
/// </summary>
public sealed class SignInProviderService(AuthorizationAdminContext admin, IHttpContextAccessor http, IDataProtectionProvider protection, IServiceProvider services)
{
    private IDataProtector Protector => protection.CreateProtector("rna.Authorization.MicrosoftClientSecret");

    public SignInProvidersModel Get()
    {
        var row = Row();
        var model = row is null ? new SignInProvidersModel() : new SignInProvidersModel
        {
            PasskeysEnabled = row.PasskeysEnabled,
            PasskeyDomain = row.PasskeyDomain,
            AppOrigins = Origins(row),
            MicrosoftEnabled = row.MicrosoftEnabled,
            MicrosoftTenant = row.MicrosoftTenant,
            MicrosoftClientId = row.MicrosoftClientId,
            MicrosoftHasSecret = Secret(row) is not null,
            MicrosoftMatchByEmail = row.MicrosoftMatchByEmail,
            PasswordResetEnabled = row.PasswordResetEnabled,
            SignUpApps = Names(row.SignUpApps),
            UpdatedAt = row.UpdatedAt,
        };
        model.MicrosoftReady = model.MicrosoftEnabled && !string.IsNullOrWhiteSpace(model.MicrosoftTenant)
            && !string.IsNullOrWhiteSpace(model.MicrosoftClientId) && model.MicrosoftHasSecret && model.AppOrigins.Count > 0;
        model.MicrosoftRedirectUri = RedirectUri();
        return model;
    }

    /// <summary>What the sign-in page of <paramref name="appName"/> offers.</summary>
    public SignInOptionsModel Options(string? appName = null)
    {
        var m = Get();
        return new SignInOptionsModel { Passkeys = m.PasskeysEnabled, Microsoft = m.MicrosoftReady, PasswordReset = m.PasswordResetEnabled, SignUp = SignUpOn(appName) };
    }

    /// <summary>"Forgot password?" is on (also before anything is saved).</summary>
    public bool PasswordResetOn() => Row() is not { PasswordResetEnabled: false };

    /// <summary>The app's sign-in page offers "Create an account".</summary>
    public bool SignUpOn(string? appName) =>
        !string.IsNullOrWhiteSpace(appName) && Row() is { } row && Names(row.SignUpApps).Contains(appName.Trim().ToLowerInvariant());

    public SignInProvidersModel Save(SignInProvidersModel model)
    {
        var scope = services.GetRequiredService<AdminScope>();
        if (!scope.IsPowerUser) this.ThrowException("Only a power user can change passkeys and Microsoft sign-in");
        if (!ManagementTables.Read(() => { _ = admin.SignInProviderSettings.Any(); _ = admin.UserPasskeys.Any(); return true; }, false))
            admin.ThrowException("The passkey and Microsoft sign-in tables have not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");

        var origins = new List<string>();
        foreach (var raw in model.AppOrigins ?? [])
        {
            var value = raw?.Trim().TrimEnd('/') ?? "";
            if (value == "") continue;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.PathAndQuery != "/")
                this.ThrowException($"“{value}” is not an app address: write it like https://gazette.company.com");
            if (uri!.Scheme == "http" && !uri.IsLoopback) this.ThrowException($"“{value}”: passkeys and Microsoft sign-in need https (http only on localhost)");
            origins.Add(uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant());
        }
        var domain = model.PasskeyDomain?.Trim().ToLowerInvariant().TrimStart('.');
        if (!string.IsNullOrEmpty(domain))
        {
            if (domain.Contains('/') || domain.Contains(':')) this.ThrowException("Write the passkey domain as a host name only, e.g. company.com");
            var bad = origins.FirstOrDefault(o => { var h = new Uri(o).Host; return h != domain && !h.EndsWith("." + domain); });
            if (bad is not null) this.ThrowException($"{bad} is not on {domain}: a passkey domain must be the apps' host or a parent of it");
        }
        if (model.MicrosoftEnabled)
        {
            if (string.IsNullOrWhiteSpace(model.MicrosoftTenant) || model.MicrosoftTenant.Trim().ToLowerInvariant() is "common" or "organizations" or "consumers")
                this.ThrowException("Enter your Entra tenant id (Directory ID) or its domain, e.g. company.onmicrosoft.com");
            if (!Guid.TryParse(model.MicrosoftClientId?.Trim(), out _)) this.ThrowException("Enter the Application (client) ID of the app registration");
            if (origins.Count == 0) this.ThrowException("Add the addresses of the apps: Microsoft sign-in only goes back to them");
        }

        var row = admin.SignInProviderSettings.FirstOrDefault(r => r.Id == 1);
        if (row is null) admin.SignInProviderSettings.Add(row = new SignInProviderSettings { Id = 1 });
        row.PasskeysEnabled = model.PasskeysEnabled;
        row.PasskeyDomain = string.IsNullOrEmpty(domain) ? null : domain;
        row.AppOrigins = origins.Count == 0 ? null : string.Join(',', origins.Distinct());
        row.MicrosoftEnabled = model.MicrosoftEnabled;
        row.MicrosoftTenant = model.MicrosoftTenant?.Trim();
        row.MicrosoftClientId = model.MicrosoftClientId?.Trim();
        if (!string.IsNullOrWhiteSpace(model.MicrosoftClientSecret)) row.MicrosoftClientSecret = Protector.Protect(model.MicrosoftClientSecret.Trim());
        if (model.MicrosoftEnabled && string.IsNullOrEmpty(row.MicrosoftClientSecret)) this.ThrowException("Enter the client secret of the app registration");
        row.MicrosoftMatchByEmail = model.MicrosoftMatchByEmail;
        row.PasswordResetEnabled = model.PasswordResetEnabled;
        var apps = (model.SignUpApps ?? []).Select(a => a?.Trim().ToLowerInvariant() ?? "").Where(a => a != "" && !a.Contains(',')).Distinct().ToList();
        row.SignUpApps = apps.Count == 0 ? null : string.Join(',', apps);
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        admin.SaveChanges();
        return Get();
    }

    /// <summary>The Microsoft settings for signing in (secret decrypted); null when not ready.</summary>
    internal (string Tenant, string ClientId, string Secret, bool MatchByEmail, List<string> Origins)? Microsoft()
    {
        var row = Row();
        if (row is not { MicrosoftEnabled: true } || string.IsNullOrWhiteSpace(row.MicrosoftTenant) || string.IsNullOrWhiteSpace(row.MicrosoftClientId)
            || string.IsNullOrEmpty(row.MicrosoftClientSecret)) return null;
        var origins = Origins(row);
        if (origins.Count == 0) return null;
        var secret = Secret(row);
        if (secret is null) return null;
        return (row.MicrosoftTenant!, row.MicrosoftClientId!, secret, row.MicrosoftMatchByEmail, origins);
    }

    /// <summary>Passkeys are turned on (whatever the address of the app asking).</summary>
    public bool PasskeysOn() => Row() is { PasskeysEnabled: true };

    /// <summary>
    /// The passkey domain and the addresses allowed for this request: the saved ones, else the address of the app
    /// calling (its Origin), so passkeys work per app before anything is set.
    /// </summary>
    internal (string RpId, HashSet<string> Origins)? Passkeys()
    {
        var row = Row();
        if (row is not { PasskeysEnabled: true }) return null;
        var origins = Origins(row);
        var origin = http.HttpContext?.Request.Headers.Origin.ToString().TrimEnd('/').ToLowerInvariant();
        if (origins.Count == 0)
        {
            if (string.IsNullOrEmpty(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out _)) return null;
            origins.Add(origin);
        }
        else if (!string.IsNullOrEmpty(origin) && !origins.Contains(origin))
        {
            this.ThrowException("Passkeys are not set up for this app's address. Ask your administrator to add it in Settings.");
        }
        var rpId = row.PasskeyDomain ?? new Uri(string.IsNullOrEmpty(origin) ? origins[0] : origin).Host;
        return (rpId, origins.ToHashSet());
    }

    /// <summary>{API}/{Authorization app}/LocalAccount/MicrosoftCallback: one address for every app.</summary>
    public string? RedirectUri()
    {
        var request = http.HttpContext?.Request;
        if (request is null) return null;
        var app = services.GetService<Microsoft.Extensions.Options.IOptions<ManagementSettings>>()?.Value.AuthorizationAppName ?? "Authorization";
        return $"{request.Scheme}://{request.Host}{request.PathBase}/{app}/LocalAccount/MicrosoftCallback";
    }

    /// <summary>The client secret; null when none is saved or the server can no longer decrypt it (its Data Protection keys changed): enter it again.</summary>
    private string? Secret(SignInProviderSettings row)
    {
        if (string.IsNullOrEmpty(row.MicrosoftClientSecret)) return null;
        try { return Protector.Unprotect(row.MicrosoftClientSecret); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    private SignInProviderSettings? Row() => ManagementTables.Read(() => admin.SignInProviderSettings.AsNoTracking().FirstOrDefault(r => r.Id == 1), null);

    private static List<string> Names(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static List<string> Origins(SignInProviderSettings row) =>
        string.IsNullOrWhiteSpace(row.AppOrigins) ? [] : row.AppOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
