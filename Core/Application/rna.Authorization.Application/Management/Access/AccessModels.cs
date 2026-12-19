namespace rna.Authorization.Application.Management.Access;

public class AccessLineModel
{
    public int ScopeClaimId { get; set; }
    public string UserId { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? UserName { get; set; }
    public string? Email { get; set; }
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    public int GroupId { get; set; }
    public string GroupName { get; set; } = "";
    public int DepartmentId { get; set; }
    public string DepartmentName { get; set; } = "";
    public int? RoleId { get; set; }
    public string? RoleName { get; set; }
    /// <summary>The access line is on (ScopeClaim.IsAtive).</summary>
    public bool IsActive { get; set; }
    /// <summary>The role on the line is on (RoleClaim.IsActive).</summary>
    public bool RoleActive { get; set; }
    public bool CustomPermissions { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? ExpiredAt { get; set; }
    public string? Note { get; set; }
}

public class AccessFilter
{
    public int? AppId { get; set; }
    public int? GroupId { get; set; }
    public int? DepartmentId { get; set; }
    public int? RoleId { get; set; }
    public string? UserId { get; set; }
    /// <summary>all (default), active, paused, expiring (ends within 14 days), no-role.</summary>
    public string? Status { get; set; }
}

public class PauseAccessModel
{
    public List<int> ScopeClaimIds { get; set; } = [];
    public bool Paused { get; set; }
}

public class AccessTermModel
{
    public List<int> ScopeClaimIds { get; set; } = [];
    /// <summary>Null removes the end date.</summary>
    public DateTime? ExpiresAt { get; set; }
    public string? Note { get; set; }
}

public class CopyAccessModel
{
    public string FromUserId { get; set; } = "";
    public List<string> ToUserIds { get; set; } = [];
    /// <summary>Only copy the lines of this app; null copies every app the administrator manages.</summary>
    public int? AppId { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public class BulkGrantModel
{
    public List<string> UserIds { get; set; } = [];
    public int AppId { get; set; }
    public int GroupId { get; set; }
    public int DepartmentId { get; set; }
    public int RoleId { get; set; }
    /// <summary>Users who already have access there get this role instead of being skipped.</summary>
    public bool ReplaceRole { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Note { get; set; }
}

public class BulkResult
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public List<string> Messages { get; set; } = [];
}

public class EffectivePermissionsModel
{
    public string UserId { get; set; } = "";
    public string FullName { get; set; } = "";
    public string AppName { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    /// <summary>none, own (a line on this group), parent (inherited from a parent group), power (power user).</summary>
    public string Source { get; set; } = "none";
    public string? InheritedFromGroup { get; set; }
    public int? ScopeClaimId { get; set; }
    public string? RoleName { get; set; }
    public bool RoleActive { get; set; }
    public bool CustomPermissions { get; set; }
    public DateTime? ExpiresAt { get; set; }
    /// <summary>Why the user has no access here, in words.</summary>
    public string? Reason { get; set; }
    public List<EffectiveDocumentModel> Documents { get; set; } = [];
}

public class EffectiveDocumentModel
{
    public int DocumentId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>role, custom, or null when the user cannot open it.</summary>
    public string? Source { get; set; }
    public List<EffectiveCategoryModel> Categories { get; set; } = [];
}

public class EffectiveCategoryModel
{
    public string Name { get; set; } = "";
    public bool Create { get; set; }
    public bool Read { get; set; }
    public bool Update { get; set; }
    public bool Delete { get; set; }
}
