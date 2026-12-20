using Microsoft.Extensions.DependencyInjection;
using rna.Core.Identity.Infrastructure.Services;
using rna.Core.Infrastructure.Extensions.Authorization;
using rna.Core.Infrastructure.Logics.Users.SignIns.Extensions;
using rna.Core.Infrastructure.Services.Authorization;

namespace rna.Authorization.Application.Management.SignIn;

/// <summary>Gives a token the way the package's password sign-in does (used when the Windows password signed someone in).</summary>
public static class TokenIssuer
{
    public static TokenResult Issue(IServiceProvider services, User user, string? appName, bool validateAppAccess)
    {
        var identity = services.GetRequiredService<IIdentityService>();
        var tokens = services.GetRequiredService<TokenService>();
        var app = validateAppAccess && !string.IsNullOrWhiteSpace(appName) ? user.ValidateUserAppAccess(appName, identity) : null;
        var token = tokens.GenerateToken(user, app);
        token.Claim = new()
        {
            IsSuperUser = identity.Configuration.VerifyIsPowerUser(user.Id),
            IsAuthorizationApp = app?.ForAuthorization ?? false,
        };
        return token;
    }
}
