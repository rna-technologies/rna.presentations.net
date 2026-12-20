using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace rna.Authorization.Application.Management.SignIn;

/// <summary>A Microsoft sign-in that came back: who it is, and the app it was for.</summary>
public sealed record MicrosoftHandoff(string UserId, string? AppName, bool ForApp, string Account);

/// <summary>
/// "Sign in with Microsoft" (Microsoft Entra ID, authorization code flow with PKCE). The sign-in page goes to
/// MicrosoftStart; Microsoft comes back to MicrosoftCallback on this API (the redirect URI registered in Entra); the
/// API checks the ID token, finds the person (linked before, or by email / user name when allowed) and goes back to
/// the page with a one-time handoff, which the page exchanges for a token (MicrosoftSignIn). No account is created.
/// </summary>
public sealed class MicrosoftSignInService(
    SignInProviderService providers,
    UserManager<User> users,
    IMemoryCache cache,
    IHttpClientFactory httpClients,
    ILogger<MicrosoftSignInService> logger)
{
    /// <summary>Identity user claim linking a person to their Microsoft account: "{tenant id}:{object id}".</summary>
    public const string LinkClaim = "rna:microsoft";
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HandoffLifetime = TimeSpan.FromMinutes(2);
    private static readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> Metadata = new();

    private sealed record Pending(string Nonce, string Verifier, string? AppName, bool ForApp, string ReturnUrl);

    /// <summary>The Microsoft address to go to.</summary>
    public string Start(string? appName, string? returnUrl, bool forApp)
    {
        var ms = providers.Microsoft();
        if (ms is null) this.ThrowException("Sign-in with Microsoft is not set up. Ask your administrator.");
        var target = SafeReturn(returnUrl, ms!.Value.Origins);
        if (target is null) this.ThrowException("This app's address is not allowed for Microsoft sign-in. Ask your administrator to add it in Settings.");

        var state = Random(32);
        var nonce = Random(32);
        var verifier = Random(48);
        cache.Set(StateKey(state), new Pending(nonce, verifier, appName, forApp, target!), StateLifetime);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = ms.Value.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = providers.RedirectUri()!,
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        };
        return $"{Authority(ms.Value.Tenant)}/oauth2/v2.0/authorize?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    /// <summary>Microsoft came back: the address of the sign-in page to go back to, with the handoff or the problem.</summary>
    public async Task<string?> CallbackAsync(string? code, string? state, string? error, string? errorDescription)
    {
        if (string.IsNullOrEmpty(state) || !cache.TryGetValue(StateKey(state), out Pending? pending) || pending is null) return null;
        cache.Remove(StateKey(state));
        string Back(string key, string value) => $"{pending.ReturnUrl}#{key}={Uri.EscapeDataString(value)}";

        if (!string.IsNullOrEmpty(error))
            return Back("microsoft-error", error == "access_denied" ? "Signing in with Microsoft was cancelled." : $"Microsoft said: {errorDescription ?? error}");
        var ms = providers.Microsoft();
        if (ms is null || string.IsNullOrEmpty(code)) return Back("microsoft-error", "Sign-in with Microsoft is not set up.");

        ClaimsPrincipal principal;
        try
        {
            var idToken = await RedeemCodeAsync(ms.Value.Tenant, ms.Value.ClientId, ms.Value.Secret, code!, pending.Verifier).ConfigureAwait(false);
            principal = await ValidateAsync(idToken, ms.Value.Tenant, ms.Value.ClientId, pending.Nonce).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Microsoft sign-in could not be completed");
            return Back("microsoft-error", "Microsoft sign-in could not be completed: " + ex.Message);
        }

        var tid = principal.FindFirst("tid")?.Value ?? principal.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        var oid = principal.FindFirst("oid")?.Value ?? principal.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value;
        var account = principal.FindFirst("preferred_username")?.Value ?? principal.FindFirst("email")?.Value ?? principal.FindFirst(ClaimTypes.Email)?.Value ?? "";
        if (string.IsNullOrEmpty(tid) || string.IsNullOrEmpty(oid)) return Back("microsoft-error", "Microsoft did not say who you are.");

        var link = $"{tid}:{oid}";
        var user = (await users.GetUsersForClaimAsync(new Claim(LinkClaim, link)).ConfigureAwait(false)).FirstOrDefault(u => !u.IsDeleted);
        if (user is null && ms.Value.MatchByEmail)
        {
            foreach (var candidate in new[] { principal.FindFirst("email")?.Value, account }.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct())
            {
                user = await users.FindByEmailAsync(candidate!).ConfigureAwait(false) ?? await users.FindByNameAsync(candidate!).ConfigureAwait(false);
                if (user is not null && !user.IsDeleted) break;
                user = null;
            }
            if (user is not null)
            {
                var others = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Any(c => c.Type == LinkClaim);
                if (others) return Back("microsoft-error", $"{account} matches an account that is linked to another Microsoft account. Ask your administrator.");
                await users.AddClaimAsync(user, new Claim(LinkClaim, link)).ConfigureAwait(false);
            }
        }
        if (user is null) return Back("microsoft-error", $"No account here is linked to {account}. Ask your administrator.");

        var handoff = Random(32);
        cache.Set(HandoffKey(handoff), new MicrosoftHandoff(user.Id, pending.AppName, pending.ForApp, account), HandoffLifetime);
        return Back("microsoft", handoff);
    }

    /// <summary>The one-time handoff from the callback (sign-in page → MicrosoftSignIn).</summary>
    public MicrosoftHandoff Redeem(string? handoff)
    {
        if (string.IsNullOrEmpty(handoff) || !cache.TryGetValue(HandoffKey(handoff), out MicrosoftHandoff? found) || found is null)
        {
            this.ThrowException("This Microsoft sign-in has expired. Sign in again.");
            throw null!;
        }
        cache.Remove(HandoffKey(handoff!));
        return found;
    }

    /// <summary>The Microsoft account linked to a person, as "tenant:object".</summary>
    public async Task<string?> LinkAsync(User user) =>
        (await users.GetClaimsAsync(user).ConfigureAwait(false)).FirstOrDefault(c => c.Type == LinkClaim)?.Value;

    public async Task UnlinkAsync(User user)
    {
        var claims = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Where(c => c.Type == LinkClaim).ToList();
        if (claims.Count > 0) await users.RemoveClaimsAsync(user, claims).ConfigureAwait(false);
    }

    private async Task<string> RedeemCodeAsync(string tenant, string clientId, string secret, string code, string verifier)
    {
        using var client = httpClients.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(20);
        using var response = await client.PostAsync($"{Authority(tenant)}/oauth2/v2.0/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = providers.RedirectUri()!,
            ["code_verifier"] = verifier,
            ["scope"] = "openid profile email",
        })).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var json = JsonDocument.Parse(body);
        if (!response.IsSuccessStatusCode)
        {
            var description = json.RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : body;
            throw new InvalidOperationException((description ?? "the code was refused").Split('\n')[0].Split(" Trace ID")[0]);
        }
        return json.RootElement.GetProperty("id_token").GetString() ?? throw new InvalidOperationException("no ID token");
    }

    private static async Task<ClaimsPrincipal> ValidateAsync(string idToken, string tenant, string clientId, string nonce)
    {
        var manager = Metadata.GetOrAdd(tenant, t => new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{Authority(t)}/v2.0/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true }));
        var config = await manager.GetConfigurationAsync(CancellationToken.None).ConfigureAwait(false);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(idToken, new TokenValidationParameters
        {
            ValidIssuer = config.Issuer,
            ValidAudience = clientId,
            IssuerSigningKeys = config.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(5),
        }, out _);
        if (principal.FindFirst("nonce")?.Value != nonce) throw new SecurityTokenException("the sign-in does not match (nonce)");
        return principal;
    }

    /// <summary>Only an address on one of the apps' origins, so the handoff never goes elsewhere.</summary>
    private static string? SafeReturn(string? returnUrl, List<string> origins)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) || !Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)) return null;
        var origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        if (!origins.Contains(origin)) return null;
        return uri.GetLeftPart(UriPartial.Path);
    }

    private static string Authority(string tenant) => $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant.Trim())}";
    private static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string StateKey(string state) => "rna:microsoft-state:" + state;
    private static string HandoffKey(string id) => "rna:microsoft-handoff:" + id;
}
