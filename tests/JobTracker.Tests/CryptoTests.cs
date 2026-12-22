using System.Net;
using System.Text;
using JobTracker.Application.Options;
using JobTracker.Application.Security;
using JobTracker.Application.Vault;
using JobTracker.Data.Identity;
using JobTracker.Data.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JobTracker.Tests;

/// <summary>The building blocks, on their own: no database, no web server.</summary>
public sealed class CryptoTests
{
    private static byte[] NewKey() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    private static string Context => FieldCipher.FieldContext("T", "C", "user-1", Guid.Parse("11111111-1111-1111-1111-111111111111"));

    // ---- FieldCipher ----

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Plain ASCII sentence.")]
    [InlineData("Zoë Müller - 東京 🚀 \u0000 line\r\nbreak")]
    public void Any_text_round_trips(string text)
    {
        var key = NewKey();

        var stored = FieldCipher.Protect(text, key, Context);

        Assert.StartsWith("jt1.", stored, StringComparison.Ordinal);
        Assert.Equal(text, FieldCipher.Unprotect(stored, key, Context));
        if (text.Length > 3)
        {
            Assert.DoesNotContain(text, stored, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_stored_form_is_nonce_then_ciphertext_then_tag_with_the_version_prefix()
    {
        var stored = FieldCipher.Protect("hello", NewKey(), Context);

        var raw = System.Buffers.Text.Base64Url.DecodeFromChars(stored.AsSpan(4));

        Assert.Equal(12 + "hello".Length + 16, raw.Length);
        Assert.True(FieldCipher.IsProtected(stored));
        Assert.False(FieldCipher.IsProtected("hello"));
        Assert.False(FieldCipher.IsProtected(null));
    }

    [Fact]
    public void The_same_text_never_encrypts_the_same_way_twice()
    {
        var key = NewKey();

        var all = Enumerable.Range(0, 50).Select(_ => FieldCipher.Protect("same", key, Context)).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(50, all.Count);
    }

    [Fact]
    public void Changing_any_part_of_a_stored_value_makes_it_fail_to_decrypt()
    {
        var key = NewKey();
        var raw = System.Buffers.Text.Base64Url.DecodeFromChars(FieldCipher.Protect("a secret sentence", key, Context).AsSpan(4));

        // One flipped bit in the nonce, in the ciphertext, and in the tag.
        foreach (var index in new[] { 0, 11, 12, raw.Length - 17, raw.Length - 16, raw.Length - 1 })
        {
            var copy = (byte[])raw.Clone();
            copy[index] ^= 0x01;
            var tampered = "jt1." + System.Buffers.Text.Base64Url.EncodeToString(copy);
            Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(tampered, key, Context));
        }

        // Truncated, extended, and not base64 at all.
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect("jt1." + System.Buffers.Text.Base64Url.EncodeToString(raw.AsSpan(0, raw.Length - 1)), key, Context));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect("jt1." + System.Buffers.Text.Base64Url.EncodeToString([.. raw, 0]), key, Context));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect("jt1.!!!not base64!!!", key, Context));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect("jt1.", key, Context));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect("plain text", key, Context));
    }

    [Fact]
    public void A_value_only_decrypts_with_its_own_key_and_its_own_context()
    {
        var key = NewKey();
        var id = Guid.NewGuid();
        var stored = FieldCipher.Protect("bound", key, FieldCipher.FieldContext("Contacts", "Name", "alice", id));

        Assert.Equal("bound", FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext("Contacts", "Name", "alice", id)));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(stored, NewKey(), FieldCipher.FieldContext("Contacts", "Name", "alice", id)));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext("Contacts", "Name", "bob", id)));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext("Contacts", "Name", "alice", Guid.NewGuid())));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext("Contacts", "Email", "alice", id)));
        Assert.Throws<VaultDataException>(() => FieldCipher.Unprotect(stored, key, FieldCipher.FieldContext("Interactions", "Name", "alice", id)));
    }

    [Fact]
    public void Keys_must_be_exactly_256_bits()
    {
        Assert.Throws<ArgumentException>(() => FieldCipher.Protect("x", new byte[16], Context));
        Assert.Throws<ArgumentException>(() => FieldCipher.Protect("x", new byte[33], Context));
        Assert.Throws<ArgumentException>(() => FieldCipher.Unprotect(FieldCipher.Protect("x", NewKey(), Context), new byte[31], Context));
    }

    [Fact]
    public void A_wrapped_key_is_bound_to_its_user_and_purpose()
    {
        var dataKey = NewKey();
        var wrapping = NewKey();
        var wrapped = FieldCipher.WrapKey(dataKey, wrapping, FieldCipher.KeyContext("alice", "passphrase"));

        Assert.Equal(dataKey, FieldCipher.UnwrapKey(wrapped, wrapping, FieldCipher.KeyContext("alice", "passphrase")));
        // The passphrase wrap cannot be passed off as the recovery wrap, nor another user's.
        Assert.Throws<VaultDataException>(() => FieldCipher.UnwrapKey(wrapped, wrapping, FieldCipher.KeyContext("alice", "recovery")));
        Assert.Throws<VaultDataException>(() => FieldCipher.UnwrapKey(wrapped, wrapping, FieldCipher.KeyContext("bob", "passphrase")));
        Assert.Throws<VaultDataException>(() => FieldCipher.UnwrapKey(wrapped, NewKey(), FieldCipher.KeyContext("alice", "passphrase")));
        Assert.Throws<VaultDataException>(() => FieldCipher.UnwrapKey("jt1.AAAA", wrapping, FieldCipher.KeyContext("alice", "passphrase")));
        Assert.Throws<VaultDataException>(() => FieldCipher.UnwrapKey("not wrapped", wrapping, FieldCipher.KeyContext("alice", "passphrase")));
    }

    // ---- Recovery key ----

    [Fact]
    public void A_recovery_key_is_160_bits_shown_as_eight_groups_of_four_and_parses_back()
    {
        var bytes = RecoveryKey.Generate();

        var text = RecoveryKey.Format(bytes);

        Assert.Equal(20, bytes.Length);
        Assert.Matches("^[A-Z2-7]{4}(-[A-Z2-7]{4}){7}$", text);
        Assert.Equal(bytes, RecoveryKey.TryParse(text));
        Assert.Equal(bytes, RecoveryKey.TryParse(text.ToLowerInvariant()));
        Assert.Equal(bytes, RecoveryKey.TryParse(text.Replace("-", string.Empty, StringComparison.Ordinal)));
        Assert.Equal(bytes, RecoveryKey.TryParse("  " + text.Replace("-", " ", StringComparison.Ordinal) + "\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABCD-EFGH")]
    [InlineData("ABCD-EFGH-ABCD-EFGH-ABCD-EFGH-ABCD-EFGH-ABCD")]
    [InlineData("ABCD-EFGH-ABCD-EFGH-ABCD-EFGH-ABCD-EFG1")]
    [InlineData("ABCD-EFGH-ABCD-EFGH-ABCD-EFGH-ABCD-EFG!")]
    public void Anything_that_cannot_be_a_recovery_key_is_rejected(string? text) => Assert.Null(RecoveryKey.TryParse(text));

    [Fact]
    public void Generated_recovery_keys_are_all_different()
    {
        Assert.Equal(200, Enumerable.Range(0, 200).Select(_ => RecoveryKey.Format(RecoveryKey.Generate())).ToHashSet(StringComparer.Ordinal).Count);
    }

    [Fact]
    public void The_recovery_wrapping_key_differs_per_user_and_per_recovery_key()
    {
        var recovery = RecoveryKey.Generate();

        Assert.Equal(RecoveryKey.DeriveWrappingKey(recovery, "alice"), RecoveryKey.DeriveWrappingKey(recovery, "alice"));
        Assert.NotEqual(RecoveryKey.DeriveWrappingKey(recovery, "alice"), RecoveryKey.DeriveWrappingKey(recovery, "bob"));
        Assert.NotEqual(RecoveryKey.DeriveWrappingKey(recovery, "alice"), RecoveryKey.DeriveWrappingKey(RecoveryKey.Generate(), "alice"));
    }

    // ---- Argon2id ----

    private static Argon2idPasswordHasher Hasher(int memory = 1024, int iterations = 1, int parallelism = 1) =>
        new(Options.Create(new Argon2Options { MemoryKiB = memory, Iterations = iterations, Parallelism = parallelism }));

    private static readonly ApplicationUser SomeUser = new() { UserName = "x" };

    [Fact]
    public void Passwords_are_hashed_with_argon2id_in_the_standard_format_with_a_fresh_salt_each_time()
    {
        var hasher = Hasher();

        var first = hasher.HashPassword(SomeUser, "correct horse battery staple");
        var second = hasher.HashPassword(SomeUser, "correct horse battery staple");

        Assert.Matches(@"^\$argon2id\$v=19\$m=1024,t=1,p=1\$[A-Za-z0-9+/]{22}\$[A-Za-z0-9+/]{43}$", first);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain("correct horse", first, StringComparison.Ordinal);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(SomeUser, first, "correct horse battery staple"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(SomeUser, first, "correct horse battery stapl"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(SomeUser, first, ""));
    }

    [Fact]
    public void A_hash_made_with_other_settings_still_verifies_and_asks_to_be_upgraded()
    {
        var old = Hasher(memory: 2048, iterations: 2).HashPassword(SomeUser, "some long password");

        var result = Hasher(memory: 1024, iterations: 1).VerifyHashedPassword(SomeUser, old, "some long password");

        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, result);
        Assert.Equal(PasswordVerificationResult.Failed, Hasher().VerifyHashedPassword(SomeUser, old, "wrong"));
    }

    [Fact]
    public void A_hash_from_the_old_default_hasher_still_verifies_and_asks_to_be_upgraded()
    {
        var legacy = new PasswordHasher<ApplicationUser>().HashPassword(SomeUser, "an older password");

        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, Hasher().VerifyHashedPassword(SomeUser, legacy, "an older password"));
        Assert.Equal(PasswordVerificationResult.Failed, Hasher().VerifyHashedPassword(SomeUser, legacy, "not it"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("$argon2id$")]
    [InlineData("$argon2id$v=19$")]
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$")]
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$AAAA$BBBB")]
    [InlineData("$argon2id$v=19$m=x,t=1,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("$argon2id$v=19$m=999999999,t=1,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("$argon2id$v=19$m=1024,t=0,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("$argon2id$v=19$m=1024,t=1,p=1$!!!$!!!")]
    [InlineData("$argon2i$v=19$m=1024,t=1,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void A_damaged_hash_never_verifies_and_never_throws(string hash) =>
        Assert.Equal(PasswordVerificationResult.Failed, Hasher().VerifyHashedPassword(SomeUser, hash, "anything"));

    [Fact]
    public void Look_alike_unicode_forms_of_a_password_are_the_same_password()
    {
        var hasher = Hasher();
        var composed = "caf\u00e9 au lait 123";
        var decomposed = "cafe\u0301 au lait 123";

        var hash = hasher.HashPassword(SomeUser, composed);

        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(SomeUser, hash, decomposed));
    }

    // ---- Breached passwords ----

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static (PwnedPasswordsChecker Checker, StubHandler Handler) Checker(Func<HttpRequestMessage, HttpResponseMessage> respond, bool enabled = true)
    {
        var handler = new StubHandler(respond);
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.pwnedpasswords.com/") };
        return (new PwnedPasswordsChecker(client, Options.Create(new PasswordSecurityOptions { BreachCheckEnabled = enabled }), NullLogger<PwnedPasswordsChecker>.Instance), handler);
    }

    private static HttpResponseMessage Body(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    [Fact]
    public async Task Only_the_first_five_characters_of_the_hash_are_sent_and_a_match_is_found_locally()
    {
        // SHA-1("password") = 5BAA61E4C9B93F3F0682250B6CF8331B7EE68FD8
        var (checker, handler) = Checker(_ => Body("0018A45C4D1DEF81644B54AB7F969B88D65:1\r\n1E4C9B93F3F0682250B6CF8331B7EE68FD8:3861493\r\n00D4F6E8FA6EECAD2A3AA415EEC418D38EC:2\r\n"));

        Assert.True(await checker.IsBreachedAsync("password"));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.pwnedpasswords.com/range/5BAA6", request.RequestUri!.ToString());
        Assert.Equal("/range/5BAA6", request.RequestUri.AbsolutePath);
        Assert.Empty(request.RequestUri.Query);
        Assert.DoesNotContain("1E4C9B93", request.RequestUri.ToString(), StringComparison.Ordinal);
        Assert.Equal("true", request.Headers.GetValues("Add-Padding").Single());
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task A_password_that_is_not_in_the_list_is_fine_and_padding_entries_with_a_zero_count_do_not_count()
    {
        var (checker, _) = Checker(_ => Body("1E4C9B93F3F0682250B6CF8331B7EE68FD8:0\r\n0018A45C4D1DEF81644B54AB7F969B88D65:7\r\n"));

        Assert.False(await checker.IsBreachedAsync("password"));
        Assert.False(await Checker(_ => Body("")).Checker.IsBreachedAsync("anything at all"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task When_the_breach_service_is_down_the_check_is_skipped_instead_of_blocking_everyone(HttpStatusCode status)
    {
        var (checker, _) = Checker(_ => new HttpResponseMessage(status));

        Assert.False(await checker.IsBreachedAsync("password"));
    }

    [Fact]
    public async Task A_network_failure_skips_the_check_and_a_disabled_check_sends_nothing()
    {
        var (failing, _) = Checker(_ => throw new HttpRequestException("no route"));
        Assert.False(await failing.IsBreachedAsync("password"));

        var (disabled, handler) = Checker(_ => Body("1E4C9B93F3F0682250B6CF8331B7EE68FD8:99"), enabled: false);
        Assert.False(await disabled.IsBreachedAsync("password"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_identity_validator_turns_a_breached_password_into_a_clear_error()
    {
        var fake = new Infrastructure.FakeBreachedPasswordChecker();
        fake.Breached["hunter2hunter2"] = true;
        var validator = new BreachedPasswordValidator(fake);

        var bad = await validator.ValidateAsync(null!, SomeUser, "hunter2hunter2");
        var good = await validator.ValidateAsync(null!, SomeUser, "a fresh unusual passphrase");

        Assert.False(bad.Succeeded);
        Assert.Equal("PasswordBreached", Assert.Single(bad.Errors).Code);
        Assert.Contains("data breach", bad.Errors.Single().Description, StringComparison.Ordinal);
        Assert.True(good.Succeeded);
        Assert.True((await validator.ValidateAsync(null!, SomeUser, "")).Succeeded);
    }

    // ---- The in-memory key store ----

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    private static (VaultSessionStore Store, ManualClock Clock) Store(int idleMinutes = 60, int pendingMinutes = 30)
    {
        var clock = new ManualClock();
        return (new VaultSessionStore(Options.Create(new VaultOptions { IdleTimeoutMinutes = idleMinutes, PendingMinutes = pendingMinutes }), clock), clock);
    }

    [Fact]
    public void An_unlocked_key_is_only_returned_to_its_own_session_and_user_and_only_as_a_copy()
    {
        var (store, _) = Store();
        var key = NewKey();
        var id = store.Unlock("alice", key);

        var copy = store.GetKey(id, "alice")!;
        Assert.Equal(key, copy);
        Array.Clear(copy);
        Assert.Equal(key, store.GetKey(id, "alice"));

        Assert.Null(store.GetKey(id, "bob"));
        Assert.Null(store.GetKey("a-different-session", "alice"));
        Assert.Null(store.GetKey(null, "alice"));
        Assert.Null(store.GetKey("", "alice"));
        Assert.NotEqual(id, store.Unlock("alice", key));
        Assert.True(id.Length >= 43, "the session id should carry at least 256 random bits");
    }

    [Fact]
    public void Idle_sessions_expire_and_activity_keeps_them_alive()
    {
        var (store, clock) = Store(idleMinutes: 60);
        var id = store.Unlock("alice", NewKey());

        clock.Advance(TimeSpan.FromMinutes(50));
        Assert.NotNull(store.GetKey(id, "alice"));
        clock.Advance(TimeSpan.FromMinutes(50));
        Assert.NotNull(store.GetKey(id, "alice"));
        clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Null(store.GetKey(id, "alice"));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Locking_one_session_or_every_session_of_a_user_forgets_the_key()
    {
        var (store, _) = Store();
        var a1 = store.Unlock("alice", NewKey());
        var a2 = store.Unlock("alice", NewKey());
        var b1 = store.Unlock("bob", NewKey());

        store.Remove(a1);
        Assert.Null(store.GetKey(a1, "alice"));
        Assert.NotNull(store.GetKey(a2, "alice"));

        store.RemoveUser("alice");
        Assert.Null(store.GetKey(a2, "alice"));
        Assert.NotNull(store.GetKey(b1, "bob"));
        store.Remove(null);
        store.Remove("unknown");
    }

    [Fact]
    public void One_user_cannot_pile_up_unlimited_sessions()
    {
        var (store, clock) = Store();
        var first = store.Unlock("alice", NewKey());
        for (var i = 0; i < 12; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            store.Unlock("alice", NewKey());
        }

        Assert.Null(store.GetKey(first, "alice"));
        Assert.True(store.Count <= 10);
    }

    [Fact]
    public void Unlocking_a_session_with_the_pending_setups_own_key_stores_the_real_key_not_a_wiped_one()
    {
        // Regression: the setup page unlocks with the key held by the pending setup, and unlocking clears that pending setup.
        var (store, clock) = Store();
        var key = NewKey();
        var original = (byte[])key.Clone();
        var pending = new PendingVaultChange { Kind = PendingVaultChangeKind.Setup, UserId = "alice", CreatedAt = clock.Now, RecoveryKeyText = "AAAA", RecoveryWrappedKey = "jt1.x" };
        pending.SetDataKey(key);
        var id = store.SetPending(null, "alice", pending);

        Assert.True(store.Unlock(id, "alice", pending.DataKey!));

        Assert.Equal(original, store.GetKey(id, "alice"));
        Assert.Null(store.GetPending(id, "alice"));
    }

    [Fact]
    public void A_half_finished_setup_expires_and_is_private_to_its_user()
    {
        var (store, clock) = Store(pendingMinutes: 30);
        var pending = new PendingVaultChange { Kind = PendingVaultChangeKind.Setup, UserId = "alice", CreatedAt = clock.Now, RecoveryKeyText = "AAAA", RecoveryWrappedKey = "jt1.x" };
        pending.SetDataKey(NewKey());
        var id = store.SetPending(null, "alice", pending);

        Assert.Same(pending, store.GetPending(id, "alice"));
        Assert.Null(store.GetPending(id, "bob"));
        Assert.Null(store.GetKey(id, "alice")); // a pending setup is not an unlocked vault

        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Null(store.GetPending(id, "alice"));
        Assert.Null(pending.DataKey);
    }
}
