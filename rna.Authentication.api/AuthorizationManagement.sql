/*
    Authorization management tables, in the identity database (the database of "DefaultIdentityConnection").
    Safe to run more than once: each object is created only when it is missing. Nothing existing is changed.

    The EF migrations of AuthorizationAdminContext (Migrations/AuthorizationAdmin: AuthorizationAdminInitial, AuthorizationAppSetup)
    do the same and also skip what exists. Use either; running both is harmless:
      dotnet ef database update --project rna.Authentication.api --context AuthorizationAdminContext

    AuditEntries         The activity log. Same columns as the Inventory's AuditEntries table (rna AuditEntry);
                         the columns that are filtered on are sized so they can be indexed.
    ScopeClaimTerms      End dates and notes of access lines (ScopeClaims).
    UserAccountStatuses  Accounts an administrator turned off, and offboarding.
    ApiDocumentReports,  The document catalog: each API writes the documents it protects when it starts (rna package
    ApiDocuments         0.10.112 and later); the Authorization app shows them on each app's page to register them.
    AppApis              Which API serves which app.
    AppAppearances       Each app's look (theme and branding) from Authorization -> Settings, and whether the app
                         may change it from its own Settings (AppTheme document).
                         Also whether the apps show the theme buttons (ShowThemeButtons, off by default), and the
                         page design (LayoutDesign: Elegant or Classic) and where it applies (LayoutScope).
    AppProfileSettings   Which sections of My profile each app shows (Authorization -> Settings); no row: all.
    SignInRules          How people sign in: per app (app:{id}) or per person (user:{id}); no row: password or code, no second step.
    DirectorySettings    The Active Directory (LDAP) connection for signing in with a Windows password.
    UserPasskeys         Passkeys people added on My profile (WebAuthn public keys; no secrets).
    SignInProviderSettings  Passkeys and sign-in with Microsoft Entra ID (the client secret is encrypted by the API),
                         "Forgot password?" and which apps offer "Create an account".
    GrantPolicies        Admin rights: what holders of an Authorization-app role may give to other people (RoleId),
                         or that narrowed for one person (UserId). Rules is JSON.

    Until this script is run the API works as before: sign-in is not checked against UserAccountStatuses,
    and audit entries, end dates and holds cannot be saved (the activity pages say so).
*/

-- Filtered indexes need these (on by default in SSMS, off by default in sqlcmd).
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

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

-- The document catalog (same as the EF migration DocumentCatalog).
IF OBJECT_ID(N'[dbo].[ApiDocumentReports]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[ApiDocumentReports]
    (
        [ApiName]        nvarchar(200)  NOT NULL,
        [Apps]           nvarchar(1000) NULL,
        [ReportedAt]     datetime2      NOT NULL,
        [PackageVersion] nvarchar(50)   NULL,
        [Host]           nvarchar(200)  NULL,
        CONSTRAINT [PK_ApiDocumentReports] PRIMARY KEY ([ApiName])
    );
END;

IF OBJECT_ID(N'[dbo].[ApiDocuments]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[ApiDocuments]
    (
        [Id]                int IDENTITY(1,1) NOT NULL,
        [ApiName]           nvarchar(200)     NOT NULL,
        [DocumentName]      nvarchar(450)     NOT NULL,
        [Operations]        nvarchar(10)      NULL,
        [AllowsAnyCategory] bit               NOT NULL,
        [FirstReportedAt]   datetime2         NOT NULL,
        [LastReportedAt]    datetime2         NOT NULL,
        CONSTRAINT [PK_ApiDocuments] PRIMARY KEY ([Id])
    );
    CREATE UNIQUE INDEX [UX_ApiDocuments_ApiName_DocumentName] ON [dbo].[ApiDocuments] ([ApiName], [DocumentName]);
END;

IF OBJECT_ID(N'[dbo].[AppApis]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[AppApis]
    (
        [AppId]          int           NOT NULL,
        [ApiName]        nvarchar(200) NOT NULL,
        [LinkedAt]       datetime2     NOT NULL,
        [LinkedByUserId] nvarchar(450) NULL,
        CONSTRAINT [PK_AppApis] PRIMARY KEY ([AppId])
    );
END;
GO

-- Each app's look (Authorization -> Settings), read by every app; same as migration AppAppearance.
IF OBJECT_ID(N'[dbo].[AppAppearances]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[AppAppearances]
    (
        [AppId]           int            NOT NULL,
        [Mode]            nvarchar(20)   NULL,
        [Accent]          nvarchar(20)   NULL,
        [Background]      nvarchar(20)   NULL,
        [Corners]         nvarchar(20)   NULL,
        [Density]         nvarchar(20)   NULL,
        [Motion]          nvarchar(20)   NULL,
        [DisplayName]     nvarchar(100)  NULL,
        [Tagline]         nvarchar(200)  NULL,
        [LogoUrl]         nvarchar(1000) NULL,
        [AllowInApp]      bit            NOT NULL,
        [UpdatedAt]       datetime2      NOT NULL,
        [UpdatedByUserId] nvarchar(450)  NULL,
        CONSTRAINT [PK_AppAppearances] PRIMARY KEY ([AppId])
    );
END;
GO

-- Whether each app shows the theme buttons (off by default), and which rows are looks; same as migration AppThemeButtons.
IF COL_LENGTH(N'dbo.AppAppearances', N'HasLook') IS NULL
    ALTER TABLE [dbo].[AppAppearances] ADD [HasLook] bit NOT NULL CONSTRAINT [DF_AppAppearances_HasLook] DEFAULT CAST(1 AS bit);
IF COL_LENGTH(N'dbo.AppAppearances', N'ShowThemeButtons') IS NULL
    ALTER TABLE [dbo].[AppAppearances] ADD [ShowThemeButtons] bit NOT NULL CONSTRAINT [DF_AppAppearances_ShowThemeButtons] DEFAULT CAST(0 AS bit);
GO

-- Each app's page design (Elegant or Classic; null is Elegant) and where it applies (scope: only the app, group and
-- department lists; app: the entire app; null is the entire app); same as migration AppLayout.
IF COL_LENGTH(N'dbo.AppAppearances', N'LayoutDesign') IS NULL
    ALTER TABLE [dbo].[AppAppearances] ADD [LayoutDesign] nvarchar(20) NULL;
IF COL_LENGTH(N'dbo.AppAppearances', N'LayoutScope') IS NULL
    ALTER TABLE [dbo].[AppAppearances] ADD [LayoutScope] nvarchar(20) NULL;
GO

-- Which sections of My profile each app shows (Authorization -> Settings); same as migration AppProfileSettings.
IF OBJECT_ID(N'[dbo].[AppProfileSettings]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[AppProfileSettings]
    (
        [AppId]           int            NOT NULL,
        [HiddenSections]  nvarchar(200)  NOT NULL,
        [UpdatedAt]       datetime2      NOT NULL,
        [UpdatedByUserId] nvarchar(450)  NULL,
        CONSTRAINT [PK_AppProfileSettings] PRIMARY KEY ([AppId])
    );
END;
GO

-- How people sign in (Authorization -> Settings -> Sign-in, and a person's own rule) and the Active Directory connection;
-- same as migration SignInRules.
IF OBJECT_ID(N'[dbo].[SignInRules]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SignInRules]
    (
        [Key]             nvarchar(500)  NOT NULL,
        [FirstSteps]      nvarchar(100)  NOT NULL,
        [SecondSteps]     nvarchar(100)  NOT NULL,
        [SecondStep]      nvarchar(20)   NOT NULL,
        [UpdatedAt]       datetime2      NOT NULL,
        [UpdatedByUserId] nvarchar(450)  NULL,
        CONSTRAINT [PK_SignInRules] PRIMARY KEY ([Key])
    );
END;

IF OBJECT_ID(N'[dbo].[DirectorySettings]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[DirectorySettings]
    (
        [Id]              int            NOT NULL,
        [Enabled]         bit            NOT NULL,
        [Host]            nvarchar(255)  NOT NULL,
        [Port]            int            NOT NULL,
        [UseSsl]          bit            NOT NULL,
        [Domain]          nvarchar(255)  NOT NULL,
        [BindMode]        nvarchar(20)   NOT NULL,
        [UpdatedAt]       datetime2      NOT NULL,
        [UpdatedByUserId] nvarchar(450)  NULL,
        CONSTRAINT [PK_DirectorySettings] PRIMARY KEY ([Id])
    );
END;
GO

-- Passkeys and sign-in with Microsoft: same as migration SignInProviders.
IF OBJECT_ID(N'[dbo].[SignInProviderSettings]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[SignInProviderSettings] (
        [Id] int NOT NULL,
        [PasskeysEnabled] bit NOT NULL,
        [PasskeyDomain] nvarchar(255) NULL,
        [AppOrigins] nvarchar(2000) NULL,
        [MicrosoftEnabled] bit NOT NULL,
        [MicrosoftTenant] nvarchar(255) NULL,
        [MicrosoftClientId] nvarchar(100) NULL,
        [MicrosoftClientSecret] nvarchar(2000) NULL,
        [MicrosoftMatchByEmail] bit NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        [UpdatedByUserId] nvarchar(450) NULL,
        CONSTRAINT [PK_SignInProviderSettings] PRIMARY KEY ([Id])
    );
END;

IF OBJECT_ID(N'[dbo].[UserPasskeys]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[UserPasskeys] (
        [Id] int NOT NULL IDENTITY(1, 1),
        [UserId] nvarchar(450) NOT NULL,
        [CredentialId] varbinary(900) NOT NULL,
        [PublicKey] varbinary(max) NOT NULL,
        [SignCount] bigint NOT NULL,
        [AaGuid] uniqueidentifier NOT NULL,
        [Transports] nvarchar(100) NULL,
        [Name] nvarchar(100) NOT NULL,
        [IsBackedUp] bit NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [LastUsedAt] datetime2 NULL,
        CONSTRAINT [PK_UserPasskeys] PRIMARY KEY ([Id])
    );
    CREATE UNIQUE INDEX [IX_UserPasskeys_CredentialId] ON [dbo].[UserPasskeys] ([CredentialId]);
    CREATE INDEX [IX_UserPasskeys_UserId] ON [dbo].[UserPasskeys] ([UserId]);
END;
GO

-- "Forgot password?" (on by default) and the apps offering "Create an account"; same as migration SignInSelfService.
IF COL_LENGTH(N'dbo.SignInProviderSettings', N'PasswordResetEnabled') IS NULL
    ALTER TABLE [dbo].[SignInProviderSettings] ADD [PasswordResetEnabled] bit NOT NULL CONSTRAINT [DF_SignInProviderSettings_PasswordResetEnabled] DEFAULT CAST(1 AS bit);
IF COL_LENGTH(N'dbo.SignInProviderSettings', N'SignUpApps') IS NULL
    ALTER TABLE [dbo].[SignInProviderSettings] ADD [SignUpApps] nvarchar(1000) NULL;
GO

/*
    The Authorization app (same as the EF migration AuthorizationAppSetup).
    The Authorization front end signs in as "Authorization" (it used to sign in as Gazette). When there is a Gazette app
    and no Authorization app yet, this creates the Authorization app from the Gazette admin roles (roles with a
    permission on ScopeClaim, User or UserRole): their documents and categories, the roles and their permissions, and the
    same access for the people who hold them. Gazette is not changed. Once the app exists this does nothing.
*/
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @SourceApp nvarchar(450) = N'Gazette';
DECLARE @TargetApp nvarchar(450) = N'Authorization';
DECLARE @src int = (SELECT TOP (1) [Id] FROM [dbo].[App] WHERE [Name] = @SourceApp);

IF @src IS NOT NULL AND NOT EXISTS (SELECT 1 FROM [dbo].[App] WHERE [Name] = @TargetApp)
BEGIN
    -- 1. The app.
    INSERT INTO [dbo].[App] ([Name], [Description], [ForAuthorization])
    VALUES (@TargetApp, N'Access management: who can sign in, and where they work', 1);
    DECLARE @dst int = SCOPE_IDENTITY();

    -- 2. The Gazette admin roles.
    DECLARE @roles TABLE ([SrcId] int PRIMARY KEY, [Name] nvarchar(450) NOT NULL, [Description] nvarchar(450) NULL);
    INSERT INTO @roles ([SrcId], [Name], [Description])
    SELECT r.[Id], r.[Name], r.[Description]
    FROM [dbo].[Role] r
    WHERE r.[AppId] = @src
      AND EXISTS (SELECT 1 FROM [dbo].[DocumentClaim] dc JOIN [dbo].[Document] d ON d.[Id] = dc.[DocumentId]
                  WHERE dc.[RoleId] = r.[Id] AND dc.[IsActive] = 1 AND d.[Name] IN (N'ScopeClaim', N'User', N'UserRole'));

    -- 3. The documents they have permissions on, and their categories.
    DECLARE @docs TABLE ([SrcId] int PRIMARY KEY, [Name] nvarchar(450) NOT NULL);
    INSERT INTO @docs ([SrcId], [Name])
    SELECT DISTINCT d.[Id], d.[Name]
    FROM [dbo].[DocumentClaim] dc JOIN [dbo].[Document] d ON d.[Id] = dc.[DocumentId]
    WHERE dc.[RoleId] IN (SELECT [SrcId] FROM @roles) AND d.[AppId] = @src;

    INSERT INTO [dbo].[Document] ([Name], [Description], [IsGrantDocument], [AppId])
    SELECT d.[Name], ISNULL(d.[Description], N''), d.[IsGrantDocument], @dst
    FROM [dbo].[Document] d JOIN @docs x ON x.[SrcId] = d.[Id];

    DECLARE @docMap TABLE ([SrcId] int PRIMARY KEY, [DstId] int NOT NULL);
    INSERT INTO @docMap ([SrcId], [DstId])
    SELECT x.[SrcId], t.[Id] FROM @docs x JOIN [dbo].[Document] t ON t.[AppId] = @dst AND t.[Name] = x.[Name];

    INSERT INTO [dbo].[DocumentCategory] ([Name], [Description], [DocumentId])
    SELECT c.[Name], ISNULL(c.[Description], N''), m.[DstId]
    FROM [dbo].[DocumentCategory] c JOIN @docMap m ON m.[SrcId] = c.[DocumentId];

    DECLARE @catMap TABLE ([SrcId] int PRIMARY KEY, [DstId] int NOT NULL);
    INSERT INTO @catMap ([SrcId], [DstId])
    SELECT c.[Id], t.[Id]
    FROM [dbo].[DocumentCategory] c
    JOIN @docMap m ON m.[SrcId] = c.[DocumentId]
    JOIN [dbo].[DocumentCategory] t ON t.[DocumentId] = m.[DstId] AND t.[Name] = c.[Name];

    -- 4. The roles (one per name) and their permissions.
    INSERT INTO [dbo].[Role] ([Name], [Description], [AppId])
    SELECT r.[Name], ISNULL(MIN(r.[Description]), N''), @dst FROM @roles r GROUP BY r.[Name];

    DECLARE @roleMap TABLE ([SrcId] int PRIMARY KEY, [DstId] int NOT NULL);
    INSERT INTO @roleMap ([SrcId], [DstId])
    SELECT r.[SrcId], (SELECT MIN(t.[Id]) FROM [dbo].[Role] t WHERE t.[AppId] = @dst AND t.[Name] = r.[Name]) FROM @roles r;

    WITH s AS (
        SELECT dc.[IsActive], rm.[DstId] AS [RoleId], dm.[DstId] AS [DocumentId],
               ROW_NUMBER() OVER (PARTITION BY rm.[DstId], dm.[DstId] ORDER BY dc.[IsActive] DESC, dc.[Id]) AS n
        FROM [dbo].[DocumentClaim] dc
        JOIN @roleMap rm ON rm.[SrcId] = dc.[RoleId]
        JOIN @docMap dm ON dm.[SrcId] = dc.[DocumentId]
        WHERE dc.[RoleClaimId] IS NULL)
    INSERT INTO [dbo].[DocumentClaim] ([IsActive], [DocumentId], [RoleId])
    SELECT [IsActive], [DocumentId], [RoleId] FROM s WHERE n = 1;

    DECLARE @claimMap TABLE ([SrcId] int PRIMARY KEY, [DstId] int NOT NULL);
    INSERT INTO @claimMap ([SrcId], [DstId])
    SELECT dc.[Id], t.[Id]
    FROM [dbo].[DocumentClaim] dc
    JOIN @roleMap rm ON rm.[SrcId] = dc.[RoleId]
    JOIN @docMap dm ON dm.[SrcId] = dc.[DocumentId]
    JOIN [dbo].[DocumentClaim] t ON t.[RoleId] = rm.[DstId] AND t.[DocumentId] = dm.[DstId] AND t.[RoleClaimId] IS NULL
    WHERE dc.[RoleClaimId] IS NULL;

    DECLARE @cc TABLE ([SrcId] int PRIMARY KEY, [ClaimId] int NOT NULL, [CategoryId] int NOT NULL, [IsActive] bit NOT NULL);
    WITH s AS (
        SELECT cc.[Id], cm.[DstId] AS [ClaimId], km.[DstId] AS [CategoryId], cc.[IsActive],
               ROW_NUMBER() OVER (PARTITION BY cm.[DstId], km.[DstId] ORDER BY cc.[IsActive] DESC, cc.[Id]) AS n
        FROM [dbo].[CategoryClaim] cc
        JOIN @claimMap cm ON cm.[SrcId] = cc.[DocumentClaimId]
        JOIN @catMap km ON km.[SrcId] = cc.[DocumentCategoryId])
    INSERT INTO @cc ([SrcId], [ClaimId], [CategoryId], [IsActive])
    SELECT [Id], [ClaimId], [CategoryId], [IsActive] FROM s WHERE n = 1;

    INSERT INTO [dbo].[CategoryClaim] ([DocumentCategoryId], [DocumentClaimId], [IsActive])
    SELECT [CategoryId], [ClaimId], [IsActive] FROM @cc;

    INSERT INTO [dbo].[CategoryTypeClaim] ([CategoryClaimId], [Create], [Read], [Update], [Delete])
    SELECT t.[Id], ct.[Create], ct.[Read], ct.[Update], ct.[Delete]
    FROM @cc x
    JOIN [dbo].[CategoryClaim] t ON t.[DocumentClaimId] = x.[ClaimId] AND t.[DocumentCategoryId] = x.[CategoryId]
    JOIN [dbo].[CategoryTypeClaim] ct ON ct.[CategoryClaimId] = x.[SrcId];

    -- 5. The same access for the people who hold those roles in Gazette.
    INSERT INTO [dbo].[ScopeClaim] ([UserId], [AppId], [GroupId], [DepartmentId], [IsAtive])
    SELECT sc.[UserId], @dst, sc.[GroupId], sc.[DepartmentId], sc.[IsAtive]
    FROM [dbo].[ScopeClaim] sc
    JOIN [dbo].[RoleClaim] rc ON rc.[ScopeClaimId] = sc.[Id]
    WHERE sc.[AppId] = @src AND rc.[RoleId] IN (SELECT [SrcId] FROM @roles);

    INSERT INTO [dbo].[RoleClaim] ([RoleId], [IsActive], [ApplyCustomClaims], [ScopeClaimId])
    SELECT rm.[DstId], rc.[IsActive], 0, t.[Id]
    FROM [dbo].[ScopeClaim] sc
    JOIN [dbo].[RoleClaim] rc ON rc.[ScopeClaimId] = sc.[Id]
    JOIN @roleMap rm ON rm.[SrcId] = rc.[RoleId]
    JOIN [dbo].[ScopeClaim] t ON t.[UserId] = sc.[UserId] AND t.[AppId] = @dst AND t.[GroupId] = sc.[GroupId] AND t.[DepartmentId] = sc.[DepartmentId]
    WHERE sc.[AppId] = @src;
END
COMMIT TRANSACTION;
GO
