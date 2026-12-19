using rna.Core.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using rna.Authorization.Application.Management.Data;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Background;

/// <summary>
/// Pauses access lines whose end date has passed, and deletes audit entries older than the kept days.
/// Never stops the API: a failure (for example, tables not created yet) is logged and tried again later.
/// </summary>
public sealed class ManagementBackgroundService(IServiceScopeFactory scopes, IOptions<ManagementSettings> options, ILogger<ManagementBackgroundService> logger)
    : BackgroundService
{
    private DateTime lastCleanup = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var every = TimeSpan.FromMinutes(Math.Max(1, options.Value.ExpiryCheckMinutes));
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ExpireAsync(stoppingToken).ConfigureAwait(false);
                if (DateTime.UtcNow - lastCleanup > TimeSpan.FromHours(6))
                {
                    await CleanupAsync(stoppingToken).ConfigureAwait(false);
                    lastCleanup = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Authorization management job failed: {Message}", ex.InnerException?.Message ?? ex.Message);
            }
            await Task.Delay(every, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task ExpireAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AuthorizationAdminContext>();
        var now = DateTime.UtcNow;
        var due = await admin.ScopeClaimTerms.Where(t => t.ExpiresAt != null && t.ExpiresAt <= now && t.ExpiredAt == null).ToListAsync(ct).ConfigureAwait(false);
        if (due.Count == 0) return;

        var identity = scope.ServiceProvider.GetRequiredService<SuiteIdentityContext>();
        var ids = due.Select(t => t.ScopeClaimId).ToList();
        var claims = await identity.Set<ScopeClaim>().Where(c => ids.Contains(c.Id) && c.IsAtive).ToListAsync(ct).ConfigureAwait(false);
        foreach (var c in claims) c.IsAtive = false;
        await identity.SaveChangesAsync(ct).ConfigureAwait(false);

        foreach (var t in due) t.ExpiredAt = now;
        await admin.SaveChangesAsync(ct).ConfigureAwait(false);

        try
        {
            // Other apps reload these documents' permissions instead of using a cached copy.
            var service = scope.ServiceProvider.GetRequiredService<rna.Core.Identity.Infrastructure.Services.IIdentityService>();
            var apps = claims.Select(c => c.AppId).Distinct().ToList();
            foreach (var name in identity.Set<Document>().Where(d => d.AppId != null && apps.Contains(d.AppId.Value)).Select(d => d.Name).ToList())
                service.SetClearUserDocmentCache(name);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not clear the document permission cache"); }
        logger.LogInformation("Paused {Count} access lines whose end date passed.", claims.Count);
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        var settings = options.Value;
        using var scope = scopes.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AuthorizationAdminContext>();
        var readDays = settings.KeepReadAuditDays > 0 ? settings.KeepReadAuditDays : settings.KeepAuditDays;
        if (readDays > 0)
        {
            var before = DateTime.UtcNow.AddDays(-readDays);
            await admin.AuditEntries.Where(e => e.State == "Read" && e.StartTime < before).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }
        if (settings.KeepAuditDays > 0)
        {
            var before = DateTime.UtcNow.AddDays(-settings.KeepAuditDays);
            await admin.AuditEntries.Where(e => e.StartTime < before).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }
    }
}
