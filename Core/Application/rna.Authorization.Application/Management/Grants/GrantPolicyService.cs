using rna.Authorization.Application.Management.Data;
using rna.Core.Infrastructure.Extensions.Authorization;

namespace rna.Authorization.Application.Management.Grants;

public class NamedId
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>Names for the ids in a set of rules, so the pages can show them.</summary>
public class GrantNames
{
    public Dictionary<int, string> Apps { get; set; } = [];
    public Dictionary<int, string> Roles { get; set; } = [];
    public Dictionary<int, string> Documents { get; set; } = [];
    public Dictionary<int, string> Categories { get; set; } = [];
}

public class RolePolicyModel
{
    public int RoleId { get; set; }
    public string RoleName { get; set; } = "";
    public bool HasPolicy { get; set; }
    public GrantRules Rules { get; set; } = new();
    public GrantNames Names { get; set; } = new();
    /// <summary>People holding the role in the Authorization app.</summary>
    public int Holders { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool CanEdit { get; set; }
    /// <summary>What happens to holders while there is no policy.</summary>
    public string Mode { get; set; } = "until-set";
    public int AuthAppId { get; set; }
    /// <summary>False for roles of other apps: admin rights are set on Authorization-app roles only.</summary>
    public bool Applies { get; set; } = true;
}

public class AdminLineModel
{
    public int ScopeClaimId { get; set; }
    public string? GroupName { get; set; }
    public string? RoleName { get; set; }
    public int RoleId { get; set; }
    public bool RoleHasPolicy { get; set; }
    /// <summary>Today's behaviour: the admin role has no policy.</summary>
    public bool Legacy { get; set; }
    public GrantRules? Rules { get; set; }
}

public class PersonRightsModel
{
    public string UserId { get; set; } = "";
    public string? FullName { get; set; }
    public bool IsPowerUser { get; set; }
    public List<AdminLineModel> Lines { get; set; } = [];
    /// <summary>Their own narrowing, or null.</summary>
    public GrantRules? Narrowing { get; set; }
    public GrantNames Names { get; set; } = new();
    public bool CanEditNarrowing { get; set; }
    public string? NarrowingProblem { get; set; }
    public string Mode { get; set; } = "until-set";
    public int AuthAppId { get; set; }
}

public class GrantCatalogDocument
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<NamedId> Categories { get; set; } = [];
}

/// <summary>What can go into a policy for one app.</summary>
public class GrantCatalogModel
{
    public int AppId { get; set; }
    public List<NamedId> Roles { get; set; } = [];
    public List<string> Departments { get; set; } = [];
    public List<GrantCatalogDocument> Documents { get; set; } = [];
    /// <summary>For the Authorization app: admin roles that have a policy (only those can be given by limited admins).</summary>
    public List<int> RolesWithPolicy { get; set; } = [];
}

public class SaveRolePolicyModel
{
    public int RoleId { get; set; }
    public GrantRules Rules { get; set; } = new();
}

public class SavePersonPolicyModel
{
    public string UserId { get; set; } = "";
    /// <summary>Null removes their narrowing.</summary>
    public GrantRules? Rules { get; set; }
}

/// <summary>Admin-rights policies: reading and saving them, and what the signed-in administrator may give.</summary>
public sealed class GrantPolicyService(AdminScope scope, AuthorizationAdminContext admin)
{
    private DbContext Db => scope.Db;
    private GrantService Grants => scope.Grants;

    private Role AdminRole(int roleId)
    {
        var role = Db.Set<Role>().AsNoTracking().FirstOrDefault(r => r.Id == roleId);
        if (role is null) this.ThrowException("The role could not be found");
        if (role!.AppId != Grants.AuthAppId) this.ThrowException("Admin rights are set on roles of the Authorization app.");
        return role;
    }

    public RolePolicyModel Role(int roleId)
    {
        var other = Db.Set<Role>().AsNoTracking().FirstOrDefault(r => r.Id == roleId);
        if (other is not null && other.AppId != Grants.AuthAppId)
            return new RolePolicyModel { RoleId = other.Id, RoleName = other.Name, Applies = false, AuthAppId = Grants.AuthAppId };
        var role = AdminRole(roleId);
        var row = ManagementTables.Read(() => admin.GrantPolicies.AsNoTracking().FirstOrDefault(p => p.RoleId == roleId), null);
        var rules = row is null ? new GrantRules() : GrantRules.FromJson(row.Rules);
        return new RolePolicyModel
        {
            RoleId = role.Id,
            RoleName = role.Name,
            HasPolicy = row is not null,
            Rules = rules,
            Names = Names(rules),
            Holders = Db.Set<ScopeClaim>().Where(c => c.AppId == Grants.AuthAppId && c.RoleClaim != null && c.RoleClaim.RoleId == roleId)
                .Select(c => c.UserId).Distinct().Count(),
            UpdatedAt = row?.UpdatedAt,
            CanEdit = scope.IsPowerUser,
            Mode = Grants.Strict ? "strict" : "until-set",
            AuthAppId = Grants.AuthAppId,
        };
    }

    public void SaveRole(SaveRolePolicyModel model)
    {
        if (!scope.IsPowerUser) this.ThrowException("Only power users set the admin rights of a role.");
        ManagementTables.EnsureGrantPolicies(admin);
        AdminRole(model.RoleId);
        var rules = Validate(model.Rules);
        var row = admin.GrantPolicies.FirstOrDefault(p => p.RoleId == model.RoleId);
        if (row is null) admin.GrantPolicies.Add(row = new GrantPolicy { RoleId = model.RoleId });
        row.Rules = rules.ToJson();
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedByUserId = scope.UserId;
        ManagementTables.Write(() => admin.SaveChanges(), () => this.ThrowException(ManagementTables.Missing));
    }

    /// <summary>Back to "no policy": today's behaviour (or nothing, in strict mode).</summary>
    public void RemoveRole(int roleId)
    {
        if (!scope.IsPowerUser) this.ThrowException("Only power users set the admin rights of a role.");
        ManagementTables.EnsureGrantPolicies(admin);
        var row = admin.GrantPolicies.FirstOrDefault(p => p.RoleId == roleId);
        if (row is null) return;
        admin.GrantPolicies.Remove(row);
        admin.SaveChanges();
    }

    public PersonRightsModel Person(string userId)
    {
        var user = scope.EnsureCanManageUser(userId);
        var power = scope.Identity.Configuration.VerifyIsPowerUser(user.Id);
        var lines = power ? [] : Grants.Lines(user.Id);
        var narrowing = Grants.PersonPolicy(user.Id);
        string? problem = null;
        try { Grants.EnsureCanSetPersonPolicy(user.Id); }
        catch (Exception ex) { problem = ex.InnerException?.Message ?? ex.Message; }

        var all = lines.Where(l => l.Rules is not null).Select(l => l.Rules!).ToList();
        if (narrowing is not null) all.Add(narrowing);
        return new PersonRightsModel
        {
            UserId = user.Id,
            FullName = user.FullName,
            IsPowerUser = power,
            Lines = lines.Select(l => new AdminLineModel
            {
                ScopeClaimId = l.ScopeClaimId,
                GroupName = l.GroupName,
                RoleName = l.RoleName,
                RoleId = l.RoleId,
                RoleHasPolicy = l.RoleHasPolicy,
                Legacy = l.Legacy,
                Rules = l.Rules,
            }).ToList(),
            Narrowing = narrowing,
            Names = Names(all.Count == 0 ? new GrantRules() : all.Aggregate(GrantRules.Union)),
            CanEditNarrowing = problem is null,
            NarrowingProblem = problem,
            Mode = Grants.Strict ? "strict" : "until-set",
            AuthAppId = Grants.AuthAppId,
        };
    }

    public void SavePerson(SavePersonPolicyModel model)
    {
        var user = scope.EnsureCanManageUser(model.UserId);
        Grants.EnsureCanSetPersonPolicy(user.Id);
        ManagementTables.EnsureGrantPolicies(admin);
        var row = admin.GrantPolicies.FirstOrDefault(p => p.UserId == user.Id);
        if (model.Rules is null)
        {
            if (row is not null) admin.GrantPolicies.Remove(row);
        }
        else
        {
            var rules = Validate(model.Rules);
            if (row is null) admin.GrantPolicies.Add(row = new GrantPolicy { UserId = user.Id });
            row.Rules = rules.ToJson();
            row.UpdatedAt = DateTime.UtcNow;
            row.UpdatedByUserId = scope.UserId;
        }
        admin.SaveChanges();
    }

    /// <summary>The signed-in administrator's own rights (Home, "what you can give").</summary>
    public PersonRightsModel Mine()
    {
        var lines = scope.IsPowerUser ? [] : Grants.MyLines;
        var all = lines.Where(l => l.Rules is not null).Select(l => l.Rules!).ToList();
        return new PersonRightsModel
        {
            UserId = scope.UserId,
            IsPowerUser = scope.IsPowerUser,
            Lines = lines.Select(l => new AdminLineModel
            {
                ScopeClaimId = l.ScopeClaimId,
                GroupName = l.GroupName,
                RoleName = l.RoleName,
                RoleId = l.RoleId,
                RoleHasPolicy = l.RoleHasPolicy,
                Legacy = l.Legacy,
                Rules = l.Rules,
            }).ToList(),
            Narrowing = scope.IsPowerUser ? null : Grants.PersonPolicy(scope.UserId),
            Names = Names(all.Count == 0 ? new GrantRules() : all.Aggregate(GrantRules.Union)),
            Mode = Grants.Strict ? "strict" : "until-set",
            AuthAppId = Grants.AuthAppId,
        };
    }

    /// <summary>Documents that let a role manage people's access or accounts: its holders are administrators.</summary>
    private static readonly string[] AdminDocuments = ["ScopeClaim", "User", "UserRole"];

    /// <summary>
    /// Admin roles (roles of the Authorization app that can open the access or user pages) with holders and no policy
    /// yet; power users are told on Home. Other roles of the app (when it is also a business app) are left out.
    /// </summary>
    public List<NamedId> AdminRolesWithoutPolicy()
    {
        if (!scope.IsPowerUser) return [];
        var withPolicy = Grants.RolePolicies.Keys.ToList();
        return Db.Set<Role>().AsNoTracking()
            .Where(r => r.AppId == Grants.AuthAppId && !withPolicy.Contains(r.Id)
                && Db.Set<RoleClaim>().Any(rc => rc.RoleId == r.Id && rc.ScopeClaim.IsAtive)
                && Db.Set<DocumentClaim>().Any(dc => dc.RoleId == r.Id && dc.IsActive && dc.Document != null && AdminDocuments.Contains(dc.Document.Name)))
            .OrderBy(r => r.Name)
            .Select(r => new NamedId { Id = r.Id, Name = r.Name })
            .ToList();
    }

    public List<NamedId> CatalogApps() =>
        Db.Set<App>().AsNoTracking().OrderBy(a => a.Name).Select(a => new NamedId { Id = a.Id, Name = a.Name }).ToList();

    public GrantCatalogModel Catalog(int appId) => new()
    {
        AppId = appId,
        Roles = Db.Set<Role>().AsNoTracking().Where(r => r.AppId == appId).OrderBy(r => r.Name)
            .Select(r => new NamedId { Id = r.Id, Name = r.Name }).ToList(),
        // Departments are per group: their names are what a policy keeps.
        Departments = Db.Set<Department>().AsNoTracking().Select(d => d.Name).Distinct().OrderBy(n => n).ToList(),
        Documents = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == appId).OrderBy(d => d.Name)
            .Select(d => new GrantCatalogDocument
            {
                Id = d.Id,
                Name = d.Name,
                Categories = d.DocumentCategories.OrderBy(c => c.Name).Select(c => new NamedId { Id = c.Id, Name = c.Name }).ToList(),
            }).ToList(),
        RolesWithPolicy = appId == Grants.AuthAppId ? Grants.RolePolicies.Keys.ToList() : [],
    };

    /// <summary>Drops ids that do not exist or do not belong together (a role of another app, a category of another document).</summary>
    private GrantRules Validate(GrantRules? rules)
    {
        var clean = (rules ?? new GrantRules()).Normalized();
        var appIds = clean.Apps.Select(a => a.AppId).ToList();
        var apps = Db.Set<App>().AsNoTracking().Where(a => appIds.Contains(a.Id)).Select(a => a.Id).ToHashSet();
        clean.Apps = clean.Apps.Where(a => apps.Contains(a.AppId)).ToList();
        foreach (var app in clean.Apps)
        {
            var roles = Db.Set<Role>().AsNoTracking().Where(r => r.AppId == app.AppId).Select(r => r.Id).ToHashSet();
            app.RoleIds = app.AllRoles ? [] : app.RoleIds.Where(roles.Contains).Distinct().ToList();
            app.Departments = app.AllDepartments ? [] : app.Departments.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            app.Permissions ??= new GrantCeiling();
            if (app.Permissions.All) app.Permissions.Documents = [];
            else
            {
                var docs = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == app.AppId)
                    .Select(d => new { d.Id, Categories = d.DocumentCategories.Select(c => c.Id).ToList() }).ToList();
                app.Permissions.Documents = app.Permissions.Documents
                    .Where(d => docs.Any(x => x.Id == d.DocumentId) && (d.Create || d.Read || d.Update || d.Delete))
                    .Select(d =>
                    {
                        var allowed = docs.First(x => x.Id == d.DocumentId).Categories;
                        d.CategoryIds = d.CategoryIds.Where(allowed.Contains).Distinct().ToList();
                        return d;
                    })
                    .GroupBy(d => d.DocumentId).Select(g => g.First()).ToList();
            }
        }
        return clean;
    }

    public GrantNames Names(GrantRules rules)
    {
        var appIds = rules.Apps.Select(a => a.AppId).ToList();
        var roleIds = rules.Apps.SelectMany(a => a.RoleIds).ToList();
        var docIds = rules.Apps.SelectMany(a => a.Permissions?.Documents ?? []).Select(d => d.DocumentId).ToList();
        var catIds = rules.Apps.SelectMany(a => a.Permissions?.Documents ?? []).SelectMany(d => d.CategoryIds).ToList();
        return new GrantNames
        {
            Apps = Db.Set<App>().AsNoTracking().Where(a => appIds.Contains(a.Id)).ToDictionary(a => a.Id, a => a.Name),
            Roles = Db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name),
            Documents = Db.Set<Document>().AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionary(d => d.Id, d => d.Name),
            Categories = Db.Set<DocumentCategory>().AsNoTracking().Where(c => catIds.Contains(c.Id)).ToDictionary(c => c.Id, c => c.Name),
        };
    }

    // Pickers (Give access) --------------------------------------------------------------------------------------------

    /// <summary>The pickers follow today's code unless a policy limits the administrator somewhere.</summary>
    public bool PickersLimited => !scope.IsPowerUser && (Grants.MyLines.Any(l => !l.Legacy) || Grants.PersonPolicy(scope.UserId) is not null);

    public IQueryable<App> PickerApps() => scope.Apps();

    public IQueryable<Group> PickerGroups(int appId)
    {
        var ids = scope.GroupIds(appId) ?? [];
        return Db.Set<Group>().AsNoTracking().Where(g => ids.Contains(g.Id));
    }

    /// <summary>
    /// Departments of the group (and its parent and child groups, as for power users), within the policy.
    /// Null: today's rule applies (the existing picker).
    /// </summary>
    public List<Department>? PickerDepartments(int appId, int groupId)
    {
        var rights = Grants.For(groupId);
        if (rights.Mode is RightsMode.Legacy) return null;
        if (rights.Mode is RightsMode.None) return [];
        var related = scope.Identity.GetParentGroups(groupId).Select(g => g.Id).ToList()
            .Concat(scope.Identity.GetChildrenGroups(groupId).Select(g => g.Id).ToList()).Append(groupId).Distinct().ToList();
        var departments = Db.Set<Department>().AsNoTracking().Where(d => related.Contains(d.GroupId)).ToList();
        if (rights.Mode == RightsMode.Power) return departments;
        var app = rights.Rules!.App(appId);
        return app is null ? [] : departments.Where(d => app.AllowsDepartment(d.Name)).ToList();
    }

    /// <summary>Roles they may give in the app (and group, when known).</summary>
    public IQueryable<Role> PickerRoles(int appId, int? groupId)
    {
        var roles = Db.Set<Role>().AsNoTracking().Where(r => r.AppId == appId);
        if (scope.IsPowerUser) return roles;
        GrantRules? rules;
        if (groupId is int g)
        {
            var rights = Grants.For(g);
            if (rights.Mode == RightsMode.Legacy) return roles;
            rules = rights.Rules;
        }
        else
        {
            if (Grants.MyLines.Any(l => l.Legacy)) return roles;
            rules = Grants.AllGovernedRules();
        }
        var app = rules?.App(appId);
        if (app is null) return roles.Where(r => false);
        var ids = app.AllRoles ? roles.Select(r => r.Id).ToList() : app.RoleIds;
        if (appId == Grants.AuthAppId)
        {
            // Admin roles: only those whose policy fits inside theirs.
            ids = ids.Where(id => Grants.RolePolicies.TryGetValue(id, out var p) && p.IsWithin(rules!)).ToList();
        }
        return roles.Where(r => ids.Contains(r.Id));
    }
}
