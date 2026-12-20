using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace rna.Authentication.api.Migrations.AuthorizationAdmin;

/// <summary>
/// The document catalog: ApiDocumentReports and ApiDocuments, written by each API when it starts (rna package
/// DocumentCatalogReporter, from rna.Core.Infrastructure 0.10.112), and AppApis, which API serves which app.
/// </summary>
/// <remarks>
/// Each table is created only when missing (AuthorizationManagement.sql creates the same tables), using the statements
/// EF generates for this model; keep them in step with the Designer file if the model changes.
/// </remarks>
public partial class DocumentCatalog : Migration
{
    public const string CreateSql = """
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
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CreateSql);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[AppApis];");
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[ApiDocuments];");
        migrationBuilder.Sql("DROP TABLE IF EXISTS [dbo].[ApiDocumentReports];");
    }
}
