/*
    Authorization management tables, in the identity database (the database of "DefaultIdentityConnection").
    Safe to run more than once: each object is created only when it is missing. Nothing existing is changed.

    The EF migration 20261219203550_AuthorizationAdminInitial (AuthorizationAdminContext, Migrations/AuthorizationAdmin)
    creates the same tables and also skips the ones that exist. Use either; running both is harmless:
      dotnet ef database update --project rna.Authentication.api --context AuthorizationAdminContext

    AuditEntries         The activity log. Same columns as the Inventory's AuditEntries table (rna AuditEntry);
                         the columns that are filtered on are sized so they can be indexed.
    ScopeClaimTerms      End dates and notes of access lines (ScopeClaims).
    UserAccountStatuses  Accounts an administrator turned off, and offboarding.
    GrantPolicies        Admin rights: what holders of an Authorization-app role may give to other people (RoleId),
                         or that narrowed for one person (UserId). Rules is JSON.

    Until this script is run the API works as before: sign-in is not checked against UserAccountStatuses,
    and audit entries, end dates and holds cannot be saved (the activity pages say so).
*/

IF OBJECT_ID(N'dbo.AuditEntries', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AuditEntries
    (
        Id                      uniqueidentifier NOT NULL CONSTRAINT PK_AuditEntries PRIMARY KEY NONCLUSTERED,
        UserName                nvarchar(max)    NOT NULL,
        IpAddress               nvarchar(max)    NOT NULL,
        OtherAddressDetails     nvarchar(max)    NULL,
        RequestAction           nvarchar(max)    NOT NULL,
        MetaData                nvarchar(max)    NOT NULL,
        StartTime               datetime2        NOT NULL,
        EndTime                 datetime2        NULL,
        TimeElapseInSeconds     float            NULL,
        Succeeded               bit              NOT NULL,
        ErrorMessage            nvarchar(max)    NULL,
        Context                 nvarchar(max)    NOT NULL,
        UserId                  nvarchar(450)    NOT NULL,
        AttemptedUserCredential nvarchar(max)    NULL,
        EntityName              nvarchar(450)    NULL,
        RequestPath             nvarchar(max)    NULL,
        State                   nvarchar(50)     NULL,
        RequestActionRoute      nvarchar(max)    NULL,
        TraceId                 nvarchar(450)    NULL
    );
    CREATE CLUSTERED INDEX CIX_AuditEntries_StartTime ON dbo.AuditEntries (StartTime);
    CREATE INDEX IX_AuditEntries_UserId_StartTime ON dbo.AuditEntries (UserId, StartTime) INCLUDE (State, EntityName, Succeeded);
    CREATE INDEX IX_AuditEntries_EntityName_StartTime ON dbo.AuditEntries (EntityName, StartTime) INCLUDE (UserId, State, Succeeded);
    CREATE INDEX IX_AuditEntries_TraceId ON dbo.AuditEntries (TraceId);
END
GO

IF OBJECT_ID(N'dbo.ScopeClaimTerms', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ScopeClaimTerms
    (
        ScopeClaimId int           NOT NULL CONSTRAINT PK_ScopeClaimTerms PRIMARY KEY,
        ExpiresAt    datetime2     NULL,
        Note         nvarchar(500) NULL,
        SetByUserId  nvarchar(450) NULL,
        SetAt        datetime2     NOT NULL,
        ExpiredAt    datetime2     NULL
    );
    -- No foreign key to ScopeClaims: removing an access line must keep working exactly as before.
    CREATE INDEX IX_ScopeClaimTerms_ExpiresAt ON dbo.ScopeClaimTerms (ExpiresAt) WHERE ExpiresAt IS NOT NULL AND ExpiredAt IS NULL;
END
GO

IF OBJECT_ID(N'dbo.UserAccountStatuses', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UserAccountStatuses
    (
        UserId             nvarchar(450) NOT NULL CONSTRAINT PK_UserAccountStatuses PRIMARY KEY,
        IsDisabled         bit           NOT NULL CONSTRAINT DF_UserAccountStatuses_IsDisabled DEFAULT (0),
        DisabledAt         datetime2     NULL,
        DisabledByUserId   nvarchar(450) NULL,
        Reason             nvarchar(500) NULL,
        OffboardedAt       datetime2     NULL,
        OffboardedByUserId nvarchar(450) NULL
    );
END
GO

IF OBJECT_ID(N'dbo.GrantPolicies', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.GrantPolicies
    (
        Id              int IDENTITY(1,1) NOT NULL CONSTRAINT PK_GrantPolicies PRIMARY KEY,
        RoleId          int               NULL,
        UserId          nvarchar(450)     NULL,
        Rules           nvarchar(max)     NOT NULL,
        UpdatedAt       datetime2         NOT NULL,
        UpdatedByUserId nvarchar(450)     NULL,
        CONSTRAINT CK_GrantPolicies_Owner CHECK ((RoleId IS NULL AND UserId IS NOT NULL) OR (RoleId IS NOT NULL AND UserId IS NULL))
    );
    CREATE UNIQUE INDEX UX_GrantPolicies_RoleId ON dbo.GrantPolicies (RoleId) WHERE RoleId IS NOT NULL;
    CREATE UNIQUE INDEX UX_GrantPolicies_UserId ON dbo.GrantPolicies (UserId) WHERE UserId IS NOT NULL;
END
GO
