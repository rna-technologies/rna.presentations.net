using rna.Core.Identity.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using rna.Authorization.Application.Management.Access;
using rna.Authorization.Application.Management.Accounts;
using rna.Authorization.Application.Management.Audit;
using rna.Authorization.Application.Management.Background;
using rna.Authorization.Application.Management.Data;
using rna.Authorization.Application.Management.Roles;
using rna.Core.Base.Infrastructure.AuditEntries;
using rna.Core.Base.Infrastructure.DbContexts;
using rna.Core.Base.Infrastructure.Model;

namespace rna.Authorization.Application.Management;

public static class ManagementServiceCollectionExtensions
{
    /// <summary>
    /// The management services: the admin context (audit trail and management tables), the audit interceptors on the
    /// identity context, the services behind the management endpoints, and the background job.
    /// Nothing in the rna package changes.
    /// </summary>
    public static WebApplicationBuilder AddAuthorizationManagement(this WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(ManagementSettings.SectionKey);
        var settings = section.Get<ManagementSettings>() ?? new ManagementSettings();
        var services = builder.Services;
        services.Configure<ManagementSettings>(section);

        // The identity connection's own EnableAuditLogging would add the package's interceptor to this context too.
        var connection = builder.Configuration.GetSection(settings.ConnectionKey).Get<DbConnectionSetting>();
        services.AddDbContext<AuthorizationAdminContext>((sp, options) =>
        {
            options.Build<AuthorizationAdminContext>(sp, builder.Configuration, settings.ConnectionKey);
            // Its migrations keep their own history, apart from the identity context's __EFMigrationsHistory.
            options.UseSqlServer(sql => sql.MigrationsHistoryTable(AuthorizationAdminContext.MigrationsHistoryTable));
            if (settings.EnableAuditLogging && connection?.EnableAuditLogging != true)
                options.AddInterceptors(new RnaAuditEntryInterceptor<AuthorizationAdminContext>(sp));
        });

        // Changes (and reads, when turned on) of the identity database are written through the admin context,
        // which has the AuditEntries table. The identity context (rna package) has none.
        if (settings.EnableAuditLogging)
            services.ConfigureDbContext<SuiteIdentityContext>((sp, options) =>
            {
                options.AddInterceptors(new RnaAuditEntryInterceptor<AuthorizationAdminContext>(sp));
                if (settings.EnableReadAuditLogging)
                    options.AddInterceptors(RnaReadAuditInterceptor<AuthorizationAdminContext>.For(sp, settings.ReadAuditIgnoredEntities));
            });

        services.AddScoped<AdminScope>();
        services.AddScoped<Grants.GrantService>();
        services.AddScoped<Grants.GrantPolicyService>();
        services.AddScoped<Access.OwnPermissionsService>();
        services.AddScoped<Roles.DocumentSyncService>();
        services.AddScoped<Settings.AppAppearanceService>();
        services.AddScoped<Profile.ProfileService>();
        services.AddScoped<Profile.ProfileSettingsService>();
        services.AddScoped<AccessService>();
        services.AddScoped<AccountService>();
        services.AddHttpContextAccessor();
        services.AddScoped<RequiredPasswordChange>();
        services.AddScoped<PasswordResetNotifier>();
        services.AddScoped<Mailer>();
        services.AddMemoryCache();
        services.AddScoped<SignIn.SignInRuleService>();
        services.AddScoped<SignIn.DirectoryService>();
        services.AddScoped<SignIn.TwoStepService>();
        services.AddScoped<SignIn.SignInProviderService>();
        services.AddScoped<SignIn.PasskeyService>();
        services.AddScoped<SignIn.MicrosoftSignInService>();
        services.AddScoped<SignIn.SignInCompletion>();
        services.AddScoped<SignIn.SelfServiceService>();
        services.AddHttpClient();
        services.AddDataProtection();
        services.AddScoped<ActivityService>();
        services.AddScoped<RoleAdminService>();
        services.AddScoped<OverviewService>();
        services.AddScoped<TellerAdminService>();
        services.AddHostedService<ManagementBackgroundService>();
        return builder;
    }
}
