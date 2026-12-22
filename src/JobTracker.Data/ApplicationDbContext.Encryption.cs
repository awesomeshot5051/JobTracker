using System.Collections.Concurrent;
using System.Reflection;
using JobTracker.Data.Domain;
using JobTracker.Data.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace JobTracker.Data;

/// <summary>
/// Field encryption. It lives in the context, not in each service, so no query or save can skip it:
/// every entity read is decrypted as it is created (including no-tracking queries and Include), every save
/// encrypts the values that changed, and a final check refuses to write any value that is not in the envelope format.
/// </summary>
public partial class ApplicationDbContext
{
    private static readonly ConcurrentDictionary<Type, EncryptedColumn[]> ColumnCache = new();

    /// <summary>
    /// Set only while an account's pre-encryption rows are being converted: values that are not in the envelope
    /// format are then accepted as plain text on read. Never set during normal requests.
    /// </summary>
    public bool AllowLegacyPlainText { get; set; }

    private sealed class ScopedUser(string userId) : ICurrentUser
    {
        public string? UserId { get; } = userId;
    }

    /// <summary>
    /// A context that acts for exactly one named user, for work that is not a web request: setting up that user's vault,
    /// erasing it, or checking their follow-up dates for a reminder. It is still tenant-filtered, so it sees only that
    /// user's rows. Request code never calls this: it gets the signed-in user's context from dependency injection.
    /// </summary>
    public static ApplicationDbContext ForUser(DbContextOptions<ApplicationDbContext> options, string userId, IVaultKeyProvider? keys = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        return new ApplicationDbContext(options, new ScopedUser(userId), keys);
    }

    internal sealed record EncryptedColumn(PropertyInfo Property, string PropertyName, string Table, string Column);

    /// <summary>The columns marked IsEncrypted() on an entity type, as the model declares them. Used by tests and the legacy converter.</summary>
    public IReadOnlyList<string> EncryptedPropertyNames(Type entityType) =>
        ColumnsFor(entityType).Select(c => c.PropertyName).ToList();

    private EncryptedColumn[] ColumnsFor(Type clrType) =>
        ColumnCache.GetOrAdd(clrType, type =>
        {
            var entityType = Model.FindEntityType(type);
            if (entityType is null)
            {
                return [];
            }

            var table = entityType.GetTableName() ?? type.Name;
            return entityType.GetProperties()
                .Where(p => p.FindAnnotation(EncryptedPropertyExtensions.Annotation) is not null && p.PropertyInfo is not null)
                .Select(p => new EncryptedColumn(p.PropertyInfo!, p.Name, table, p.GetColumnName()))
                .ToArray();
        });

    private byte[] RequireKey(string userId) =>
        vaultKeys?.GetKey(userId) ?? throw new VaultLockedException();

    /// <summary>Called by the materialization interceptor for every entity a query creates.</summary>
    internal void DecryptMaterialized(object instance)
    {
        if (instance is not IEncryptedEntity entity)
        {
            return;
        }

        byte[]? key = null;
        try
        {
            foreach (var column in ColumnsFor(instance.GetType()))
            {
                if (column.Property.GetValue(instance) is not string stored)
                {
                    continue;
                }

                if (!FieldCipher.IsProtected(stored))
                {
                    if (AllowLegacyPlainText)
                    {
                        continue;
                    }

                    throw new VaultDataException($"A stored value in {column.Table}.{column.Column} is not encrypted.");
                }

                key ??= RequireKey(entity.UserId);
                try
                {
                    column.Property.SetValue(instance, FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext(column.Table, column.Column, entity.UserId, entity.Id)));
                }
                catch (VaultDataException) when (AllowLegacyPlainText)
                {
                    // Only while converting old rows: a plain value that happens to look like the envelope stays plain.
                }
            }
        }
        finally
        {
            if (key is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            }
        }

        (instance as IPackedEntity)?.Unpack();
    }

    private sealed record ProtectedValue(PropertyEntry Entry, string PlainText);

    /// <summary>Encrypts every changed encrypted value in place, remembering the plain text so the entity can be given back as it was.</summary>
    private List<ProtectedValue> ProtectPendingWrites()
    {
        var done = new List<ProtectedValue>();
        try
        {
            foreach (var entry in ChangeTracker.Entries<IEncryptedEntity>().ToList())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified))
                {
                    continue;
                }

                byte[]? key = null;
                try
                {
                    foreach (var column in ColumnsFor(entry.Entity.GetType()))
                    {
                        var property = entry.Property(column.PropertyName);
                        if (entry.State == EntityState.Modified && !property.IsModified)
                        {
                            continue;
                        }

                        if (property.CurrentValue is not string plain)
                        {
                            continue;
                        }

                        key ??= RequireKey(entry.Entity.UserId);
                        property.CurrentValue = FieldCipher.Protect(plain, key, FieldCipher.FieldContext(column.Table, column.Column, entry.Entity.UserId, entry.Entity.Id));
                        done.Add(new ProtectedValue(property, plain));
                    }
                }
                finally
                {
                    if (key is not null)
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                    }
                }
            }

            EnsureNothingPlainIsWritten();
        }
        catch
        {
            RestorePlainText(done, saved: false);
            throw;
        }

        return done;
    }

    /// <summary>Last line of defense: whatever happens above, a plain value in an encrypted column is never sent to the database.</summary>
    private void EnsureNothingPlainIsWritten()
    {
        foreach (var entry in ChangeTracker.Entries<IEncryptedEntity>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            foreach (var column in ColumnsFor(entry.Entity.GetType()))
            {
                var property = entry.Property(column.PropertyName);
                if ((entry.State == EntityState.Added || property.IsModified)
                    && property.CurrentValue is string value
                    && !FieldCipher.IsProtected(value))
                {
                    throw new VaultDataException($"Refusing to store an unencrypted value in {column.Table}.{column.Column}.");
                }
            }
        }
    }

    /// <summary>
    /// Puts plain text back on the entities after a save (or a failed save), so callers keep working with plain values and
    /// EF does not think they changed. After a successful save the original value is set too, otherwise the next
    /// save would write the row again.
    /// </summary>
    private static void RestorePlainText(List<ProtectedValue> values, bool saved)
    {
        foreach (var (property, plain) in values)
        {
            if (saved)
            {
                property.OriginalValue = plain;
            }

            property.CurrentValue = plain;
            if (saved)
            {
                property.IsModified = false;
            }
        }
    }
}

/// <summary>Decrypts entities as queries create them. Stateless, so one instance serves every context.</summary>
public sealed class DecryptingMaterializationInterceptor : IMaterializationInterceptor
{
    /// <summary>One shared instance: EF builds a new internal service provider for every distinct interceptor instance it sees.</summary>
    public static readonly DecryptingMaterializationInterceptor Instance = new();

    private DecryptingMaterializationInterceptor()
    {
    }

    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        (materializationData.Context as ApplicationDbContext)?.DecryptMaterialized(entity);
        return entity;
    }
}
