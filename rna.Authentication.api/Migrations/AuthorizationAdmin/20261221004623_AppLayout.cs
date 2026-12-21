using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// AppAppearances.LayoutDesign ("elegant" / "classic"; null is Elegant) and LayoutScope ("scope": only the app, group
/// and department lists / "app": the entire app; null is the entire app). Idempotent, like AuthorizationManagement.sql.
/// </summary>
public partial class AppLayout : Migration
{
    public const string CreateSql = """
        IF OBJECT_ID(N'[dbo].[AppAppearances]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AppAppearances', N'LayoutDesign') IS NULL
            ALTER TABLE [dbo].[AppAppearances] ADD [LayoutDesign] nvarchar(20) NULL;
        IF OBJECT_ID(N'[dbo].[AppAppearances]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.AppAppearances', N'LayoutScope') IS NULL
            ALTER TABLE [dbo].[AppAppearances] ADD [LayoutScope] nvarchar(20) NULL;
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.AppAppearances', N'LayoutScope') IS NOT NULL
            ALTER TABLE [dbo].[AppAppearances] DROP COLUMN [LayoutScope];
        IF COL_LENGTH(N'dbo.AppAppearances', N'LayoutDesign') IS NOT NULL
            ALTER TABLE [dbo].[AppAppearances] DROP COLUMN [LayoutDesign];
        """);
}
