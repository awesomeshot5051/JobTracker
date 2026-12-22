using System.Text.Json;
using JobTracker.Data.Domain;
using JobTracker.Data.Identity;
using JobTracker.Data.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace JobTracker.Data;

/// <summary>
/// EF Core context for Identity and, in later phases, all tenant-owned application data.
/// </summary>
/// <param name="options">EF options.</param>
/// <param name="currentUser">
/// Scopes every tenant-owned query and write to this user. Optional so design-time tooling and tests can build
/// a context without one, in which case tenant data is invisible and cannot be written.
/// </param>
/// <param name="vaultKeys">
/// Supplies the signed-in user's unlocked data key. Columns marked <c>IsEncrypted()</c> are encrypted on save and decrypted
/// on read with it. Without a key, reading or writing such a row throws <see cref="VaultLockedException"/>.
/// </param>
public partial class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options,
    ICurrentUser? currentUser = null,
    IVaultKeyProvider? vaultKeys = null)
    : IdentityDbContext<ApplicationUser>(options)
{
    private static readonly JsonSerializerOptions PasskeyJsonOptions = new();

    public DbSet<JobApplication> JobApplications => Set<JobApplication>();

    public DbSet<Contact> Contacts => Set<Contact>();

    public DbSet<Interaction> Interactions => Set<Interaction>();

    public DbSet<CustomFieldDefinition> CustomFieldDefinitions => Set<CustomFieldDefinition>();

    /// <summary>Key material per user. Touched only by the vault service (it is not tenant-filtered).</summary>
    public DbSet<UserVault> UserVaults => Set<UserVault>();

    /// <summary>Read by the global query filters. EF evaluates it per context instance, so each request sees only its own user.</summary>
    private string? CurrentUserId => currentUser?.UserId;

    /// <summary>
    /// The MySQL driver writes a DateTimeOffset without its fractional seconds, so every DateTimeOffset is stored as a
    /// UTC DateTime instead (microsecond precision, always UTC). The column type is unchanged: datetime(6).
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        MapPasskeyDataAsJson(builder);

        builder.Entity<ApplicationUser>(b =>
        {
            b.Property(u => u.CreatedAt).HasPrecision(6);
            b.Property(u => u.LastReminderSentAt).HasPrecision(6);
        });
        ConfigureTenantData(builder);
        ConfigureVault(builder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenant();
        var protectedValues = ProtectPendingWrites();
        try
        {
            var saved = base.SaveChanges(acceptAllChangesOnSuccess);
            RestorePlainText(protectedValues, saved: acceptAllChangesOnSuccess);
            return saved;
        }
        catch
        {
            RestorePlainText(protectedValues, saved: false);
            throw;
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenant();
        var protectedValues = ProtectPendingWrites();
        try
        {
            var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            RestorePlainText(protectedValues, saved: acceptAllChangesOnSuccess);
            return saved;
        }
        catch
        {
            RestorePlainText(protectedValues, saved: false);
            throw;
        }
    }

    /// <summary>
    /// Second line of defense behind the query filters. New tenant rows are stamped with the current user and
    /// can never be created without one. Existing rows can only be changed or deleted by their owner, and an
    /// owner can never be reassigned.
    /// </summary>
    private void EnforceTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    if (string.IsNullOrEmpty(CurrentUserId))
                    {
                        throw new InvalidOperationException("Cannot save tenant data without a signed-in user.");
                    }

                    if (!string.IsNullOrEmpty(entry.Entity.UserId) && !string.Equals(entry.Entity.UserId, CurrentUserId, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Cannot create data for another user.");
                    }

                    entry.Entity.UserId = CurrentUserId;
                    break;

                case EntityState.Modified:
                case EntityState.Deleted:
                    if (!string.Equals(entry.Entity.UserId, CurrentUserId, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Cannot change or delete another user's data.");
                    }

                    if (entry.State == EntityState.Modified && entry.Property(nameof(ITenantOwned.UserId)).IsModified)
                    {
                        throw new InvalidOperationException("The owner of a row cannot be changed.");
                    }

                    break;
            }
        }
    }

    private void ConfigureTenantData(ModelBuilder builder)
    {
        builder.Entity<JobApplication>(b =>
        {
            b.ToTable("JobApplications");
            b.HasKey(a => a.Id);
            b.Property(a => a.UserId).HasMaxLength(255).IsRequired();
            // Encrypted columns hold the versioned envelope (see FieldCipher), so they are text, not sized varchar. The
            // length limits users see are enforced on the input models. Column names stay as they were.
            b.Property(a => a.Company).HasColumnType("text").IsRequired().IsEncrypted();
            b.Property(a => a.JobTitle).HasColumnType("text").IsRequired().IsEncrypted();
            b.Property(a => a.PostingUrl).HasColumnType("text").IsEncrypted();
            b.Property(a => a.Source).HasColumnType("text").IsEncrypted();
            b.Property(a => a.Location).HasColumnType("text").IsEncrypted();
            b.Property(a => a.EmploymentType).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.WorkArrangement).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.PayPeriod).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.PayCurrency).HasMaxLength(3);
            // Pay amounts live encrypted in the "Pay" column. The old plain decimal columns are kept (and emptied by the
            // vault setup) so existing rows survive the upgrade.
            b.Ignore(a => a.PayMin);
            b.Ignore(a => a.PayMax);
            b.Property(a => a.PayData).HasColumnName("Pay").HasColumnType("text").IsEncrypted();
            b.Property(a => a.LegacyPayMin).HasColumnName("PayMin").HasPrecision(12, 2);
            b.Property(a => a.LegacyPayMax).HasColumnName("PayMax").HasPrecision(12, 2);
            // The MySQL driver hands back DATE columns as DateTime, which it cannot cast to DateOnly, so convert.
            b.Property(a => a.DateApplied).HasColumnType("date").HasConversion(new DateOnlyConverter());
            b.Property(a => a.FollowUpDate).HasColumnType("date").HasConversion(new DateOnlyConverter());
            // TEXT columns are stored off-row, so the table stays well under the 64 KB row limit. The 10000 character cap
            // on notes is enforced by validation. MEDIUMTEXT leaves room for 10000 four-byte characters plus the envelope.
            b.Property(a => a.CustomFieldsJson).HasColumnType("mediumtext").IsEncrypted();
            b.Property(a => a.Notes).HasColumnType("mediumtext").IsEncrypted();
            b.Property(a => a.CreatedAt).HasPrecision(6);
            b.Property(a => a.UpdatedAt).HasPrecision(6);
            b.Property(a => a.StatusChangedAt).HasPrecision(6);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            // Children reference (Id, UserId), not just Id, so the database itself refuses a contact or interaction
            // that points at another user's application. This backs up the ownership checks in the services.
            b.HasAlternateKey(a => new { a.Id, a.UserId });
            b.HasMany(a => a.Contacts).WithOne(c => c.JobApplication)
                .HasForeignKey(c => new { c.JobApplicationId, c.UserId })
                .HasPrincipalKey(a => new { a.Id, a.UserId })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasMany(a => a.Interactions).WithOne(i => i.JobApplication)
                .HasForeignKey(i => new { i.JobApplicationId, i.UserId })
                .HasPrincipalKey(a => new { a.Id, a.UserId })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(a => new { a.UserId, a.Status });
            b.HasIndex(a => new { a.UserId, a.DateApplied });
            b.HasIndex(a => new { a.UserId, a.FollowUpDate });
            b.HasQueryFilter(a => a.UserId == CurrentUserId);
        });

        builder.Entity<CustomFieldDefinition>(b =>
        {
            b.ToTable("CustomFieldDefinitions");
            b.HasKey(d => d.Id);
            b.Property(d => d.UserId).HasMaxLength(255).IsRequired();
            b.Property(d => d.Name).HasColumnType("text").IsRequired().IsEncrypted();
            b.Property(d => d.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.OptionsJson).HasColumnType("text").IsEncrypted();
            b.Property(d => d.CreatedAt).HasPrecision(6);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            // A field name is encrypted, so the database cannot enforce unique names. The service does, per user.
            b.HasIndex(d => d.UserId);
            b.HasQueryFilter(d => d.UserId == CurrentUserId);
        });

        builder.Entity<Contact>(b =>
        {
            b.ToTable("Contacts");
            b.HasKey(c => c.Id);
            b.Property(c => c.UserId).HasMaxLength(255).IsRequired();
            b.Property(c => c.Name).HasColumnType("text").IsRequired().IsEncrypted();
            b.Property(c => c.Role).HasColumnType("text").IsEncrypted();
            b.Property(c => c.Email).HasColumnType("text").IsEncrypted();
            b.Property(c => c.Phone).HasColumnType("text").IsEncrypted();
            b.Property(c => c.LinkedInUrl).HasColumnType("text").IsEncrypted();
            b.Property(c => c.CreatedAt).HasPrecision(6);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(c => new { c.UserId, c.JobApplicationId });
            b.HasQueryFilter(c => c.UserId == CurrentUserId);
        });

        builder.Entity<Interaction>(b =>
        {
            b.ToTable("Interactions");
            b.HasKey(i => i.Id);
            b.Property(i => i.UserId).HasMaxLength(255).IsRequired();
            b.Property(i => i.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.Summary).HasColumnType("text").IsRequired().IsEncrypted();
            b.Property(i => i.OccurredAt).HasPrecision(6);
            b.Property(i => i.CreatedAt).HasPrecision(6);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(i => new { i.UserId, i.JobApplicationId, i.OccurredAt });
            b.HasQueryFilter(i => i.UserId == CurrentUserId);
        });
    }

    private static void ConfigureVault(ModelBuilder builder)
    {
        builder.Entity<UserVault>(b =>
        {
            b.ToTable("UserVaults");
            b.HasKey(v => v.UserId);
            b.Property(v => v.UserId).HasMaxLength(255);
            b.Property(v => v.PassphraseSalt).HasMaxLength(16).IsRequired();
            b.Property(v => v.PassphraseWrappedKey).HasMaxLength(512).IsRequired();
            b.Property(v => v.RecoveryWrappedKey).HasMaxLength(512).IsRequired();
            b.Property(v => v.CreatedAt).HasPrecision(6);
            b.Property(v => v.PassphraseChangedAt).HasPrecision(6);
            b.Property(v => v.RecoveryKeyCreatedAt).HasPrecision(6);
            b.HasOne<ApplicationUser>().WithOne().HasForeignKey<UserVault>(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>
    /// ASP.NET Core Identity maps <see cref="IdentityPasskeyData"/> as an EF owned JSON type, which the
    /// MySQL provider cannot map (it also cannot map the string[] Transports member). Store the whole
    /// object as one JSON string in a longtext column instead. Transports is serialized inside that JSON.
    /// </summary>
    private static void MapPasskeyDataAsJson(ModelBuilder builder)
    {
        builder.Ignore<IdentityPasskeyData>();
        builder.Entity<IdentityUserPasskey<string>>(b =>
        {
            b.Property(p => p.Data)
                .HasColumnType("longtext")
                .HasConversion(
                    v => Serialize(v),
                    v => Deserialize(v),
                    new ValueComparer<IdentityPasskeyData>(
                        (x, y) => Serialize(x!) == Serialize(y!),
                        v => Serialize(v).GetHashCode(StringComparison.Ordinal),
                        v => Deserialize(Serialize(v))));
        });
    }

    private static string Serialize(IdentityPasskeyData data) =>
        JsonSerializer.Serialize(data, PasskeyJsonOptions);

    private static IdentityPasskeyData Deserialize(string json) =>
        JsonSerializer.Deserialize<IdentityPasskeyData>(json, PasskeyJsonOptions)
        ?? throw new InvalidOperationException("Stored passkey data was empty.");
}

/// <summary>Stores a <see cref="DateOnly"/> in a DATE column through a DateTime, which the MySQL driver can read and write.</summary>
public sealed class DateOnlyConverter : ValueConverter<DateOnly, DateTime>
{
    public DateOnlyConverter()
        : base(d => d.ToDateTime(TimeOnly.MinValue), dt => DateOnly.FromDateTime(dt))
    {
    }
}

/// <summary>Stores a <see cref="DateTimeOffset"/> as a UTC DateTime and reads it back as a UTC DateTimeOffset.</summary>
public sealed class UtcDateTimeOffsetConverter : ValueConverter<DateTimeOffset, DateTime>
{
    public UtcDateTimeOffsetConverter()
        : base(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)))
    {
    }
}
