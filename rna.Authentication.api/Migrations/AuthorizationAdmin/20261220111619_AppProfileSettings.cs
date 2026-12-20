using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// AppProfileSettings: which sections of My profile each app shows, set in Authorization → Settings.
/// </summary>
/// <remarks>
/// Created only when missing (AuthorizationManagement.sql creates the same table), using the statement EF generates
/// for this model; keep it in step with the Designer file if the model changes.
/// </remarks>
public partial class AppProfileSettings : Migration
{
    public const string CreateSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[AppProfileSettings];");
}
