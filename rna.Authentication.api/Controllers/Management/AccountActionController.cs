using rna.Exceptions.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace rna.Authentication.api.Controllers.Management;

public class ChangeOwnPasswordModel
{
    public string CurrentPassword { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

/// <summary>
/// The signed-in user's own account. An action document (the name ends in "Action"): any signed-in user may call it,
/// with no document permission, because it only ever touches their own account.
/// </summary>
[ApiController]
public class AccountActionController : RnaBaseController
{
    private UserManager<User> Users => HttpContext.RequestServices.GetRequiredService<UserManager<User>>();

    /// <summary>Whether the user must choose a new password before going on.</summary>
    [HttpGet("password-state")]
    public async Task<IActionResult> GetPasswordState()
    {
        var user = await Users.FindByIdAsync(LoggedUserId).ConfigureAwait(false);
        if (user is null) return NotFound();
        return Ok(new { PasswordChangeRequired = user.NextLoginChangePassword, user.FullName });
    }

    [HttpPut("change-password")]
    public async Task<IActionResult> PutChangePassword([FromBody] ChangeOwnPasswordModel model)
    {
        // The same change as My profile → Security, which also records it in the activity log. Not subject to the
        // app's profile sections: a password an administrator asked for must always be changeable.
        await HttpContext.RequestServices.GetRequiredService<rna.Authorization.Application.Management.Profile.ProfileService>()
            .ChangePasswordAsync(model.CurrentPassword, model.NewPassword, checkSection: false).ConfigureAwait(false);
        return NoContent();
    }
}
