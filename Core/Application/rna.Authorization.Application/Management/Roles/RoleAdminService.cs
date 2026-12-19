namespace rna.Authorization.Application.Management.Roles;

public class CopyRoleModel
{
    public int RoleId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
}

public class CopyRoleToAppModel
{
    public int RoleId { get; set; }
    public int TargetAppId { get; set; }
    /// <summary>Empty: the role's own name.</summary>
    public string? Name { get; set; }
    public string? Description { get; set; }
    /// <summary>Create the documents and categories the target app does not have; otherwise their permissions are skipped.</summary>
    public bool CreateMissing { get; set; }
    /// <summary>Only work out what would be copied; nothing is saved.</summary>
    public bool Preview { get; set; }
}

public class CopiedCategory
{
    public string Name { get; set; } = "";
    /// <summary>matched (the target app has it), created, or skipped (missing, and not created).</summary>
    public string Status { get; set; } = "";
    /// <summary>"CRUD" letters of what the role allows on it.</summary>
    public string Permissions { get; set; } = "";
}

public class CopiedDocument
{
    public string Name { get; set; } = "";
    /// <summary>matched, created, or skipped.</summary>
    public string Status { get; set; } = "";
    public bool IsActive { get; set; }
    public List<CopiedCategory> Categories { get; set; } = [];
}

public class CopyRoleToAppResult
{
    public bool Preview { get; set; }
    public int? RoleId { get; set; }
    public string RoleName { get; set; } = "";
    public int TargetAppId { get; set; }
    public string TargetAppName { get; set; } = "";
    public List<CopiedDocument> Documents { get; set; } = [];
    public int Matched => Documents.Count(d => d.Status == "matched");
    public int Created => Documents.Count(d => d.Status == "created");
    public int Skipped => Documents.Count(d => d.Status == "skipped");
    /// <summary>Categories skipped in documents that are copied.</summary>
    public int SkippedCategories => Documents.Where(d => d.Status != "skipped").Sum(d => d.Categories.Count(c => c.Status == "skipped"));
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
    /// A role with the same permissions in another app. Documents and categories are matched by name; the ones the
    /// target app does not have are created when asked, otherwise their permissions are left out. With Preview, only
    /// the plan is returned. Holders are not copied: the new role has no holders yet.
    /// </summary>
    public CopyRoleToAppResult CopyToApp(CopyRoleToAppModel model)
    {
        scope.Grants.EnsureCanEditRoles();
        var source = Find(model.RoleId);
        var target = Db.Set<App>().AsNoTracking().FirstOrDefault(a => a.Id == model.TargetAppId);
        if (target is null) this.ThrowException("Choose the app to copy the role to");
        if (target!.Id == source.AppId) this.ThrowException("Choose another app: Copy makes a copy in the same app");
        if (!scope.IsPowerUser && !scope.Apps().Any(a => a.Id == target.Id)) this.ThrowException($"You do not manage {target.Name}");

        var name = string.IsNullOrWhiteSpace(model.Name) ? source.Name : model.Name.Trim();
        if (Db.Set<Role>().Any(r => r.AppId == target.Id && r.Name == name))
            this.ThrowException($"{target.Name} already has a role named {name}. Give the copy another name.");

        var claims = Db.Set<DocumentClaim>().AsNoTracking()
            .Where(d => d.RoleId == source.Id && d.RoleClaimId == null && d.Document != null)
            .Select(d => new
            {
                d.Document.Name,
                d.Document.Description,
                d.Document.IsGrantDocument,
                d.IsActive,
                Categories = d.CategoryClaims.Select(c => new
                {
                    c.DocumentCategory.Name,
                    c.DocumentCategory.Description,
                    c.IsActive,
                    Types = c.CategoryTypeClaims.Select(t => new { t.Create, t.Read, t.Update, t.Delete }).ToList(),
                }).ToList(),
            })
            .ToList()
            .OrderBy(d => d.Name)
            .ToList();

        var names = claims.Select(c => c.Name).Distinct().ToList();
        var existing = Db.Set<Document>().Include(d => d.DocumentCategories)
            .Where(d => d.AppId == target.Id && names.Contains(d.Name))
            .ToList()
            .ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);

        static string Crud(bool c, bool r, bool u, bool d) => (c ? "C" : "") + (r ? "R" : "") + (u ? "U" : "") + (d ? "D" : "");

        var result = new CopyRoleToAppResult { Preview = model.Preview, RoleName = name!, TargetAppId = target.Id, TargetAppName = target.Name };
        var role = new Role
        {
            Name = name!,
            Description = string.IsNullOrWhiteSpace(model.Description) ? source.Description ?? "" : model.Description.Trim(),
            AppId = target.Id,
            DocumentClaims = [],
        };

        foreach (var claim in claims)
        {
            var doc = new CopiedDocument { Name = claim.Name, IsActive = claim.IsActive };
            result.Documents.Add(doc);
            existing.TryGetValue(claim.Name, out var targetDoc);
            if (targetDoc is null && !model.CreateMissing)
            {
                doc.Status = "skipped";
                doc.Categories = claim.Categories.Select(c => new CopiedCategory { Name = c.Name, Status = "skipped",
                    Permissions = string.Join(" ", c.Types.Select(t => Crud(t.Create, t.Read, t.Update, t.Delete))) }).ToList();
                continue;
            }
            if (targetDoc is null)
            {
                targetDoc = new Document { Name = claim.Name, Description = claim.Description ?? "", IsGrantDocument = claim.IsGrantDocument, AppId = target.Id, DocumentCategories = [] };
                existing[claim.Name] = targetDoc;
                if (!model.Preview) Db.Set<Document>().Add(targetDoc);
                doc.Status = "created";
            }
            else doc.Status = "matched";
            targetDoc.DocumentCategories ??= [];

            var documentClaim = new DocumentClaim { Document = targetDoc, IsActive = claim.IsActive, CategoryClaims = [] };
            foreach (var category in claim.Categories.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                var copied = new CopiedCategory { Name = category.Name,
                    Permissions = string.Join(" ", category.Types.Select(t => Crud(t.Create, t.Read, t.Update, t.Delete))) };
                doc.Categories.Add(copied);
                var targetCategory = targetDoc.DocumentCategories.FirstOrDefault(c => string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase));
                if (targetCategory is null && !model.CreateMissing && doc.Status == "matched")
                {
                    copied.Status = "skipped";
                    continue;
                }
                if (targetCategory is null)
                {
                    targetCategory = new DocumentCategory { Name = category.Name, Description = category.Description ?? "", Document = targetDoc };
                    targetDoc.DocumentCategories.Add(targetCategory);
                    copied.Status = "created";
                }
                else copied.Status = "matched";

                documentClaim.CategoryClaims.Add(new CategoryClaim
                {
                    DocumentCategory = targetCategory,
                    IsActive = category.IsActive,
                    CategoryTypeClaims = category.Types.Select(t => new CategoryTypeClaim { Create = t.Create, Read = t.Read, Update = t.Update, Delete = t.Delete }).ToList(),
                });
            }
            role.DocumentClaims.Add(documentClaim);
        }

        if (model.Preview) return result;

        Db.Set<Role>().Add(role);
        Db.SaveChanges();
        scope.ClearDocumentCache(target.Id);
        result.RoleId = role.Id;
        return result;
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
