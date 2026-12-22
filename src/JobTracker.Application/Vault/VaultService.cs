using System.Security.Cryptography;
using System.Text;
using JobTracker.Application.Options;
using JobTracker.Application.Security;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Vault;

/// <summary>
/// Creates, unlocks, re-wraps, and erases a user's vault. This service and nothing else touches the key material table.
/// There is deliberately no method that opens a vault without the user's passphrase or recovery key: no administrator
/// override, no escrow, no master key.
/// </summary>
public sealed partial class VaultService(
    ApplicationDbContext db,
    DbContextOptions<ApplicationDbContext> dbOptions,
    VaultSessionStore sessions,
    IOptions<Argon2Options> kdf,
    IBreachedPasswordChecker breached,
    TimeProvider clock,
    ILogger<VaultService> logger)
{
    public const int MinPassphraseLength = 12;
    public const int MaxPassphraseLength = 128;

    public Task<UserVault?> LoadAsync(string userId, CancellationToken cancellationToken = default) =>
        db.UserVaults.AsNoTracking().SingleOrDefaultAsync(v => v.UserId == userId, cancellationToken);

    /// <summary>The rule for a new vault passphrase: long enough, and not a password from a known breach. Null means acceptable.</summary>
    public async Task<string?> ValidatePassphraseAsync(string? passphrase, CancellationToken cancellationToken = default)
    {
        if (passphrase is null || passphrase.Length < MinPassphraseLength || passphrase.Length > MaxPassphraseLength)
        {
            return $"The passphrase must be {MinPassphraseLength} to {MaxPassphraseLength} characters long.";
        }

        return await breached.IsBreachedAsync(passphrase, cancellationToken) ? BreachedPasswordValidator.Message : null;
    }

    /// <summary>
    /// Generates a data key and a recovery key, and wraps the data key with both. Nothing is stored. The caller shows
    /// the recovery key, asks the user to type it back, then calls <see cref="CommitSetupAsync"/>.
    /// </summary>
    public PendingVaultChange PrepareSetup(string userId, string passphrase, bool tracksPassword)
    {
        var settings = kdf.Value;
        var dataKey = RandomNumberGenerator.GetBytes(FieldCipher.KeySize);
        var salt = RandomNumberGenerator.GetBytes(16);
        var recovery = RecoveryKey.Generate();
        var passphraseKey = DerivePassphraseKey(passphrase, salt, settings.MemoryKiB, settings.Iterations, settings.Parallelism);
        var recoveryKey = RecoveryKey.DeriveWrappingKey(recovery, userId);
        try
        {
            var pending = new PendingVaultChange
            {
                Kind = PendingVaultChangeKind.Setup,
                UserId = userId,
                CreatedAt = clock.GetUtcNow(),
                RecoveryKeyText = RecoveryKey.Format(recovery),
                RecoveryWrappedKey = FieldCipher.WrapKey(dataKey, recoveryKey, FieldCipher.KeyContext(userId, "recovery")),
                PassphraseSalt = salt,
                KdfMemoryKiB = settings.MemoryKiB,
                KdfIterations = settings.Iterations,
                KdfParallelism = settings.Parallelism,
                PassphraseWrappedKey = FieldCipher.WrapKey(dataKey, passphraseKey, FieldCipher.KeyContext(userId, "passphrase")),
                TracksPassword = tracksPassword,
            };
            pending.SetDataKey(dataKey);
            return pending;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseKey);
            CryptographicOperations.ZeroMemory(recoveryKey);
            CryptographicOperations.ZeroMemory(recovery);
        }
    }

    /// <summary>
    /// Stores the vault, and encrypts any rows the account already had from before encryption existed, in one
    /// transaction: either the account ends up with a vault and fully encrypted data, or with neither.
    /// </summary>
    public async Task CommitSetupAsync(PendingVaultChange pending, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Kind != PendingVaultChangeKind.Setup || pending.DataKey is not { } dataKey)
        {
            throw new InvalidOperationException("This is not a vault setup.");
        }

        var now = clock.GetUtcNow();
        await using var context = ApplicationDbContext.ForUser(dbOptions, pending.UserId, new FixedVaultKeyProvider(pending.UserId, dataKey));
        context.AllowLegacyPlainText = true;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        context.UserVaults.Add(new UserVault
        {
            UserId = pending.UserId,
            TracksPassword = pending.TracksPassword,
            PassphraseSalt = pending.PassphraseSalt!,
            KdfMemoryKiB = pending.KdfMemoryKiB,
            KdfIterations = pending.KdfIterations,
            KdfParallelism = pending.KdfParallelism,
            PassphraseWrappedKey = pending.PassphraseWrappedKey!,
            RecoveryWrappedKey = pending.RecoveryWrappedKey,
            CreatedAt = now,
            PassphraseChangedAt = now,
            RecoveryKeyCreatedAt = now,
        });
        var converted = await EncryptExistingRowsAsync(context, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (converted > 0)
        {
            LogConverted(logger, pending.UserId, converted);
        }
    }

    /// <summary>Opens the vault with the password or vault passphrase. Null when it is wrong.</summary>
    public static byte[]? TryUnlock(UserVault vault, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(passphrase);
        if (passphrase.Length == 0)
        {
            return null;
        }

        var key = DerivePassphraseKey(passphrase, vault.PassphraseSalt, vault.KdfMemoryKiB, vault.KdfIterations, vault.KdfParallelism);
        try
        {
            return FieldCipher.UnwrapKey(vault.PassphraseWrappedKey, key, FieldCipher.KeyContext(vault.UserId, "passphrase"));
        }
        catch (VaultDataException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Opens the vault with the recovery key (any case, with or without dashes). Null when it is wrong.</summary>
    public static byte[]? TryUnlockWithRecoveryKey(UserVault vault, string? recoveryKeyText)
    {
        ArgumentNullException.ThrowIfNull(vault);
        var recovery = RecoveryKey.TryParse(recoveryKeyText);
        if (recovery is null)
        {
            return null;
        }

        var key = RecoveryKey.DeriveWrappingKey(recovery, vault.UserId);
        try
        {
            return FieldCipher.UnwrapKey(vault.RecoveryWrappedKey, key, FieldCipher.KeyContext(vault.UserId, "recovery"));
        }
        catch (VaultDataException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(recovery);
        }
    }

    /// <summary>Wraps the (already unlocked) data key with a new passphrase, with fresh salt and current cost settings.</summary>
    public async Task<bool> ReplacePassphraseAsync(string userId, byte[] dataKey, string newPassphrase, bool tracksPassword, CancellationToken cancellationToken = default)
    {
        var vault = await db.UserVaults.SingleOrDefaultAsync(v => v.UserId == userId, cancellationToken);
        if (vault is null)
        {
            return false;
        }

        var settings = kdf.Value;
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = DerivePassphraseKey(newPassphrase, salt, settings.MemoryKiB, settings.Iterations, settings.Parallelism);
        try
        {
            vault.PassphraseSalt = salt;
            vault.KdfMemoryKiB = settings.MemoryKiB;
            vault.KdfIterations = settings.Iterations;
            vault.KdfParallelism = settings.Parallelism;
            vault.PassphraseWrappedKey = FieldCipher.WrapKey(dataKey, key, FieldCipher.KeyContext(userId, "passphrase"));
            vault.TracksPassword = tracksPassword;
            vault.PassphraseChangedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Generates a replacement recovery key. Like setup, nothing is stored until <see cref="CommitNewRecoveryKeyAsync"/>.</summary>
    public PendingVaultChange PrepareNewRecoveryKey(string userId, ReadOnlySpan<byte> dataKey)
    {
        var recovery = RecoveryKey.Generate();
        var wrapping = RecoveryKey.DeriveWrappingKey(recovery, userId);
        try
        {
            return new PendingVaultChange
            {
                Kind = PendingVaultChangeKind.NewRecoveryKey,
                UserId = userId,
                CreatedAt = clock.GetUtcNow(),
                RecoveryKeyText = RecoveryKey.Format(recovery),
                RecoveryWrappedKey = FieldCipher.WrapKey(dataKey, wrapping, FieldCipher.KeyContext(userId, "recovery")),
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapping);
            CryptographicOperations.ZeroMemory(recovery);
        }
    }

    public async Task CommitNewRecoveryKeyAsync(PendingVaultChange pending, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Kind != PendingVaultChangeKind.NewRecoveryKey)
        {
            throw new InvalidOperationException("This is not a new recovery key.");
        }

        var vault = await db.UserVaults.SingleOrDefaultAsync(v => v.UserId == pending.UserId, cancellationToken)
            ?? throw new InvalidOperationException("The vault no longer exists.");
        vault.RecoveryWrappedKey = pending.RecoveryWrappedKey;
        vault.RecoveryKeyCreatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Permanently erases everything the vault protects: the vault, every application with its contacts and timeline,
    /// and the custom fields. The account itself stays, and the user can set up a fresh vault. The data cannot be
    /// recovered afterwards by anyone, because the key that opened it is gone.
    /// </summary>
    public async Task WipeAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);

        // Acts as this one user and reads only ids, so nothing is decrypted and no key is needed (the key is what is being lost).
        // The children of an application (contacts, timeline) go with it through the database's ON DELETE CASCADE.
        await using var context = ApplicationDbContext.ForUser(dbOptions, userId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var applicationIds = await context.JobApplications.Where(a => a.UserId == userId).Select(a => a.Id).ToListAsync(cancellationToken);
        context.JobApplications.RemoveRange(applicationIds.Select(id => new JobApplication { Id = id, UserId = userId }));
        var definitionIds = await context.CustomFieldDefinitions.Where(d => d.UserId == userId).Select(d => d.Id).ToListAsync(cancellationToken);
        context.CustomFieldDefinitions.RemoveRange(definitionIds.Select(id => new CustomFieldDefinition { Id = id, UserId = userId }));
        context.UserVaults.Remove(new UserVault { UserId = userId });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        sessions.RemoveUser(userId);
        LogWiped(logger, userId);
    }

    private static byte[] DerivePassphraseKey(string passphrase, ReadOnlySpan<byte> salt, int memoryKiB, int iterations, int parallelism)
    {
        var raw = Argon2Kdf.Derive(passphrase, salt, memoryKiB, iterations, parallelism);
        try
        {
            // Separate the wrapping key from anything else that could be derived from the same password.
            var output = new byte[FieldCipher.KeySize];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, raw, output, ReadOnlySpan<byte>.Empty, "jobtracker/passphrase-kek/v1"u8);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <summary>Marks every encrypted value of the user's rows as changed so the next save writes it encrypted, and moves old plain pay columns into the encrypted one.</summary>
    private static async Task<int> EncryptExistingRowsAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var application in await context.JobApplications.ToListAsync(cancellationToken))
        {
            if (application.LegacyPayMin is not null || application.LegacyPayMax is not null)
            {
                application.PayMin = application.LegacyPayMin;
                application.PayMax = application.LegacyPayMax;
                application.LegacyPayMin = null;
                application.LegacyPayMax = null;
            }

            MarkAllEncrypted(context, application);
            count++;
        }

        foreach (var contact in await context.Contacts.ToListAsync(cancellationToken))
        {
            MarkAllEncrypted(context, contact);
            count++;
        }

        foreach (var interaction in await context.Interactions.ToListAsync(cancellationToken))
        {
            MarkAllEncrypted(context, interaction);
            count++;
        }

        foreach (var definition in await context.CustomFieldDefinitions.ToListAsync(cancellationToken))
        {
            MarkAllEncrypted(context, definition);
            count++;
        }

        return count;
    }

    private static void MarkAllEncrypted(ApplicationDbContext context, IEncryptedEntity entity)
    {
        var entry = context.Entry(entity);
        foreach (var name in context.EncryptedPropertyNames(entity.GetType()))
        {
            var property = entry.Property(name);
            if (property.CurrentValue is not null)
            {
                property.IsModified = true;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Encrypted {Count} existing rows while setting up the vault of user {UserId}")]
    private static partial void LogConverted(ILogger logger, string userId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} erased their vault and its data")]
    private static partial void LogWiped(ILogger logger, string userId);
}
