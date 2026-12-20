using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Settings;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// The look of the app in the route ({appName}/AppAppearanceAction), read by every app when it starts.
/// Anonymous, so the sign-in page has it too; it holds nothing private (theme, display name, tagline, logo).
/// </summary>
[ApiController]
public class AppAppearanceActionController : RnaBaseController
{
    private AppAppearanceService Appearance => HttpContext.RequestServices.GetRequiredService<AppAppearanceService>();

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Get() => Ok(Appearance.ForApp(RouteData.Values["appName"]?.ToString()));
}
