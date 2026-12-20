using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// SignInProviderSettings.PasswordResetEnabled ("Forgot password?" on the sign-in pages; on by default) and SignUpApps
/// (the apps whose sign-in page offers "Create an account"; none by default). Idempotent, like AuthorizationManagement.sql.
/// </summary>
public partial class SignInSelfService : Migration
{
    public const string CreateSql = """
        IF OBJECT_ID(N'[dbo].[SignInProviderSettings]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SignInProviderSettings', N'PasswordResetEnabled') IS NULL
            ALTER TABLE [dbo].[SignInProviderSettings] ADD [PasswordResetEnabled] bit NOT NULL CONSTRAINT [DF_SignInProviderSettings_PasswordResetEnabled] DEFAULT CAST(1 AS bit);
        IF OBJECT_ID(N'[dbo].[SignInProviderSettings]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.SignInProviderSettings', N'SignUpApps') IS NULL
            ALTER TABLE [dbo].[SignInProviderSettings] ADD [SignUpApps] nvarchar(1000) NULL;
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.SignInProviderSettings', N'SignUpApps') IS NOT NULL
            ALTER TABLE [dbo].[SignInProviderSettings] DROP COLUMN [SignUpApps];
        IF COL_LENGTH(N'dbo.SignInProviderSettings', N'PasswordResetEnabled') IS NOT NULL
        BEGIN
            ALTER TABLE [dbo].[SignInProviderSettings] DROP CONSTRAINT IF EXISTS [DF_SignInProviderSettings_PasswordResetEnabled];
            ALTER TABLE [dbo].[SignInProviderSettings] DROP COLUMN [PasswordResetEnabled];
        END;
        """);
}
