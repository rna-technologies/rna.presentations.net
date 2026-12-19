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
        if (string.IsNullOrWhiteSpace(model.NewPassword)) this.ThrowException("Enter a new password");
        if (model.NewPassword == model.CurrentPassword) this.ThrowException("Choose a password different from the current one");
        var user = await Users.FindByIdAsync(LoggedUserId).ConfigureAwait(false);
        if (user is null) return NotFound();

        var result = await Users.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword).ConfigureAwait(false);
        if (!result.Succeeded) this.ThrowException(string.Join(" ", result.Errors.Select(e => e.Description)));

        if (user.NextLoginChangePassword)
        {
            user.NextLoginChangePassword = false;
            await Users.UpdateAsync(user).ConfigureAwait(false);
        }
        return NoContent();
    }
}
