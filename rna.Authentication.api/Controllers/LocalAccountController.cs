using rna.Authorization.Application.Management.Accounts;
//using Authorization.Application.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Accounts;
using rna.Core.Infrastructure.Logics.Users.Verifications.Models;
using rna.Core.Infrastructure.Logics.Users.Verifications.ContactSignInVerification;
using rna.Core.Infrastructure.Logics.Users.SignIns.PasswordSignIn;
using rna.Core.Infrastructure.Logics.Users.SignIns.PasswordSignIn.Models;
using rna.Core.Infrastructure.Logics.Users.Verifications.ContactSignInVerification.Models;
using rna.Core.Infrastructure.Logics.Users.SignIns.CodeSignIn;
using rna.Core.Infrastructure.Logics.Users.SignUps.CodeSignUp;
using rna.Core.Infrastructure.Extensions;
using rna.Authorization.Application.Management.SignIn;

namespace rna.Authentication.api.Controllers
{

    [AllowAnonymous]
    [Route("{appName}/[controller]/[action]")]
    public class LocalAccountController : RnaBaseController
    {
        public LocalAccountController() : base(new string[] { "FullName" }) { }


        //[HttpGet]
        //[AllowAnonymousUser]
        //public async Task<IActionResult> GetBusinessSignUpOptions()
        //{
        //    return Ok(await Mediator.Send(new GetBusinessSignUpOptions()).ConfigureAwait(false));
        //}

        //[HttpGet]
        //[AllowAnonymousUser]
        //public async Task<IActionResult> GetPersonSignUpOptions()
        //{
        //    return Ok(await Mediator.Send(new GetPersonSignUpOptions()).ConfigureAwait(false));
        //}

        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> VerifySignInAndSendCode([FromBody] VerificationRequestModel model)
        {
            return (await Mediator.Send(new VerifyUserPhoneOrEmail
            {
                VerificationType = model.VerifyByEmail ? ContactVerificationType.Email : ContactVerificationType.Sms,

                EmailModel = model.VerifyByEmail ? new VerifyUserEmail { Email = model.Contact } : null,

                SmsModel = !model.VerifyByEmail ? new VerifyUserPhone { Phone = model.Contact, ZipCode = model.ZipCode } : null,

            }).ConfigureAwait(false))
            .ToOk();

        }

        //[HttpPost]
        //[AllowAnonymousUser]
        //public async Task<IActionResult> VerifyUserPhone([FromBody] VerificationRequestModel model)
        //{
        //    return Ok(await Mediator.Send(new VerifyUserPhone { Model = model }).ConfigureAwait(false));
        //}

        //[HttpPost]
        //[AllowAnonymousUser]
        //public async Task<IActionResult> VerifyUserEmail([FromBody] VerificationRequestModel model)
        //{
        //    return Ok(await Mediator.Send(new VerifyUserEmail { Model = model }).ConfigureAwait(false));
        //}

        //[HttpPost]
        //[AllowAnonymousUser]
        //public async Task<IActionResult> VerifySignUpAndSendCode([FromBody] ClientSignUpModel model)
        //{
        //    return Ok(await Mediator.Send(new VerifyClientSignUp { Model = model }).ConfigureAwait(false));
        //}

        [HttpPost]
        [AllowAnonymousUser]
        [SignInGuard]
        public async Task<IActionResult> UserNameOrPhoneOrEmailAndPassword([FromBody] LoginViewModel model)
        {
            return Ok(await Mediator.Send(new SignInUserNameOrPhoneOrEmailAndPassword
            {
                Model = model,
                //AppName = appName
            }).ConfigureAwait(false));
        }

        [HttpPost]
        [AllowAnonymousUser]
        [SignInGuard]
        public async Task<IActionResult> UserNameAndPasswordSignIn([FromBody] LoginViewModel model)
        {
            return Ok(await Mediator.Send(new SignInUserNameAndPassword { Model = model }).ConfigureAwait(false));
        }

        [HttpPost]
        [AllowAnonymousUser]
        [SignInGuard]
        public async Task<IActionResult> EmailAndPasswordSignIn([FromBody] LoginViewModel model, [FromQuery] string appName = null)
        {
            return Ok(await Mediator.Send(new SignInEmailAndPassword { Model = model }).ConfigureAwait(false));
        }

        /// <summary>
        /// The new password an administrator asked for ("Ask for a new password at the next sign-in"), chosen on the
        /// sign-in page of any app after the sign-in answered "password-change-required". Then sign in with the new password.
        /// </summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> ChangeRequiredPassword([FromBody] RequiredPasswordChangeModel model)
        {
            await HttpContext.RequestServices.GetRequiredService<RequiredPasswordChange>().ChangeAsync(model).ConfigureAwait(false);
            return Ok();
        }

        /// <summary>
        /// The second step of a sign-in that answered "second-factor-required" (Authorization → Settings → Sign-in):
        /// sends a code by email or SMS.
        /// </summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SecondStepSend([FromBody] SecondStepRequest model)
            => Ok(await HttpContext.RequestServices.GetRequiredService<TwoStepService>().SendAsync(model).ConfigureAwait(false));

        /// <summary>No second step set up yet: a new authenticator key and QR code.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SecondStepSetup([FromBody] SecondStepRequest model)
            => Ok(await HttpContext.RequestServices.GetRequiredService<TwoStepService>().SetupAsync(model).ConfigureAwait(false));

        /// <summary>The first code from the new authenticator; answers the recovery codes. Then SecondStepVerify with method "setup".</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SecondStepSetupConfirm([FromBody] SecondStepRequest model)
            => Ok(new { recoveryCodes = await HttpContext.RequestServices.GetRequiredService<TwoStepService>().ConfirmSetupAsync(model).ConfigureAwait(false) });

        /// <summary>Checks the second step and answers the token, as the first step would have.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SecondStepVerify([FromBody] SecondStepRequest model)
            => Ok(await HttpContext.RequestServices.GetRequiredService<TwoStepService>().VerifyAsync(model).ConfigureAwait(false));

        /// <summary>Second step with a passkey: the options for navigator.credentials.get (JSON).</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SecondStepPasskeyOptions([FromBody] SecondStepRequest model)
            => Content(await HttpContext.RequestServices.GetRequiredService<TwoStepService>().PasskeyOptionsAsync(model).ConfigureAwait(false), "application/json");

        /// <summary>The extra sign-in buttons the sign-in page shows: passkey, Microsoft.</summary>
        [HttpGet]
        [AllowAnonymousUser]
        public IActionResult SignInOptions([FromQuery] string signInApp = null)
            => Ok(HttpContext.RequestServices.GetRequiredService<SignInProviderService>().Options(signInApp ?? AppName()));

        /// <summary>"Forgot password?": sends a code to the person's email or phone. Answers the same for an unknown account.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> PasswordResetStart([FromBody] PasswordResetStartModel model)
        {
            model.AppName ??= AppName();
            return Ok(await HttpContext.RequestServices.GetRequiredService<SelfServiceService>().StartResetAsync(model).ConfigureAwait(false));
        }

        /// <summary>"Forgot password?": the code and the new password. Answers the user name to sign in with.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> PasswordResetFinish([FromBody] PasswordResetFinishModel model)
            => Ok(new { user = await HttpContext.RequestServices.GetRequiredService<SelfServiceService>().FinishResetAsync(model).ConfigureAwait(false) });

        /// <summary>"Create an account" (when the app allows it): checks the details and sends a code to confirm the email or phone.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SignUpStart([FromBody] SignUpStartModel model)
        {
            model.AppName ??= AppName();
            return Ok(await HttpContext.RequestServices.GetRequiredService<SelfServiceService>().StartSignUpAsync(model).ConfigureAwait(false));
        }

        /// <summary>"Create an account": the code. Creates the account (no access yet) and answers the user name to sign in with.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SignUpFinish([FromBody] SignUpFinishModel model)
            => Ok(new { user = await HttpContext.RequestServices.GetRequiredService<SelfServiceService>().FinishSignUpAsync(model).ConfigureAwait(false) });

        /// <summary>Signing in with a passkey instead of a password: the options for navigator.credentials.get.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public IActionResult PasskeyOptions()
        {
            var (id, options) = HttpContext.RequestServices.GetRequiredService<PasskeyService>().BeginAssertion();
            return Content($"{{\"id\":\"{id}\",\"options\":{options}}}", "application/json");
        }

        /// <summary>The browser's answer: the token (a passkey counts as both steps).</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> PasskeySignIn([FromBody] PasskeySignInModel model)
        {
            var services = HttpContext.RequestServices;
            var user = await services.GetRequiredService<PasskeyService>().FinishAssertionAsync(model?.Id, model?.Credential).ConfigureAwait(false);
            return await services.GetRequiredService<SignInCompletion>()
                .CompleteAsync(user, SignInSteps.Passkey, model?.AppName ?? AppName(), model?.ValidateAppAccess ?? false, user.UserName).ConfigureAwait(false);
        }

        /// <summary>"Sign in with Microsoft": goes to Microsoft, which comes back to MicrosoftCallback.</summary>
        [HttpGet]
        [AllowAnonymousUser]
        public IActionResult MicrosoftStart([FromQuery] string returnUrl, [FromQuery] string signInApp = null, [FromQuery] bool validateAppAccess = false)
            => Redirect(HttpContext.RequestServices.GetRequiredService<MicrosoftSignInService>().Start(signInApp ?? AppName(), returnUrl, validateAppAccess));

        /// <summary>The redirect URI registered in Microsoft Entra: back to the sign-in page with a one-time handoff.</summary>
        [HttpGet]
        [AllowAnonymousUser]
        public async Task<IActionResult> MicrosoftCallback([FromQuery] string code = null, [FromQuery] string state = null, [FromQuery] string error = null, [FromQuery(Name = "error_description")] string errorDescription = null)
        {
            var back = await HttpContext.RequestServices.GetRequiredService<MicrosoftSignInService>().CallbackAsync(code, state, error, errorDescription).ConfigureAwait(false);
            if (back is null) return Content("This sign-in has expired. Close this page and sign in again.", "text/plain");
            return Redirect(back);
        }

        /// <summary>The handoff from MicrosoftCallback: the token, or the second step.</summary>
        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> MicrosoftSignIn([FromBody] MicrosoftSignInModel model)
        {
            var services = HttpContext.RequestServices;
            var handoff = services.GetRequiredService<MicrosoftSignInService>().Redeem(model?.Handoff);
            var user = await services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>().FindByIdAsync(handoff.UserId).ConfigureAwait(false);
            if (user is null || user.IsDeleted) return BadRequest(new { error = "The account no longer exists." });
            return await services.GetRequiredService<SignInCompletion>()
                .CompleteAsync(user, SignInSteps.Microsoft, handoff.AppName, handoff.ForApp, handoff.Account).ConfigureAwait(false);
        }

        public class PasskeySignInModel
        {
            public string Id { get; set; }
            public string Credential { get; set; }
            public string AppName { get; set; }
            public bool? ValidateAppAccess { get; set; }
        }

        public class MicrosoftSignInModel
        {
            public string Handoff { get; set; }
        }

        private string AppName() => RouteData.Values["appName"]?.ToString();

        [HttpPost]
        [AllowAnonymousUser]
        [SignInGuard]
        public async Task<IActionResult> UserCodeSignIn([FromBody] CodeVerificationModel model)
        {
            return Ok(await Mediator.Send(new SignInUserIdKeyAndCode { Model = model }).ConfigureAwait(false));
        }

        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> SignUpCodeSignIn([FromBody] CodeVerificationModel model)
        {
            return Ok(await Mediator.Send(new SignUpWithUserIdKeyAndCode
            {
                HasPassword = false,
                ImageDirectory = ImageDirectory,
                IsTellerable = false,
                SetDefaultRole = true,
                Model = model
            }).ConfigureAwait(false));
        }

        [HttpPost]
        [AllowAnonymousUser]
        public async Task<IActionResult> VerifySignUpCode([FromBody] CodeVerificationModel model)
        {
            // This will not send the generated Token to the client
            _ = await Mediator.Send(new SignUpWithUserIdKeyAndCode
            {
                HasPassword = false,
                ImageDirectory = ImageDirectory,
                IsTellerable = false,
                SetDefaultRole = true,
                Model = model
            }).ConfigureAwait(false);

            return Ok();
        }








    }
}
