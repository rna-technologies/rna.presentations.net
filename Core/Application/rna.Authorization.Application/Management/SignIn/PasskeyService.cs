using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.SignIn;

public class PasskeyModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    /// <summary>Synced by the platform (iCloud Keychain, Google Password Manager …).</summary>
    public bool Synced { get; set; }
}

/// <summary>
/// Passkeys (WebAuthn, through Fido2NetLib): adding them on My profile, signing in with one instead of a password, and
/// using one as the second step. The options and the browser's answers travel as JSON strings in the WebAuthn format.
/// Ceremonies are kept in memory for <see cref="Lifetime"/>.
/// </summary>
public sealed class PasskeyService(
    AuthorizationAdminContext admin,
    UserManager<User> users,
    IMemoryCache cache,
    SignInProviderService providers,
    ILogger<PasskeyService> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---- My profile ----

    public List<PasskeyModel> List(string userId) =>
        ManagementTables.Read(() => admin.UserPasskeys.AsNoTracking().Where(p => p.UserId == userId).OrderBy(p => p.CreatedAt)
            .Select(p => new PasskeyModel { Id = p.Id, Name = p.Name, CreatedAt = p.CreatedAt, LastUsedAt = p.LastUsedAt, Synced = p.IsBackedUp }).ToList(), []);

    public int Count(string userId) => ManagementTables.Read(() => admin.UserPasskeys.Count(p => p.UserId == userId), 0);

    /// <summary>Options for navigator.credentials.create (JSON).</summary>
    public string BeginRegistration(User user)
    {
        var fido = Fido();
        var existing = Descriptors(user.Id);
        var options = fido.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = Encoding.UTF8.GetBytes(user.Id), Name = user.Email ?? user.UserName ?? user.Id, DisplayName = user.FullName ?? user.UserName ?? "" },
            ExcludeCredentials = existing,
            AuthenticatorSelection = new AuthenticatorSelection { ResidentKey = ResidentKeyRequirement.Required, UserVerification = UserVerificationRequirement.Required },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        cache.Set(RegistrationKey(user.Id), options.ToJson(), Lifetime);
        return options.ToJson();
    }

    /// <summary>The browser's answer to create(): checks it and keeps the passkey.</summary>
    public async Task<PasskeyModel> FinishRegistrationAsync(User user, string? name, string? credentialJson)
    {
        if (!cache.TryGetValue(RegistrationKey(user.Id), out string? optionsJson) || optionsJson is null) this.ThrowException("Adding the passkey took too long. Try again.");
        cache.Remove(RegistrationKey(user.Id));
        var response = Parse<AuthenticatorAttestationRawResponse>(credentialJson);
        RegisteredPublicKeyCredential credential;
        try
        {
            credential = await Fido().MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = response,
                OriginalOptions = CredentialCreateOptions.FromJson(optionsJson!),
                IsCredentialIdUniqueToUserCallback = async (args, _) => !await admin.UserPasskeys.AnyAsync(p => p.CredentialId == args.CredentialId).ConfigureAwait(false),
            }).ConfigureAwait(false);
        }
        catch (Fido2VerificationException ex)
        {
            logger.LogWarning(ex, "Passkey registration failed");
            this.ThrowException("The passkey could not be added: " + ex.Message);
            throw;
        }
        if (credential.Id.Length > 900) this.ThrowException("This passkey's id is too long to keep.");

        var row = new UserPasskey
        {
            UserId = user.Id,
            CredentialId = credential.Id,
            PublicKey = credential.PublicKey,
            SignCount = credential.SignCount,
            AaGuid = credential.AaGuid,
            Transports = credential.Transports is { Length: > 0 } t ? string.Join(',', t.Select(x => x.ToString().ToLowerInvariant())) : null,
            Name = Clean(name) ?? "Passkey",
            IsBackedUp = credential.IsBackedUp,
            CreatedAt = DateTime.UtcNow,
        };
        admin.UserPasskeys.Add(row);
        await admin.SaveChangesAsync().ConfigureAwait(false);
        return ToModel(row);
    }

    public PasskeyModel Rename(string userId, int id, string? name)
    {
        var row = admin.UserPasskeys.FirstOrDefault(p => p.Id == id && p.UserId == userId);
        if (row is null) this.ThrowException("The passkey could not be found");
        row!.Name = Clean(name) ?? row.Name;
        admin.SaveChanges();
        return ToModel(row);
    }

    public void Remove(string userId, int? id = null)
    {
        var rows = ManagementTables.Read(() => admin.UserPasskeys.Where(p => p.UserId == userId && (id == null || p.Id == id)).ToList(), []);
        if (id is not null && rows.Count == 0) this.ThrowException("The passkey could not be found");
        admin.UserPasskeys.RemoveRange(rows);
        admin.SaveChanges();
    }

    // ---- Signing in ----

    /// <summary>Options for navigator.credentials.get: any passkey of this site (first step), or the person's (second step).</summary>
    public (string Id, string Options) BeginAssertion(string? userId = null)
    {
        var options = Fido().GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = userId is null ? [] : Descriptors(userId),
            UserVerification = UserVerificationRequirement.Required,
        });
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        cache.Set(AssertionKey(id), (userId, options.ToJson()), Lifetime);
        return (id, options.ToJson());
    }

    /// <summary>Checks the browser's answer to get(); the person it belongs to (and, for a second step, it must be theirs).</summary>
    public async Task<User> FinishAssertionAsync(string? id, string? credentialJson, string? expectedUserId = null)
    {
        if (string.IsNullOrEmpty(id) || !cache.TryGetValue(AssertionKey(id), out (string? UserId, string Options) pending))
        {
            this.ThrowException("Signing in with the passkey took too long. Try again.");
            throw null!;
        }
        cache.Remove(AssertionKey(id!));
        var response = Parse<AuthenticatorAssertionRawResponse>(credentialJson);
        var credentialId = response.RawId;
        var row = await admin.UserPasskeys.FirstOrDefaultAsync(p => p.CredentialId == credentialId).ConfigureAwait(false);
        if (row is null) this.ThrowException("This passkey is not known here. It may have been removed: sign in another way.");
        if ((expectedUserId ?? pending.UserId) is { } owner && row!.UserId != owner) this.ThrowException("This passkey belongs to someone else.");

        try
        {
            var result = await Fido().MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = response,
                OriginalOptions = AssertionOptions.FromJson(pending.Options),
                StoredPublicKey = row!.PublicKey,
                StoredSignatureCounter = (uint)row.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (args, _) => Task.FromResult(Encoding.UTF8.GetString(args.UserHandle) == row.UserId),
            }).ConfigureAwait(false);
            row.SignCount = result.SignCount;
            row.IsBackedUp = result.IsBackedUp;
            row.LastUsedAt = DateTime.UtcNow;
            await admin.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Fido2VerificationException ex)
        {
            logger.LogWarning(ex, "Passkey sign-in failed");
            this.ThrowException("The passkey was not accepted: " + ex.Message);
        }

        var user = await users.FindByIdAsync(row!.UserId).ConfigureAwait(false);
        if (user is null || user.IsDeleted) this.ThrowException("The account of this passkey no longer exists.");
        return user!;
    }

    // ---- Helpers ----

    private Fido2 Fido()
    {
        var settings = providers.Passkeys();
        if (settings is null) this.ThrowException("Passkeys are not turned on. Ask your administrator.");
        return new Fido2(new Fido2Configuration
        {
            ServerDomain = settings!.Value.RpId,
            ServerName = "Sign-in",
            Origins = settings.Value.Origins,
            TimestampDriftTolerance = 300_000,
        }, null!);
    }

    private List<PublicKeyCredentialDescriptor> Descriptors(string userId) =>
        ManagementTables.Read(() => admin.UserPasskeys.AsNoTracking().Where(p => p.UserId == userId).Select(p => new { p.CredentialId, p.Transports }).ToList(), [])
            .Select(p => new PublicKeyCredentialDescriptor(PublicKeyCredentialType.PublicKey, p.CredentialId, Transports(p.Transports)))
            .ToList();

    private static AuthenticatorTransport[]? Transports(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var list = new List<AuthenticatorTransport>();
        foreach (var t in value.Split(','))
            if (Enum.TryParse<AuthenticatorTransport>(t, true, out var parsed)) list.Add(parsed);
        return list.Count == 0 ? null : list.ToArray();
    }

    private T Parse<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) this.ThrowException("No passkey answer was sent.");
        try
        {
            return JsonSerializer.Deserialize<T>(json!, Json) ?? throw new JsonException("empty");
        }
        catch (JsonException)
        {
            this.ThrowException("The passkey answer could not be read.");
            throw;
        }
    }

    private static string? Clean(string? name)
    {
        name = name?.Trim();
        return string.IsNullOrEmpty(name) ? null : name.Length > 100 ? name[..100] : name;
    }

    private static PasskeyModel ToModel(UserPasskey p) => new() { Id = p.Id, Name = p.Name, CreatedAt = p.CreatedAt, LastUsedAt = p.LastUsedAt, Synced = p.IsBackedUp };

    private static string RegistrationKey(string userId) => "rna:passkey-register:" + userId;
    private static string AssertionKey(string id) => "rna:passkey-assert:" + id;
}
