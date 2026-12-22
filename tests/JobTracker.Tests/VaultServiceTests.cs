using JobTracker.Application.Applications;
using JobTracker.Application.Vault;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Security;
using JobTracker.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class VaultServiceTests(MariaDbFixture db) : IAsyncLifetime
{
    private const string Passphrase = "a long enough vault passphrase";

    private TenantHarness _h = null!;
    private string _user = "";

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _user = await _h.CreateUserAsync();
        _h.VaultKeys.Keys.Remove(_user); // start with no vault, like a brand new account
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private Task<T> Vault<T>(Func<VaultService, Task<T>> action, string? user = null) =>
        _h.AsAsync(user ?? _user, sp => action(sp.GetRequiredService<VaultService>()));

    private async Task<PendingVaultChange> CreateVaultAsync(string? user = null, string passphrase = Passphrase, bool tracks = false)
    {
        var id = user ?? _user;
        var pending = await Vault(async v =>
        {
            var p = v.PrepareSetup(id, passphrase, tracks);
            await v.CommitSetupAsync(p);
            return p;
        }, id);
        _h.VaultKeys.Keys[id] = pending.DataKey!;
        return pending;
    }

    private Task<UserVault> StoredVaultAsync(string? user = null) => Vault(async v => (await v.LoadAsync(user ?? _user))!, user);

    [Fact]
    public async Task A_new_vault_opens_with_its_passphrase_and_with_nothing_else()
    {
        var pending = await CreateVaultAsync();
        var vault = await StoredVaultAsync();

        var opened = VaultService.TryUnlock(vault, Passphrase);

        Assert.Equal(pending.DataKey, opened);
        Assert.Null(VaultService.TryUnlock(vault, "a long enough vault passphras"));
        Assert.Null(VaultService.TryUnlock(vault, Passphrase.ToUpperInvariant()));
        Assert.Null(VaultService.TryUnlock(vault, ""));
        Assert.Null(VaultService.TryUnlock(vault, Passphrase + " "));
        Assert.False(vault.TracksPassword);
        Assert.Equal(1, vault.FormatVersion);
        Assert.Equal(16, vault.PassphraseSalt.Length);
        Assert.Equal(1024, vault.KdfMemoryKiB);
    }

    [Fact]
    public async Task The_data_key_is_never_stored_in_the_clear_in_any_form()
    {
        var pending = await CreateVaultAsync();
        var key = pending.DataKey!;

        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);

        foreach (var form in new[] { Convert.ToBase64String(key), Convert.ToHexString(key), Convert.ToHexString(key).ToLowerInvariant(), System.Buffers.Text.Base64Url.EncodeToString(key) })
        {
            Assert.DoesNotContain(form, dump, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Passphrase, dump, StringComparison.Ordinal);
        Assert.DoesNotContain(pending.RecoveryKeyText, dump, StringComparison.Ordinal);
        var vault = await StoredVaultAsync();
        Assert.StartsWith("jt1.", vault.PassphraseWrappedKey, StringComparison.Ordinal);
        Assert.StartsWith("jt1.", vault.RecoveryWrappedKey, StringComparison.Ordinal);
        Assert.NotEqual(vault.PassphraseWrappedKey, vault.RecoveryWrappedKey);
    }

    [Fact]
    public async Task The_recovery_key_opens_the_vault_in_any_common_spelling_and_a_wrong_one_does_not()
    {
        var pending = await CreateVaultAsync();
        var vault = await StoredVaultAsync();
        var text = pending.RecoveryKeyText;

        foreach (var spelling in new[] { text, text.ToLowerInvariant(), text.Replace("-", string.Empty, StringComparison.Ordinal), $"  {text.Replace("-", " ", StringComparison.Ordinal)}  " })
        {
            Assert.Equal(pending.DataKey, VaultService.TryUnlockWithRecoveryKey(vault, spelling));
        }

        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, RecoveryKey.Format(RecoveryKey.Generate())));
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, null));
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, "not a key"));
        // The passphrase is not a recovery key and the recovery key is not a passphrase.
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, Passphrase));
        Assert.Null(VaultService.TryUnlock(vault, text));
    }

    [Fact]
    public async Task One_users_recovery_key_cannot_open_another_users_vault_even_if_the_stored_keys_are_swapped()
    {
        var other = await _h.CreateUserAsync();
        _h.VaultKeys.Keys.Remove(other);
        var mine = await CreateVaultAsync();
        var theirs = await CreateVaultAsync(other);
        var myVault = await StoredVaultAsync();
        var theirVault = await StoredVaultAsync(other);

        Assert.Null(VaultService.TryUnlockWithRecoveryKey(theirVault, mine.RecoveryKeyText));
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(myVault, theirs.RecoveryKeyText));

        // Even with the other user's wrapped key copied into my row (someone with database write access), nothing opens.
        var spliced = new UserVault
        {
            UserId = myVault.UserId,
            RecoveryWrappedKey = theirVault.RecoveryWrappedKey,
            PassphraseWrappedKey = theirVault.PassphraseWrappedKey,
            PassphraseSalt = theirVault.PassphraseSalt,
            KdfMemoryKiB = theirVault.KdfMemoryKiB,
            KdfIterations = theirVault.KdfIterations,
            KdfParallelism = theirVault.KdfParallelism,
        };
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(spliced, theirs.RecoveryKeyText));
        Assert.Null(VaultService.TryUnlock(spliced, Passphrase));
    }

    [Fact]
    public async Task Changing_the_passphrase_keeps_the_data_readable_and_retires_the_old_passphrase()
    {
        var pending = await CreateVaultAsync();
        var app = await _h.AsAsync(_user, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Kept Co Rt4", "Kept")));
        var before = await StoredVaultAsync();

        Assert.True(await Vault(v => v.ReplacePassphraseAsync(_user, pending.DataKey!, "a brand new passphrase!", tracksPassword: true)));

        var after = await StoredVaultAsync();
        Assert.Null(VaultService.TryUnlock(after, Passphrase));
        Assert.Equal(pending.DataKey, VaultService.TryUnlock(after, "a brand new passphrase!"));
        Assert.True(after.TracksPassword);
        Assert.NotEqual(before.PassphraseSalt, after.PassphraseSalt);
        Assert.NotEqual(before.PassphraseWrappedKey, after.PassphraseWrappedKey);
        Assert.Equal(before.RecoveryWrappedKey, after.RecoveryWrappedKey); // the recovery key is unaffected
        Assert.Equal(pending.DataKey, VaultService.TryUnlockWithRecoveryKey(after, pending.RecoveryKeyText));
        Assert.Equal("Kept Co Rt4", (await _h.AsAsync(_user, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(app.Id)))!.Company);
        Assert.False(await Vault(v => v.ReplacePassphraseAsync("someone-without-a-vault", pending.DataKey!, "whatever it is here", false)));
    }

    [Fact]
    public async Task A_new_recovery_key_retires_the_old_one_and_keeps_the_data_key()
    {
        var pending = await CreateVaultAsync();

        var change = await Vault(async v =>
        {
            var c = v.PrepareNewRecoveryKey(_user, pending.DataKey!);
            // Prepared but not stored: the old key still works until the new one is committed.
            Assert.Equal(pending.DataKey, VaultService.TryUnlockWithRecoveryKey((await v.LoadAsync(_user))!, pending.RecoveryKeyText));
            await v.CommitNewRecoveryKeyAsync(c);
            return c;
        });

        var vault = await StoredVaultAsync();
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, pending.RecoveryKeyText));
        Assert.Equal(pending.DataKey, VaultService.TryUnlockWithRecoveryKey(vault, change.RecoveryKeyText));
        Assert.Equal(pending.DataKey, VaultService.TryUnlock(vault, Passphrase));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Vault(async v =>
        {
            await v.CommitNewRecoveryKeyAsync(pending); // a setup is not a recovery-key change
            return 0;
        }));
    }

    [Fact]
    public async Task Setting_up_twice_is_refused_by_the_database()
    {
        await CreateVaultAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => CreateVaultAsync());
    }

    [Fact]
    public async Task Erasing_removes_everything_the_vault_protects_for_that_user_only_and_needs_no_key()
    {
        var other = await _h.CreateUserAsync();
        await CreateVaultAsync();
        var theirs = await CreateVaultAsync(other, "another users passphrase!");
        for (var i = 0; i < 3; i++)
        {
            var app = await _h.AsAsync(_user, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Doomed " + i, "T")));
            await _h.AsAsync(_user, sp => sp.GetRequiredService<ContactService>().AddAsync(app.Id, new ContactInput { Name = "Doomed Contact" }));
            await _h.AsAsync(_user, sp => sp.GetRequiredService<InteractionService>().AddAsync(app.Id, new InteractionInput { Summary = "Doomed note" }));
        }

        await _h.AsAsync(_user, sp => sp.GetRequiredService<JobTracker.Application.CustomFields.CustomFieldService>().CreateAsync(new JobTracker.Application.CustomFields.CustomFieldInput { Name = "Doomed field" }));
        var survivor = await _h.AsAsync(other, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Survivor", "S")));
        var sessions = _h.Sessions;
        sessions.Unlock(_user, new byte[32]);

        // The key is gone from the harness, as it is for a user who lost both secrets.
        _h.VaultKeys.Keys.Remove(_user);
        await Vault(async v =>
        {
            await v.WipeAsync(_user);
            return 0;
        });

        var mine = await _h.CountAllAsync(_user);
        Assert.Equal((0, 0, 0), mine);
        Assert.Null(await StoredVaultOrNullAsync(_user));
        Assert.Equal(0, await RawCountAsync("CustomFieldDefinitions", _user));
        Assert.Equal(0, sessions.Count);
        Assert.Equal((1, 0, 0), await _h.CountAllAsync(other));
        Assert.NotNull(await StoredVaultOrNullAsync(other));
        Assert.Equal("Survivor", (await _h.AsAsync(other, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(survivor.Id)))!.Company);
        Assert.Equal(theirs.DataKey, VaultService.TryUnlock((await StoredVaultOrNullAsync(other))!, "another users passphrase!"));
        Assert.DoesNotContain("Doomed", await RawDb.DumpEverythingAsync(db.ConnectionString), StringComparison.Ordinal);

        // After the wipe a fresh vault can be created, and it does not open the old data (which is gone).
        var fresh = await CreateVaultAsync(passphrase: "a completely new passphrase");
        Assert.NotEqual(fresh.DataKey, theirs.DataKey);
    }

    private Task<UserVault?> StoredVaultOrNullAsync(string user) => Vault(v => v.LoadAsync(user), user);

    private async Task<int> RawCountAsync(string table, string user) =>
        Convert.ToInt32(await RawDb.ScalarStringAsync(db.ConnectionString, $"SELECT COUNT(*) FROM `{table}` WHERE UserId = @u", ("@u", user)), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_new_passphrase_must_be_long_enough_and_not_a_breached_password()
    {
        _h.BreachedPasswords.Breached["this one is in a breach"] = true;

        Assert.NotNull(await Vault(v => v.ValidatePassphraseAsync(null)));
        Assert.NotNull(await Vault(v => v.ValidatePassphraseAsync("short")));
        Assert.NotNull(await Vault(v => v.ValidatePassphraseAsync(new string('x', 11))));
        Assert.NotNull(await Vault(v => v.ValidatePassphraseAsync(new string('x', 129))));
        Assert.Contains("breach", (await Vault(v => v.ValidatePassphraseAsync("this one is in a breach")))!, StringComparison.Ordinal);
        Assert.Null(await Vault(v => v.ValidatePassphraseAsync(new string('x', 12))));
        Assert.Null(await Vault(v => v.ValidatePassphraseAsync("an ordinary new passphrase")));
    }

    [Fact]
    public void Only_the_vault_service_touches_key_material_and_no_back_door_exists_in_the_code()
    {
        var root = SourceRoot();
        var sources = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        // The key material table is reached through the vault service, and nowhere else.
        var touching = sources.Where(f => File.ReadAllText(f).Contains("UserVaults", StringComparison.Ordinal)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["ApplicationDbContext.cs", "VaultService.cs"], touching);

        // There is no master key, escrow, operator unlock, or bypass anywhere in the program.
        string[] backDoorWords = ["masterkey", "master key", "escrow", "backdoor", "back door", "adminunlock", "adminoverride", "operatorunlock", "skeleton"];
        var offenders = sources
            .SelectMany(f => File.ReadLines(f).Select((line, index) => (f, index, line)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && !x.line.TrimStart().StartsWith("///", StringComparison.Ordinal) && !x.line.TrimStart().StartsWith('*'))
            .Where(x => backDoorWords.Any(w => x.line.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.index + 1}")
            .ToList();
        Assert.Empty(offenders);

        // Nothing but the key provider hands out the unlocked key.
        var providers = sources.Where(f => File.ReadAllText(f).Contains(": IVaultKeyProvider", StringComparison.Ordinal)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["FixedVaultKeyProvider.cs", "VaultSessionAccessor.cs"], providers);
    }

    private static string SourceRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        var dir = new FileInfo(file).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobTracker.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
