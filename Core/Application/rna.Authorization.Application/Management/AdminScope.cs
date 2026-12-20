using rna.Core.Infrastructure.Extensions.Authorization;
using rna.Core.Identity.Infrastructure.Services;
using rna.Authorization.Application.Management.Grants;

namespace rna.Authorization.Application.Management;

/// <summary>
/// What the signed-in administrator may manage. Power users manage everything. An administrator whose admin role has
/// an admin-rights policy manages the groups of their Authorization-app access lines (and the groups under them), in
/// the apps the policy covers. An admin role without a policy keeps today's rule: the groups they hold active access to
/// in an app, and those groups' sub-groups.
/// </summary>
public sealed class AdminScope(IIdentityService identity, GrantService grants)
{
    public GrantService Grants => grants;

    private bool? isPowerUser;
    private readonly Dictionary<int, List<int>?> groups = [];

    public IIdentityService Identity => identity;
    public DbContext Db => identity.DbContext();
    public string UserId => identity.LoggedUserId;
    public bool IsPowerUser => isPowerUser ??= identity.Configuration.VerifyIsPowerUser(UserId);
    public int? SelectedAppId => identity.SelectedAppId;

    /// <summary>The groups of the app the administrator may manage; null means every group.</summary>
    public List<int>? GroupIds(int appId)
    {
        if (IsPowerUser) return null;
        if (groups.TryGetValue(appId, out var known)) return known;
        var ids = new HashSet<int>(grants.GovernedGroups(appId));
        if (grants.LegacyAnywhere)
        {
            var mine = Db.Set<ScopeClaim>().AsNoTracking()
                .Where(c => c.UserId == UserId && c.AppId == appId && c.IsAtive)
                .Select(c => c.GroupId).Distinct().ToList();
            if (mine.Count > 0) ids.UnionWith(identity.GetChildrenGroups(mine, includeMainGroups: true).Select(g => g.Id).ToList());
        }
        return groups[appId] = ids.ToList();
    }

    /// <summary>Apps the administrator may manage.</summary>
    public IQueryable<App> Apps()
    {
        var apps = Db.Set<App>().AsNoTracking();
        if (IsPowerUser) return apps;
        var governed = grants.GovernedApps().ToList();
        if (!grants.LegacyAnywhere) return apps.Where(a => governed.Contains(a.Id));
        var mine = Db.Set<ScopeClaim>().Where(c => c.UserId == UserId && c.IsAtive).Select(c => c.AppId);
        return apps.Where(a => mine.Contains(a.Id) || governed.Contains(a.Id));
    }

    /// <summary>Access lines the administrator may see and change.</summary>
    public IQueryable<ScopeClaim> Claims(int? appId = null)
    {
        var claims = Db.Set<ScopeClaim>().AsQueryable();
        if (appId is int id) claims = claims.Where(c => c.AppId == id);
        if (IsPowerUser) return claims;
        var appIds = Apps().Select(a => a.Id).ToList();
        var allowed = new List<int>();
        foreach (var app in appId is int one ? [one] : appIds) allowed.AddRange(GroupIds(app) ?? []);
        return claims.Where(c => allowed.Contains(c.GroupId));
    }

    public bool CanManageGroup(int appId, int groupId) => GroupIds(appId) is not { } ids || ids.Contains(groupId);

    public void EnsureCanManageGroup(int appId, int groupId)
    {
        if (!CanManageGroup(appId, groupId))
            this.ThrowException("You do not manage the selected group. Ask an administrator of that group.");
    }

    /// <summary>
    /// Users the administrator may manage: those with access in their groups, those with no access yet, and themselves.
    /// </summary>
    public IQueryable<User> Users()
    {
        var users = Db.Set<User>().AsQueryable();
        if (IsPowerUser) return users;
        var visible = Claims().Select(c => c.UserId);
        return users.Where(u => visible.Contains(u.Id) || !u.ScopeClaims.Any() || u.Id == UserId);
    }

    /// <summary>A person they manage, whose account their admin rights let them change.</summary>
    public User EnsureCanManageAccount(string? userId)
    {
        var user = EnsureCanManageUser(userId);
        grants.EnsureCanManageAccount(user.Id);
        return user;
    }

    public User EnsureCanManageUser(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) this.ThrowException("Select a user");
        var user = Users().FirstOrDefault(u => u.Id == userId);
        if (user is null) this.ThrowException("The user could not be found, or you do not manage them.");
        return user!;
    }

    /// <summary>
    /// Tells the other apps that permissions of these documents changed, so they reload them instead of using a cached copy.
    /// </summary>
    public void ClearDocumentCache(int appId)
    {
        foreach (var name in Db.Set<Document>().AsNoTracking().Where(d => d.AppId == appId).Select(d => d.Name).ToList())
            identity.SetClearUserDocmentCache(name);
    }
}

public static class PageExtensions
{
    public static PaginationInfo<T> ToPage<T>(this IEnumerable<T> rows, int total, UrlQueryParams? param) => new()
    {
        Data = rows.ToList(),
        Total = total,
        Page = Math.Max(1, param?.Page ?? 1),
        PageSize = PageSize(param),
    };

    public static int PageSize(UrlQueryParams? param) => Math.Clamp(param?.PageSize ?? 10, 1, 500);
    public static int Skip(UrlQueryParams? param) => (Math.Max(1, param?.Page ?? 1) - 1) * PageSize(param);
    public static string? Search(this UrlQueryParams? param) => string.IsNullOrWhiteSpace(param?.SearchValue) ? null : param!.SearchValue!.Trim();
}

/// <summary>
/// Reads of the management tables that must not break a page when the tables have not been created yet
/// (Management SQL script not run): the page then shows what the identity database has, without end dates or holds.
/// </summary>
public static class ManagementTables
{
    public static T Read<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Microsoft.Data.SqlClient.SqlException) { return fallback; }
        catch (InvalidOperationException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException) { return fallback; }
    }

    public static void Write(Action write, Action? missing = null)
    {
        try { write(); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 208 })
        {
            if (missing is null) throw new InvalidOperationException(Missing, ex);
            missing();
        }
    }

    /// <summary>Stops with a clear message, before anything is saved, when the tables are missing.</summary>
    public static void Ensure(Data.AuthorizationAdminContext admin)
    {
        if (!Read(() => { _ = admin.UserAccountStatuses.Any(); _ = admin.ScopeClaimTerms.Any(); _ = admin.AuditEntries.Any(); return true; }, false))
            admin.ThrowException(Missing);
    }

    /// <summary>The admin-rights table, added to the script later: a database set up with an earlier script lacks it.</summary>
    public static void EnsureGrantPolicies(Data.AuthorizationAdminContext admin)
    {
        if (!Read(() => { _ = admin.GrantPolicies.Any(); return true; }, false))
            admin.ThrowException("The admin rights table has not been created. Run AuthorizationManagement.sql again on the identity database (it only adds what is missing).");
    }

    /// <summary>The document catalog tables (AuthorizationAdmin migration DocumentCatalog, or the script).</summary>
    public static void EnsureDocumentCatalog(Data.AuthorizationAdminContext admin)
    {
        if (!Read(() => { _ = admin.ApiDocumentReports.Any(); _ = admin.ApiDocuments.Any(); _ = admin.AppApis.Any(); return true; }, false))
            admin.ThrowException("The document catalog tables have not been created. Apply the AuthorizationAdminContext migrations or run AuthorizationManagement.sql again.");
    }

    public const string Missing = "The authorization management tables have not been created. Run AuthorizationManagement.sql on the identity database.";
}
