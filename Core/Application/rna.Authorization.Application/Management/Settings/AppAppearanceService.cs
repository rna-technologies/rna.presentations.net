using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management.Settings;

/// <summary>An app's look as the apps read it, and as Settings edits it. Null values keep the default.</summary>
public class AppAppearanceModel
{
    public int AppId { get; set; }
    public string AppName { get; set; } = "";
    /// <summary>False when the app has no look of its own yet: the apps keep today's behaviour (each person chooses).</summary>
    public bool IsSet { get; set; }
    public string? Mode { get; set; }
    public string? Accent { get; set; }
    public string? Background { get; set; }
    public string? Corners { get; set; }
    public string? Density { get; set; }
    public string? Motion { get; set; }
    public string? DisplayName { get; set; }
    public string? Tagline { get; set; }
    public string? LogoUrl { get; set; }
    public bool AllowInApp { get; set; }
    /// <summary>The apps show the theme buttons (Appearance, light/dark). Off by default: everyone sees the app's look.</summary>
    public bool ShowThemeButtons { get; set; }
    /// <summary>The page design: "elegant" (default) or "classic".</summary>
    public string LayoutDesign { get; set; } = AppAppearanceService.DefaultLayoutDesign;
    /// <summary>Where the design applies: "app" (the entire app, default) or "scope" (only the app, group and department lists; the rest of the app stays Classic).</summary>
    public string LayoutScope { get; set; } = AppAppearanceService.DefaultLayoutScope;
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>The page design and where it applies (Authorization → Settings → Appearance).</summary>
public class AppLayoutModel
{
    public string? Design { get; set; }
    public string? Scope { get; set; }
}

public class SaveAppAppearanceModel
{
    public int AppId { get; set; }
    public string? Mode { get; set; }
    public string? Accent { get; set; }
    public string? Background { get; set; }
    public string? Corners { get; set; }
    public string? Density { get; set; }
    public string? Motion { get; set; }
    public string? DisplayName { get; set; }
    public string? Tagline { get; set; }
    public string? LogoUrl { get; set; }
    /// <summary>Ignored when saved from inside the app.</summary>
    public bool AllowInApp { get; set; }
    /// <summary>Show the theme buttons in the app; null keeps it as it is. Ignored when saved from inside the app.</summary>
    public bool? ShowThemeButtons { get; set; }
}

/// <summary>
/// Each app's look: set in Authorization → Settings, read by every app when it starts (anonymously, so the sign-in
/// page has it too), and, where Authorization allows it, changed from the app's own Settings by people whose role
/// has the AppTheme document.
/// </summary>
public sealed class AppAppearanceService(AdminScope scope, AuthorizationAdminContext admin)
{
    /// <summary>The document that lets people change their app's look from inside the app.</summary>
    public const string InAppDocument = "AppTheme";

    public const string DefaultLayoutDesign = "elegant";
    public const string DefaultLayoutScope = "app";
    private static readonly string[] LayoutDesigns = ["elegant", "classic"];
    private static readonly string[] LayoutScopes = ["app", "scope"];

    private static readonly string[] Modes = ["light", "dark", "system"];
    private static readonly string[] Accents = ["auto", "royal", "ocean", "teal", "emerald", "violet", "rose", "amber", "graphite", "sky", "forest", "lime", "plum", "magenta", "crimson", "coral", "cocoa"];
    private static readonly string[] Backgrounds = ["aurora", "mesh", "grid", "dots", "plain", "spotlight", "sunrise", "horizon", "diagonal", "blueprint"];
    private static readonly string[] CornerOptions = ["sharp", "soft", "rounded"];
    private static readonly string[] Densities = ["comfortable", "compact"];
    private static readonly string[] Motions = ["full", "reduced"];

    private DbContext Db => scope.Db;

    // Read by every app ---------------------------------------------------------------------------------------

    /// <summary>The look of the app with this name; IsSet false when it has none (or the table is not there yet).</summary>
    public AppAppearanceModel ForApp(string? appName)
    {
        var app = string.IsNullOrWhiteSpace(appName) ? null : Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Name == appName);
        if (app is null) return new AppAppearanceModel { AppName = appName ?? "" };
        return ToModel(app, Row(app.Id));
    }

    // Authorization → Settings ------------------------------------------------------------------------------

    /// <summary>The apps the administrator manages, with their look.</summary>
    public List<AppAppearanceModel> List()
    {
        var apps = scope.Apps().OrderBy(a => a.Name).ToList();
        var ids = apps.Select(a => a.Id).ToList();
        var rows = ManagementTables.Read(() => admin.AppAppearances.AsNoTracking().Where(r => ids.Contains(r.AppId)).ToList(), new List<AppAppearance>())
            .ToDictionary(r => r.AppId);
        return apps.Select(a => ToModel(a, rows.GetValueOrDefault(a.Id))).ToList();
    }

    public AppAppearanceModel Get(int appId)
    {
        var app = ManagedApp(appId);
        return ToModel(app, Row(app.Id));
    }

    public AppAppearanceModel Save(SaveAppAppearanceModel model)
    {
        var app = ManagedApp(model.AppId);
        var row = Upsert(app, model);
        row.AllowInApp = model.AllowInApp;
        if (model.ShowThemeButtons is { } show) row.ShowThemeButtons = show;
        admin.SaveChanges();
        if (model.AllowInApp) EnsureInAppDocument(app);
        return ToModel(app, row);
    }

    /// <summary>Back to the default look. Whether the theme buttons show is kept.</summary>
    public void Reset(int appId)
    {
        var app = ManagedApp(appId);
        EnsureTable();
        var row = admin.AppAppearances.FirstOrDefault(r => r.AppId == app.Id);
        if (row is null) return;
        if (KeepsSwitches(row))
        {
            row.HasLook = false;
            row.Mode = row.Accent = row.Background = row.Corners = row.Density = row.Motion = null;
            row.DisplayName = row.Tagline = row.LogoUrl = null;
            row.AllowInApp = false;
            row.UpdatedAt = DateTime.UtcNow;
            row.UpdatedByUserId = scope.UserId;
        }
        else admin.AppAppearances.Remove(row);
        admin.SaveChanges();
    }

    /// <summary>Shows or hides the theme buttons in the app; its look is left as it is.</summary>
    public AppAppearanceModel SetThemeButtons(int appId, bool show)
    {
        var app = ManagedApp(appId);
        EnsureTable();
        var row = admin.AppAppearances.FirstOrDefault(r => r.AppId == app.Id);
        if (row is null)
        {
            if (!show) return ToModel(app, null);
            admin.AppAppearances.Add(row = new AppAppearance { AppId = app.Id, HasLook = false });
        }
        row.ShowThemeButtons = show;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        if (!row.HasLook && !KeepsSwitches(row))
        {
            admin.AppAppearances.Remove(row);
            admin.SaveChanges();
            return ToModel(app, null);
        }
        admin.SaveChanges();
        return ToModel(app, row);
    }

    /// <summary>The page design (Elegant or Classic) and where it applies; the look is left as it is.</summary>
    public AppAppearanceModel SetLayout(int appId, AppLayoutModel model)
    {
        var app = ManagedApp(appId);
        var design = Pick(model?.Design, LayoutDesigns, "design") ?? DefaultLayoutDesign;
        var where = Pick(model?.Scope, LayoutScopes, "place for the design") ?? DefaultLayoutScope;
        EnsureTable();
        var row = admin.AppAppearances.FirstOrDefault(r => r.AppId == app.Id);
        var isDefault = design == DefaultLayoutDesign && where == DefaultLayoutScope;
        if (row is null)
        {
            if (isDefault) return ToModel(app, null);
            admin.AppAppearances.Add(row = new AppAppearance { AppId = app.Id, HasLook = false });
        }
        // Defaults are stored as null, so rows from before keep meaning "Elegant, entire app".
        row.LayoutDesign = design == DefaultLayoutDesign ? null : design;
        row.LayoutScope = where == DefaultLayoutScope ? null : where;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        if (!row.HasLook && !KeepsSwitches(row))
        {
            admin.AppAppearances.Remove(row);
            admin.SaveChanges();
            return ToModel(app, null);
        }
        admin.SaveChanges();
        return ToModel(app, row);
    }

    /// <summary>A row without a look of its own is kept while it holds a switch: the theme buttons or a layout other than the default.</summary>
    private static bool KeepsSwitches(AppAppearance row) => row.ShowThemeButtons || row.LayoutDesign is not null || row.LayoutScope is not null;

    // The app's own Settings (AppTheme document) ------------------------------------------------------------

    public AppAppearanceModel Mine()
    {
        var app = SignedInApp();
        return ToModel(app, Row(app.Id));
    }

    public AppAppearanceModel SaveMine(SaveAppAppearanceModel model)
    {
        var app = SignedInApp();
        var current = Row(app.Id);
        if (current?.AllowInApp != true) this.ThrowException($"{app.Name} cannot change its own look. Ask an administrator to allow it in Authorization → Settings.");
        var row = Upsert(app, model);
        admin.SaveChanges();
        return ToModel(app, row);
    }

    // ------------------------------------------------------------------------------------------------------

    private App ManagedApp(int appId)
    {
        var app = Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == appId);
        if (app is null) this.ThrowException("The app could not be found");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == appId)) this.ThrowException("You do not manage this app");
        return app!;
    }

    private App SignedInApp()
    {
        var appId = scope.SelectedAppId;
        var app = appId is null ? null : Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == appId);
        if (app is null) this.ThrowException("Sign in to an app first");
        return app!;
    }

    private AppAppearance? Row(int appId)
        => ManagementTables.Read(() => admin.AppAppearances.AsNoTracking().FirstOrDefault(r => r.AppId == appId), null);

    private void EnsureTable()
    {
        if (!ManagementTables.Read(() => { _ = admin.AppAppearances.Any(); return true; }, false))
            admin.ThrowException("The app appearance table has not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");
    }

    private AppAppearance Upsert(App app, SaveAppAppearanceModel model)
    {
        EnsureTable();
        var row = admin.AppAppearances.FirstOrDefault(r => r.AppId == app.Id);
        if (row is null) admin.AppAppearances.Add(row = new AppAppearance { AppId = app.Id });
        row.Mode = Pick(model.Mode, Modes, "mode");
        row.Accent = Pick(model.Accent, Accents, "accent");
        row.Background = Pick(model.Background, Backgrounds, "background");
        row.Corners = Pick(model.Corners, CornerOptions, "corners");
        row.Density = Pick(model.Density, Densities, "density");
        row.Motion = Pick(model.Motion, Motions, "motion");
        row.DisplayName = Text(model.DisplayName, 100, "display name");
        row.Tagline = Text(model.Tagline, 200, "tagline");
        row.LogoUrl = Logo(model.LogoUrl);
        row.HasLook = true;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        return row;
    }

    /// <summary>Adds the AppTheme document (with the "Any" category) to the app, so roles can be given it.</summary>
    private void EnsureInAppDocument(App app)
    {
        if (Db.Set<Document>().Any(d => d.AppId == app.Id && d.Name == InAppDocument)) return;
        Db.Set<Document>().Add(new Document
        {
            Name = InAppDocument,
            Description = "Change this app's look from its Settings",
            AppId = app.Id,
            DocumentCategories = [new DocumentCategory { Name = rna.Core.Base.Infrastructure.Model.Constants.Constant.Categories.Any, Description = "Everything in this document" }],
        });
        Db.SaveChanges();
        scope.ClearDocumentCache(app.Id);
    }

    private string? Pick(string? value, string[] allowed, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToLowerInvariant();
        if (!allowed.Contains(v)) this.ThrowException($"Unknown {what}: {value}");
        return v;
    }

    private string? Text(string? value, int max, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.Length > max) this.ThrowException($"The {what} can be at most {max} characters");
        return v;
    }

    /// <summary>A web address (https, http) or a path on the site; nothing that could run script.</summary>
    private string? Logo(string? value)
    {
        var v = Text(value, 1000, "logo address");
        if (v is null) return null;
        var ok = v.StartsWith('/') && !v.StartsWith("//")
            || Uri.TryCreate(v, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        if (!ok) this.ThrowException("The logo must be a web address (https://…) or a path on the site (/assets/…)");
        return v;
    }

    private static AppAppearanceModel ToModel(App app, AppAppearance? row) => new()
    {
        AppId = app.Id,
        AppName = app.Name,
        IsSet = row is { HasLook: true },
        Mode = row?.Mode,
        Accent = row?.Accent,
        Background = row?.Background,
        Corners = row?.Corners,
        Density = row?.Density,
        Motion = row?.Motion,
        DisplayName = row?.DisplayName,
        Tagline = row?.Tagline,
        LogoUrl = row?.LogoUrl,
        AllowInApp = row?.AllowInApp ?? false,
        ShowThemeButtons = row?.ShowThemeButtons ?? false,
        LayoutDesign = row?.LayoutDesign ?? DefaultLayoutDesign,
        LayoutScope = row?.LayoutScope ?? DefaultLayoutScope,
        UpdatedAt = row?.UpdatedAt,
    };
}
