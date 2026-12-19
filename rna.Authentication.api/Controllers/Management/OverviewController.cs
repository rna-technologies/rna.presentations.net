using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// Counts for the home page and the app pages. A document of its own ("Overview"): add it with Documents → Find new
/// documents, then give it to the roles that should see it. Power users see it at once.
/// </summary>
[ApiController]
[AllowParentGroupEdits]
[AllowAnyDocumentCategory]
public class OverviewController : RnaBaseController
{
    private OverviewService Service => HttpContext.RequestServices.GetRequiredService<OverviewService>();

    [HttpGet]
    public IActionResult Get() => Ok(Service.Overview());

    [HttpGet("apps")]
    public IActionResult GetApps() => Ok(Service.Apps());

    [HttpGet("apps/{appId:int}")]
    public IActionResult GetApp(int appId) => Ok(Service.App(appId));
}
