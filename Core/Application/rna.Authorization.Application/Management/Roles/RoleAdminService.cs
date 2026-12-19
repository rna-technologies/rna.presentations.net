namespace rna.Authorization.Application.Management.Roles;

public class CopyRoleModel
{
    public int RoleId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
}

public class DeleteRoleResult
{
    public int MovedLines { get; set; }
    public int RemovedDocuments { get; set; }
}

/// <summary>Copy and delete roles. Holders are listed with the access lines (AccessService, filtered by role).</summary>
public sealed class RoleAdminService(AdminScope scope)
{
    private DbContext Db => scope.Db;

    private Role Find(int roleId)
    {
        var role = Db.Set<Role>().FirstOrDefault(r => r.Id == roleId);
        if (role is null) this.ThrowException("The role could not be found");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == role!.AppId)) this.ThrowException("You do not manage the role's app");
        return role!;
    }

    /// <summary>A new role with the same documents and permissions.</summary>
    public int Copy(CopyRoleModel model)
    {
        scope.Grants.EnsureCanEditRoles();
        var source = Find(model.RoleId);
        var name = model.Name?.Trim();
        if (string.IsNullOrEmpty(name)) this.ThrowException("Give the new role a name");
        if (Db.Set<Role>().Any(r => r.AppId == source.AppId && r.Name == name)) this.ThrowException($"The app already has a role named {name}");

        var claims = Db.Set<DocumentClaim>().AsNoTracking()
            .Where(d => d.RoleId == source.Id && d.RoleClaimId == null)
            .Select(d => new
            {
                d.DocumentId,
                d.IsActive,
                Categories = d.CategoryClaims.Select(c => new
                {
                    c.DocumentCategoryId,
                    c.IsActive,
                    Types = c.CategoryTypeClaims.Select(t => new { t.Create, t.Read, t.Update, t.Delete, t.AllowCreate, t.AllowRead, t.AllowUpdate, t.AllowDelete }).ToList(),
                }).ToList(),
            }).ToList();

        var role = new Role
        {
            Name = name!,
            Description = string.IsNullOrWhiteSpace(model.Description) ? source.Description : model.Description.Trim(),
            AppId = source.AppId,
            DocumentClaims = claims.Select(d => new DocumentClaim
            {
                DocumentId = d.DocumentId,
                IsActive = d.IsActive,
                CategoryClaims = d.Categories.Select(c => new CategoryClaim
                {
                    DocumentCategoryId = c.DocumentCategoryId,
                    IsActive = c.IsActive,
                    CategoryTypeClaims = c.Types.Select(t => new CategoryTypeClaim
                    {
                        Create = t.Create, Read = t.Read, Update = t.Update, Delete = t.Delete,
                        AllowCreate = t.AllowCreate, AllowRead = t.AllowRead, AllowUpdate = t.AllowUpdate, AllowDelete = t.AllowDelete,
                    }).ToList(),
                }).ToList(),
            }).ToList(),
        };
        Db.Set<Role>().Add(role);
        Db.SaveChanges();
        return role.Id;
    }

    /// <summary>
    /// Deletes a role. A role people still hold is only deleted when their lines move to another role of the same app.
    /// </summary>
    public DeleteRoleResult Delete(int roleId, int? moveToRoleId)
    {
        scope.Grants.EnsureCanEditRoles();
        var role = Find(roleId);
        var result = new DeleteRoleResult();
        var holders = Db.Set<RoleClaim>().Where(r => r.RoleId == role.Id).ToList();
        if (holders.Count > 0)
        {
            if (moveToRoleId is not int target || target == role.Id)
                this.ThrowException($"{holders.Count} access {(holders.Count == 1 ? "line uses" : "lines use")} this role. Choose a role to move them to.");
            if (!Db.Set<Role>().Any(r => r.Id == moveToRoleId && r.AppId == role.AppId)) this.ThrowException("Move the lines to a role of the same app");
            if (!scope.IsPowerUser)
            {
                var lineIds = holders.Select(h => h.ScopeClaimId).ToList();
                var manageable = scope.Claims(role.AppId).Count(c => lineIds.Contains(c.Id));
                if (manageable != lineIds.Count) this.ThrowException("Some people who hold this role are in groups you do not manage. Ask a power user to delete it.");
            }
            foreach (var h in holders) h.RoleId = moveToRoleId;
            result.MovedLines = holders.Count;
        }

        // Custom permissions belong to an access line (RoleClaimId): they stay, pointing at the new role.
        foreach (var custom in Db.Set<DocumentClaim>().Where(d => d.RoleId == role.Id && d.RoleClaimId != null).ToList())
            custom.RoleId = moveToRoleId;

        var documentClaims = Db.Set<DocumentClaim>().Where(d => d.RoleId == role.Id && d.RoleClaimId == null)
            .Include(d => d.CategoryClaims).ThenInclude(c => c.CategoryTypeClaims).ToList();
        foreach (var d in documentClaims)
        {
            foreach (var c in d.CategoryClaims)
            {
                Db.Set<CategoryTypeClaim>().RemoveRange(c.CategoryTypeClaims);
                Db.Set<CategoryClaim>().Remove(c);
            }
            Db.Set<DocumentClaim>().Remove(d);
        }
        result.RemovedDocuments = documentClaims.Count;
        Db.Set<Role>().Remove(role);
        Db.SaveChanges();
        scope.ClearDocumentCache(role.AppId);
        return result;
    }
}
