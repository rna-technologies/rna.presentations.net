using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Settings;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// An app's own Settings → Appearance ({appName}/AppTheme): the signed-in app's look. Needs the AppTheme document in
/// that app (added to it when Authorization allows the app to change its look); saving also needs that allowance.
/// </summary>
[ApiController]
[AllowAnyDocumentCategory]
public class AppThemeController : RnaBaseController
{
    private AppAppearanceService Appearance => HttpContext.RequestServices.GetRequiredService<AppAppearanceService>();

    [HttpGet]
    public IActionResult Get() => Ok(Appearance.Mine());

    [HttpPut]
    public IActionResult Put([FromBody] SaveAppAppearanceModel model) => Ok(Appearance.SaveMine(model));
}
