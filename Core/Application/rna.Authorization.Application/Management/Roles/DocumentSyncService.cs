using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.Roles;

public class ReportedApiModel
{
    public string ApiName { get; set; } = "";
    public string[] Apps { get; set; } = [];
    public DateTime ReportedAt { get; set; }
    public string? PackageVersion { get; set; }
    public string? Host { get; set; }
    public int Documents { get; set; }
}

public class SyncDocumentModel
{
    public string Name { get; set; } = "";
    /// <summary>
    /// new: the API protects it and the app does not have it; registered: both;
    /// not-reported: the app has it and the API does not report it (renamed or removed, or not from this API).
    /// </summary>
    public string Status { get; set; } = "";
    public string? Operations { get; set; }
    public bool AllowsAnyCategory { get; set; }
    /// <summary>Roles with a permission on it (registered documents).</summary>
    public int Roles { get; set; }
    public DateTime? FirstReportedAt { get; set; }
}

public class DocumentSyncModel
{
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    /// <summary>The API linked to the app, or the one suggested (Suggested true).</summary>
    public string? ApiName { get; set; }
    public bool Suggested { get; set; }
    public ReportedApiModel? Api { get; set; }
    public List<ReportedApiModel> Apis { get; set; } = [];
    public List<SyncDocumentModel> Documents { get; set; } = [];
    public bool CanEdit { get; set; }
    /// <summary>The catalog tables do not exist yet (migration or script not run).</summary>
    public bool NotSetUp { get; set; }
}

public class LinkAppApiModel
{
    public int AppId { get; set; }
    /// <summary>Null or empty unlinks.</summary>
    public string? ApiName { get; set; }
}

public class AddApiDocumentsModel
{
    public int AppId { get; set; }
    public string ApiName { get; set; } = "";
    public List<string> Names { get; set; } = [];
}

/// <summary>
/// An app's documents compared with what its API reports (the document catalog), and adding the ones it lacks.
/// Nothing is ever deleted here: documents the API no longer reports are only shown, because roles may use them.
/// </summary>
public sealed class DocumentSyncService(AdminScope scope, AuthorizationAdminContext admin)
{
    private DbContext Db => scope.Db;

    private App FindApp(int appId)
    {
        var app = Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == appId);
        if (app is null) this.ThrowException("The app could not be found");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == appId)) this.ThrowException("You do not manage this app");
        return app!;
    }

    private bool CanEdit()
    {
        try { scope.Grants.EnsureCanEditRoles(); return true; }
        catch { return false; }
    }

    public DocumentSyncModel Get(int appId)
    {
        var app = FindApp(appId);
        var model = new DocumentSyncModel { AppId = app.Id, AppName = app.Name, CanEdit = CanEdit() };

        var reports = ManagementTables.Read(() => admin.ApiDocumentReports.AsNoTracking().ToList(), null);
        if (reports is null)
        {
            model.NotSetUp = true;
            return model;
        }
        var counts = admin.ApiDocuments.AsNoTracking()
            .Join(admin.ApiDocumentReports.AsNoTracking(), d => d.ApiName, r => r.ApiName, (d, r) => new { d.ApiName, Current = d.LastReportedAt >= r.ReportedAt })
            .Where(x => x.Current)
            .GroupBy(x => x.ApiName)
            .Select(g => new { ApiName = g.Key, Count = g.Count() })
            .ToDictionary(x => x.ApiName, x => x.Count);
        model.Apis = reports
            .Select(r => new ReportedApiModel
            {
                ApiName = r.ApiName,
                Apps = (r.Apps ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                ReportedAt = r.ReportedAt,
                PackageVersion = r.PackageVersion,
                Host = r.Host,
                Documents = counts.GetValueOrDefault(r.ApiName),
            })
            .OrderBy(r => r.ApiName)
            .ToList();

        var registered = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == app.Id)
            .Select(d => new
            {
                d.Name,
                Roles = Db.Set<DocumentClaim>().Where(c => c.DocumentId == d.Id && c.RoleId != null && c.RoleClaimId == null).Select(c => c.RoleId).Distinct().Count(),
            })
            .ToList();

        var link = admin.AppApis.AsNoTracking().FirstOrDefault(l => l.AppId == app.Id);
        model.ApiName = link?.ApiName;
        if (model.ApiName is null)
        {
            model.ApiName = Suggest(app, model.Apis, registered.Select(r => r.Name).ToList());
            model.Suggested = model.ApiName is not null;
        }
        model.Api = model.Apis.FirstOrDefault(a => a.ApiName == model.ApiName);

        var reported = model.Api is null
            ? []
            : admin.ApiDocuments.AsNoTracking().Where(d => d.ApiName == model.Api.ApiName && d.LastReportedAt >= model.Api.ReportedAt).ToList();
        var byName = registered.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var reportedNames = reported.Select(r => r.DocumentName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        model.Documents = reported
            .Select(r => new SyncDocumentModel
            {
                Name = r.DocumentName,
                Status = byName.ContainsKey(r.DocumentName) ? "registered" : "new",
                Operations = r.Operations,
                AllowsAnyCategory = r.AllowsAnyCategory,
                Roles = byName.TryGetValue(r.DocumentName, out var reg) ? reg.Roles : 0,
                FirstReportedAt = r.FirstReportedAt,
            })
            .Concat(model.Api is null ? [] : registered
                .Where(r => !reportedNames.Contains(r.Name))
                .Select(r => new SyncDocumentModel { Name = r.Name, Status = "not-reported", Roles = r.Roles }))
            .OrderBy(d => d.Status == "new" ? 0 : d.Status == "not-reported" ? 1 : 2)
            .ThenBy(d => d.Name)
            .ToList();
        return model;
    }

    /// <summary>The API that names the app among the apps it serves, else the one sharing the most document names.</summary>
    private string? Suggest(App app, List<ReportedApiModel> apis, List<string> registered)
    {
        var named = apis.Where(a => a.Apps.Contains(app.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return named[0].ApiName;
        if (registered.Count == 0) return null;
        var best = admin.ApiDocuments.AsNoTracking()
            .Where(d => registered.Contains(d.DocumentName))
            .GroupBy(d => d.ApiName)
            .Select(g => new { ApiName = g.Key, Count = g.Count() })
            .OrderByDescending(g => g.Count)
            .FirstOrDefault();
        return best?.ApiName;
    }

    public void Link(LinkAppApiModel model)
    {
        var app = FindApp(model.AppId);
        scope.Grants.EnsureCanEditRoles();
        ManagementTables.EnsureDocumentCatalog(admin);
        var row = admin.AppApis.FirstOrDefault(l => l.AppId == app.Id);
        if (string.IsNullOrWhiteSpace(model.ApiName))
        {
            if (row is not null) admin.AppApis.Remove(row);
        }
        else
        {
            var apiName = model.ApiName.Trim();
            if (!admin.ApiDocumentReports.Any(r => r.ApiName == apiName)) this.ThrowException($"No API named {apiName} has reported its documents");
            if (row is null) admin.AppApis.Add(row = new AppApi { AppId = app.Id });
            row.ApiName = apiName;
            row.LinkedAt = DateTime.UtcNow;
            row.LinkedByUserId = scope.UserId;
        }
        admin.SaveChanges();
    }

    /// <summary>Registers the chosen documents the API reports and the app lacks, each with the "Any" category.</summary>
    public List<string> Add(AddApiDocumentsModel model)
    {
        var app = FindApp(model.AppId);
        scope.Grants.EnsureCanEditRoles();
        ManagementTables.EnsureDocumentCatalog(admin);
        var wanted = model.Names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) this.ThrowException("Choose the documents to add");

        var report = admin.ApiDocumentReports.AsNoTracking().FirstOrDefault(r => r.ApiName == model.ApiName);
        if (report is null) this.ThrowException($"No API named {model.ApiName} has reported its documents");
        var reported = admin.ApiDocuments.AsNoTracking()
            .Where(d => d.ApiName == model.ApiName && d.LastReportedAt >= report!.ReportedAt)
            .Select(d => d.DocumentName)
            .ToList();
        var notReported = wanted.Where(w => !reported.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        if (notReported.Count > 0) this.ThrowException($"{model.ApiName} does not report {string.Join(", ", notReported)}");

        var existing = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == app.Id).Select(d => d.Name).ToList();
        var added = new List<string>();
        foreach (var name in wanted.Where(w => !existing.Contains(w, StringComparer.OrdinalIgnoreCase)))
        {
            // Spelled as the API names it: the authorization check compares the controller name.
            var exact = reported.First(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
            Db.Set<Document>().Add(new Document
            {
                Name = exact,
                Description = $"From {model.ApiName}",
                AppId = app.Id,
                DocumentCategories = [new DocumentCategory { Name = rna.Core.Base.Infrastructure.Model.Constants.Constant.Categories.Any, Description = "Everything in this document" }],
            });
            added.Add(exact);
        }
        if (added.Count == 0) return added;
        Db.SaveChanges();
        scope.ClearDocumentCache(app.Id);
        return added;
    }
}
