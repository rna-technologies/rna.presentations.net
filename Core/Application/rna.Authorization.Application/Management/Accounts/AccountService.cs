using rna.Core.Infrastructure.Extensions.Authorization;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Accounts;

public class AccountRowModel
{
    public string Id { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? UserName { get; set; }
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public bool IsTellerable { get; set; }
    public int AccessCount { get; set; }
    public int ActiveAccessCount { get; set; }
    public bool IsDisabled { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public bool PasswordChangeRequired { get; set; }
    public DateTime? LastSignIn { get; set; }
    public DateTime? OffboardedAt { get; set; }
}

public class AccountModel : AccountRowModel
{
    public string? DisabledReason { get; set; }
    public DateTime? DisabledAt { get; set; }
    public string? DisabledBy { get; set; }
    public int FailedSignIns { get; set; }
    public bool EmailConfirmed { get; set; }
    public bool PhoneNumberConfirmed { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public DateTime? LastFailedSignIn { get; set; }
    public int TellerCount { get; set; }
    /// <summary>When they were last signed out of all devices (by themselves or an administrator).</summary>
    public DateTime? SignedOutEverywhereAt { get; set; }
}

public class AccountFilter
{
    /// <summary>all, active, disabled, locked, no-access, password-change, tellers, offboarded.</summary>
    public string? Status { get; set; }
    public int? AppId { get; set; }
    public int? GroupId { get; set; }
}

public class AccountStatusModel
{
    public string UserId { get; set; } = "";
    public bool Disabled { get; set; }
    public string? Reason { get; set; }
}

public class OffboardModel
{
    public string UserId { get; set; } = "";
    public string? Reason { get; set; }
    /// <summary>Also remove the user's teller rights (tellers with an open register are kept).</summary>
    public bool RemoveTellers { get; set; } = true;
}

public class OffboardResult
{
    public int PausedAccess { get; set; }
    public int RemovedTellers { get; set; }
    public int KeptTellers { get; set; }
    public List<string> Messages { get; set; } = [];
}

/// <summary>User accounts: their status, sign-in holds and history.</summary>
public sealed class AccountService(AdminScope scope, AuthorizationAdminContext admin)
{
    private DbContext Db => scope.Db;

    public PaginationInfo<AccountRowModel> Directory(AccountFilter filter, UrlQueryParams? param)
    {
        var users = scope.Users().AsNoTracking().Where(u => !u.IsDeleted);
        var claims = scope.Claims(filter.AppId);
        if (filter.GroupId is int g) claims = claims.Where(c => c.GroupId == g);
        if (filter.AppId is not null || filter.GroupId is not null)
        {
            var ids = claims.Select(c => c.UserId);
            users = users.Where(u => ids.Contains(u.Id));
        }

        var disabled = ManagementTables.Read(() => admin.UserAccountStatuses.AsNoTracking().Where(s => s.IsDisabled).Select(s => s.UserId).ToList(), []);
        var now = DateTimeOffset.UtcNow;
        switch (filter.Status?.Trim().ToLowerInvariant())
        {
            case "active": users = users.Where(u => !disabled.Contains(u.Id) && (u.LockoutEnd == null || u.LockoutEnd <= now)); break;
            case "disabled": users = users.Where(u => disabled.Contains(u.Id)); break;
            case "locked": users = users.Where(u => u.LockoutEnd != null && u.LockoutEnd > now); break;
            case "no-access": users = users.Where(u => !u.ScopeClaims.Any(c => c.IsAtive)); break;
            case "password-change": users = users.Where(u => u.NextLoginChangePassword); break;
            case "tellers": users = users.Where(u => u.IsTellerable || u.Tellers.Any(t => !t.IsDeleted)); break;
            case "offboarded":
                var gone = ManagementTables.Read(() => admin.UserAccountStatuses.AsNoTracking().Where(s => s.OffboardedAt != null).Select(s => s.UserId).ToList(), []);
                users = users.Where(u => gone.Contains(u.Id));
                break;
        }

        if (param.Search() is string s)
            users = users.Where(u => u.FullName.Contains(s) || u.UserName!.Contains(s) || u.Email!.Contains(s) || u.PhoneNumber!.Contains(s));

        var total = users.Count();
        var rows = users.OrderBy(u => u.FullName)
            .Skip(PageExtensions.Skip(param)).Take(PageExtensions.PageSize(param))
            .Select(u => new AccountRowModel
            {
                Id = u.Id,
                FullName = u.FullName,
                UserName = u.UserName,
                Email = u.Email,
                PhoneNumber = u.PhoneNumber,
                IsTellerable = u.IsTellerable,
                AccessCount = u.ScopeClaims.Count(),
                ActiveAccessCount = u.ScopeClaims.Count(c => c.IsAtive && c.RoleClaim.IsActive),
                LockedUntil = u.LockoutEnd != null && u.LockoutEnd > now ? u.LockoutEnd : null,
                PasswordChangeRequired = u.NextLoginChangePassword,
            }).ToList();
        Decorate(rows);
        return rows.ToPage(total, param);
    }

    public List<AccountRowModel> All(AccountFilter filter, string? search) =>
        Directory(filter, new UrlQueryParams { Page = 1, PageSize = 500, SearchValue = search }).Data!.ToList();

    private void Decorate(List<AccountRowModel> rows)
    {
        if (rows.Count == 0) return;
        var ids = rows.Select(r => r.Id).ToList();
        var statuses = ManagementTables.Read(() => admin.UserAccountStatuses.AsNoTracking().Where(s => ids.Contains(s.UserId)).ToDictionary(s => s.UserId), []);
        var lastSignIns = ManagementTables.Read(() => admin.AuditEntries.AsNoTracking()
            .Where(e => e.EntityName == SignInAudit.EntityName && e.Succeeded && ids.Contains(e.UserId))
            .GroupBy(e => e.UserId).Select(g => new { g.Key, Last = g.Max(e => e.StartTime) })
            .ToDictionary(x => x.Key, x => x.Last), []);
        foreach (var row in rows)
        {
            if (statuses.TryGetValue(row.Id, out var s))
            {
                row.IsDisabled = s.IsDisabled;
                row.OffboardedAt = s.OffboardedAt;
            }
            if (lastSignIns.TryGetValue(row.Id, out var last)) row.LastSignIn = last;
        }
    }

    public AccountModel Account(string userId)
    {
        var user = scope.EnsureCanManageUser(userId);
        var now = DateTimeOffset.UtcNow;
        var model = new AccountModel
        {
            Id = user.Id,
            FullName = user.FullName,
            UserName = user.UserName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            IsTellerable = user.IsTellerable,
            LockedUntil = user.LockoutEnd > now ? user.LockoutEnd : null,
            PasswordChangeRequired = user.NextLoginChangePassword,
            FailedSignIns = user.AccessFailedCount,
            EmailConfirmed = user.EmailConfirmed,
            PhoneNumberConfirmed = user.PhoneNumberConfirmed,
            TwoFactorEnabled = user.TwoFactorEnabled,
            AccessCount = Db.Set<ScopeClaim>().Count(c => c.UserId == userId),
            ActiveAccessCount = Db.Set<ScopeClaim>().Count(c => c.UserId == userId && c.IsAtive && c.RoleClaim.IsActive),
            TellerCount = Db.Set<Teller>().Count(t => t.UserId == userId && !t.IsDeleted),
            SignedOutEverywhereAt = SessionSignOut.Last(Db, userId),
        };
        var status = ManagementTables.Read(() => admin.UserAccountStatuses.AsNoTracking().FirstOrDefault(s => s.UserId == userId), null);
        if (status is not null)
        {
            model.IsDisabled = status.IsDisabled;
            model.DisabledAt = status.DisabledAt;
            model.DisabledReason = status.Reason;
            model.OffboardedAt = status.OffboardedAt;
            model.DisabledBy = status.DisabledByUserId is null ? null
                : Db.Set<User>().Where(u => u.Id == status.DisabledByUserId).Select(u => u.FullName).FirstOrDefault();
        }
        var signIns = admin.AuditEntries.AsNoTracking().Where(e => e.EntityName == SignInAudit.EntityName && e.UserId == userId);
        model.LastSignIn = ManagementTables.Read(() => signIns.Where(e => e.Succeeded).Max(e => (DateTime?)e.StartTime), null);
        model.LastFailedSignIn = ManagementTables.Read(() => signIns.Where(e => !e.Succeeded).Max(e => (DateTime?)e.StartTime), null);
        return model;
    }

    public void SetDisabled(AccountStatusModel model)
    {
        ManagementTables.Ensure(admin);
        var user = scope.EnsureCanManageAccount(model.UserId);
        if (user.Id == scope.UserId && model.Disabled) this.ThrowException("You cannot disable your own account.");
        if (model.Disabled && scope.Identity.Configuration.VerifyIsPowerUser(user.Id) && !scope.IsPowerUser)
            this.ThrowException("Only a power user can disable a power user.");

        var status = admin.UserAccountStatuses.FirstOrDefault(s => s.UserId == user.Id);
        if (status is null)
        {
            if (!model.Disabled) return;
            status = new UserAccountStatus { UserId = user.Id };
            admin.UserAccountStatuses.Add(status);
        }
        status.IsDisabled = model.Disabled;
        status.DisabledAt = model.Disabled ? DateTime.UtcNow : null;
        status.DisabledByUserId = model.Disabled ? scope.UserId : null;
        status.Reason = model.Disabled ? (string.IsNullOrWhiteSpace(model.Reason) ? null : model.Reason.Trim()) : null;
        if (!model.Disabled) status.OffboardedAt = null;
        admin.SaveChanges();
    }

    public async Task Unlock(string userId)
    {
        var user = scope.EnsureCanManageAccount(userId);
        var manager = scope.Identity.UserManager;
        await manager.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
        await manager.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
    }

    /// <summary>
    /// Signs the person out of every app on every device (the APIs refuse their current tokens within half a minute);
    /// they can sign in again straight away unless sign-in is also turned off. Recorded in their sign-in history.
    /// </summary>
    public async Task<DateTime> SignOutEverywhere(string userId, Microsoft.AspNetCore.Http.HttpContext? http)
    {
        var started = DateTime.UtcNow;
        var user = scope.EnsureCanManageAccount(userId);
        DateTime at = default;
        try
        {
            at = await SessionSignOut.RevokeAsync(scope.Identity.UserManager, user).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            this.ThrowException(ex.Message);
        }
        if (http is not null)
        {
            var by = http.User?.Identity?.Name;
            await SignInAudit.RecordAsync(admin, http, SignInAudit.SignedOutEverywhere, true, user.Id, user.UserName, null, null, started,
                null, string.IsNullOrWhiteSpace(by) ? "By an administrator" : $"By {by}").ConfigureAwait(false);
        }
        return at;
    }

    public void RequirePasswordChange(string userId, bool required)
    {
        var user = scope.EnsureCanManageAccount(userId);
        user.NextLoginChangePassword = required;
        Db.SaveChanges();
    }

    /// <summary>When someone leaves: sign-in is turned off, every access line the administrator manages is paused, and teller rights are removed.</summary>
    public OffboardResult Offboard(OffboardModel model)
    {
        ManagementTables.Ensure(admin);
        var user = scope.EnsureCanManageAccount(model.UserId);
        if (user.Id == scope.UserId) this.ThrowException("You cannot offboard yourself.");
        var result = new OffboardResult();

        // Only the lines their admin rights let them pause.
        var claims = scope.Claims().Where(c => c.UserId == user.Id && c.IsAtive).ToList()
            .Where(c => scope.Grants.PauseProblem(c.Id) is null).ToList();
        foreach (var c in claims) c.IsAtive = false;
        result.PausedAccess = claims.Count;

        if (model.RemoveTellers)
        {
            var apps = scope.IsPowerUser ? null : scope.Apps().Select(a => a.Id).ToList();
            var tellers = Db.Set<Teller>().Where(t => t.UserId == user.Id && !t.IsDeleted && (apps == null || apps.Contains(t.AppId)))
                .Select(t => new { Teller = t, Open = t.TellerRegisters.Any(r => r.CloseDate == null) }).ToList();
            foreach (var t in tellers)
            {
                if (t.Open) { result.KeptTellers++; continue; }
                t.Teller.IsDeleted = true;
                result.RemovedTellers++;
            }
            if (result.KeptTellers > 0)
                result.Messages.Add($"{result.KeptTellers} teller {(result.KeptTellers == 1 ? "right was" : "rights were")} kept: the register is still open. Close it, then remove the teller.");
        }
        Db.SaveChanges();

        var status = admin.UserAccountStatuses.FirstOrDefault(s => s.UserId == user.Id);
        if (status is null)
        {
            status = new UserAccountStatus { UserId = user.Id };
            admin.UserAccountStatuses.Add(status);
        }
        var now = DateTime.UtcNow;
        status.IsDisabled = true;
        status.DisabledAt ??= now;
        status.DisabledByUserId ??= scope.UserId;
        status.Reason = string.IsNullOrWhiteSpace(model.Reason) ? status.Reason ?? "Offboarded" : model.Reason.Trim();
        status.OffboardedAt = now;
        status.OffboardedByUserId = scope.UserId;
        admin.SaveChanges();

        foreach (var app in claims.Select(c => c.AppId).Distinct()) scope.ClearDocumentCache(app);
        return result;
    }

    public PaginationInfo<AuditEntryRow> SignIns(string userId, UrlQueryParams? param)
    {
        scope.EnsureCanManageUser(userId);
        ManagementTables.Ensure(admin);
        var query = admin.AuditEntries.AsNoTracking().Where(e => e.EntityName == SignInAudit.EntityName && e.UserId == userId);
        var total = query.Count();
        var rows = query.OrderByDescending(e => e.StartTime).Skip(PageExtensions.Skip(param)).Take(PageExtensions.PageSize(param))
            .Select(e => new AuditEntryRow
            {
                Id = e.Id,
                When = e.StartTime,
                Action = e.RequestAction,
                Succeeded = e.Succeeded,
                Details = e.ErrorMessage ?? e.MetaData,
                IpAddress = e.IpAddress,
                Device = e.OtherAddressDetails,
            }).ToList();
        return rows.ToPage(total, param);
    }

    /// <summary>Whether the user may sign in through this API (used by the sign-in check).</summary>
    public static (bool Disabled, string? Reason) SignInHold(AuthorizationAdminContext admin, string userId)
    {
        var status = admin.UserAccountStatuses.AsNoTracking().FirstOrDefault(s => s.UserId == userId);
        return (status?.IsDisabled == true, status?.Reason);
    }
}

public class AuditEntryRow
{
    public Guid Id { get; set; }
    public DateTime When { get; set; }
    public string Action { get; set; } = "";
    public bool Succeeded { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
    public string? Device { get; set; }
}
