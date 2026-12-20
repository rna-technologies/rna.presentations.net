using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// SignInRules (how people sign in to each app, or a person in every app) and DirectorySettings (the Active Directory
/// connection), set in Authorization → Settings and on a person's Sign-in &amp; security page.
/// </summary>
/// <remarks>
/// Created only when missing (AuthorizationManagement.sql creates the same tables), using the statements EF generates
/// for this model; keep them in step with the Designer file if the model changes.
/// </remarks>
public partial class SignInRules : Migration
{
    public const string CreateSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[SignInRules]; DROP TABLE IF EXISTS [dbo].[DirectorySettings];");
}
