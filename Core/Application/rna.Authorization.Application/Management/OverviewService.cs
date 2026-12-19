using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;

namespace rna.Authorization.Application.Management;

public class OverviewModel
{
    public int Users { get; set; }
    public int DisabledUsers { get; set; }
    public int LockedUsers { get; set; }
    public int UsersWithoutAccess { get; set; }
    public int PasswordChangeRequired { get; set; }
    public int Apps { get; set; }
    public int Roles { get; set; }
    public int AccessLines { get; set; }
    public int PausedLines { get; set; }
    public int ExpiringLines { get; set; }
    public int LinesWithoutRole { get; set; }
    public int Tellers { get; set; }
    public int OpenRegisters { get; set; }
    public int SignInsToday { get; set; }
    public int FailedSignInsToday { get; set; }
    public int ChangesThisWeek { get; set; }
    public bool IsPowerUser { get; set; }
    public bool AuditReady { get; set; }
}

public class AppSummaryModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int Groups { get; set; }
    public int Roles { get; set; }
    public int Documents { get; set; }
    public int People { get; set; }
    public int ActiveLines { get; set; }
    public int PausedLines { get; set; }
}

public class AppDetailModel : AppSummaryModel
{
    public List<GroupSummaryModel> GroupList { get; set; } = [];
    public List<RoleSummaryModel> RoleList { get; set; } = [];
}

public class GroupSummaryModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? SuperGroupId { get; set; }
    public int Departments { get; set; }
    public int People { get; set; }
}

public class RoleSummaryModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int Holders { get; set; }
    public int Documents { get; set; }
}

/// <summary>Counts for the home page and the app pages.</summary>
public sealed class OverviewService(AdminScope scope, AuthorizationAdminContext admin)
{
    private DbContext Db => scope.Db;

    public OverviewModel Overview()
    {
        var now = DateTimeOffset.UtcNow;
        var users = scope.Users().AsNoTracking().Where(u => !u.IsDeleted);
        var claims = scope.Claims().AsNoTracking().Where(c => !c.User.IsDeleted);
        var appIds = scope.Apps().Select(a => a.Id).ToList();
        var userIds = users.Select(u => u.Id);
        var model = new OverviewModel
        {
            IsPowerUser = scope.IsPowerUser,
            Users = users.Count(),
            LockedUsers = users.Count(u => u.LockoutEnd != null && u.LockoutEnd > now),
            UsersWithoutAccess = users.Count(u => !u.ScopeClaims.Any(c => c.IsAtive)),
            PasswordChangeRequired = users.Count(u => u.NextLoginChangePassword),
            Apps = appIds.Count,
            Roles = Db.Set<Role>().Count(r => appIds.Contains(r.AppId)),
            AccessLines = claims.Count(),
            PausedLines = claims.Count(c => !c.IsAtive || !c.RoleClaim.IsActive),
            LinesWithoutRole = claims.Count(c => c.RoleClaim == null || c.RoleClaim.RoleId == null),
            Tellers = Db.Set<Teller>().Count(t => !t.IsDeleted && appIds.Contains(t.AppId)),
            OpenRegisters = Db.Set<TellerRegister>().Count(r => r.CloseDate == null && appIds.Contains(r.Teller.AppId)),
        };

        try
        {
            var visible = users.Select(u => u.Id).ToList();
            model.DisabledUsers = admin.UserAccountStatuses.Count(s => s.IsDisabled && visible.Contains(s.UserId));
            var until = DateTime.UtcNow.AddDays(14);
            var expiring = admin.ScopeClaimTerms.Where(t => t.ExpiresAt != null && t.ExpiresAt <= until && t.ExpiredAt == null).Select(t => t.ScopeClaimId).ToList();
            model.ExpiringLines = claims.Count(c => c.IsAtive && expiring.Contains(c.Id));
            var today = DateTime.UtcNow.Date;
            var signIns = admin.AuditEntries.Where(e => e.EntityName == SignInAudit.EntityName && e.StartTime >= today);
            if (!scope.IsPowerUser) signIns = signIns.Where(e => visible.Contains(e.UserId));
            model.SignInsToday = signIns.Count(e => e.Succeeded);
            model.FailedSignInsToday = signIns.Count(e => !e.Succeeded && e.RequestAction != SignInAudit.PasswordRequired);
            var week = DateTime.UtcNow.AddDays(-7);
            var changes = admin.AuditEntries.Where(e => e.StartTime >= week && e.State != "Read" && e.EntityName != SignInAudit.EntityName);
            if (!scope.IsPowerUser) changes = changes.Where(e => visible.Contains(e.UserId));
            model.ChangesThisWeek = changes.Count();
            model.AuditReady = true;
        }
        catch (Exception)
        {
            // The management tables have not been created yet (run Management/Sql/AuthorizationManagement.sql).
            model.AuditReady = false;
        }
        return model;
    }

    public List<AppSummaryModel> Apps()
    {
        var apps = scope.Apps().OrderBy(a => a.Name).Select(a => new { a.Id, a.Name, a.Description }).ToList();
        return apps.Select(a => Summary(a.Id, a.Name, a.Description)).ToList();
    }

    private AppSummaryModel Summary(int id, string name, string? description)
    {
        var claims = scope.Claims(id).AsNoTracking().Where(c => !c.User.IsDeleted);
        var groups = scope.GroupIds(id);
        return new AppSummaryModel
        {
            Id = id,
            Name = name,
            Description = description,
            Groups = Db.Set<Group>().Count(g => g.AppId == id && (groups == null || groups.Contains(g.Id))),
            Roles = Db.Set<Role>().Count(r => r.AppId == id),
            Documents = Db.Set<Document>().Count(d => d.AppId == id),
            People = claims.Select(c => c.UserId).Distinct().Count(),
            ActiveLines = claims.Count(c => c.IsAtive && c.RoleClaim.IsActive),
            PausedLines = claims.Count(c => !c.IsAtive || !c.RoleClaim.IsActive),
        };
    }

    public AppDetailModel App(int appId)
    {
        var app = scope.Apps().FirstOrDefault(a => a.Id == appId);
        if (app is null) this.ThrowException("The app could not be found, or you do not manage it.");
        var summary = Summary(app!.Id, app.Name, app.Description);
        var groups = scope.GroupIds(appId);
        var claims = scope.Claims(appId).AsNoTracking().Where(c => !c.User.IsDeleted);
        var detail = new AppDetailModel
        {
            Id = summary.Id, Name = summary.Name, Description = summary.Description, Groups = summary.Groups, Roles = summary.Roles,
            Documents = summary.Documents, People = summary.People, ActiveLines = summary.ActiveLines, PausedLines = summary.PausedLines,
        };
        detail.GroupList = Db.Set<Group>().AsNoTracking().Where(g => g.AppId == appId && (groups == null || groups.Contains(g.Id)))
            .OrderBy(g => g.Name)
            .Select(g => new GroupSummaryModel
            {
                Id = g.Id,
                Name = g.Name,
                SuperGroupId = g.SuperGroupId,
                Departments = Db.Set<Department>().Count(d => d.GroupId == g.Id),
                People = claims.Where(c => c.GroupId == g.Id).Select(c => c.UserId).Distinct().Count(),
            }).ToList();
        detail.RoleList = Db.Set<Role>().AsNoTracking().Where(r => r.AppId == appId).OrderBy(r => r.Name)
            .Select(r => new RoleSummaryModel
            {
                Id = r.Id,
                Name = r.Name,
                Description = r.Description,
                Holders = claims.Count(c => c.RoleClaim.RoleId == r.Id),
                Documents = r.DocumentClaims.Count(d => d.RoleClaimId == null),
            }).ToList();
        return detail;
    }
}
