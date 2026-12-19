using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Grants;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// Admin rights: what holders of an Authorization-app role may give to other people, and a person's own narrowing.
/// An action document (the name ends in "Action"): it needs no document of its own, because every call checks itself:
/// only power users set a role's rights; a person's narrowing needs the right to manage administrators; anyone signed
/// in may read their own rights.
/// </summary>
[ApiController]
public class AdminRightsActionController : RnaBaseController
{
    private GrantPolicyService Policies => HttpContext.RequestServices.GetRequiredService<GrantPolicyService>();

    /// <summary>The signed-in administrator's own rights.</summary>
    [HttpGet("mine")]
    public IActionResult GetMine() => Ok(Policies.Mine());

    /// <summary>Admin roles with holders and no policy yet (power users).</summary>
    [HttpGet("roles-without-policy")]
    public IActionResult GetRolesWithoutPolicy() => Ok(Policies.AdminRolesWithoutPolicy());

    [HttpGet("role")]
    public IActionResult GetRole([FromQuery] int roleId) => Ok(Policies.Role(roleId));

    [HttpPut("role")]
    public IActionResult PutRole([FromBody] SaveRolePolicyModel model)
    {
        Policies.SaveRole(model);
        return NoContent();
    }

    [HttpDelete("role")]
    public IActionResult DeleteRole([FromQuery] int roleId)
    {
        Policies.RemoveRole(roleId);
        return NoContent();
    }

    [HttpGet("person")]
    public IActionResult GetPerson([FromQuery] string userId) => Ok(Policies.Person(userId));

    [HttpPut("person")]
    public IActionResult PutPerson([FromBody] SavePersonPolicyModel model)
    {
        Policies.SavePerson(model);
        return NoContent();
    }

    /// <summary>Apps that can go into a policy.</summary>
    [HttpGet("apps")]
    public IActionResult GetApps() => Ok(Policies.CatalogApps());

    /// <summary>Roles, department names and documents with categories of one app, for the policy editor.</summary>
    [HttpGet("catalog")]
    public IActionResult GetCatalog([FromQuery] int appId) => Ok(Policies.Catalog(appId));
}
