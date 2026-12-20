using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.Profile;

public class AppProfileSettingsModel
{
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    /// <summary>Keys of the sections the app hides; empty when it shows them all.</summary>
    public List<string> HiddenSections { get; set; } = [];
    public DateTime? UpdatedAt { get; set; }
}

public class SaveAppProfileSettingsModel
{
    public int AppId { get; set; }
    public List<string> HiddenSections { get; set; } = [];
}

/// <summary>
/// Which sections of My profile each app shows, set in Authorization → Settings. An app with no row shows them all,
/// as does every app while the table has not been created.
/// </summary>
public sealed class ProfileSettingsService(AdminScope scope, AuthorizationAdminContext admin)
{
    public const string Details = "details";
    public const string Photo = "photo";
    public const string Contact = "contact";
    public const string Security = "security";
    public const string Access = "access";
    public const string Activity = "activity";

    public static readonly string[] Sections = [Details, Photo, Contact, Security, Access, Activity];

    private DbContext Db => scope.Db;

    /// <summary>The sections the app shows, in page order.</summary>
    public List<string> Visible(int? appId)
    {
        if (appId is not { } id) return [.. Sections];
        var hidden = Hidden(ManagementTables.Read(() => admin.AppProfileSettings.AsNoTracking().FirstOrDefault(r => r.AppId == id), null));
        return Sections.Where(s => !hidden.Contains(s)).ToList();
    }

    public List<AppProfileSettingsModel> List()
    {
        var apps = scope.Apps().OrderBy(a => a.Name).Select(a => new { a.Id, a.Name }).ToList();
        var ids = apps.Select(a => a.Id).ToList();
        var rows = ManagementTables.Read(() => admin.AppProfileSettings.AsNoTracking().Where(r => ids.Contains(r.AppId)).ToList(), new List<AppProfileSettings>())
            .ToDictionary(r => r.AppId);
        return apps.Select(a => ToModel(a.Id, a.Name, rows.GetValueOrDefault(a.Id))).ToList();
    }

    public AppProfileSettingsModel Save(SaveAppProfileSettingsModel model)
    {
        var app = Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == model.AppId);
        if (app is null) this.ThrowException("The app could not be found");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == model.AppId)) this.ThrowException("You do not manage this app");

        var hidden = (model.HiddenSections ?? []).Select(s => s?.Trim().ToLowerInvariant() ?? "").Where(s => s != "").Distinct().ToList();
        var unknown = hidden.FirstOrDefault(s => !Sections.Contains(s));
        if (unknown is not null) this.ThrowException($"Unknown profile section: {unknown}");
        if (hidden.Count == Sections.Length) this.ThrowException("Keep at least one section on the profile page");

        if (!ManagementTables.Read(() => { _ = admin.AppProfileSettings.Any(); return true; }, false))
            admin.ThrowException("The profile settings table has not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");

        var row = admin.AppProfileSettings.FirstOrDefault(r => r.AppId == app!.Id);
        if (row is null) admin.AppProfileSettings.Add(row = new AppProfileSettings { AppId = app!.Id });
        row.HiddenSections = string.Join(',', Sections.Where(hidden.Contains));
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        admin.SaveChanges();
        return ToModel(app!.Id, app.Name, row);
    }

    private static HashSet<string> Hidden(AppProfileSettings? row) =>
        string.IsNullOrWhiteSpace(row?.HiddenSections) ? [] : row.HiddenSections.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

    private static AppProfileSettingsModel ToModel(int appId, string name, AppProfileSettings? row) => new()
    {
        AppId = appId,
        AppName = name,
        HiddenSections = Sections.Where(Hidden(row).Contains).ToList(),
        UpdatedAt = row?.UpdatedAt,
    };
}
