using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Data;
using rna.Notifications.Email;
using rna.Notifications.Sms;

namespace rna.Authorization.Application.Management.Accounts;

public class PasswordResetOutcome
{
    public string? EmailSentTo { get; set; }
    public string? SmsSentTo { get; set; }
    public bool PasswordChangeRequired { get; set; }
    /// <summary>What could not be done, in words for the administrator (no email address, SMS failed, …).</summary>
    public List<string> Problems { get; set; } = [];
}

/// <summary>
/// After an administrator resets someone's password (User/reset-password): tells the person the new password by email
/// and/or SMS, and can ask them to choose their own at the next sign-in. Only what the request asks for is done, so
/// callers that ask for nothing keep the old behaviour.
/// </summary>
public sealed class PasswordResetNotifier(UserManager<User> users, AuthorizationAdminContext admin, IServiceProvider services, IHttpContextAccessor http)
{
    public async Task<PasswordResetOutcome> AfterResetAsync(string userId, string newPassword, bool email, bool sms, bool requireChange)
    {
        var started = DateTime.UtcNow;
        var user = await users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) this.ThrowException("The user could not be found");
        var outcome = new PasswordResetOutcome();

        if (requireChange && !user!.NextLoginChangePassword)
        {
            user.NextLoginChangePassword = true;
            var saved = await users.UpdateAsync(user).ConfigureAwait(false);
            if (!saved.Succeeded) outcome.Problems.Add("They could not be asked to choose a new password: " + string.Join(" ", saved.Errors.Select(e => e.Description)));
        }
        outcome.PasswordChangeRequired = user!.NextLoginChangePassword;

        var name = string.IsNullOrWhiteSpace(user.FirstName) ? user.FullName : user.FirstName;
        var then = outcome.PasswordChangeRequired ? " You will be asked to choose your own password when you sign in." : "";

        if (email)
        {
            if (string.IsNullOrWhiteSpace(user.Email)) outcome.Problems.Add("No email was sent: they have no email address.");
            else
            {
                try
                {
                    var sender = services.GetService<IEmailService>() ?? throw new InvalidOperationException("email is not set up on the server");
                    sender.Send(new EmailMessageMini
                    {
                        ToAddress = user.Email!,
                        Subject = "Your password was reset",
                        Content = $"Hello {name},\n\nAn administrator reset the password of your account.\n\nUser name: {user.UserName}\nNew password: {newPassword}\n\n{then.Trim()}\nIf you did not expect this, contact your administrator.",
                    });
                    outcome.EmailSentTo = user.Email;
                }
                catch (Exception ex)
                {
                    outcome.Problems.Add($"The email to {user.Email} could not be sent: {ex.Message}");
                }
            }
        }

        if (sms)
        {
            var phone = Recipient(user);
            if (phone is null) outcome.Problems.Add("No SMS was sent: they have no phone number.");
            else
            {
                try
                {
                    var sender = services.GetService<ISmsService>() ?? throw new InvalidOperationException("SMS is not set up on the server");
                    var res = await sender.SendAsync<string>(new RnaSmsRequest
                    {
                        Body = new { recipients = new[] { phone }, msg = $"Your password was reset. User name: {user.UserName}. New password: {newPassword}.{then}" },
                    }).ConfigureAwait(false);
                    if (res?.HttpResponseMessage is { IsSuccessStatusCode: false } r) throw new InvalidOperationException($"the SMS provider answered {(int)r.StatusCode}");
                    outcome.SmsSentTo = phone;
                }
                catch (Exception ex)
                {
                    outcome.Problems.Add($"The SMS to {phone} could not be sent: {ex.Message}");
                }
            }
        }

        if (http.HttpContext is { } context)
        {
            var sent = new[] { outcome.EmailSentTo is null ? null : "email", outcome.SmsSentTo is null ? null : "SMS" }.Where(s => s is not null);
            await SignInAudit.RecordAsync(admin, context, SignInAudit.PasswordReset, true, user.Id, user.UserName, null,
                null, started, null, sent.Any() ? "Sent by " + string.Join(" and ", sent) : "Not sent").ConfigureAwait(false);
        }
        return outcome;
    }

    /// <summary>Digits only, with the country code in front when there is one (233244123456): as the SMS provider takes it.</summary>
    private static string? Recipient(User user)
    {
        var number = new string((user.PhoneNumber ?? "").Where(char.IsDigit).ToArray());
        if (number.Length < 6) return null;
        var zip = new string((user.ZipCode ?? "").Where(char.IsDigit).ToArray());
        if (zip.Length == 0 || number.StartsWith(zip) && number.Length > 10) return number;
        return zip + number.TrimStart('0');
    }
}
