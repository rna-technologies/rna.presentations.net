using rna.Authorization.Application.Management.Grants;

namespace rna.Authorization.Application.Management.Access;

public class CrudFlags
{
    public bool Create { get; set; }
    public bool Read { get; set; }
    public bool Update { get; set; }
    public bool Delete { get; set; }

    public bool Any => Create || Read || Update || Delete;

    public bool Has(Crud action) => action switch
    {
        Crud.Create => Create,
        Crud.Read => Read,
        Crud.Update => Update,
        _ => Delete,
    };
}

public class OwnCategoryModel
{
    public int CategoryId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>What the role gives.</summary>
    public CrudFlags Role { get; set; } = new();
    /// <summary>The person's own permission (when the document is set for them).</summary>
    public CrudFlags Own { get; set; } = new();
    /// <summary>What the administrator may switch on (their ceiling, or what the role already gives).</summary>
    public CrudFlags CanGive { get; set; } = new();
}

public class OwnDocumentModel
{
    public int DocumentId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Set for this person: their own permissions replace the role's on this document.</summary>
    public bool Own { get; set; }
    public List<OwnCategoryModel> Categories { get; set; } = [];
}

public class OwnPermissionsModel
{
    public int ScopeClaimId { get; set; }
    public string? FullName { get; set; }
    public string? AppName { get; set; }
    public string? GroupName { get; set; }
    public string? DepartmentName { get; set; }
    public string? RoleName { get; set; }
    /// <summary>Own permissions are in use on this line.</summary>
    public bool UseOwn { get; set; }
    public bool CanEdit { get; set; }
    public string? Problem { get; set; }
    /// <summary>The administrator's ceiling limits what they may switch on.</summary>
    public bool Limited { get; set; }
    public List<OwnDocumentModel> Documents { get; set; } = [];
}

public class SaveOwnCategory : CrudFlags
{
    public int CategoryId { get; set; }
}

public class SaveOwnDocument
{
    public int DocumentId { get; set; }
    public bool Own { get; set; }
    public List<SaveOwnCategory> Categories { get; set; } = [];
}

public class SaveOwnPermissionsModel
{
    public int ScopeClaimId { get; set; }
    public bool UseOwn { get; set; }
    /// <summary>Only the documents listed are changed.</summary>
    public List<SaveOwnDocument> Documents { get; set; } = [];
}

/// <summary>
/// A person's own permissions on one access line: for chosen documents, their own create/read/update/delete per
/// category replaces what the role gives (the claim builder already reads these: a document claim on the role claim,
/// used when ApplyCustomClaims is on). An administrator limited by admin rights may switch on only what their
/// permission ceiling allows, or what the role already gives.
/// </summary>
public sealed class OwnPermissionsService(AdminScope scope)
{
    private DbContext Db => scope.Db;
    private GrantService Grants => scope.Grants;

    private ScopeClaim Line(int scopeClaimId)
    {
        var line = scope.Claims().Include(c => c.RoleClaim).FirstOrDefault(c => c.Id == scopeClaimId);
        if (line is null) this.ThrowException("The access line could not be found, or you do not manage it.");
        if (line!.RoleClaim is null || line.RoleClaim.RoleId is null) this.ThrowException("Give this access line a role first.");
        return line;
    }

    private sealed record Flag(int DocumentClaimId, int DocumentId, int CategoryId, bool Create, bool Read, bool Update, bool Delete);

    private List<Flag> Flags(IQueryable<DocumentClaim> claims) => Db.Set<CategoryTypeClaim>().AsNoTracking()
        .Where(t => claims.Select(d => d.Id).Contains(t.CategoryClaim.DocumentClaimId))
        .Select(t => new Flag(t.CategoryClaim.DocumentClaimId, t.CategoryClaim.DocumentClaim.DocumentId ?? 0, t.CategoryClaim.DocumentCategoryId,
            t.Create, t.Read, t.Update, t.Delete))
        .ToList();

    private static CrudFlags Merge(IEnumerable<Flag> flags) => new()
    {
        Create = flags.Any(f => f.Create),
        Read = flags.Any(f => f.Read),
        Update = flags.Any(f => f.Update),
        Delete = flags.Any(f => f.Delete),
    };

    public OwnPermissionsModel Get(int scopeClaimId)
    {
        var line = Line(scopeClaimId);
        var roleClaim = line.RoleClaim;
        var info = Db.Set<ScopeClaim>().AsNoTracking().Where(c => c.Id == line.Id).Select(c => new
        {
            c.User.FullName,
            AppName = c.App.Name,
            GroupName = c.Group.Name,
            DepartmentName = c.Department.Name,
            RoleName = c.RoleClaim.Role.Name,
        }).First();

        var problem = Grants.FullyGoverned || Grants.For(line.GroupId).Mode == RightsMode.Governed
            ? TryProblem(() => Grants.EnsureCanEditPermissions(line.Id)) : null;
        var ceiling = Grants.CeilingFor(line.Id);

        var documents = Db.Set<Document>().AsNoTracking().Where(d => d.AppId == line.AppId).OrderBy(d => d.Name)
            .Select(d => new { d.Id, d.Name, Categories = d.DocumentCategories.OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToList() })
            .ToList();

        var roleFlags = Flags(Db.Set<DocumentClaim>().Where(d => d.RoleId == roleClaim.RoleId && d.IsActive));
        var ownClaims = Db.Set<DocumentClaim>().AsNoTracking().Where(d => d.RoleClaimId == roleClaim.Id).Select(d => new { d.Id, d.DocumentId }).ToList();
        var ownFlags = Flags(Db.Set<DocumentClaim>().Where(d => d.RoleClaimId == roleClaim.Id));

        return new OwnPermissionsModel
        {
            ScopeClaimId = line.Id,
            FullName = info.FullName,
            AppName = info.AppName,
            GroupName = info.GroupName,
            DepartmentName = info.DepartmentName,
            RoleName = info.RoleName,
            UseOwn = roleClaim.ApplyCustomClaims,
            CanEdit = problem is null,
            Problem = problem,
            Limited = ceiling is not null && !ceiling.All,
            Documents = documents.Select(d => new OwnDocumentModel
            {
                DocumentId = d.Id,
                Name = d.Name,
                Own = ownClaims.Any(o => o.DocumentId == d.Id),
                Categories = d.Categories.Select(c =>
                {
                    var role = Merge(roleFlags.Where(f => f.DocumentId == d.Id && f.CategoryId == c.Id));
                    return new OwnCategoryModel
                    {
                        CategoryId = c.Id,
                        Name = c.Name,
                        Role = role,
                        Own = Merge(ownFlags.Where(f => f.DocumentId == d.Id && f.CategoryId == c.Id)),
                        CanGive = new CrudFlags
                        {
                            Create = ceiling is null || role.Create || ceiling.Allows(d.Id, c.Id, Crud.Create),
                            Read = ceiling is null || role.Read || ceiling.Allows(d.Id, c.Id, Crud.Read),
                            Update = ceiling is null || role.Update || ceiling.Allows(d.Id, c.Id, Crud.Update),
                            Delete = ceiling is null || role.Delete || ceiling.Allows(d.Id, c.Id, Crud.Delete),
                        },
                    };
                }).ToList(),
            }).ToList(),
        };
    }

    public void Save(SaveOwnPermissionsModel model)
    {
        var line = Line(model.ScopeClaimId);
        var roleClaim = line.RoleClaim;
        Grants.EnsureCanEditPermissions(line.Id);
        var ceiling = Grants.CeilingFor(line.Id);

        var documentIds = model.Documents.Select(d => d.DocumentId).Distinct().ToList();
        var documents = Db.Set<Document>().AsNoTracking().Where(d => documentIds.Contains(d.Id))
            .Select(d => new { d.Id, d.Name, d.AppId, Categories = d.DocumentCategories.Select(c => new { c.Id, c.Name }).ToList() })
            .ToList();
        var roleFlags = Flags(Db.Set<DocumentClaim>().Where(d => d.RoleId == roleClaim.RoleId && d.IsActive && documentIds.Contains(d.DocumentId!.Value)));
        var ownFlags = Flags(Db.Set<DocumentClaim>().Where(d => d.RoleClaimId == roleClaim.Id && documentIds.Contains(d.DocumentId!.Value)));

        // Check everything before changing anything.
        foreach (var change in model.Documents.Where(d => d.Own))
        {
            var document = documents.FirstOrDefault(d => d.Id == change.DocumentId);
            if (document is null || document.AppId != line.AppId) this.ThrowException("A document is not a document of this app.");
            foreach (var category in change.Categories)
            {
                var name = document!.Categories.FirstOrDefault(c => c.Id == category.CategoryId)?.Name;
                if (name is null) this.ThrowException($"A category is not a category of {document.Name}.");
                if (ceiling is null) continue;
                var role = Merge(roleFlags.Where(f => f.DocumentId == document.Id && f.CategoryId == category.CategoryId));
                var before = Merge(ownFlags.Where(f => f.DocumentId == document.Id && f.CategoryId == category.CategoryId));
                foreach (var action in Enum.GetValues<Crud>())
                {
                    // Switching on: allowed within the ceiling, or when the role already gives it, or it was on already.
                    if (category.Has(action) && !role.Has(action) && !before.Has(action) && !ceiling.Allows(document.Id, category.CategoryId, action))
                        this.ThrowException($"Your admin rights do not let you give {action.ToString().ToLowerInvariant()} on {document.Name} ({name}).");
                }
            }
        }

        var existing = Db.Set<DocumentClaim>()
            .Include(d => d.CategoryClaims).ThenInclude(c => c.CategoryTypeClaims)
            .Where(d => d.RoleClaimId == roleClaim.Id && documentIds.Contains(d.DocumentId!.Value))
            .ToList();

        foreach (var change in model.Documents)
        {
            var claim = existing.FirstOrDefault(d => d.DocumentId == change.DocumentId);
            if (claim is not null)
            {
                foreach (var cc in claim.CategoryClaims ?? []) Db.RemoveRange(cc.CategoryTypeClaims ?? []);
                Db.RemoveRange(claim.CategoryClaims ?? []);
                if (!change.Own)
                {
                    Db.Remove(claim);
                    continue;
                }
            }
            if (!change.Own) continue;

            claim ??= Db.Set<DocumentClaim>().Add(new DocumentClaim
            {
                DocumentId = change.DocumentId,
                RoleClaimId = roleClaim.Id,
                IsActive = true,
            }).Entity;
            claim.IsActive = true;
            claim.CategoryClaims = change.Categories.Where(c => c.Any).Select(c => new CategoryClaim
            {
                DocumentCategoryId = c.CategoryId,
                IsActive = true,
                CategoryTypeClaims = [new CategoryTypeClaim { Create = c.Create, Read = c.Read, Update = c.Update, Delete = c.Delete }],
            }).ToList();
        }

        var tracked = Db.Set<RoleClaim>().First(r => r.Id == roleClaim.Id);
        tracked.ApplyCustomClaims = model.UseOwn;
        Db.SaveChanges();
        scope.ClearDocumentCache(line.AppId);
    }

    private static string? TryProblem(Action check)
    {
        try { check(); return null; }
        catch (Exception ex) { return ex.InnerException?.Message ?? ex.Message; }
    }
}
