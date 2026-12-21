using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Data;

/// <summary>
/// The tables this API owns in the identity database: the audit trail (same table and shape as the Inventory's
/// AuditEntries) and the management tables. Created by the migrations in rna.Authentication.api/Migrations/AuthorizationAdmin
/// (their own history table, apart from the identity context's), or by AuthorizationManagement.sql: both create the same
/// tables and each skips what already exists.
/// </summary>
public class AuthorizationAdminContext(DbContextOptions<AuthorizationAdminContext> options) : DbContext(options), IRnaAuditEntryDbContext
{
    /// <summary>The migrations history of this context (the identity context keeps __EFMigrationsHistory).</summary>
    public const string MigrationsHistoryTable = "__AuthorizationAdminMigrationsHistory";

    public DbSet<AuditEntry> AuditEntries { get; set; } = null!;
    public DbSet<ScopeClaimTerm> ScopeClaimTerms { get; set; } = null!;
    public DbSet<UserAccountStatus> UserAccountStatuses { get; set; } = null!;
    public DbSet<GrantPolicy> GrantPolicies { get; set; } = null!;
    public DbSet<ApiDocumentReport> ApiDocumentReports { get; set; } = null!;
    public DbSet<ApiDocument> ApiDocuments { get; set; } = null!;
    public DbSet<AppApi> AppApis { get; set; } = null!;
    public DbSet<AppAppearance> AppAppearances { get; set; } = null!;
    public DbSet<AppProfileSettings> AppProfileSettings { get; set; } = null!;
    public DbSet<SignInRule> SignInRules { get; set; } = null!;
    public DbSet<DirectorySettings> DirectorySettings { get; set; } = null!;
    public DbSet<UserPasskey> UserPasskeys { get; set; } = null!;
    public DbSet<SignInProviderSettings> SignInProviderSettings { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<AuditEntry>(b =>
        {
            b.ToTable("AuditEntries");
            b.HasKey(e => e.Id).IsClustered(false);
            // The columns that are filtered on are sized so they can be indexed.
            b.Property(e => e.UserId).HasMaxLength(450);
            b.Property(e => e.EntityName).HasMaxLength(450);
            b.Property(e => e.State).HasMaxLength(50);
            b.Property(e => e.TraceId).HasMaxLength(450);
            b.HasIndex(e => e.StartTime).IsClustered().HasDatabaseName("CIX_AuditEntries_StartTime");
            b.HasIndex(e => new { e.UserId, e.StartTime }).IncludeProperties(e => new { e.State, e.EntityName, e.Succeeded }).HasDatabaseName("IX_AuditEntries_UserId_StartTime");
            b.HasIndex(e => new { e.EntityName, e.StartTime }).IncludeProperties(e => new { e.UserId, e.State, e.Succeeded }).HasDatabaseName("IX_AuditEntries_EntityName_StartTime");
            b.HasIndex(e => e.TraceId).HasDatabaseName("IX_AuditEntries_TraceId");
        });
        builder.Entity<ScopeClaimTerm>(b =>
        {
            b.ToTable("ScopeClaimTerms").HasKey(e => e.ScopeClaimId);
            b.Property(e => e.ScopeClaimId).ValueGeneratedNever();
            b.Property(e => e.Note).HasMaxLength(500);
            b.Property(e => e.SetByUserId).HasMaxLength(450);
            // No foreign key to ScopeClaims: removing an access line must keep working exactly as before.
            b.HasIndex(e => e.ExpiresAt).HasFilter("[ExpiresAt] IS NOT NULL AND [ExpiredAt] IS NULL").HasDatabaseName("IX_ScopeClaimTerms_ExpiresAt");
        });
        builder.Entity<UserAccountStatus>(b =>
        {
            b.ToTable("UserAccountStatuses").HasKey(e => e.UserId);
            b.Property(e => e.UserId).HasMaxLength(450);
            b.Property(e => e.Reason).HasMaxLength(500);
            b.Property(e => e.DisabledByUserId).HasMaxLength(450);
            b.Property(e => e.OffboardedByUserId).HasMaxLength(450);
            b.Property(e => e.IsDisabled).HasDefaultValue(false);
        });
        builder.Entity<GrantPolicy>(b =>
        {
            b.ToTable("GrantPolicies", t => t.HasCheckConstraint("CK_GrantPolicies_Owner",
                "([RoleId] IS NULL AND [UserId] IS NOT NULL) OR ([RoleId] IS NOT NULL AND [UserId] IS NULL)"));
            b.HasKey(e => e.Id);
            b.Property(e => e.UserId).HasMaxLength(450);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
            b.HasIndex(e => e.RoleId).IsUnique().HasFilter("[RoleId] IS NOT NULL").HasDatabaseName("UX_GrantPolicies_RoleId");
            b.HasIndex(e => e.UserId).IsUnique().HasFilter("[UserId] IS NOT NULL").HasDatabaseName("UX_GrantPolicies_UserId");
        });

        // The document catalog: written by each API when it starts (rna package), read by the Authorization app.
        builder.Entity<ApiDocumentReport>(b =>
        {
            b.ToTable("ApiDocumentReports").HasKey(e => e.ApiName);
            b.Property(e => e.ApiName).HasMaxLength(200);
            b.Property(e => e.Apps).HasMaxLength(1000);
            b.Property(e => e.PackageVersion).HasMaxLength(50);
            b.Property(e => e.Host).HasMaxLength(200);
        });
        builder.Entity<ApiDocument>(b =>
        {
            b.ToTable("ApiDocuments").HasKey(e => e.Id);
            b.Property(e => e.ApiName).HasMaxLength(200);
            b.Property(e => e.DocumentName).HasMaxLength(450);
            b.Property(e => e.Operations).HasMaxLength(10);
            b.HasIndex(e => new { e.ApiName, e.DocumentName }).IsUnique().HasDatabaseName("UX_ApiDocuments_ApiName_DocumentName");
        });
        builder.Entity<AppApi>(b =>
        {
            b.ToTable("AppApis").HasKey(e => e.AppId);
            b.Property(e => e.AppId).ValueGeneratedNever();
            b.Property(e => e.ApiName).HasMaxLength(200);
            b.Property(e => e.LinkedByUserId).HasMaxLength(450);
        });

        builder.Entity<AppAppearance>(b =>
        {
            b.ToTable("AppAppearances").HasKey(e => e.AppId);
            b.Property(e => e.AppId).ValueGeneratedNever();
            b.Property(e => e.Mode).HasMaxLength(20);
            b.Property(e => e.Accent).HasMaxLength(20);
            b.Property(e => e.Background).HasMaxLength(20);
            b.Property(e => e.Corners).HasMaxLength(20);
            b.Property(e => e.Density).HasMaxLength(20);
            b.Property(e => e.Motion).HasMaxLength(20);
            b.Property(e => e.DisplayName).HasMaxLength(100);
            b.Property(e => e.Tagline).HasMaxLength(200);
            b.Property(e => e.LogoUrl).HasMaxLength(1000);
            b.Property(e => e.LayoutDesign).HasMaxLength(20);
            b.Property(e => e.LayoutScope).HasMaxLength(20);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
        });

        builder.Entity<AppProfileSettings>(b =>
        {
            b.ToTable("AppProfileSettings").HasKey(e => e.AppId);
            b.Property(e => e.AppId).ValueGeneratedNever();
            b.Property(e => e.HiddenSections).HasMaxLength(200);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
        });

        builder.Entity<SignInRule>(b =>
        {
            b.ToTable("SignInRules").HasKey(e => e.Key);
            b.Property(e => e.Key).HasMaxLength(500);
            b.Property(e => e.FirstSteps).HasMaxLength(100);
            b.Property(e => e.SecondSteps).HasMaxLength(100);
            b.Property(e => e.SecondStep).HasMaxLength(20);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
        });

        builder.Entity<UserPasskey>(b =>
        {
            b.ToTable("UserPasskeys").HasKey(e => e.Id);
            b.Property(e => e.UserId).HasMaxLength(450);
            b.Property(e => e.CredentialId).HasMaxLength(900);
            b.Property(e => e.Transports).HasMaxLength(100);
            b.Property(e => e.Name).HasMaxLength(100);
            b.HasIndex(e => e.CredentialId).IsUnique();
            b.HasIndex(e => e.UserId);
        });

        builder.Entity<SignInProviderSettings>(b =>
        {
            b.ToTable("SignInProviderSettings").HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.PasskeyDomain).HasMaxLength(255);
            b.Property(e => e.AppOrigins).HasMaxLength(2000);
            b.Property(e => e.MicrosoftTenant).HasMaxLength(255);
            b.Property(e => e.MicrosoftClientId).HasMaxLength(100);
            b.Property(e => e.MicrosoftClientSecret).HasMaxLength(2000);
            b.Property(e => e.SignUpApps).HasMaxLength(1000);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
        });

        builder.Entity<DirectorySettings>(b =>
        {
            b.ToTable("DirectorySettings").HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.Host).HasMaxLength(255);
            b.Property(e => e.Domain).HasMaxLength(255);
            b.Property(e => e.BindMode).HasMaxLength(20);
            b.Property(e => e.UpdatedByUserId).HasMaxLength(450);
        });

        // Every time here is stored in UTC; read back as UTC so it is sent with its zone and shown in local time.
        var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        var utcOrNull = new ValueConverter<DateTime?, DateTime?>(v => v, v => v == null ? v : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
        foreach (var property in builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            if (property.ClrType == typeof(DateTime)) property.SetValueConverter(utc);
            else if (property.ClrType == typeof(DateTime?)) property.SetValueConverter(utcOrNull);
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ScrubSecrets();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ScrubSecrets();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// The audit interceptor copies EF's change view, which holds password hashes, security stamps and tokens.
    /// They are masked before the entry is written, so the audit trail never holds them.
    /// </summary>
    private void ScrubSecrets()
    {
        foreach (var entry in ChangeTracker.Entries<AuditEntry>().Where(e => e.State == EntityState.Added))
            entry.Entity.MetaData = AuditSecrets.Mask(entry.Entity.MetaData, entry.Entity.EntityName);
    }
}

public static partial class AuditSecrets
{
    private static readonly string[] Always = ["PasswordHash", "SecurityStamp", "ConcurrencyStamp", "PasswordResetToken", "Validation"];

    [GeneratedRegex(@"^(?<indent>\s+)(?<name>\w+): (?<rest>.*)$", RegexOptions.Multiline)]
    private static partial Regex PropertyLine();

    public static string Mask(string? metaData, string? entityName)
    {
        if (string.IsNullOrEmpty(metaData)) return metaData ?? string.Empty;
        var tokenEntity = entityName?.Contains("Token", StringComparison.OrdinalIgnoreCase) == true;
        return PropertyLine().Replace(metaData, m =>
        {
            var name = m.Groups["name"].Value;
            var secret = Always.Contains(name, StringComparer.OrdinalIgnoreCase) || (tokenEntity && name == "Value");
            if (!secret) return m.Value;
            var modified = m.Groups["rest"].Value.Contains(" Modified") ? " Modified Originally '***'" : "";
            return $"{m.Groups["indent"].Value}{name}: '***'{modified}";
        });
    }
}
