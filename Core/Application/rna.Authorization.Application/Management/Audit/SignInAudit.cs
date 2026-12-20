using Microsoft.AspNetCore.Http;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Audit;

/// <summary>Sign-in attempts, written to AuditEntries with EntityName "SignIn".</summary>
public static class SignInAudit
{
    public const string EntityName = "SignIn";
    public const string SignedIn = "Signed in";
    public const string Failed = "Sign-in failed";
    public const string LockedOut = "Locked out";
    public const string Blocked = "Sign-in blocked";
    public const string PasswordChanged = "Changed own password";
    /// <summary>An administrator reset the password (User/reset-password); the method says how it was sent.</summary>
    public const string PasswordReset = "Password reset by an administrator";
    /// <summary>My profile → Security: every token issued before now is refused by the APIs (rna package 0.10.113 and later).</summary>
    public const string PasswordResetByCode = "Reset own password with a code";
    public const string SignedUp = "Created an account";
    public const string SignedOutEverywhere = "Signed out of all devices";
    /// <summary>Right password, but an administrator asked for a new one first: no token was given.</summary>
    public const string PasswordRequired = "New password required";
    /// <summary>Chose the new password an administrator asked for, from a sign-in page.</summary>
    public const string RequiredPasswordChanged = "Chose a new password";
    /// <summary>Right first step; the sign-in waits for the second (authenticator app, code by email or SMS).</summary>
    public const string SecondStepAsked = "Second step asked";
    public const string SecondStepFailed = "Wrong second-step code";
    /// <summary>The way of signing in is not allowed by the sign-in rule (e.g. a password where only the Windows password is).</summary>
    public const string NotAllowed = "Sign-in way not allowed";

    public static async Task RecordAsync(AuthorizationAdminContext admin, HttpContext http, string action, bool succeeded,
        string? userId, string? userName, string? attempted, string? message, DateTime started, string? appName, string? method)
    {
        var request = http.Request;
        var end = DateTime.UtcNow;
        var meta = new List<string> { $"{EntityName} {{Method: {method}}}" };
        if (!string.IsNullOrWhiteSpace(appName)) meta.Add($"  App: '{appName}'");
        if (!string.IsNullOrWhiteSpace(method)) meta.Add($"  Method: '{method}'");
        admin.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            UserId = userId ?? string.Empty,
            UserName = userName ?? attempted ?? string.Empty,
            AttemptedUserCredential = attempted,
            IpAddress = http.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
            OtherAddressDetails = Trim(request.Headers.UserAgent.ToString(), 400),
            RequestAction = action,
            MetaData = string.Join('\n', meta),
            StartTime = started,
            EndTime = end,
            TimeElapseInSeconds = (end - started).TotalSeconds,
            Succeeded = succeeded,
            ErrorMessage = succeeded ? null : message,
            Context = EntityName,
            EntityName = EntityName,
            State = EntityName,
            RequestPath = $"{request.Method} {request.Path}",
            RequestActionRoute = method,
            TraceId = http.TraceIdentifier,
        });
        try { await admin.SaveChangesAsync().ConfigureAwait(false); }
        catch { /* the sign-in itself must never fail because it could not be recorded */ }
    }

    private static string? Trim(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length > max ? value[..max] : value;
}
