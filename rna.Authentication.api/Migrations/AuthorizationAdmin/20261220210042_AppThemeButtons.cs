using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// AppAppearances.ShowThemeButtons (the apps show the theme buttons; off by default) and HasLook (1 for every row
/// before this, which are all looks). Idempotent, like AuthorizationManagement.sql.
/// </summary>
public partial class AppThemeButtons : Migration
{
    public const string CreateSql = """
        IF OBJECT_ID(N'[dbo].[AppAppearances]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AppAppearances', N'HasLook') IS NULL
            ALTER TABLE [dbo].[AppAppearances] ADD [HasLook] bit NOT NULL CONSTRAINT [DF_AppAppearances_HasLook] DEFAULT CAST(1 AS bit);
        IF OBJECT_ID(N'[dbo].[AppAppearances]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AppAppearances', N'ShowThemeButtons') IS NULL
            ALTER TABLE [dbo].[AppAppearances] ADD [ShowThemeButtons] bit NOT NULL CONSTRAINT [DF_AppAppearances_ShowThemeButtons] DEFAULT CAST(0 AS bit);
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.AppAppearances', N'ShowThemeButtons') IS NOT NULL
        BEGIN
            ALTER TABLE [dbo].[AppAppearances] DROP CONSTRAINT IF EXISTS [DF_AppAppearances_ShowThemeButtons];
            ALTER TABLE [dbo].[AppAppearances] DROP COLUMN [ShowThemeButtons];
        END;
        IF COL_LENGTH(N'dbo.AppAppearances', N'HasLook') IS NOT NULL
        BEGIN
            ALTER TABLE [dbo].[AppAppearances] DROP CONSTRAINT IF EXISTS [DF_AppAppearances_HasLook];
            ALTER TABLE [dbo].[AppAppearances] DROP COLUMN [HasLook];
        END;
        """);
}
