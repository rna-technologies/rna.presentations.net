using Microsoft.Extensions.Options;
using rna.Authorization.Application.Management.Data;
using rna.Core.Identity.Infrastructure.Services;
using rna.Core.Infrastructure.Extensions.Authorization;

namespace rna.Authorization.Application.Management.Grants;

/// <summary>How the signed-in administrator's rights are decided for one group.</summary>
public enum RightsMode
{
    /// <summary>A power user: everything.</summary>
    Power,
    /// <summary>An admin role with no admin-rights policy yet ("until-set"): today's behaviour, today's checks.</summary>
    Legacy,
    /// <summary>Limited by the admin-rights policies of their admin roles (and their own narrowing).</summary>
    Governed,
    /// <summary>No admin role covers the group.</summary>
    None,
}

public sealed record Rights(RightsMode Mode, GrantRules? Rules);

/// <summary>One of an administrator's access lines to the Authorization app, with what it lets them give.</summary>
public sealed class AdminLine
{
    public int ScopeClaimId { get; init; }
    public int GroupId { get; init; }
    public string? GroupName { get; init; }
    public int RoleId { get; init; }
    public string? RoleName { get; init; }
    /// <summary>The group of the line and every group under it.</summary>
    public HashSet<int> Groups { get; init; } = [];
    /// <summary>True when the admin role has no policy and today's behaviour applies.</summary>
    public bool Legacy { get; init; }
    public bool RoleHasPolicy { get; init; }
    /// <summary>What the line lets them give (null when <see cref="Legacy"/>).</summary>
    public GrantRules? Rules { get; init; }
}

/// <summary>
/// Admin rights ("delegated administration"). Where an administrator acts comes from their access lines to the
/// Authorization app: the group of each line and the groups under it. What they may give there comes from the
/// admin-rights policy of the line's role, narrowed by their own policy if one is set. Every change of access, account
/// or permission is checked here on the server; the pickers only offer what passes.
/// Roles of the Authorization app without a policy keep today's behaviour unless AdminRightsMode is "strict".
/// </summary>
public sealed class GrantService(IIdentityService identity, AuthorizationAdminContext admin, IOptions<ManagementSettings> options)
{
    private readonly ManagementSettings settings = options.Value;
    private bool? isPowerUser;
    private int? authAppId;
    private List<AdminLine>? myLines;
    private Dictionary<int, GrantRules>? rolePolicies;
    private readonly Dictionary<string, GrantRules?> personPolicies = [];

    public DbContext Db => identity.DbContext();
    public string UserId => identity.LoggedUserId;
    public bool IsPowerUser => isPowerUser ??= identity.Configuration.VerifyIsPowerUser(UserId);
    public bool Strict => string.Equals(settings.AdminRightsMode, "strict", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Authorization app: admin roles are its roles.</summary>
    /// <summary>
    /// The app this Authorization front end signs in as: the app named in AuthorizationAppName, else the one marked
    /// ForAuthorization, else the app of the request.
    /// </summary>
    public int AuthAppId => authAppId ??= Db.Set<App>().AsNoTracking()
        .Where(a => a.Name == settings.AuthorizationAppName).Select(a => (int?)a.Id).FirstOrDefault()
        ?? Db.Set<App>().AsNoTracking().Where(a => a.ForAuthorization).OrderBy(a => a.Id).Select(a => (int?)a.Id).FirstOrDefault()
        ?? identity.SelectedAppId ?? 0;

    // Policies -------------------------------------------------------------------------------------------------------

    /// <summary>Admin-rights policies of Authorization-app roles (empty until the table exists).</summary>
    public Dictionary<int, GrantRules> RolePolicies => rolePolicies ??= ManagementTables.Read(
        () => admin.GrantPolicies.AsNoTracking().Where(p => p.RoleId != null).ToList()
            .ToDictionary(p => p.RoleId!.Value, p => GrantRules.FromJson(p.Rules)),
        new Dictionary<int, GrantRules>());

    /// <summary>A person's own narrowing, or null.</summary>
    public GrantRules? PersonPolicy(string userId)
    {
        if (personPolicies.TryGetValue(userId, out var known)) return known;
        var json = ManagementTables.Read(() => admin.GrantPolicies.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Rules).FirstOrDefault(), null);
        return personPolicies[userId] = json is null ? null : GrantRules.FromJson(json);
    }

    /// <summary>A person's access lines to the Authorization app, each with what it lets them give.</summary>
    public List<AdminLine> Lines(string userId)
    {
        var person = PersonPolicy(userId);
        var raw = Db.Set<ScopeClaim>().AsNoTracking()
            .Where(c => c.UserId == userId && c.AppId == AuthAppId && c.IsAtive
                && c.RoleClaim != null && c.RoleClaim.IsActive && c.RoleClaim.RoleId != null)
            .Select(c => new { c.Id, c.GroupId, GroupName = c.Group.Name, RoleId = c.RoleClaim.RoleId!.Value, RoleName = c.RoleClaim.Role.Name })
            .ToList();

        var lines = new List<AdminLine>();
        foreach (var r in raw)
        {
            var hasPolicy = RolePolicies.TryGetValue(r.RoleId, out var policy);
            GrantRules? rules = null;
            var legacy = false;
            if (hasPolicy) rules = person is null ? policy : GrantRules.Intersect(policy!, person);
            else if (person is not null) rules = person;          // their own policy replaces "today's behaviour"
            else if (Strict) rules = new GrantRules();            // nothing until a policy is set
            else legacy = true;

            lines.Add(new AdminLine
            {
                ScopeClaimId = r.Id,
                GroupId = r.GroupId,
                GroupName = r.GroupName,
                RoleId = r.RoleId,
                RoleName = r.RoleName,
                Groups = identity.GetChildrenGroups(r.GroupId, includeParent: true).Select(g => g.Id).ToHashSet(),
                Legacy = legacy,
                RoleHasPolicy = hasPolicy,
                Rules = rules,
            });
        }
        return lines;
    }

    public List<AdminLine> MyLines => myLines ??= IsPowerUser ? [] : Lines(UserId);

    /// <summary>
    /// Today's behaviour applies somewhere: an admin role without a policy, or no admin line and no policy at all
    /// (then the existing checks decide, as before).
    /// </summary>
    public bool LegacyAnywhere => !IsPowerUser && (MyLines.Any(l => l.Legacy) || (MyLines.Count == 0 && PersonPolicy(UserId) is null));

    /// <summary>Every one of their admin lines is limited by a policy.</summary>
    public bool FullyGoverned => !IsPowerUser && !LegacyAnywhere;

    /// <summary>The rights of the signed-in administrator in one group.</summary>
    public Rights For(int groupId)
    {
        if (IsPowerUser) return new(RightsMode.Power, null);
        var covering = MyLines.Where(l => l.Groups.Contains(groupId)).ToList();
        if (covering.Any(l => l.Legacy)) return new(RightsMode.Legacy, null);
        if (covering.Count > 0) return new(RightsMode.Governed, covering.Select(l => l.Rules!).Aggregate(GrantRules.Union));
        if (LegacyAnywhere) return new(RightsMode.Legacy, null);
        return new(RightsMode.None, null);
    }

    /// <summary>Groups where their policies cover the app (the groups of those lines and the groups under them).</summary>
    public HashSet<int> GovernedGroups(int appId) =>
        MyLines.Where(l => !l.Legacy && l.Rules!.App(appId) is not null).SelectMany(l => l.Groups).ToHashSet();

    /// <summary>Apps their policies cover.</summary>
    public HashSet<int> GovernedApps() =>
        MyLines.Where(l => !l.Legacy).SelectMany(l => l.Rules!.Apps.Select(a => a.AppId)).ToHashSet();

    /// <summary>Everything their policies allow in any group (for "what can I give" and the role picker without a group).</summary>
    public GrantRules? AllGovernedRules()
    {
        var rules = MyLines.Where(l => !l.Legacy).Select(l => l.Rules!).ToList();
        return rules.Count == 0 ? null : rules.Aggregate(GrantRules.Union);
    }

    // Checks ---------------------------------------------------------------------------------------------------------

    /// <summary>Why the action may not be done on this app and group (null: it may).</summary>
    private string? Problem(int appId, int groupId, Func<GrantActions, bool> action, string what, out Rights rights)
    {
        rights = For(groupId);
        if (rights.Mode == RightsMode.None) return $"You do not manage {GroupName(groupId)}. Your admin rights cover other groups.";
        if (rights.Mode != RightsMode.Governed) return null;
        var rules = rights.Rules!;
        if (!action(rules.Actions)) return $"Your admin rights do not let you {what}.";
        if (rules.App(appId) is null) return $"Your admin rights do not cover {AppName(appId)}.";
        if (appId == AuthAppId && !rules.Actions.MakeAdmins) return "Your admin rights do not let you manage administrators.";
        return null;
    }

    /// <summary>Why a line with this department and role may not be given (null: it may).</summary>
    private string? LineProblem(GrantRules rules, int appId, int departmentId, int? roleId)
    {
        var app = rules.App(appId)!;
        var department = Db.Set<Department>().AsNoTracking().Where(d => d.Id == departmentId).Select(d => d.Name).FirstOrDefault();
        if (!app.AllowsDepartment(department)) return $"Your admin rights do not cover the {department ?? "selected"} department.";
        if (roleId is not int id) return null;
        if (!app.AllowsRole(id)) return $"Your admin rights do not let you give the {RoleName(id)} role.";
        if (appId == AuthAppId) return AdminRoleProblem(id, rules);
        return null;
    }

    /// <summary>An admin role may be given only when its policy gives nothing the giver's rights do not.</summary>
    private string? AdminRoleProblem(int roleId, GrantRules mine)
    {
        if (!RolePolicies.TryGetValue(roleId, out var theirs))
            return $"The {RoleName(roleId)} admin role has no admin-rights policy yet. Only a power user can give it.";
        var why = new List<string>();
        return theirs.IsWithin(mine, why) ? null
            : $"The {RoleName(roleId)} admin role can do more than you can ({string.Join(", ", why.Distinct())}), so you cannot give it.";
    }

    /// <summary>Why access with this app, group, department and role may not be given (null: it may).</summary>
    public string? GiveProblem(int appId, int groupId, int departmentId, int? roleId)
    {
        var problem = Problem(appId, groupId, a => a.GiveAccess, "give access", out var rights);
        if (problem is not null || rights.Mode != RightsMode.Governed) return problem;
        return LineProblem(rights.Rules!, appId, departmentId, roleId);
    }

    public void EnsureCanGive(int appId, int groupId, int departmentId, int? roleId) => Throw(GiveProblem(appId, groupId, departmentId, roleId));

    private sealed record LineFacts(int Id, int AppId, int GroupId, int DepartmentId, int? RoleId, int? RoleClaimId, bool ApplyCustom);

    private LineFacts Facts(int scopeClaimId)
    {
        var line = Db.Set<ScopeClaim>().AsNoTracking().Where(c => c.Id == scopeClaimId)
            .Select(c => new LineFacts(c.Id, c.AppId, c.GroupId, c.DepartmentId,
                c.RoleClaim == null ? null : c.RoleClaim.RoleId,
                c.RoleClaim == null ? null : (int?)c.RoleClaim.Id,
                c.RoleClaim != null && c.RoleClaim.ApplyCustomClaims))
            .FirstOrDefault();
        if (line is null) this.ThrowException("The access line could not be found");
        return line!;
    }

    /// <summary>Acting on an existing line: allowed only on lines they could have given (its department and role).</summary>
    private string? ExistingProblem(int scopeClaimId, Func<GrantActions, bool> action, string what)
    {
        var line = Facts(scopeClaimId);
        var problem = Problem(line.AppId, line.GroupId, action, what, out var rights);
        if (problem is not null || rights.Mode != RightsMode.Governed) return problem;
        return LineProblem(rights.Rules!, line.AppId, line.DepartmentId, line.RoleId);
    }

    public string? ChangeRoleProblem(int scopeClaimId, int newRoleId)
    {
        var line = Facts(scopeClaimId);
        var problem = ExistingProblem(scopeClaimId, a => a.ChangeRole, "change roles");
        if (problem is null && For(line.GroupId) is { Mode: RightsMode.Governed, Rules: { } rules })
            problem = LineProblem(rules, line.AppId, line.DepartmentId, newRoleId);
        return problem;
    }

    public void EnsureCanChangeRole(int scopeClaimId, int newRoleId) => Throw(ChangeRoleProblem(scopeClaimId, newRoleId));

    public string? PauseProblem(int scopeClaimId) => ExistingProblem(scopeClaimId, a => a.PauseAndEnd, "pause or end access");

    public void EnsureCanPause(IEnumerable<int> scopeClaimIds)
    {
        foreach (var id in scopeClaimIds.Distinct()) Throw(ExistingProblem(id, a => a.PauseAndEnd, "pause or end access"));
    }

    public void EnsureCanRemove(int scopeClaimId) => Throw(ExistingProblem(scopeClaimId, a => a.Remove, "remove access"));

    public void EnsureCanEditPermissions(int scopeClaimId) => Throw(ExistingProblem(scopeClaimId, a => a.EditPermissions, "give people their own permissions"));

    /// <summary>The permission ceiling for a line, or null when there is none (power user, today's behaviour).</summary>
    public GrantCeiling? CeilingFor(int scopeClaimId)
    {
        var line = Facts(scopeClaimId);
        var rights = For(line.GroupId);
        return rights.Mode == RightsMode.Governed ? rights.Rules!.App(line.AppId)?.Permissions ?? new GrantCeiling() : null;
    }

    /// <summary>Accounts: profile, password, sign-in on or off, unlock, offboard, delete.</summary>
    public void EnsureCanManageAccount(string? userId)
    {
        if (IsPowerUser || string.IsNullOrWhiteSpace(userId)) return;
        if (identity.Configuration.VerifyIsPowerUser(userId)) this.ThrowException("Only a power user can change a power user's account.");
        if (LegacyAnywhere) return;
        if (!MyLines.Any(l => l.Rules!.Actions.ManageAccounts)) this.ThrowException("Your admin rights do not let you manage people's accounts.");
        var isAdmin = Db.Set<ScopeClaim>().Any(c => c.UserId == userId && c.AppId == AuthAppId && c.IsAtive);
        if (isAdmin && userId != UserId && !MyLines.Any(l => l.Rules!.Actions.ManageAccounts && l.Rules.Actions.MakeAdmins))
            this.ThrowException("Only administrators who can make admins can change another administrator's account.");
    }

    /// <summary>Adding a person (no access yet, so no group to check).</summary>
    public void EnsureCanAddPeople()
    {
        if (IsPowerUser || LegacyAnywhere) return;
        if (!MyLines.Any(l => l.Rules!.Actions.ManageAccounts)) this.ThrowException("Your admin rights do not let you add people.");
    }

    /// <summary>What a role allows, documents and categories: power users only, once an admin is limited by a policy.</summary>
    public void EnsureCanEditRoles()
    {
        if (IsPowerUser || LegacyAnywhere) return;
        this.ThrowException("Only power users change what a role allows, documents and categories. You can give a person their own permissions on their access instead.");
    }

    /// <summary>Their own narrowing: power users, or administrators who can make admins, for people they manage.</summary>
    public void EnsureCanSetPersonPolicy(string userId)
    {
        if (userId == UserId) this.ThrowException("You cannot change your own admin rights.");
        if (identity.Configuration.VerifyIsPowerUser(userId)) this.ThrowException("A power user's rights cannot be narrowed.");
        if (IsPowerUser || LegacyAnywhere) return;
        if (!MyLines.Any(l => l.Rules!.Actions.MakeAdmins)) this.ThrowException("Your admin rights do not let you manage administrators.");
    }

    private static void Throw(string? problem)
    {
        if (problem is not null) problem.ThrowException(problem);
    }

    // Names ----------------------------------------------------------------------------------------------------------

    private string AppName(int appId) => Db.Set<App>().AsNoTracking().Where(a => a.Id == appId).Select(a => a.Name).FirstOrDefault() ?? "this app";
    private string GroupName(int groupId) => Db.Set<Group>().AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).FirstOrDefault() ?? "this group";
    private string RoleName(int roleId) => Db.Set<Role>().AsNoTracking().Where(r => r.Id == roleId).Select(r => r.Name).FirstOrDefault() ?? "selected";
}
