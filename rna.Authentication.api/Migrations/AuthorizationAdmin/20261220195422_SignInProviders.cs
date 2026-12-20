using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// Passkeys (UserPasskeys) and the passkey / Microsoft Entra ID settings (SignInProviderSettings). Idempotent, like
/// AuthorizationManagement.sql, so it runs on a database where the script already made the tables.
/// </summary>
public partial class SignInProviders : Migration
{
    public const string CreateSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[UserPasskeys]; DROP TABLE IF EXISTS [dbo].[SignInProviderSettings];");
}
