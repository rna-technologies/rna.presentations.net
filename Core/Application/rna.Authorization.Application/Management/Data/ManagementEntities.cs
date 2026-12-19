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
