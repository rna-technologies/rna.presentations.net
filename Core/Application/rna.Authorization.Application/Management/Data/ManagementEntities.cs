namespace rna.Authorization.Application.Management.Data;

/// <summary>
/// An end date (and a note) on one access line (<see cref="ScopeClaim"/>). When the date passes the line is paused
/// (<c>ScopeClaim.IsAtive = false</c>); nothing is deleted, so it can be resumed.
/// Kept in a table of its own so the shared identity model (rna package) is not changed.
/// </summary>
public class ScopeClaimTerm
{
    public int ScopeClaimId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Note { get; set; }
    public string? SetByUserId { get; set; }
    public DateTime SetAt { get; set; }
    /// <summary>When the line was paused because its end date passed; null while it has not.</summary>
    public DateTime? ExpiredAt { get; set; }
}

/// <summary>
/// An administrator's hold on a user account. A disabled user cannot sign in through this API.
/// <c>User.AccountEnabled</c> is not used: it is only set for uploaded users, so most existing users have it false.
/// </summary>
public class UserAccountStatus
{
    public string UserId { get; set; } = null!;
    public bool IsDisabled { get; set; }
    public DateTime? DisabledAt { get; set; }
    public string? DisabledByUserId { get; set; }
    public string? Reason { get; set; }
    public DateTime? OffboardedAt { get; set; }
    public string? OffboardedByUserId { get; set; }
}

/// <summary>
/// An "admin rights" policy (see Grants/GrantRules): on a role of the Authorization app (RoleId), or narrowing it for one
/// person (UserId). One of the two is set.
/// </summary>
public class GrantPolicy
{
    public int Id { get; set; }
    public int? RoleId { get; set; }
    public string? UserId { get; set; }
    /// <summary>GrantRules as JSON.</summary>
    public string Rules { get; set; } = "{}";
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>
/// An API's last report of its documents (written by the rna package's DocumentCatalogReporter when the API starts).
/// </summary>
public class ApiDocumentReport
{
    public string ApiName { get; set; } = "";
    /// <summary>Apps the API says it serves ("RnaDocumentCatalog:Apps"), comma separated; a hint only.</summary>
    public string? Apps { get; set; }
    public DateTime ReportedAt { get; set; }
    public string? PackageVersion { get; set; }
    public string? Host { get; set; }
}

/// <summary>A document an API protects. Current when LastReportedAt is the API's ReportedAt.</summary>
public class ApiDocument
{
    public int Id { get; set; }
    public string ApiName { get; set; } = "";
    public string DocumentName { get; set; } = "";
    /// <summary>"CRUD" letters of what its actions offer.</summary>
    public string? Operations { get; set; }
    public bool AllowsAnyCategory { get; set; }
    public DateTime FirstReportedAt { get; set; }
    public DateTime LastReportedAt { get; set; }
}

/// <summary>
/// An app's look (Authorization → Settings): the theme everyone in the app sees, and its branding.
/// Null values keep the default. Only light/dark stays a personal choice in the apps.
/// </summary>
public class AppAppearance
{
    public int AppId { get; set; }
    public string? Mode { get; set; }
    public string? Accent { get; set; }
    public string? Background { get; set; }
    public string? Corners { get; set; }
    public string? Density { get; set; }
    public string? Motion { get; set; }
    public string? DisplayName { get; set; }
    public string? Tagline { get; set; }
    public string? LogoUrl { get; set; }
    /// <summary>The app may change its own look from its Settings (people with the AppTheme document).</summary>
    public bool AllowInApp { get; set; }
    /// <summary>
    /// The app has a look of its own (the fields above). False for a row kept only for <see cref="ShowThemeButtons"/>:
    /// the app then looks as by default. Rows from before this column are looks (the column defaults to 1).
    /// </summary>
    public bool HasLook { get; set; } = true;
    /// <summary>The apps show the theme buttons (Appearance, light/dark), so each person may choose. Off by default.</summary>
    public bool ShowThemeButtons { get; set; }
    /// <summary>The page design: "elegant" or "classic"; null is Elegant.</summary>
    public string? LayoutDesign { get; set; }
    /// <summary>Where the design applies: "scope" (only the app, group and department lists) or "app" (the entire app); null is the entire app.</summary>
    public string? LayoutScope { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>
/// Which sections of My profile an app shows (Authorization → Settings). No row: every section.
/// </summary>
public class AppProfileSettings
{
    public int AppId { get; set; }
    /// <summary>Comma-separated keys of the sections the app hides: details, photo, contact, security, access, activity.</summary>
    public string HiddenSections { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>
/// How people sign in (Authorization → Settings for an app, or a person's Sign-in &amp; security page). No row for an app
/// and none for the person: password or a one-time code, no second step, as before.
/// </summary>
public class SignInRule
{
    /// <summary>"app:{appId}" (everyone signing in to the app) or "user:{userId}" (that person, in every app; wins).</summary>
    public string Key { get; set; } = "";
    /// <summary>Comma-separated ways to do the first step: password, directory (Active Directory), code (one-time code by email or SMS).</summary>
    public string FirstSteps { get; set; } = "";
    /// <summary>Comma-separated ways to do the second step: authenticator, email, sms.</summary>
    public string SecondSteps { get; set; } = "";
    /// <summary>none, optional (only people who set up an authenticator), required.</summary>
    public string SecondStep { get; set; } = "none";
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>The Active Directory (LDAP) connection used by the "directory" first step. One row (Id 1).</summary>
public class DirectorySettings
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; }
    /// <summary>Domain controller or domain name, e.g. dc1.corp.local or corp.local.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; } = 636;
    public bool UseSsl { get; set; } = true;
    /// <summary>The domain: corp.local (user@corp.local) or CORP (CORP\user).</summary>
    public string Domain { get; set; } = "";
    /// <summary>simple (LDAP simple bind; use with SSL) or negotiate (Kerberos/NTLM; Windows servers).</summary>
    public string BindMode { get; set; } = "simple";
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>A passkey (WebAuthn credential: Windows Hello, Touch ID, a phone, a security key) a person added on My profile.</summary>
public class UserPasskey
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public byte[] CredentialId { get; set; } = [];
    public byte[] PublicKey { get; set; } = [];
    public long SignCount { get; set; }
    public Guid AaGuid { get; set; }
    /// <summary>Comma-separated: usb, nfc, ble, internal, hybrid.</summary>
    public string? Transports { get; set; }
    /// <summary>The person's name for it, e.g. "Work laptop".</summary>
    public string Name { get; set; } = "";
    /// <summary>Synced by the platform (iCloud Keychain, Google Password Manager …).</summary>
    public bool IsBackedUp { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

/// <summary>Passkeys and Microsoft Entra ID sign-in (Authorization → Settings). One row (Id 1).</summary>
public class SignInProviderSettings
{
    public int Id { get; set; } = 1;
    public bool PasskeysEnabled { get; set; }
    /// <summary>The passkey domain (WebAuthn RP ID), e.g. company.com for apps on its sub-domains. Empty: each app's own host.</summary>
    public string? PasskeyDomain { get; set; }
    /// <summary>Comma-separated addresses of the apps (https://gazette.company.com …): passkeys and Microsoft sign-in only answer these.</summary>
    public string? AppOrigins { get; set; }
    public bool MicrosoftEnabled { get; set; }
    /// <summary>The Entra tenant: its id (GUID) or a verified domain.</summary>
    public string? MicrosoftTenant { get; set; }
    public string? MicrosoftClientId { get; set; }
    /// <summary>The client secret, encrypted with ASP.NET Data Protection.</summary>
    public string? MicrosoftClientSecret { get; set; }
    /// <summary>A Microsoft account not linked yet is linked to the person with the same email address or user name.</summary>
    public bool MicrosoftMatchByEmail { get; set; } = true;
    /// <summary>"Forgot password?" on the sign-in pages: a code by email or SMS, then a new password. On by default.</summary>
    public bool PasswordResetEnabled { get; set; } = true;
    /// <summary>Comma-separated lower-case names of the apps whose sign-in page offers "Create an account" (authentication: the Workplace Suite page).</summary>
    public string? SignUpApps { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedByUserId { get; set; }
}

/// <summary>Which API serves an app's documents (chosen on the app's page).</summary>
public class AppApi
{
    public int AppId { get; set; }
    public string ApiName { get; set; } = "";
    public DateTime LinkedAt { get; set; }
    public string? LinkedByUserId { get; set; }
}
