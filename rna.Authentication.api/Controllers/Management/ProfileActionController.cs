using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Profile;

namespace rna.Authentication.api.Controllers.Management;

/// <summary>
/// My profile ({appName}/ProfileAction): the signed-in person's own account, from any app. An action document (the
/// name ends in "Action"), so any signed-in user may call it without a document permission: it only ever touches their
/// own account. The sections the signed-in app hides (Authorization → Settings) are refused.
/// </summary>
[ApiController]
public class ProfileActionController : RnaBaseController
{
    private ProfileService Profile => HttpContext.RequestServices.GetRequiredService<ProfileService>();

    [HttpGet]
    public async Task<IActionResult> Get() => Ok(await Profile.GetAsync().ConfigureAwait(false));

    [HttpPut("details")]
    public async Task<IActionResult> PutDetails([FromBody] SaveProfileDetailsModel model) => Ok(await Profile.SaveDetailsAsync(model).ConfigureAwait(false));

    [HttpPut("photo")]
    [RequestSizeLimit(1_048_576)]
    public async Task<IActionResult> PutPhoto([FromBody] SaveProfilePhotoModel model) => Ok(await Profile.SavePhotoAsync(model).ConfigureAwait(false));

    [HttpDelete("photo")]
    public async Task<IActionResult> DeletePhoto() => Ok(await Profile.RemovePhotoAsync().ConfigureAwait(false));

    /// <summary>The picture itself. Anonymous because an img tag sends no token; the address holds the user id.</summary>
    [HttpGet("photo/{userId}")]
    [AllowAnonymous]
    public IActionResult GetPhoto(string userId)
    {
        if (Profile.PhotoFile(userId) is not { } file) return NotFound();
        Response.Headers.CacheControl = "public, max-age=604800";
        return PhysicalFile(file.Path, file.ContentType);
    }

    [HttpPost("contact/code")]
    public async Task<IActionResult> PostContactCode([FromBody] ContactCodeRequestModel model) => Ok(await Profile.SendContactCodeAsync(model).ConfigureAwait(false));

    /// <summary>The code already sent, if it can still be entered ("I have a code"); 204 when there is none.</summary>
    [HttpGet("contact/pending")]
    public async Task<IActionResult> GetContactPending([FromQuery] string kind)
        => await Profile.PendingContactAsync(kind).ConfigureAwait(false) is { } sent ? Ok(sent) : NoContent();

    [HttpPost("contact/confirm")]
    public async Task<IActionResult> PostContactConfirm([FromBody] ContactCodeConfirmModel model) => Ok(await Profile.ConfirmContactAsync(model).ConfigureAwait(false));

    [HttpPut("password")]
    public async Task<IActionResult> PutPassword([FromBody] ChangeProfilePasswordModel model)
    {
        await Profile.ChangePasswordAsync(model.CurrentPassword, model.NewPassword).ConfigureAwait(false);
        return Ok(await Profile.GetAsync().ConfigureAwait(false));
    }

    /// <summary>Two-step sign-in: the authenticator app, recovery codes, and what this app asks for.</summary>
    [HttpGet("two-step")]
    public async Task<IActionResult> GetTwoStep() => Ok(await Profile.TwoStepAsync().ConfigureAwait(false));

    /// <summary>A new authenticator key and QR code; then confirm with the first code.</summary>
    [HttpPost("two-step/authenticator")]
    public async Task<IActionResult> PostAuthenticator() => Ok(await Profile.StartAuthenticatorAsync().ConfigureAwait(false));

    /// <summary>Turns the authenticator on; answers the recovery codes (shown once).</summary>
    [HttpPost("two-step/authenticator/confirm")]
    public async Task<IActionResult> PostAuthenticatorConfirm([FromBody] TwoStepCodeModel model)
        => Ok(new { recoveryCodes = await Profile.ConfirmAuthenticatorAsync(model?.Code).ConfigureAwait(false) });

    [HttpPost("two-step/authenticator/remove")]
    public async Task<IActionResult> PostAuthenticatorRemove([FromBody] TwoStepCodeModel model)
    {
        await Profile.RemoveAuthenticatorAsync(model?.Password).ConfigureAwait(false);
        return Ok(await Profile.TwoStepAsync().ConfigureAwait(false));
    }

    /// <summary>New recovery codes; the old ones stop working.</summary>
    [HttpPost("two-step/recovery-codes")]
    public async Task<IActionResult> PostRecoveryCodes([FromBody] TwoStepCodeModel model)
        => Ok(new { recoveryCodes = await Profile.NewRecoveryCodesAsync(model?.Password).ConfigureAwait(false) });

    /// <summary>Options for adding a passkey (navigator.credentials.create).</summary>
    [HttpPost("passkeys/options")]
    public async Task<IActionResult> PostPasskeyOptions() => Content(await Profile.StartPasskeyAsync().ConfigureAwait(false), "application/json");

    /// <summary>The browser's answer to create(): keeps the passkey.</summary>
    [HttpPost("passkeys")]
    public async Task<IActionResult> PostPasskey([FromBody] PasskeyModel model) => Ok(await Profile.AddPasskeyAsync(model?.Name, model?.Credential).ConfigureAwait(false));

    [HttpPut("passkeys/{id:int}")]
    public async Task<IActionResult> PutPasskey(int id, [FromBody] PasskeyModel model) => Ok(await Profile.RenamePasskeyAsync(id, model?.Name).ConfigureAwait(false));

    [HttpDelete("passkeys/{id:int}")]
    public async Task<IActionResult> DeletePasskey(int id) => Ok(await Profile.RemovePasskeyAsync(id).ConfigureAwait(false));

    [HttpPost("microsoft/unlink")]
    public async Task<IActionResult> PostMicrosoftUnlink() => Ok(await Profile.UnlinkMicrosoftAsync().ConfigureAwait(false));

    public class PasskeyModel
    {
        public string? Name { get; set; }
        public string? Credential { get; set; }
    }

    public class TwoStepCodeModel
    {
        public string? Code { get; set; }
        public string? Password { get; set; }
    }

    /// <summary>Signs the person out of every device, this one included: they sign in again.</summary>
    [HttpPost("sign-out-everywhere")]
    public async Task<IActionResult> PostSignOutEverywhere()
    {
        await Profile.SignOutEverywhereAsync().ConfigureAwait(false);
        return NoContent();
    }

    [HttpGet("access")]
    public IActionResult GetAccess() => Ok(Profile.Access());

    [HttpGet("activity")]
    public IActionResult GetActivity([FromQuery] int? days) => Ok(Profile.Activity(days));
}
