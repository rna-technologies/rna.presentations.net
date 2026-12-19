using System.Text.Json;
using System.Text.Json.Serialization;

namespace rna.Authorization.Application.Management.Grants;

/// <summary>
/// What an administrator may give to other people (an "admin rights" policy). Set on a role of the Authorization app
/// (everyone holding that role there gets it, in the groups of their access line) and, optionally, narrowed for one
/// person. Stored as JSON in GrantPolicies.Rules.
/// </summary>
public class GrantRules
{
    public GrantActions Actions { get; set; } = new();

    /// <summary>The apps they may give access to, each with its roles, departments and permission ceiling.</summary>
    public List<GrantApp> Apps { get; set; } = [];

    public GrantApp? App(int appId) => Apps.FirstOrDefault(a => a.AppId == appId);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(Normalized(), Json);

    public static GrantRules FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new GrantRules();
        try { return (JsonSerializer.Deserialize<GrantRules>(json, Json) ?? new GrantRules()).Normalized(); }
        catch (JsonException) { return new GrantRules(); }
    }

    /// <summary>Same rules without duplicates or empty lists that mean nothing.</summary>
    public GrantRules Normalized() => new()
    {
        Actions = Actions ?? new(),
        Apps = (Apps ?? []).Where(a => a.AppId > 0).GroupBy(a => a.AppId).Select(g => g.Aggregate(GrantApp.Union)).OrderBy(a => a.AppId).ToList(),
    };

    /// <summary>Everything either set allows (an admin holding two admin roles in the same group gets both).</summary>
    public static GrantRules Union(GrantRules a, GrantRules b) => new GrantRules
    {
        Actions = GrantActions.Union(a.Actions, b.Actions),
        Apps = a.Apps.Concat(b.Apps).ToList(),
    }.Normalized();

    /// <summary>Only what both allow (a role's rules narrowed for one person).</summary>
    public static GrantRules Intersect(GrantRules a, GrantRules b) => new GrantRules
    {
        Actions = GrantActions.Intersect(a.Actions, b.Actions),
        Apps = a.Apps.Select(x => b.App(x.AppId) is { } y ? GrantApp.Intersect(x, y) : null).OfType<GrantApp>().ToList(),
    }.Normalized();

    /// <summary>True when these rules give nothing that <paramref name="outer"/> does not (to hand out an admin role).</summary>
    public bool IsWithin(GrantRules outer, List<string>? why = null)
    {
        var ok = Actions.IsWithin(outer.Actions, why);
        foreach (var app in Apps)
        {
            if (outer.App(app.AppId) is not { } o) { why?.Add($"app {app.AppId}"); ok = false; continue; }
            ok &= app.IsWithin(o, why);
        }
        return ok;
    }
}

public class GrantActions
{
    /// <summary>Give people access (app, group, department and role).</summary>
    public bool GiveAccess { get; set; }
    /// <summary>Change the role on an access line.</summary>
    public bool ChangeRole { get; set; }
    /// <summary>Pause, resume and set end dates.</summary>
    public bool PauseAndEnd { get; set; }
    /// <summary>Remove access lines.</summary>
    public bool Remove { get; set; }
    /// <summary>Add people and edit their accounts: profile, password, sign-in on/off, unlock, offboard, delete.</summary>
    public bool ManageAccounts { get; set; }
    /// <summary>Give a person their own permissions on an access line (within the permission ceiling).</summary>
    public bool EditPermissions { get; set; }
    /// <summary>Make other people administrators, with admin roles whose rules fit inside their own.</summary>
    public bool MakeAdmins { get; set; }

    public static GrantActions Union(GrantActions a, GrantActions b) => new()
    {
        GiveAccess = a.GiveAccess || b.GiveAccess,
        ChangeRole = a.ChangeRole || b.ChangeRole,
        PauseAndEnd = a.PauseAndEnd || b.PauseAndEnd,
        Remove = a.Remove || b.Remove,
        ManageAccounts = a.ManageAccounts || b.ManageAccounts,
        EditPermissions = a.EditPermissions || b.EditPermissions,
        MakeAdmins = a.MakeAdmins || b.MakeAdmins,
    };

    public static GrantActions Intersect(GrantActions a, GrantActions b) => new()
    {
        GiveAccess = a.GiveAccess && b.GiveAccess,
        ChangeRole = a.ChangeRole && b.ChangeRole,
        PauseAndEnd = a.PauseAndEnd && b.PauseAndEnd,
        Remove = a.Remove && b.Remove,
        ManageAccounts = a.ManageAccounts && b.ManageAccounts,
        EditPermissions = a.EditPermissions && b.EditPermissions,
        MakeAdmins = a.MakeAdmins && b.MakeAdmins,
    };

    public bool IsWithin(GrantActions o, List<string>? why)
    {
        var missing = new List<string>();
        if (GiveAccess && !o.GiveAccess) missing.Add("give access");
        if (ChangeRole && !o.ChangeRole) missing.Add("change roles");
        if (PauseAndEnd && !o.PauseAndEnd) missing.Add("pause and end access");
        if (Remove && !o.Remove) missing.Add("remove access");
        if (ManageAccounts && !o.ManageAccounts) missing.Add("manage accounts");
        if (EditPermissions && !o.EditPermissions) missing.Add("give own permissions");
        if (MakeAdmins && !o.MakeAdmins) missing.Add("make admins");
        why?.AddRange(missing);
        return missing.Count == 0;
    }
}

public class GrantApp
{
    public int AppId { get; set; }

    /// <summary>Every role of the app; otherwise only <see cref="RoleIds"/>.</summary>
    public bool AllRoles { get; set; }
    public List<int> RoleIds { get; set; } = [];

    /// <summary>
    /// Every department; otherwise only departments with these names. Departments belong to a group, so the same
    /// department ("Accounts") is a different record in every group: names make one rule work in all their groups.
    /// </summary>
    public bool AllDepartments { get; set; } = true;
    public List<string> Departments { get; set; } = [];

    /// <summary>The most they may give as a person's own permissions in this app.</summary>
    public GrantCeiling Permissions { get; set; } = new();

    public bool AllowsRole(int roleId) => AllRoles || RoleIds.Contains(roleId);

    public bool AllowsDepartment(string? name) =>
        AllDepartments || (name is not null && Departments.Any(d => string.Equals(d.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)));

    public static GrantApp Union(GrantApp a, GrantApp b) => new()
    {
        AppId = a.AppId,
        AllRoles = a.AllRoles || b.AllRoles,
        RoleIds = a.AllRoles || b.AllRoles ? [] : a.RoleIds.Union(b.RoleIds).Order().ToList(),
        AllDepartments = a.AllDepartments || b.AllDepartments,
        Departments = a.AllDepartments || b.AllDepartments ? [] : Names(a.Departments.Concat(b.Departments)),
        Permissions = GrantCeiling.Union(a.Permissions ?? new(), b.Permissions ?? new()),
    };

    public static GrantApp Intersect(GrantApp a, GrantApp b) => new()
    {
        AppId = a.AppId,
        AllRoles = a.AllRoles && b.AllRoles,
        RoleIds = a.AllRoles ? b.RoleIds.ToList() : b.AllRoles ? a.RoleIds.ToList() : a.RoleIds.Intersect(b.RoleIds).ToList(),
        AllDepartments = a.AllDepartments && b.AllDepartments,
        Departments = a.AllDepartments ? b.Departments.ToList() : b.AllDepartments ? a.Departments.ToList()
            : a.Departments.Where(d => b.AllowsDepartment(d)).ToList(),
        Permissions = GrantCeiling.Intersect(a.Permissions ?? new(), b.Permissions ?? new()),
    };

    public bool IsWithin(GrantApp o, List<string>? why)
    {
        var ok = true;
        if (AllRoles ? !o.AllRoles : RoleIds.Any(r => !o.AllowsRole(r))) { why?.Add("roles"); ok = false; }
        if (AllDepartments ? !o.AllDepartments : Departments.Any(d => !o.AllowsDepartment(d))) { why?.Add("departments"); ok = false; }
        if (!(Permissions ?? new()).IsWithin(o.Permissions ?? new())) { why?.Add("permissions"); ok = false; }
        return ok;
    }

    private static List<string> Names(IEnumerable<string> names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
}

/// <summary>The most an admin may give as a person's own permissions in one app.</summary>
public class GrantCeiling
{
    /// <summary>Any document, any category, any action.</summary>
    public bool All { get; set; }

    /// <summary>Otherwise only these (none: they cannot give own permissions in this app).</summary>
    public List<GrantDocument> Documents { get; set; } = [];

    /// <summary>May this action on this document and category be switched on?</summary>
    public bool Allows(int documentId, int? categoryId, Crud action)
    {
        if (All) return true;
        return Documents.Any(d => d.DocumentId == documentId
            && (d.CategoryIds.Count == 0 || (categoryId is int c && d.CategoryIds.Contains(c)))
            && d.Has(action));
    }

    public static GrantCeiling Union(GrantCeiling a, GrantCeiling b) => a.All || b.All
        ? new GrantCeiling { All = true }
        : new GrantCeiling { Documents = a.Documents.Concat(b.Documents).ToList() };

    public static GrantCeiling Intersect(GrantCeiling a, GrantCeiling b)
    {
        if (a.All) return Copy(b);
        if (b.All) return Copy(a);
        var docs = new List<GrantDocument>();
        foreach (var x in a.Documents)
            foreach (var y in b.Documents.Where(y => y.DocumentId == x.DocumentId))
            {
                var categories = x.CategoryIds.Count == 0 ? y.CategoryIds.ToList()
                    : y.CategoryIds.Count == 0 ? x.CategoryIds.ToList()
                    : x.CategoryIds.Intersect(y.CategoryIds).ToList();
                if (x.CategoryIds.Count > 0 && y.CategoryIds.Count > 0 && categories.Count == 0) continue;
                var d = new GrantDocument
                {
                    DocumentId = x.DocumentId,
                    CategoryIds = categories,
                    Create = x.Create && y.Create,
                    Read = x.Read && y.Read,
                    Update = x.Update && y.Update,
                    Delete = x.Delete && y.Delete,
                };
                if (d.Create || d.Read || d.Update || d.Delete) docs.Add(d);
            }
        return new GrantCeiling { Documents = docs };
    }

    public bool IsWithin(GrantCeiling o)
    {
        if (o.All) return true;
        if (All) return false;
        foreach (var d in Documents)
            foreach (var action in d.Actions())
                foreach (var category in d.CategoryIds.Count == 0 ? [null] : d.CategoryIds.Select(c => (int?)c))
                    if (category is null
                        ? !o.Documents.Any(x => x.DocumentId == d.DocumentId && x.CategoryIds.Count == 0 && x.Has(action))
                        : !o.Allows(d.DocumentId, category, action))
                        return false;
        return true;
    }

    private static GrantCeiling Copy(GrantCeiling c) => new() { All = c.All, Documents = c.Documents.ToList() };
}

public enum Crud { Create, Read, Update, Delete }

public class GrantDocument
{
    public int DocumentId { get; set; }
    /// <summary>Empty: every category of the document.</summary>
    public List<int> CategoryIds { get; set; } = [];
    public bool Create { get; set; }
    public bool Read { get; set; }
    public bool Update { get; set; }
    public bool Delete { get; set; }

    public bool Has(Crud action) => action switch
    {
        Crud.Create => Create,
        Crud.Read => Read,
        Crud.Update => Update,
        _ => Delete,
    };

    public IEnumerable<Crud> Actions()
    {
        if (Create) yield return Crud.Create;
        if (Read) yield return Crud.Read;
        if (Update) yield return Crud.Update;
        if (Delete) yield return Crud.Delete;
    }
}
