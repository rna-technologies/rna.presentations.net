namespace rna.Authorization.Application.Management.Data;

/// <summary>The "AuthorizationManagement" section of appsettings.</summary>
public class ManagementSettings
{
    public const string SectionKey = "AuthorizationManagement";

    /// <summary>The connection section of the identity database (the management tables live there too).</summary>
    public string ConnectionKey { get; set; } = "DefaultIdentityConnection";

    /// <summary>Record every create, update and delete of the identity database in AuditEntries.</summary>
    public bool EnableAuditLogging { get; set; } = true;

    /// <summary>Also record reads (one entry per query). Heavy: every request reads the identity database.</summary>
    public bool EnableReadAuditLogging { get; set; } = false;

    public string[] ReadAuditIgnoredEntities { get; set; } = ["AuditEntry", "GroupRelationModel"];

    /// <summary>Record sign-ins (succeeded, failed, locked out, blocked).</summary>
    public bool RecordSignIns { get; set; } = true;

    /// <summary>Delete audit entries older than this many days; 0 keeps them for ever.</summary>
    public int KeepAuditDays { get; set; } = 0;

    /// <summary>Reads are deleted sooner than changes; 0 uses <see cref="KeepAuditDays"/>.</summary>
    public int KeepReadAuditDays { get; set; } = 30;

    /// <summary>How often access end dates are checked, in minutes.</summary>
    public int ExpiryCheckMinutes { get; set; } = 5;

    /// <summary>
    /// Admin rights for Authorization-app roles with no policy yet: "until-set" (default) keeps today's behaviour for
    /// them; "strict" gives them nothing until a power user sets a policy.
    /// </summary>
    public string AdminRightsMode { get; set; } = "until-set";

    /// <summary>The name of the Authorization app (used when a request does not say which app it comes from).</summary>
    public string AuthorizationAppName { get; set; } = "Authorization";
}
