using Microsoft.Extensions.DependencyInjection;
using System.DirectoryServices.Protocols;
using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.SignIn;

public class DirectorySettingsModel
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 636;
    public bool UseSsl { get; set; } = true;
    public string Domain { get; set; } = "";
    /// <summary>simple or negotiate.</summary>
    public string BindMode { get; set; } = "simple";
    public DateTime? UpdatedAt { get; set; }
}

public class DirectoryTestModel
{
    /// <summary>A Windows account (jdoe, jdoe@corp.local or CORP\jdoe) and its password, to try the connection.</summary>
    public string Account { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>Try these settings instead of the saved ones (before saving).</summary>
    public DirectorySettingsModel? Settings { get; set; }
}

public class DirectoryCheck
{
    public bool Ok { get; set; }
    /// <summary>The server answered that the account or password is wrong (not a connection problem).</summary>
    public bool WrongPassword { get; set; }
    public string? Problem { get; set; }
}

/// <summary>
/// Signing in with a Windows (Active Directory) password: the password is checked by binding to the domain controller
/// with the person's directory account (LDAP, simple bind over SSL or Negotiate). Nothing is stored but the connection;
/// a person's directory account is their user name unless an administrator set another one.
/// </summary>
public sealed class DirectoryService(AuthorizationAdminContext admin, UserManager<User> users, IServiceProvider services, ILogger<DirectoryService> logger)
{
    /// <summary>Identity user claim with the person's directory account, when it is not their user name.</summary>
    public const string AccountClaim = "rna:directory-account";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public DirectorySettingsModel Get()
    {
        var row = Row();
        return row is null ? new DirectorySettingsModel() : ToModel(row);
    }

    public bool IsReady() => Row() is { Enabled: true } row && !string.IsNullOrWhiteSpace(row.Host);

    public DirectorySettingsModel Save(DirectorySettingsModel model)
    {
        var scope = services.GetRequiredService<AdminScope>();
        if (!scope.IsPowerUser) this.ThrowException("Only a power user can change the Active Directory connection");
        Validate(model);
        if (!ManagementTables.Read(() => { _ = admin.DirectorySettings.Any(); return true; }, false))
            admin.ThrowException("The Active Directory settings table has not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");

        var row = admin.DirectorySettings.FirstOrDefault(r => r.Id == 1);
        if (row is null) admin.DirectorySettings.Add(row = new DirectorySettings { Id = 1 });
        row.Enabled = model.Enabled;
        row.Host = model.Host.Trim();
        row.Port = model.Port;
        row.UseSsl = model.UseSsl;
        row.Domain = model.Domain.Trim();
        row.BindMode = model.BindMode.Trim().ToLowerInvariant();
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        admin.SaveChanges();
        return ToModel(row);
    }

    /// <summary>Tries an account and password against the settings given (or the saved ones). Nothing is saved.</summary>
    public DirectoryCheck Test(DirectoryTestModel model)
    {
        var scope = services.GetRequiredService<AdminScope>();
        if (!scope.IsPowerUser) this.ThrowException("Only a power user can test the Active Directory connection");
        var settings = model.Settings is { } s ? FromModel(s) : Row();
        if (settings is null || string.IsNullOrWhiteSpace(settings.Host)) return new DirectoryCheck { Problem = "Enter the domain controller first." };
        if (string.IsNullOrWhiteSpace(model.Account) || string.IsNullOrEmpty(model.Password)) return new DirectoryCheck { Problem = "Enter a Windows account and its password." };
        return Bind(settings, model.Account.Trim(), model.Password);
    }

    /// <summary>Checks the person's Windows password (sign-in).</summary>
    public async Task<DirectoryCheck> VerifyAsync(User user, string password)
    {
        var settings = Row();
        if (settings is not { Enabled: true } || string.IsNullOrWhiteSpace(settings.Host))
            return new DirectoryCheck { Problem = "Signing in with a Windows password is not set up." };
        if (string.IsNullOrEmpty(password)) return new DirectoryCheck { WrongPassword = true, Problem = "Enter your password." };
        var account = await AccountAsync(user).ConfigureAwait(false);
        return await Task.Run(() => Bind(settings, account, password)).ConfigureAwait(false);
    }

    /// <summary>The person's directory account: the one an administrator set, else their user name.</summary>
    public async Task<string> AccountAsync(User user)
    {
        var set = (await users.GetClaimsAsync(user).ConfigureAwait(false)).FirstOrDefault(c => c.Type == AccountClaim)?.Value;
        return string.IsNullOrWhiteSpace(set) ? user.UserName ?? "" : set;
    }

    /// <summary>Sets (or, when empty, clears) a person's directory account.</summary>
    public async Task SetAccountAsync(User user, string? account)
    {
        var old = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Where(c => c.Type == AccountClaim).ToList();
        if (old.Count > 0) await users.RemoveClaimsAsync(user, old).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(account))
            await users.AddClaimAsync(user, new System.Security.Claims.Claim(AccountClaim, account.Trim())).ConfigureAwait(false);
    }

    private DirectoryCheck Bind(DirectorySettings settings, string account, string password)
    {
        // An empty password is an anonymous bind, which most servers accept: never treat it as a sign-in.
        if (string.IsNullOrEmpty(password)) return new DirectoryCheck { WrongPassword = true, Problem = "Enter your password." };
        try
        {
            using var connection = new LdapConnection(new LdapDirectoryIdentifier(settings.Host, settings.Port, false, false)) { Timeout = Timeout };
            connection.SessionOptions.ProtocolVersion = 3;
            if (settings.UseSsl) connection.SessionOptions.SecureSocketLayer = true;

            NetworkCredential credential;
            if (settings.BindMode == "negotiate")
            {
                connection.AuthType = AuthType.Negotiate;
                credential = account.Contains('\\')
                    ? new NetworkCredential(account[(account.IndexOf('\\') + 1)..], password, account[..account.IndexOf('\\')])
                    : account.Contains('@') ? new NetworkCredential(account, password) : new NetworkCredential(account, password, settings.Domain);
            }
            else
            {
                connection.AuthType = AuthType.Basic;
                var name = account.Contains('@') || account.Contains('\\') || string.IsNullOrWhiteSpace(settings.Domain) ? account
                    : settings.Domain.Contains('.') ? $"{account}@{settings.Domain}" : $"{settings.Domain}\\{account}";
                credential = new NetworkCredential(name, password);
            }
            connection.Bind(credential);
            return new DirectoryCheck { Ok = true };
        }
        catch (LdapException ex) when (ex.ErrorCode == 49)
        {
            // 49: invalid credentials (wrong password, unknown, disabled or locked account).
            return new DirectoryCheck { WrongPassword = true, Problem = "The User Name or Password is incorrect" };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Active Directory {Host}:{Port} could not be reached", settings.Host, settings.Port);
            return new DirectoryCheck { Problem = $"The Windows domain could not be reached ({ex.Message.TrimEnd('.')})." };
        }
    }

    private static void Validate(DirectorySettingsModel model)
    {
        if (model.Enabled && string.IsNullOrWhiteSpace(model.Host)) model.ThrowException("Enter the domain controller (or the domain name)");
        if (model.Port is < 1 or > 65535) model.ThrowException("Enter a port between 1 and 65535 (636 for LDAPS, 389 for LDAP)");
        model.BindMode = string.IsNullOrWhiteSpace(model.BindMode) ? "simple" : model.BindMode.Trim().ToLowerInvariant();
        if (model.BindMode is not ("simple" or "negotiate")) model.ThrowException("Choose simple or Negotiate");
        if (model.Enabled && model.BindMode == "simple" && !model.UseSsl)
            model.ThrowException("A simple bind sends the password as it is: turn SSL on (LDAPS, port 636), or use Negotiate");
        model.Host ??= "";
        model.Domain ??= "";
    }

    private DirectorySettings? Row() => ManagementTables.Read(() => admin.DirectorySettings.AsNoTracking().FirstOrDefault(r => r.Id == 1), null);

    private static DirectorySettings FromModel(DirectorySettingsModel m) => new()
    {
        Enabled = true, Host = (m.Host ?? "").Trim(), Port = m.Port, UseSsl = m.UseSsl, Domain = (m.Domain ?? "").Trim(),
        BindMode = string.IsNullOrWhiteSpace(m.BindMode) ? "simple" : m.BindMode.Trim().ToLowerInvariant(),
    };

    private static DirectorySettingsModel ToModel(DirectorySettings r) => new()
    {
        Enabled = r.Enabled, Host = r.Host, Port = r.Port, UseSsl = r.UseSsl, Domain = r.Domain, BindMode = r.BindMode, UpdatedAt = r.UpdatedAt,
    };
}
