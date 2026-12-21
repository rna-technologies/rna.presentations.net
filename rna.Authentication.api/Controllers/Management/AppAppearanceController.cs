using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Profile;
using rna.Authorization.Application.Management.Settings;
using rna.Authorization.Application.Management.SignIn;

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

    /// <summary>Shows or hides the theme buttons (Appearance, light/dark) in an app.</summary>
    [HttpPut("theme-buttons")]
    public IActionResult PutThemeButtons([FromQuery] int appId, [FromBody] ThemeButtonsModel model) => Ok(Appearance.SetThemeButtons(appId, model?.Show ?? false));

    /// <summary>The page design (Elegant or Classic) and whether it applies to the entire app or only the app, group and department lists.</summary>
    [HttpPut("layout")]
    public IActionResult PutLayout([FromQuery] int appId, [FromBody] AppLayoutModel model) => Ok(Appearance.SetLayout(appId, model));

    public class ThemeButtonsModel
    {
        public bool Show { get; set; }
    }

    /// <summary>Which sections of My profile each app the administrator manages shows.</summary>
    [HttpGet("profile")]
    public IActionResult GetProfile() => Ok(HttpContext.RequestServices.GetRequiredService<ProfileSettingsService>().List());

    [HttpPut("profile")]
    public IActionResult PutProfile([FromBody] SaveAppProfileSettingsModel model)
        => Ok(HttpContext.RequestServices.GetRequiredService<ProfileSettingsService>().Save(model));

    /// <summary>How people sign in to each app the administrator manages (Settings → Sign-in).</summary>
    [HttpGet("sign-in")]
    public IActionResult GetSignIn() => Ok(Rules.Apps());

    /// <summary>People whose own sign-in rule wins over the app rules.</summary>
    [HttpGet("sign-in/people")]
    public IActionResult GetSignInPeople() => Ok(Rules.People());

    [HttpPut("sign-in")]
    public IActionResult PutSignIn([FromQuery] int appId, [FromBody] SaveSignInRuleModel model) => Ok(Rules.SaveApp(appId, model));

    /// <summary>Back to the default: password or one-time code, no second step.</summary>
    [HttpDelete("sign-in")]
    public IActionResult DeleteSignIn([FromQuery] int appId)
    {
        Rules.ResetApp(appId);
        return NoContent();
    }

    /// <summary>The Active Directory connection (power users).</summary>
    [HttpGet("directory")]
    public IActionResult GetDirectory() => Ok(Directory.Get());

    [HttpPut("directory")]
    public IActionResult PutDirectory([FromBody] DirectorySettingsModel model) => Ok(Directory.Save(model));

    /// <summary>Tries a Windows account and password; nothing is saved.</summary>
    [HttpPost("directory/test")]
    public IActionResult PostDirectoryTest([FromBody] DirectoryTestModel model) => Ok(Directory.Test(model));

    /// <summary>Passkeys and sign-in with Microsoft (power users).</summary>
    [HttpGet("sign-in-providers")]
    public IActionResult GetSignInProviders() => Ok(Providers.Get());

    [HttpPut("sign-in-providers")]
    public IActionResult PutSignInProviders([FromBody] SignInProvidersModel model) => Ok(Providers.Save(model));

    private SignInProviderService Providers => HttpContext.RequestServices.GetRequiredService<SignInProviderService>();
    private SignInRuleService Rules => HttpContext.RequestServices.GetRequiredService<SignInRuleService>();
    private DirectoryService Directory => HttpContext.RequestServices.GetRequiredService<DirectoryService>();

    /// <summary>Back to the default look.</summary>
    [HttpDelete]
    public IActionResult Delete([FromQuery] int appId)
    {
        Appearance.Reset(appId);
        return NoContent();
    }
}
