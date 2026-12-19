using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// Creates the "Authorization" app, the app the Authorization front end signs in as (it used to sign in as Gazette),
/// from what the Gazette administrators have today, so they keep working after the switch.
/// </summary>
/// <remarks>
/// Runs only when there is a Gazette app and no Authorization app yet; otherwise it changes nothing. It:
/// <list type="number">
/// <item>creates the Authorization app, marked ForAuthorization (power users then need no access line in it);</item>
/// <item>finds the Gazette admin roles: roles with an active permission on the ScopeClaim, User or UserRole document;</item>
/// <item>copies the documents those roles have permissions on, with their categories;</item>
/// <item>copies those roles (same names) with their permissions, per category, with create/read/update/delete;</item>
/// <item>gives everyone who holds one of those roles in Gazette the same access in the Authorization app: same group,
/// department, role and active/paused state. Own permissions on a line are not copied: the role's apply.</item>
/// </list>
/// Gazette is not changed: its roles, documents and access stay as they are.
/// The same statements are at the end of AuthorizationManagement.sql, for databases set up with the script.
/// Down does nothing: the app may be in use by then, and removing it would take away people's access.
/// </remarks>
public partial class AuthorizationAppSetup : Migration
{
    public const string SetupSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(SetupSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Nothing: see the remarks.
    }
}
