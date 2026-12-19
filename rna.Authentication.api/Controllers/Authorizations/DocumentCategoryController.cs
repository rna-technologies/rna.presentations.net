using rna.Core.Identity.Infrastructure.Pageables;

namespace rna.Authentication.api.Controllers.Authorizations;

[AllowParentGroupEdits]
[rna.Authorization.Application.Management.Grants.RoleEditing]
public class DocumentCategoryController : RnaBaseController
{

    public DocumentCategoryController() : base(new string[] { "name" }) { }

    [HttpGet]
    public async Task<IActionResult> Get(UrlQueryParams param, [FromQuery] int? documentId = null)
    {
        var queryable = Identity.Entity<DocumentCategory>().Get();
        // Optional: only the categories of one document (callers that leave it out get every category, as before).
        if (documentId is int docId) queryable = queryable.Where(c => c.DocumentId == docId);

        if (param.Id != null)
        {
            var role = queryable.FirstOrDefault(a => a.Id == param.Id);
            return Ok(role);
        }

        var pagable = queryable.ToPageable<DocumentCategoryPageable>(Identity.DbContext(), param);

        return Ok(pagable);
    }

    [HttpPost]
    [AllowAnyDocumentCategory]
    public async Task<IActionResult> Post([FromBody] DocumentCategory model)
    {
        var DocumentCategory = await Identity.CreateAsync(model).ConfigureAwait(false);
        return Created("DocumentCategory", new { DocumentCategory.Id });
    }

    [HttpPut]
    [AllowAnyDocumentCategory]
    public async Task<IActionResult> Put([FromBody] DocumentCategory model)
    {
        var rolePermissionClaim = await Identity.UpdateAsync(model).ConfigureAwait(false);
        return Ok(rolePermissionClaim);
    }
}
