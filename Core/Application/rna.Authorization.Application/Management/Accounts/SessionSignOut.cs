using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace rna.Authorization.Application.Management.Accounts;

/// <summary>
/// "Sign out of all devices", for oneself (My profile) or by an administrator (User → Sign-in &amp; security): every API
/// on rna package 0.10.113+ refuses the person's tokens issued before now, within half a minute. Stored as the identity
/// user claim <see cref="Claim"/> (unix seconds) so each API can read it.
/// </summary>
public static class SessionSignOut
{
    public const string Claim = "rna:sessions-revoked-at";

    public static async Task<DateTime> RevokeAsync(UserManager<User> users, User user)
    {
        var now = DateTimeOffset.UtcNow;
        var old = (await users.GetClaimsAsync(user).ConfigureAwait(false)).Where(c => c.Type == Claim).ToList();
        if (old.Count > 0)
        {
            var removed = await users.RemoveClaimsAsync(user, old).ConfigureAwait(false);
            if (!removed.Succeeded) throw new InvalidOperationException(string.Join(" ", removed.Errors.Select(e => e.Description)));
        }
        var added = await users.AddClaimAsync(user, new System.Security.Claims.Claim(Claim, now.ToUnixTimeSeconds().ToString())).ConfigureAwait(false);
        if (!added.Succeeded) throw new InvalidOperationException(string.Join(" ", added.Errors.Select(e => e.Description)));
        await users.UpdateSecurityStampAsync(user).ConfigureAwait(false);
        return now.UtcDateTime;
    }

    /// <summary>When the person was last signed out of all devices, if ever.</summary>
    public static DateTime? Last(DbContext identity, string userId)
    {
        try
        {
            var value = identity.Set<IdentityUserClaim<string>>().AsNoTracking()
                .Where(c => c.UserId == userId && c.ClaimType == Claim).Select(c => c.ClaimValue).FirstOrDefault();
            return long.TryParse(value, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
        }
        catch
        {
            return null;
        }
    }
}
