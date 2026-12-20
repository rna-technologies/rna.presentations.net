using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// AppAppearances: each app's look (theme and branding), set in Authorization → Settings and read by every app,
/// and whether the app may change it from its own Settings.
/// </summary>
/// <remarks>
/// Created only when missing (AuthorizationManagement.sql creates the same table), using the statement EF generates
/// for this model; keep it in step with the Designer file if the model changes.
/// </remarks>
public partial class AppAppearance : Migration
{
    public const string CreateSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[AppAppearances];");
}
