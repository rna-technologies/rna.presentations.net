using rna.Authorization.Application.Management.SignIn;
﻿using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using rna.Authorization.Application.Management;
using rna.Authorization.Application.Management.Access;
using rna.Core.Infrastructure.Logics.Users.Validations;
using rna.Core.Infrastructure.Logics.Users.Validations.Models;
using rna.Authorization.Application.Management.Accounts;
using rna.Authorization.Application.Management.Audit;
//using Authorization.Application.Logics.Users.Models.EditModels;
using rna.Core.Base.Infrastructure;
using rna.Core.Infrastructure.Logics.Users.Models.EditModels;
using rna.Exceptions.Extensions;
using System.IO;
using System.Threading;

namespace rna.Authentication.api.Controllers.Authorizations
{
    [ApiController]
    [AllowParentGroupEdits]
    public class UserController : UserBaseController
    {
        public UserController() : base(new string[] { "fullname", "userName" }) { }

        // Profile actions ----------------------------------------------------------------------------------------
        // The package's versions find the user only among people with access to the app you are signed in to
        // (Authorization), so a person who only works in, say, Accounting could be listed but not opened
        // ("The selected user is not available"). These use the same people as the Users list: everyone in the
        // groups you manage, in any app (power users: everyone). Otherwise they do what the package does.

        private AdminScope Admin => HttpContext.RequestServices.GetRequiredService<AdminScope>();
        private UserManager<User> Users => HttpContext.RequestServices.GetRequiredService<UserManager<User>>();

        /// <summary>A person they manage; to change their account, also one their admin rights let them change.</summary>
        private async Task<User> ManagedUserAsync(string userId, string notFound, bool change = true)
        {
            if (change) Admin.EnsureCanManageAccount(userId);
            else Admin.EnsureCanManageUser(userId);
            var user = await Users.FindByIdAsync(userId).ConfigureAwait(false);
            if (user is null || user.IsDeleted) this.ThrowException(notFound);
            return user!;
        }

        private async Task SaveAsync(User user)
        {
            var result = await Users.UpdateAsync(user).ConfigureAwait(false);
            if (!result.Succeeded)
                this.ThrowException($"User update failed. {result.Errors.FirstOrDefault()?.Description ?? ""}");
        }

        public override async Task<IActionResult> GetSelectedUser([FromQuery] string userId, [FromQuery] UrlQueryParams param)
            => Ok((await ManagedUserAsync(userId, "The selected user is not available", change: false).ConfigureAwait(false)).Map<UserSignUpModel>());

        public override async Task<IActionResult> UpdateDefaultUser([FromBody] UserSignUpModel model)
        {
            await Mediator.Send(new ValidateDefaultUser { Model = model, ValidateType = ValidateType.ProfileUpdate }).ConfigureAwait(false);
            var user = await ManagedUserAsync(model?.Id, "Selected user is unavailable").ConfigureAwait(false);
            await SaveAsync(model!.Map(user)).ConfigureAwait(false);
            return NoContent();
        }

        public override async Task<IActionResult> UpdateDefaultUserProperties([FromQuery] string userId, [FromBody] Dictionary<string, object> model)
        {
            var user = await ManagedUserAsync(userId, "Selected user is unavailable").ConfigureAwait(false);
            user.SetValue(model);
            await SaveAsync(user).ConfigureAwait(false);
            return NoContent();
        }

        public override async Task<IActionResult> DeleteUser([FromQuery] string id)
        {
            var user = await ManagedUserAsync(id, "Selected user is unavailable").ConfigureAwait(false);
            user.IsDeleted = true;
            user.DeletedDate = DateTimeOffset.Now;
            await SaveAsync(user).ConfigureAwait(false);
            return NoContent();
        }

        //[HttpGet(Constants.GetUsers)]
        //public override Task<IActionResult> GetUsers([FromQuery] UrlQueryParams param)
        //{
        //    return base.GetUsers(param);
        //}

        //[HttpGet(Constants.GetSelectedUser)]
        //public override Task<IActionResult> GetSelectedUser([FromQuery] string userId, [FromQuery] UrlQueryParams param)
        //{
        //    return base.GetSelectedUser(userId, param);
        //}

        //[HttpPut(Constants.UpdateBusinessUser)]
        //public override Task<IActionResult> UpdateBusinessUser([FromBody] BusinessSignUpModel model)
        //{
        //    return base.UpdateBusinessUser(model);
        //}

        //[HttpPost(Constants.CreateBusinessUser)]
        //public override Task<IActionResult> CreateBusinessUser([FromBody] BusinessSignUpModel model,
        //    [FromQuery] bool? setDefaultRole,
        //    [FromQuery] bool hasPassword = false,
        //    [FromQuery] bool isTellerable = false)
        //{
        //    return base.CreateBusinessUser(model, setDefaultRole, hasPassword, isTellerable);
        //}

        //[HttpPut(Constants.UpdatePersonUser)]
        //public override Task<IActionResult> UpdatePersonUser([FromBody] PersonSignUpModel model)
        //{
        //    return base.UpdatePersonUser(model);
        //}

        //[HttpPost(Constants.CreatePersonUser)]
        //public override Task<IActionResult> CreatePersonUser([FromBody] PersonSignUpModel model,
        //    [FromQuery] bool? setDefaultRole,
        //    [FromQuery] bool hasPassword = false,
        //    [FromQuery] bool isTellerable = false)
        //{
        //    return base.CreatePersonUser(model, setDefaultRole, hasPassword, isTellerable);
        //}







        //[HttpPut(Constants.UpdateDefaultUser)]
        //public override Task<IActionResult> UpdateDefaultUser([FromBody] UserSignUpModel model)
        //{
        //    return base.UpdateDefaultUser(model);
        //}

        //[HttpPut(Constants.UpdateDefaultUserProperties)]
        //public override Task<IActionResult> UpdateDefaultUserProperties([FromQuery] string userId, [FromBody] Dictionary<string, object> model)
        //{
        //    return base.UpdateDefaultUserProperties(userId, model);
        //}

        [HttpPost(Constants.CreateDefaultUser)]
        public override Task<IActionResult> CreateDefaultUser(
            [FromBody] UserSignUpModel userModel,
            [FromQuery] bool? setDefaultRole,
            [FromQuery] bool? hasPassword)
        {
            Admin.Grants.EnsureCanAddPeople();
            return base.CreateDefaultUser(userModel.SetValue(u => u.RegisteredGroupId == SelectedGroupId.Value), setDefaultRole, hasPassword);
        }

        // Passwords: the package changes any user's password; here only people whose account the administrator may change.
        public override Task<IActionResult> ChangeUserPassword([FromBody] ChangeUserPasswordModel model)
        {
            Admin.EnsureCanManageAccount(model?.UserId);
            return base.ChangeUserPassword(model);
        }

        /// <summary>
        /// Resets the password; with ?notifyEmail=true / ?notifySms=true it also sends the new one to the person, and with
        /// ?requireChange=true asks them to choose their own at the next sign-in. Without them it answers 204 as before.
        /// </summary>
        public override async Task<IActionResult> ResetUserPassword([FromBody] ResetUserPasswordModel model)
        {
            Admin.EnsureCanManageAccount(model?.UserId);
            var result = await base.ResetUserPassword(model).ConfigureAwait(false);

            bool Flag(string key) => bool.TryParse(Request.Query[key], out var on) && on;
            bool email = Flag("notifyEmail"), sms = Flag("notifySms"), requireChange = Flag("requireChange");
            if (!email && !sms && !requireChange) return result;

            var outcome = await HttpContext.RequestServices.GetRequiredService<PasswordResetNotifier>()
                .AfterResetAsync(model!.UserId, model.NewPassword, email, sms, requireChange).ConfigureAwait(false);
            return Ok(outcome);
        }

        public override Task<IActionResult> UploadDefaultUsers(CancellationToken cancellationToken)
        {
            Admin.Grants.EnsureCanAddPeople();
            return base.UploadDefaultUsers(cancellationToken);
        }

        //[HttpPut(Constants.ResetUserPassword)]
        //public override Task<IActionResult> ResetUserPassword([FromBody] ResetUserPasswordModel model)
        //{
        //    return base.ResetUserPassword(model);
        //}

        // Management ---------------------------------------------------------------------------------------------
        // Same document (User) and operations as the rest of this controller: GET reads, PUT updates, POST creates.

        private AccountService Accounts => HttpContext.RequestServices.GetRequiredService<AccountService>();

        /// <summary>Users with their status: turned off, locked, access count, last sign-in.</summary>
        [HttpGet("directory")]
        [AllowAnyDocumentCategory]
        public IActionResult GetDirectory([FromQuery] AccountFilter filter, [FromQuery] UrlQueryParams param)
            => Ok(Accounts.Directory(filter, param));

        [HttpGet("directory/export")]
        [AllowAnyDocumentCategory]
        public IActionResult ExportDirectory([FromQuery] AccountFilter filter, [FromQuery] string searchValue)
        {
            var sb = new StringBuilder("Name,User name,Email,Phone,Status,Access lines,Active lines,Teller,Must change password,Last sign-in (UTC)\n");
            foreach (var u in Accounts.All(filter, searchValue))
            {
                var status = u.IsDisabled ? "Turned off" : u.LockedUntil != null ? "Locked" : "Active";
                sb.AppendLine(string.Join(',', new[] { u.FullName, u.UserName, u.Email, u.PhoneNumber, status, u.AccessCount.ToString(), u.ActiveAccessCount.ToString(),
                    u.IsTellerable ? "Yes" : "No", u.PasswordChangeRequired ? "Yes" : "No", u.LastSignIn?.ToString("yyyy-MM-dd HH:mm") }.Select(ActivityService.CsvCell)));
            }
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"users-{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpGet("account")]
        [AllowAnyDocumentCategory]
        public IActionResult GetAccount([FromQuery] string userId) => Ok(Accounts.Account(userId));

        /// <summary>Turns sign-in off or on for a user (an administrator's hold; nothing is deleted).</summary>
        [HttpPut("account-status")]
        [AllowAnyDocumentCategory]
        public IActionResult PutAccountStatus([FromBody] AccountStatusModel model)
        {
            Accounts.SetDisabled(model);
            return NoContent();
        }

        [HttpPut("unlock")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PutUnlock([FromQuery] string userId)
        {
            await Accounts.Unlock(userId).ConfigureAwait(false);
            return NoContent();
        }

        /// <summary>How the user signs in: their own rule (or each app's), Windows account, authenticator.</summary>
        [HttpGet("sign-in")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> GetSignIn([FromQuery] string userId) => Ok(await SignInRules.UserAsync(userId).ConfigureAwait(false));

        /// <summary>Gives the user their own sign-in rule, used in every app instead of the app's.</summary>
        [HttpPut("sign-in")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PutSignIn([FromQuery] string userId, [FromBody] SaveSignInRuleModel model)
        {
            SignInRules.SaveUser(userId, model);
            return Ok(await SignInRules.UserAsync(userId).ConfigureAwait(false));
        }

        /// <summary>Back to the rule of each app.</summary>
        [HttpDelete("sign-in")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> DeleteSignIn([FromQuery] string userId)
        {
            SignInRules.ResetUser(userId);
            return Ok(await SignInRules.UserAsync(userId).ConfigureAwait(false));
        }

        /// <summary>The Windows account to check their Windows password with; empty: their user name.</summary>
        [HttpPut("directory-account")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PutDirectoryAccount([FromQuery] string userId, [FromBody] DirectoryAccountModel model)
            => Ok(await SignInRules.SetDirectoryAccountAsync(userId, model?.Account).ConfigureAwait(false));

        /// <summary>Lost phone: removes their authenticator app.</summary>
        [HttpPost("remove-authenticator")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PostRemoveAuthenticator([FromQuery] string userId)
            => Ok(await SignInRules.RemoveAuthenticatorAsync(userId).ConfigureAwait(false));

        /// <summary>Lost or stolen device: removes all their passkeys.</summary>
        [HttpPost("remove-passkeys")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PostRemovePasskeys([FromQuery] string userId)
            => Ok(await SignInRules.RemovePasskeysAsync(userId).ConfigureAwait(false));

        [HttpPost("unlink-microsoft")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PostUnlinkMicrosoft([FromQuery] string userId)
            => Ok(await SignInRules.UnlinkMicrosoftAsync(userId).ConfigureAwait(false));

        public class DirectoryAccountModel
        {
            public string? Account { get; set; }
        }

        private SignInRuleService SignInRules => HttpContext.RequestServices.GetRequiredService<SignInRuleService>();

        /// <summary>Signs the user out of every app on every device; they can sign in again.</summary>
        [HttpPost("sign-out-everywhere")]
        [AllowAnyDocumentCategory]
        public async Task<IActionResult> PostSignOutEverywhere([FromQuery] string userId)
        {
            var at = await Accounts.SignOutEverywhere(userId, HttpContext).ConfigureAwait(false);
            return Ok(new { signedOutEverywhereAt = at });
        }

        [HttpPut("password-change")]
        [AllowAnyDocumentCategory]
        public IActionResult PutPasswordChange([FromQuery] string userId, [FromQuery] bool required = true)
        {
            Accounts.RequirePasswordChange(userId, required);
            return NoContent();
        }

        /// <summary>When someone leaves: sign-in off, access paused, teller rights removed.</summary>
        [HttpPost("offboard")]
        [AllowAnyDocumentCategory]
        public IActionResult PostOffboard([FromBody] OffboardModel model) => Ok(Accounts.Offboard(model));

        [HttpGet("sign-ins")]
        [AllowAnyDocumentCategory]
        public IActionResult GetSignIns([FromQuery] string userId, [FromQuery] UrlQueryParams param) => Ok(Accounts.SignIns(userId, param));

        /// <summary>What the user can open and do in one app, group and department.</summary>
        [HttpGet("permissions")]
        [AllowAnyDocumentCategory]
        public IActionResult GetPermissions([FromQuery] string userId, [FromQuery] int appId, [FromQuery] int groupId, [FromQuery] int departmentId)
            => Ok(HttpContext.RequestServices.GetRequiredService<AccessService>().Effective(userId, appId, groupId, departmentId));
    }
}
