using rna.Core.Infrastructure.Extensions.Authorization;
using rna.Authorization.Application.Management.Data;
using rna.Core.Identity.Infrastructure.Services;

namespace rna.Authorization.Application.Management.Access;

/// <summary>Access lines (who may work in which app, group and department, with which role) and what they allow.</summary>
public sealed class AccessService(AdminScope scope, AuthorizationAdminContext admin)
{
    private DbContext Db => scope.Db;
    private IIdentityService Identity => scope.Identity;

    // Reading -------------------------------------------------------------------------------------------------------

    public PaginationInfo<AccessLineModel> Lines(AccessFilter filter, UrlQueryParams? param)
    {
        var query = Filtered(filter, param.Search());
        var total = query.Count();
        var rows = Project(query.OrderBy(c => c.User.FullName).ThenBy(c => c.App.Name).ThenBy(c => c.Group.Name)
            .Skip(PageExtensions.Skip(param)).Take(PageExtensions.PageSize(param)));
        return rows.ToPage(total, param);
    }

    /// <summary>Every line matching the filter, for an export.</summary>
    public List<AccessLineModel> AllLines(AccessFilter filter, string? search) =>
        Project(Filtered(filter, search).OrderBy(c => c.User.FullName).ThenBy(c => c.App.Name).ThenBy(c => c.Group.Name).Take(20_000));

    private IQueryable<ScopeClaim> Filtered(AccessFilter filter, string? search)
    {
        var query = scope.Claims(filter.AppId).AsNoTracking();
        if (filter.GroupId is int g) query = query.Where(c => c.GroupId == g);
        if (filter.DepartmentId is int d) query = query.Where(c => c.DepartmentId == d);
        if (filter.RoleId is int r) query = query.Where(c => c.RoleClaim.RoleId == r);
        if (!string.IsNullOrWhiteSpace(filter.UserId)) query = query.Where(c => c.UserId == filter.UserId);
        query = query.Where(c => !c.User.IsDeleted);

        switch (filter.Status?.Trim().ToLowerInvariant())
        {
            case "active": query = query.Where(c => c.IsAtive && c.RoleClaim.IsActive); break;
            case "paused": query = query.Where(c => !c.IsAtive || !c.RoleClaim.IsActive); break;
            case "no-role": query = query.Where(c => c.RoleClaim == null || c.RoleClaim.RoleId == null); break;
            case "expiring":
                var until = DateTime.UtcNow.AddDays(14);
                var ids = ManagementTables.Read(() => admin.ScopeClaimTerms.AsNoTracking()
                    .Where(t => t.ExpiresAt != null && t.ExpiresAt <= until && t.ExpiredAt == null)
                    .Select(t => t.ScopeClaimId).ToList(), []);
                query = query.Where(c => ids.Contains(c.Id) && c.IsAtive);
                break;
        }

        if (search is string s)
            query = query.Where(c => c.User.FullName.Contains(s) || c.User.UserName!.Contains(s) || c.User.Email!.Contains(s)
                || c.Group.Name.Contains(s) || c.Department.Name.Contains(s) || c.RoleClaim.Role.Name.Contains(s));
        return query;
    }

    private List<AccessLineModel> Project(IQueryable<ScopeClaim> query)
    {
        var rows = query.Select(c => new AccessLineModel
        {
            ScopeClaimId = c.Id,
            UserId = c.UserId,
            FullName = c.User.FullName,
            UserName = c.User.UserName,
            Email = c.User.Email,
            AppId = c.AppId,
            AppName = c.App.Name,
            GroupId = c.GroupId,
            GroupName = c.Group.Name,
            DepartmentId = c.DepartmentId,
            DepartmentName = c.Department.Name,
            RoleId = c.RoleClaim.RoleId,
            RoleName = c.RoleClaim.Role.Name,
            IsActive = c.IsAtive,
            RoleActive = c.RoleClaim != null && c.RoleClaim.IsActive,
            CustomPermissions = c.RoleClaim != null && c.RoleClaim.ApplyCustomClaims,
        }).ToList();
        AttachTerms(rows);
        return rows;
    }

    private void AttachTerms(List<AccessLineModel> rows)
    {
        if (rows.Count == 0) return;
        var ids = rows.Select(r => r.ScopeClaimId).ToList();
        var terms = ManagementTables.Read(() => admin.ScopeClaimTerms.AsNoTracking().Where(t => ids.Contains(t.ScopeClaimId)).ToDictionary(t => t.ScopeClaimId), []);
        foreach (var row in rows)
            if (terms.TryGetValue(row.ScopeClaimId, out var t))
            {
                row.ExpiresAt = t.ExpiresAt;
                row.ExpiredAt = t.ExpiredAt;
                row.Note = t.Note;
            }
    }

    // Changing ------------------------------------------------------------------------------------------------------

    /// <summary>Pauses or resumes access lines. Paused lines stay, with their role, and can be resumed.</summary>
    public int Pause(PauseAccessModel model)
    {
        var claims = Editable(model.ScopeClaimIds);
        scope.Grants.EnsureCanPause(claims.Select(c => c.Id));
        foreach (var claim in claims) claim.IsAtive = !model.Paused;
        Db.SaveChanges();

        if (!model.Paused)
        {
            // A resumed line whose end date has passed would be paused again at once: its end date is cleared.
            var ids = claims.Select(c => c.Id).ToList();
            var now = DateTime.UtcNow;
            foreach (var term in ManagementTables.Read(() => admin.ScopeClaimTerms.Where(t => ids.Contains(t.ScopeClaimId)).ToList(), []))
            {
                term.ExpiredAt = null;
                if (term.ExpiresAt <= now) term.ExpiresAt = null;
            }
            ManagementTables.Write(() => admin.SaveChanges(), () => { });
        }

        foreach (var app in claims.Select(c => c.AppId).Distinct()) scope.ClearDocumentCache(app);
        return claims.Count;
    }

    /// <summary>Sets or removes the end date of access lines.</summary>
    public int SetTerm(AccessTermModel model)
    {
        ManagementTables.Ensure(admin);
        if (model.ExpiresAt is DateTime at && at.ToUniversalTime() <= DateTime.UtcNow)
            this.ThrowException("The end date must be in the future. To stop access now, pause it.");
        var claims = Editable(model.ScopeClaimIds);
        var ids = claims.Select(c => c.Id).ToList();
        scope.Grants.EnsureCanPause(ids);
        var terms = ManagementTables.Read(() => admin.ScopeClaimTerms.Where(t => ids.Contains(t.ScopeClaimId)).ToDictionary(t => t.ScopeClaimId), null!);
        if (terms is null) this.ThrowException(ManagementTables.Missing);
        foreach (var id in ids) Upsert(terms!, id, model.ExpiresAt, model.Note);
        admin.SaveChanges();
        return ids.Count;
    }

    private void Upsert(Dictionary<int, ScopeClaimTerm> terms, int scopeClaimId, DateTime? expiresAt, string? note)
    {
        var expires = expiresAt?.ToUniversalTime();
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (!terms.TryGetValue(scopeClaimId, out var term))
        {
            if (expires is null && text is null) return;
            term = new ScopeClaimTerm { ScopeClaimId = scopeClaimId };
            admin.ScopeClaimTerms.Add(term);
            terms[scopeClaimId] = term;
        }
        term.ExpiresAt = expires;
        term.Note = text;
        term.ExpiredAt = null;
        term.SetAt = DateTime.UtcNow;
        term.SetByUserId = scope.UserId;
    }

    /// <summary>Gives other users the same access lines (app, group, department and role) as one user.</summary>
    public BulkResult Copy(CopyAccessModel model)
    {
        var result = new BulkResult();
        scope.EnsureCanManageUser(model.FromUserId);
        var targets = model.ToUserIds.Where(id => !string.IsNullOrWhiteSpace(id) && id != model.FromUserId).Distinct().ToList();
        if (targets.Count == 0) this.ThrowException("Select at least one person to copy the access to");
        foreach (var id in targets) scope.EnsureCanManageUser(id);

        var source = scope.Claims(model.AppId).AsNoTracking()
            .Where(c => c.UserId == model.FromUserId)
            .Select(c => new { c.AppId, c.GroupId, c.DepartmentId, RoleId = c.RoleClaim.RoleId, c.RoleClaim.ApplyCustomClaims })
            .ToList();
        if (source.Count == 0) this.ThrowException("The person has no access you manage to copy");

        var existing = Db.Set<ScopeClaim>().AsNoTracking().Where(c => targets.Contains(c.UserId))
            .Select(c => new { c.UserId, c.AppId, c.GroupId, c.DepartmentId }).ToList();

        // Lines the administrator could not give themselves are left out, and said so.
        var refused = new Dictionary<string, string>();
        foreach (var line in source)
            if (scope.Grants.GiveProblem(line.AppId, line.GroupId, line.DepartmentId, line.RoleId) is { } problem)
                refused[$"{line.AppId}:{line.GroupId}:{line.DepartmentId}"] = problem;

        var created = new List<ScopeClaim>();
        foreach (var userId in targets)
            foreach (var line in source)
            {
                if (refused.ContainsKey($"{line.AppId}:{line.GroupId}:{line.DepartmentId}"))
                {
                    result.Skipped++;
                    continue;
                }
                if (existing.Any(e => e.UserId == userId && e.AppId == line.AppId && e.GroupId == line.GroupId && e.DepartmentId == line.DepartmentId))
                {
                    result.Skipped++;
                    continue;
                }
                created.Add(NewClaim(userId, line.AppId, line.GroupId, line.DepartmentId, line.RoleId));
                result.Created++;
            }

        foreach (var problem in refused.Values.Distinct())
            result.Messages.Add($"Not copied: {problem}");
        if (source.Any(s => s.ApplyCustomClaims))
            result.Messages.Add("Custom permissions are not copied; the copies use their role's permissions.");
        Save(created, model.ExpiresAt, null);
        return result;
    }

    /// <summary>Gives many users access to one app, group and department with one role.</summary>
    public BulkResult BulkGrant(BulkGrantModel model)
    {
        var result = new BulkResult();
        if (model.RoleId == 0) this.ThrowException("Select a role");
        if (model.AppId == 0 || model.GroupId == 0 || model.DepartmentId == 0) this.ThrowException("Select the app, group and department");
        scope.EnsureCanManageGroup(model.AppId, model.GroupId);
        if (!Db.Set<Role>().Any(r => r.Id == model.RoleId && r.AppId == model.AppId)) this.ThrowException("The role is not a role of the selected app");
        if (!Db.Set<Department>().Any(d => d.Id == model.DepartmentId && d.GroupId == model.GroupId))
            this.ThrowException("The department is not a department of the selected group");
        scope.Grants.EnsureCanGive(model.AppId, model.GroupId, model.DepartmentId, model.RoleId);

        var users = model.UserIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (users.Count == 0) this.ThrowException("Select at least one person");
        foreach (var id in users) scope.EnsureCanManageUser(id);

        var existing = Db.Set<ScopeClaim>().Include(c => c.RoleClaim)
            .Where(c => users.Contains(c.UserId) && c.AppId == model.AppId && c.GroupId == model.GroupId && c.DepartmentId == model.DepartmentId)
            .ToList();

        var created = new List<ScopeClaim>();
        var touched = new List<int>();
        foreach (var userId in users)
        {
            var line = existing.FirstOrDefault(c => c.UserId == userId);
            if (line is null)
            {
                created.Add(NewClaim(userId, model.AppId, model.GroupId, model.DepartmentId, model.RoleId));
                result.Created++;
            }
            else if (model.ReplaceRole && scope.Grants.ChangeRoleProblem(line.Id, model.RoleId) is { } problem)
            {
                result.Skipped++;
                if (!result.Messages.Contains(problem)) result.Messages.Add(problem);
            }
            else if (model.ReplaceRole)
            {
                if (line.RoleClaim is null)
                    line.RoleClaim = new RoleClaim { RoleId = model.RoleId, IsActive = true, ScopeClaimId = line.Id };
                else
                {
                    line.RoleClaim.RoleId = model.RoleId;
                    line.RoleClaim.IsActive = true;
                }
                line.IsAtive = true;
                touched.Add(line.Id);
                result.Updated++;
            }
            else result.Skipped++;
        }

        if (result.Skipped > 0) result.Messages.Add($"{result.Skipped} already had access there and were left as they were.");
        Save(created, model.ExpiresAt, model.Note, touched);
        return result;
    }

    private static ScopeClaim NewClaim(string userId, int appId, int groupId, int departmentId, int? roleId) => new()
    {
        UserId = userId,
        AppId = appId,
        GroupId = groupId,
        DepartmentId = departmentId,
        IsAtive = true,
        RoleClaim = new RoleClaim { RoleId = roleId, IsActive = roleId != null, ApplyCustomClaims = false },
    };

    private void Save(List<ScopeClaim> created, DateTime? expiresAt, string? note, List<int>? updatedIds = null)
    {
        if (created.Count > 0) Db.Set<ScopeClaim>().AddRange(created);
        Db.SaveChanges();

        var ids = created.Select(c => c.Id).Concat(updatedIds ?? []).ToList();
        if (ids.Count > 0 && (expiresAt is not null || !string.IsNullOrWhiteSpace(note)))
        {
            // Access was given already; an end date that cannot be saved (tables missing) is reported, not thrown.
            ManagementTables.Write(() =>
            {
                var terms = admin.ScopeClaimTerms.Where(t => ids.Contains(t.ScopeClaimId)).ToDictionary(t => t.ScopeClaimId);
                foreach (var id in ids) Upsert(terms, id, expiresAt, note);
                admin.SaveChanges();
            }, () => { });
        }
        foreach (var app in created.Select(c => c.AppId).Distinct()) scope.ClearDocumentCache(app);
    }

    /// <summary>The lines the administrator may change, tracked.</summary>
    private List<ScopeClaim> Editable(List<int> ids)
    {
        if (ids is not { Count: > 0 }) this.ThrowException("Select at least one access line");
        var claims = scope.Claims().Where(c => ids.Contains(c.Id)).ToList();
        if (claims.Count != ids.Distinct().Count()) this.ThrowException("Some of the selected access lines could not be found, or you do not manage them.");
        return claims;
    }

    // What a user can do --------------------------------------------------------------------------------------------

    /// <summary>
    /// What the user can open and do in one app, group and department, worked out as the sign-in check does:
    /// the user's active line on the group, else on the nearest parent group; its role's permissions, or the line's
    /// own (custom) permissions when it has them.
    /// </summary>
    public EffectivePermissionsModel Effective(string userId, int appId, int groupId, int departmentId)
    {
        var user = scope.EnsureCanManageUser(userId);
        scope.EnsureCanManageGroup(appId, groupId);

        var model = new EffectivePermissionsModel
        {
            UserId = user.Id,
            FullName = user.FullName,
            AppName = Db.Set<App>().Where(a => a.Id == appId).Select(a => a.Name).FirstOrDefault() ?? "",
            GroupName = Db.Set<Group>().Where(g => g.Id == groupId).Select(g => g.Name).FirstOrDefault() ?? "",
            DepartmentName = Db.Set<Department>().Where(d => d.Id == departmentId).Select(d => d.Name).FirstOrDefault() ?? "",
        };

        var documents = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == appId).OrderBy(d => d.Name)
            .Select(d => new EffectiveDocumentModel { DocumentId = d.Id, Name = d.Name, Description = d.Description }).ToList();
        model.Documents = documents;

        if (Identity.Configuration.VerifyIsPowerUser(userId))
        {
            model.Source = "power";
            model.Reason = "A power user: every document, with every permission, in every group.";
            foreach (var d in documents)
            {
                d.Source = "power";
                d.Categories = [new EffectiveCategoryModel { Name = "Any", Create = true, Read = true, Update = true, Delete = true }];
            }
            return model;
        }

        var lines = Db.Set<ScopeClaim>().Where(c => c.IsAtive && c.AppId == appId && c.DepartmentId == departmentId && c.UserId == userId);
        var line = lines.GetInheritableScopeClaim(groupId, Identity, includeRoleClaim: true);
        if (line is null)
        {
            var paused = Db.Set<ScopeClaim>().Any(c => !c.IsAtive && c.AppId == appId && c.DepartmentId == departmentId && c.UserId == userId && c.GroupId == groupId);
            model.Reason = paused
                ? "The access line for this group is paused, and no parent group gives access."
                : "No access line for this group and department, or any of its parent groups.";
            return model;
        }

        // GetInheritableScopeClaim reports the requested group; find the line's own group to say where it comes from.
        var own = Db.Set<ScopeClaim>().AsNoTracking().Where(c => c.Id == line.Id).Select(c => new { c.GroupId, GroupName = c.Group.Name }).First();
        model.ScopeClaimId = line.Id;
        model.Source = own.GroupId == groupId ? "own" : "parent";
        model.InheritedFromGroup = own.GroupId == groupId ? null : own.GroupName;
        model.ExpiresAt = ManagementTables.Read(() => admin.ScopeClaimTerms.AsNoTracking().Where(t => t.ScopeClaimId == line.Id).Select(t => t.ExpiresAt).FirstOrDefault(), null);

        var roleClaim = line.RoleClaim;
        if (roleClaim is null || roleClaim.RoleId is null)
        {
            model.Reason = "The access line has no role.";
            return model;
        }
        model.RoleName = Db.Set<Role>().Where(r => r.Id == roleClaim.RoleId).Select(r => r.Name).FirstOrDefault();
        model.RoleActive = roleClaim.IsActive;
        model.CustomPermissions = roleClaim.ApplyCustomClaims;
        if (!roleClaim.IsActive)
        {
            model.Reason = "The role on the access line is turned off.";
            return model;
        }

        var claims = Db.Set<DocumentClaim>().AsNoTracking()
            .Where(d => d.IsActive && d.DocumentId != null && (d.RoleId == roleClaim.RoleId || (roleClaim.ApplyCustomClaims && d.RoleClaimId == roleClaim.Id)))
            .Select(d => new { d.Id, DocumentId = d.DocumentId!.Value, Custom = d.RoleClaimId == roleClaim.Id })
            .ToList();
        var chosen = claims.GroupBy(c => c.DocumentId)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(c => c.Custom) ?? g.First());
        var chosenIds = chosen.Values.Select(c => c.Id).ToList();

        var permissions = Db.Set<CategoryTypeClaim>().AsNoTracking()
            .Where(t => chosenIds.Contains(t.CategoryClaim.DocumentClaimId))
            .Select(t => new { t.CategoryClaim.DocumentClaimId, Category = t.CategoryClaim.DocumentCategory.Name, t.Create, t.Read, t.Update, t.Delete })
            .ToList();

        foreach (var d in documents)
        {
            if (!chosen.TryGetValue(d.DocumentId, out var claim)) continue;
            d.Source = claim.Custom ? "custom" : "role";
            d.Categories = permissions.Where(p => p.DocumentClaimId == claim.Id)
                .GroupBy(p => p.Category)
                .Select(g => new EffectiveCategoryModel
                {
                    Name = g.Key,
                    Create = g.Any(p => p.Create),
                    Read = g.Any(p => p.Read),
                    Update = g.Any(p => p.Update),
                    Delete = g.Any(p => p.Delete),
                })
                .OrderBy(c => c.Name != "Any").ThenBy(c => c.Name).ToList();
        }
        return model;
    }
}
