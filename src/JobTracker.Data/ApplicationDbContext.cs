using System.Text.Json;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace JobTracker.Data;

/// <summary>
/// EF Core context for Identity and, in later phases, all tenant-owned application data.
/// </summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    private static readonly JsonSerializerOptions PasskeyJsonOptions = new();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        MapPasskeyDataAsJson(builder);

        builder.Entity<ApplicationUser>(b => b.Property(u => u.CreatedAt).HasPrecision(6));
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
