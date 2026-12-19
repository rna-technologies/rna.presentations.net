using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace rna.Authorization.Application.Management.Grants;

/// <summary>
/// On the Role, Document and DocumentCategory controllers: changes (anything but GET) are refused to administrators
/// whose admin rights are limited by a policy. What a role allows is shared by every holder in every group, so only
/// power users change it once policies are in use; admin roles without a policy keep today's behaviour.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RoleEditingAttribute : Attribute, IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (HttpMethods.IsGet(context.HttpContext.Request.Method)) return;
        context.HttpContext.RequestServices.GetRequiredService<GrantService>().EnsureCanEditRoles();
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
