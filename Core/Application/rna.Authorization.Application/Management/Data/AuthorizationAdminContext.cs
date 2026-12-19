using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using rna.Core.Base.Infrastructure.AuditEntries;

namespace rna.Authorization.Application.Management.Data;

/// <summary>
/// The tables this API owns in the identity database: the audit trail (same table and shape as the Inventory's
/// AuditEntries) and the management tables. Created by Management/Sql/AuthorizationManagement.sql.
/// </summary>
public class AuthorizationAdminContext(DbContextOptions<AuthorizationAdminContext> options) : DbContext(options), IRnaAuditEntryDbContext
{
    public DbSet<AuditEntry> AuditEntries { get; set; } = null!;
    public DbSet<ScopeClaimTerm> ScopeClaimTerms { get; set; } = null!;
    public DbSet<UserAccountStatus> UserAccountStatuses { get; set; } = null!;
    public DbSet<GrantPolicy> GrantPolicies { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<AuditEntry>().ToTable("AuditEntries").HasKey(e => e.Id);
        builder.Entity<ScopeClaimTerm>(b =>
        {
            b.ToTable("ScopeClaimTerms").HasKey(e => e.ScopeClaimId);
            b.Property(e => e.ScopeClaimId).ValueGeneratedNever();
            b.Property(e => e.Note).HasMaxLength(500);
            b.Property(e => e.SetByUserId).HasMaxLength(450);
        });
        builder.Entity<UserAccountStatus>(b =>
        {
            b.ToTable("UserAccountStatuses").HasKey(e => e.UserId);
            b.Property(e => e.UserId).HasMaxLength(450);
            b.Property(e => e.Reason).HasMaxLength(500);
            b.Property(e => e.DisabledByUserId).HasMaxLength(450);
            b.Property(e => e.OffboardedByUserId).HasMaxLength(450);
        });
        builder.Entity<GrantPolicy>(b =>
        {
            b.ToTable("GrantPolicies").HasKey(e => e.Id);
            b.Property(e => e.UserId).HasMaxLength(450);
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
