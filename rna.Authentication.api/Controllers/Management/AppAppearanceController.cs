using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Profile;
using rna.Authorization.Application.Management.Settings;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// Authorization → Settings: each app's look (theme and branding), and whether the app may change it from its own
/// Settings. Needs the AppAppearance document in the Authorization app; only apps the administrator manages.
/// </summary>
[ApiController]
[AllowAnyDocumentCategory]
public class AppAppearanceController : RnaBaseController
{
    private AppAppearanceService Appearance => HttpContext.RequestServices.GetRequiredService<AppAppearanceService>();

    /// <summary>Every app the administrator manages, with its look; one app with ?appId.</summary>
    [HttpGet]
    public IActionResult Get([FromQuery] int? appId) => appId is { } id ? Ok(Appearance.Get(id)) : Ok(Appearance.List());

    [HttpPut]
    public IActionResult Put([FromBody] SaveAppAppearanceModel model) => Ok(Appearance.Save(model));

    /// <summary>Which sections of My profile each app the administrator manages shows.</summary>
    [HttpGet("profile")]
    public IActionResult GetProfile() => Ok(HttpContext.RequestServices.GetRequiredService<ProfileSettingsService>().List());

    [HttpPut("profile")]
    public IActionResult PutProfile([FromBody] SaveAppProfileSettingsModel model)
        => Ok(HttpContext.RequestServices.GetRequiredService<ProfileSettingsService>().Save(model));

    /// <summary>Back to the default look.</summary>
    [HttpDelete]
    public IActionResult Delete([FromQuery] int appId)
    {
        Appearance.Reset(appId);
        return NoContent();
    }
}
