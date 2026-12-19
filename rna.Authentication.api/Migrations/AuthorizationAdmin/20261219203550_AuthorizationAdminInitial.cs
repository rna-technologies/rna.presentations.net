using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// The tables of AuthorizationAdminContext: AuditEntries, ScopeClaimTerms, UserAccountStatuses and GrantPolicies.
/// </summary>
/// <remarks>
/// Some databases already have some or all of these tables from AuthorizationManagement.sql. So each table (with its
/// indexes) is created only when it is missing, instead of with EF's CreateTable, which would fail on those databases.
/// The statements are what EF generates for this model (the Designer file and the snapshot describe the same tables);
/// keep the two in step if the model changes. Apply with:
///   dotnet ef database update --project rna.Authentication.api --context AuthorizationAdminContext
/// The history is kept in __AuthorizationAdminMigrationsHistory, apart from the identity context's __EFMigrationsHistory.
/// </remarks>
public partial class AuthorizationAdminInitial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'[dbo].[AuditEntries]', N'U') IS NULL
            BEGIN
                CREATE TABLE [dbo].[AuditEntries]
                (
                    [Id]                      uniqueidentifier NOT NULL,
                    [UserName]                nvarchar(max)    NOT NULL,
                    [IpAddress]               nvarchar(max)    NOT NULL,
                    [OtherAddressDetails]     nvarchar(max)    NULL,
                    [RequestAction]           nvarchar(max)    NOT NULL,
                    [MetaData]                nvarchar(max)    NOT NULL,
                    [StartTime]               datetime2        NOT NULL,
                    [EndTime]                 datetime2        NULL,
                    [TimeElapseInSeconds]     float            NULL,
                    [Succeeded]               bit              NOT NULL,
                    [ErrorMessage]            nvarchar(max)    NULL,
                    [Context]                 nvarchar(max)    NOT NULL,
                    [UserId]                  nvarchar(450)    NOT NULL,
                    [AttemptedUserCredential] nvarchar(max)    NULL,
                    [EntityName]              nvarchar(450)    NULL,
                    [RequestPath]             nvarchar(max)    NULL,
                    [State]                   nvarchar(50)     NULL,
                    [RequestActionRoute]      nvarchar(max)    NULL,
                    [TraceId]                 nvarchar(450)    NULL,
                    CONSTRAINT [PK_AuditEntries] PRIMARY KEY NONCLUSTERED ([Id])
                );
                CREATE CLUSTERED INDEX [CIX_AuditEntries_StartTime] ON [dbo].[AuditEntries] ([StartTime]);
                CREATE INDEX [IX_AuditEntries_UserId_StartTime] ON [dbo].[AuditEntries] ([UserId], [StartTime]) INCLUDE ([State], [EntityName], [Succeeded]);
                CREATE INDEX [IX_AuditEntries_EntityName_StartTime] ON [dbo].[AuditEntries] ([EntityName], [StartTime]) INCLUDE ([UserId], [State], [Succeeded]);
                CREATE INDEX [IX_AuditEntries_TraceId] ON [dbo].[AuditEntries] ([TraceId]);
            END
            """);

        // No foreign key to ScopeClaims: removing an access line must keep working exactly as before.
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'[dbo].[ScopeClaimTerms]', N'U') IS NULL
            BEGIN
                CREATE TABLE [dbo].[ScopeClaimTerms]
                (
                    [ScopeClaimId] int           NOT NULL,
                    [ExpiresAt]    datetime2     NULL,
                    [Note]         nvarchar(500) NULL,
                    [SetByUserId]  nvarchar(450) NULL,
                    [SetAt]        datetime2     NOT NULL,
                    [ExpiredAt]    datetime2     NULL,
                    CONSTRAINT [PK_ScopeClaimTerms] PRIMARY KEY ([ScopeClaimId])
                );
                CREATE INDEX [IX_ScopeClaimTerms_ExpiresAt] ON [dbo].[ScopeClaimTerms] ([ExpiresAt]) WHERE [ExpiresAt] IS NOT NULL AND [ExpiredAt] IS NULL;
            END
            """);

        migrationBuilder.Sql("""
            IF OBJECT_ID(N'[dbo].[UserAccountStatuses]', N'U') IS NULL
            BEGIN
                CREATE TABLE [dbo].[UserAccountStatuses]
                (
                    [UserId]             nvarchar(450) NOT NULL,
                    [IsDisabled]         bit           NOT NULL CONSTRAINT [DF_UserAccountStatuses_IsDisabled] DEFAULT (CAST(0 AS bit)),
                    [DisabledAt]         datetime2     NULL,
                    [DisabledByUserId]   nvarchar(450) NULL,
                    [Reason]             nvarchar(500) NULL,
                    [OffboardedAt]       datetime2     NULL,
                    [OffboardedByUserId] nvarchar(450) NULL,
                    CONSTRAINT [PK_UserAccountStatuses] PRIMARY KEY ([UserId])
                );
            END
            """);

        migrationBuilder.Sql("""
            IF OBJECT_ID(N'[dbo].[GrantPolicies]', N'U') IS NULL
            BEGIN
                CREATE TABLE [dbo].[GrantPolicies]
                (
                    [Id]              int IDENTITY(1,1) NOT NULL,
                    [RoleId]          int               NULL,
                    [UserId]          nvarchar(450)     NULL,
                    [Rules]           nvarchar(max)     NOT NULL,
                    [UpdatedAt]       datetime2         NOT NULL,
                    [UpdatedByUserId] nvarchar(450)     NULL,
                    CONSTRAINT [PK_GrantPolicies] PRIMARY KEY ([Id]),
                    CONSTRAINT [CK_GrantPolicies_Owner] CHECK (([RoleId] IS NULL AND [UserId] IS NOT NULL) OR ([RoleId] IS NOT NULL AND [UserId] IS NULL))
                );
                CREATE UNIQUE INDEX [UX_GrantPolicies_RoleId] ON [dbo].[GrantPolicies] ([RoleId]) WHERE [RoleId] IS NOT NULL;
                CREATE UNIQUE INDEX [UX_GrantPolicies_UserId] ON [dbo].[GrantPolicies] ([UserId]) WHERE [UserId] IS NOT NULL;
            END
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops the tables and their data, including the activity log.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[GrantPolicies];");
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[UserAccountStatuses];");
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[ScopeClaimTerms];");
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[AuditEntries];");
    }
}
