using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Application.Vault;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>Everything a person does with their vault, through the real pages, sessions, and MariaDB.</summary>
[Collection(MariaDbCollection.Name)]
public sealed partial class VaultWebTests(MariaDbFixture db) : IAsyncLifetime
{
    private const string NewPassword = "a different new password";
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    // ---- helpers ----

    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
    }

    private async Task<string> UserIdAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;
    }

    private async Task<UserVault?> VaultOfAsync(string email)
    {
        var id = await UserIdAsync(email);
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<VaultService>().LoadAsync(id);
    }

    /// <summary>What a server restart does to the unlocked keys: they are gone, and nothing else changes.</summary>
    private async Task RestartAsync(string email) => _factory.Services.GetRequiredService<VaultSessionStore>().RemoveUser(await UserIdAsync(email));

    private static async Task<Guid> AddApplicationAsync(HttpClient client, string company, string? followUp = null, string status = "Applied", string title = "Engineer")
    {
        var fields = new Dictionary<string, string>
        {
            ["Input.Company"] = company,
            ["Input.JobTitle"] = title,
            ["Input.Status"] = status,
            ["Input.EmploymentType"] = "FullTime",
            ["Input.WorkArrangement"] = "Remote",
        };
        if (followUp is not null)
        {
            fields["Input.FollowUpDate"] = followUp;
        }

        var response = await FormHelper.PostFormAsync(client, "/Applications/Create", fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return Guid.Parse(IdRegex().Match(response.Headers.Location!.OriginalString).Groups[1].Value);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields, string? tokenFrom = null) =>
        FormHelper.PostFormAsync(client, path, fields, tokenFrom);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? tokenFrom = null) =>
        FormHelper.PostFormAsync(client, path, new Dictionary<string, string>(), tokenFrom);

    private static async Task SignOutAsync(HttpClient client) =>
        Assert.Equal(HttpStatusCode.Redirect, (await FormHelper.PostFormAsync(client, "/Account/Logout", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage")).StatusCode);

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client, TestUsers.Session user, string password = TestUsers.Password)
    {
        var login = await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = user.Email, ["Input.Password"] = password });
        if (login.StatusCode == HttpStatusCode.Redirect && login.Headers.Location!.OriginalString.Contains("LoginWith2fa", StringComparison.Ordinal))
        {
            return await FormHelper.PostFormAsync(client, "/Account/LoginWith2fa", new Dictionary<string, string> { ["Input.Code"] = Totp.Code(user.AuthenticatorKey) }, tokenFromPath: "/Account/LoginWith2fa");
        }

        return login;
    }

    private async Task<string> ResetCodeAsync(string email)
    {
        using var anonymous = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(anonymous, "/Account/ForgotPassword", new Dictionary<string, string> { ["Input.Email"] = email });
        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ResetPassword");
        return System.Web.HttpUtility.ParseQueryString(new Uri(link).Query)["code"]!;
    }

    private async Task<HttpResponseMessage> ResetAsync(string email, string code, string? recoveryKey = null, string? erase = null, string password = NewPassword, string? secondFactor = null)
    {
        using var anonymous = _factory.CreateBrowser();
        var fields = new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Code"] = code,
            ["Input.Password"] = password,
            ["Input.ConfirmPassword"] = password,
        };
        if (recoveryKey is not null)
        {
            fields["Input.RecoveryKey"] = recoveryKey;
        }

        if (erase is not null)
        {
            fields["Input.EraseConfirmation"] = erase;
        }

        if (secondFactor is not null)
        {
            fields["Input.SecondFactorCode"] = secondFactor;
        }

        return await FormHelper.PostFormAsync(anonymous, "/Account/ResetPassword", fields, tokenFromPath: "/Account/ResetPassword?code=" + code);
    }

    private async Task<bool> PasswordWorksAsync(TestUsers.Session user, string password)
    {
        using var fresh = _factory.CreateBrowser();
        var login = await FormHelper.PostFormAsync(fresh, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = user.Email, ["Input.Password"] = password });
        return login.StatusCode == HttpStatusCode.Redirect;
    }

    // ---- setup ----

    [Fact]
    public async Task A_new_account_cannot_reach_its_data_pages_until_the_vault_is_set_up()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);

        foreach (var path in new[] { "/Dashboard", "/Applications", "/Applications/Board", "/Applications/Create", "/Applications/Import", "/Settings/CustomFields", "/Account/Manage/Data", "/" })
        {
            var response = await user.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            if (path != "/")
            {
                Assert.StartsWith("/Vault/Setup", PathOf(response), StringComparison.Ordinal);
            }
        }

        // Writing is blocked as well, not just reading.
        var post = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", new Dictionary<string, string> { ["Input.Company"] = "X", ["Input.JobTitle"] = "Y" }, tokenFromPath: "/Vault/Setup");
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.StartsWith("/Vault/Setup", PathOf(post), StringComparison.Ordinal);

        // The security and sign-in pages work without a vault.
        foreach (var path in new[] { "/Account/Manage", "/Account/Manage/Passkeys", "/Account/Manage/DeleteAccount", "/Vault/Setup", "/Privacy" })
        {
            Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync(path)).StatusCode);
        }
    }

    [Fact]
    public async Task Setup_stores_nothing_until_the_recovery_key_has_been_typed_back()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);

        var wrongPassword = await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Password"] = "not my password" });
        Assert.Equal(HttpStatusCode.OK, wrongPassword.StatusCode);
        var wrongBody = await wrongPassword.Content.ReadAsStringAsync();
        Assert.Contains("not correct", wrongBody, StringComparison.Ordinal);
        Assert.DoesNotContain("recovery-key", wrongBody, StringComparison.Ordinal);

        var step1 = await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password }, tokenFrom: "/Vault/Setup");
        var body = await step1.Content.ReadAsStringAsync();
        var key = RecoveryKeyRegex().Match(body).Groups[1].Value;
        Assert.Matches("^[A-Z2-7]{4}(-[A-Z2-7]{4}){7}$", key);
        Assert.Contains("forget your password and lose this recovery key", body, StringComparison.Ordinal);
        Assert.Equal(["no-store"], step1.Headers.GetValues("Cache-Control"));

        // Shown but not confirmed: no vault exists, and the data pages are still closed.
        Assert.Null(await VaultOfAsync(user.Email));
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Dashboard")).StatusCode);

        // A wrong or empty confirmation changes nothing.
        foreach (var typed in new[] { "AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA", "", "nonsense" })
        {
            var wrong = await PostAsync(user.Client, "/Vault/Setup?handler=Confirm", new Dictionary<string, string> { ["Input.RecoveryKey"] = typed }, tokenFrom: "/Vault/Setup");
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("does not match", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Null(await VaultOfAsync(user.Email));
        }

        // Typed back (in lower case and without dashes is fine): the vault is created and the app opens.
        var confirmed = await PostAsync(user.Client, "/Vault/Setup?handler=Confirm", new Dictionary<string, string> { ["Input.RecoveryKey"] = key.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant() }, tokenFrom: "/Vault/Setup");
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal("/Dashboard", PathOf(confirmed));
        var vault = (await VaultOfAsync(user.Email))!;
        Assert.True(vault.TracksPassword);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/Dashboard")).StatusCode);

        // The key that was shown really is the recovery key, and the page does not offer setup again.
        Assert.NotNull(VaultService.TryUnlockWithRecoveryKey(vault, key));
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Vault/Setup")).StatusCode);
    }

    [Fact]
    public async Task Abandoning_setup_after_seeing_the_key_leaves_no_vault_and_a_restart_starts_over()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);
        await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password });
        await RestartAsync(user.Email); // the pending setup lived only in memory

        var confirm = await PostAsync(user.Client, "/Vault/Setup?handler=Confirm", new Dictionary<string, string> { ["Input.RecoveryKey"] = "ABCD-ABCD-ABCD-ABCD-ABCD-ABCD-ABCD-ABCD" }, tokenFrom: "/Vault/Setup");

        Assert.Equal(HttpStatusCode.Redirect, confirm.StatusCode);
        Assert.StartsWith("/Vault/Setup", PathOf(confirm), StringComparison.Ordinal);
        Assert.Null(await VaultOfAsync(user.Email));
    }

    // ---- unlocking ----

    [Fact]
    public async Task After_a_restart_the_vault_is_locked_until_the_password_is_entered()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Restart Co Qv7");
        Assert.Contains("Restart Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);

        await RestartAsync(user.Email);

        var locked = await user.Client.GetAsync("/Applications?search=restart");
        Assert.Equal(HttpStatusCode.Redirect, locked.StatusCode);
        Assert.Equal("/Vault/Unlock?returnUrl=%2FApplications%3Fsearch%3Drestart", PathOf(locked));
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/Account/Manage")).StatusCode);

        var wrong = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "definitely wrong" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Contains("did not unlock", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);

        var right = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = TestUsers.Password, ["ReturnUrl"] = "/Applications?search=restart" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Equal("/Applications?search=restart", PathOf(right));
        Assert.Contains("Restart Co Qv7", await user.Client.GetStringAsync("/Applications?search=restart"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_return_address_after_unlocking_cannot_send_the_user_to_another_site()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await RestartAsync(user.Email);

        var right = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = TestUsers.Password, ["ReturnUrl"] = "https://evil.example/steal" }, tokenFrom: "/Vault/Unlock");

        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Equal("/Dashboard", PathOf(right));
    }

    [Fact]
    public async Task Wrong_unlock_attempts_lock_the_account_just_like_wrong_passwords_do()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await RestartAsync(user.Email);

        for (var i = 0; i < 5; i++)
        {
            var wrong = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "guess number " + i }, tokenFrom: "/Vault/Unlock");
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        }

        // Now even the right password is refused for a while, on the unlock page and on the sign-in page.
        var right = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = TestUsers.Password }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);
        Assert.False(await PasswordWorksAsync(user, TestUsers.Password));
    }

    [Fact]
    public async Task Signing_in_with_the_password_opens_the_vault_and_signing_out_locks_it()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Signin Co Qv7");
        var store = _factory.Services.GetRequiredService<VaultSessionStore>();
        var before = store.Count;

        await SignOutAsync(user.Client);
        Assert.True(store.Count < before, "signing out should wipe the key from memory");
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);

        var signedIn = await SignInAsync(user.Client, user);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var page = await user.Client.GetAsync("/Applications");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode); // no unlock prompt: the password already opened it
        Assert.Contains("Signin Co Qv7", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Locking_now_closes_the_data_pages_until_unlocked_again()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Lock Co Qv7");

        var lockNow = await PostAsync(user.Client, "/Vault/Manage?handler=Lock", tokenFrom: "/Vault/Manage");
        Assert.Equal(HttpStatusCode.Redirect, lockNow.StatusCode);
        Assert.StartsWith("/Vault/Unlock", PathOf(lockNow), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Dashboard")).StatusCode);

        await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = TestUsers.Password }, tokenFrom: "/Vault/Unlock");
        Assert.Contains("Lock Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_recovery_key_unlocks_without_the_password()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Recover Co Qv7");
        await RestartAsync(user.Email);

        var wrong = await PostAsync(user.Client, "/Vault/Unlock?handler=Recovery", new Dictionary<string, string> { ["Input.RecoveryKey"] = "AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);

        var right = await PostAsync(user.Client, "/Vault/Unlock?handler=Recovery", new Dictionary<string, string> { ["Input.RecoveryKey"] = user.RecoveryKey.ToLowerInvariant() }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Contains("Recover Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    // ---- account without a password (passkey or social sign-in) ----

    private async Task<TestUsers.Session> PasswordlessUserAsync(bool setUp = true)
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.RemovePasswordAsync((await users.FindByEmailAsync(user.Email))!)).Succeeded);
        }

        if (!setUp)
        {
            return user;
        }

        const string passphrase = "my separate vault passphrase";
        var step1 = await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Passphrase"] = passphrase, ["Input.ConfirmPassphrase"] = passphrase });
        var key = RecoveryKeyRegex().Match(await step1.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(key);
        var done = await PostAsync(user.Client, "/Vault/Setup?handler=Confirm", new Dictionary<string, string> { ["Input.RecoveryKey"] = key }, tokenFrom: "/Vault/Setup");
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        return user with { RecoveryKey = key };
    }

    [Fact]
    public async Task An_account_without_a_password_chooses_a_separate_vault_passphrase()
    {
        var user = await PasswordlessUserAsync(setUp: false);
        var page = await user.Client.GetStringAsync("/Vault/Setup");
        Assert.Contains("Input_Passphrase", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Input_Password\"", page, StringComparison.Ordinal);

        _factory.BreachedPasswords.Breached["this passphrase is breached"] = true;
        foreach (var (passphrase, confirm, expected) in new[]
        {
            ("short", "short", "12 to 128"),
            ("a long enough passphrase", "a different long passphrase", "do not match"),
            ("this passphrase is breached", "this passphrase is breached", "data breach"),
        })
        {
            var rejected = await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Passphrase"] = passphrase, ["Input.ConfirmPassphrase"] = confirm }, tokenFrom: "/Vault/Setup");
            var body = await rejected.Content.ReadAsStringAsync();
            Assert.Contains(expected, body, StringComparison.Ordinal);
            Assert.DoesNotContain("recovery-key", body, StringComparison.Ordinal);
        }

        Assert.Null(await VaultOfAsync(user.Email));
    }

    [Fact]
    public async Task A_separate_passphrase_unlocks_after_a_restart_and_wrong_guesses_count_toward_lockout()
    {
        var user = await PasswordlessUserAsync();
        await AddApplicationAsync(user.Client, "Passkey Co Qv7");
        Assert.False((await VaultOfAsync(user.Email))!.TracksPassword);
        await RestartAsync(user.Email);

        var page = await user.Client.GetStringAsync("/Vault/Unlock");
        Assert.Contains("vault passphrase", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/Vault/Reset", page, StringComparison.Ordinal);

        var wrong = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "my separate vault passphras" }, tokenFrom: "/Vault/Unlock");
        Assert.Contains("did not unlock", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var right = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "my separate vault passphrase" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Contains("Passkey Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);

        await RestartAsync(user.Email);
        for (var i = 0; i < 5; i++)
        {
            await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "guess " + i }, tokenFrom: "/Vault/Unlock");
        }

        var locked = await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "my separate vault passphrase" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
    }

    [Fact]
    public async Task After_unlocking_with_the_recovery_key_a_new_passphrase_needs_no_old_one_and_the_old_one_stops_working()
    {
        var user = await PasswordlessUserAsync();
        await AddApplicationAsync(user.Client, "Newpass Co Qv7");
        await RestartAsync(user.Email);

        var recovered = await PostAsync(user.Client, "/Vault/Unlock?handler=Recovery", new Dictionary<string, string> { ["Input.RecoveryKey"] = user.RecoveryKey }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.Redirect, recovered.StatusCode);
        Assert.Equal("/Vault/Manage#passphrase", PathOf(recovered));

        var mismatch = await PostAsync(user.Client, "/Vault/Manage?handler=Passphrase", new Dictionary<string, string> { ["Input.NewPassphrase"] = "brand new vault passphrase", ["Input.ConfirmPassphrase"] = "something else entirely" }, tokenFrom: "/Vault/Manage");
        Assert.Contains("do not match", await mismatch.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var changed = await PostAsync(user.Client, "/Vault/Manage?handler=Passphrase", new Dictionary<string, string> { ["Input.NewPassphrase"] = "brand new vault passphrase", ["Input.ConfirmPassphrase"] = "brand new vault passphrase" }, tokenFrom: "/Vault/Manage");
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.Contains(_factory.Mail.Sent, m => m.To == user.Email && m.TextBody.Contains("passphrase was changed", StringComparison.Ordinal));

        await RestartAsync(user.Email);
        await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "my separate vault passphrase" }, tokenFrom: "/Vault/Unlock");
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);
        await PostAsync(user.Client, "/Vault/Unlock", new Dictionary<string, string> { ["Input.Secret"] = "brand new vault passphrase" }, tokenFrom: "/Vault/Unlock");
        Assert.Contains("Newpass Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_the_passphrase_normally_needs_the_current_one()
    {
        var user = await PasswordlessUserAsync();
        var fields = new Dictionary<string, string> { ["Input.NewPassphrase"] = "brand new vault passphrase", ["Input.ConfirmPassphrase"] = "brand new vault passphrase" };

        var without = await PostAsync(user.Client, "/Vault/Manage?handler=Passphrase", fields, tokenFrom: "/Vault/Manage");
        Assert.Contains("current passphrase is not correct", await without.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        fields["Input.Current"] = "my separate vault passphrase";
        var with = await PostAsync(user.Client, "/Vault/Manage?handler=Passphrase", fields, tokenFrom: "/Vault/Manage");
        Assert.Equal(HttpStatusCode.Redirect, with.StatusCode);
    }

    [Fact]
    public async Task Erasing_with_a_lost_passphrase_needs_the_typed_phrase_removes_everything_and_there_is_no_other_way()
    {
        var user = await PasswordlessUserAsync();
        await AddApplicationAsync(user.Client, "Erase Co Qv7");
        await RestartAsync(user.Email);
        var id = await UserIdAsync(user.Email);

        // The page explains what happens and points to the recovery key first.
        var page = await user.Client.GetStringAsync("/Vault/Reset");
        Assert.Contains("ERASE MY DATA", page, StringComparison.Ordinal);
        Assert.Contains("Try your recovery key first", page, StringComparison.Ordinal);

        foreach (var wrong in new[] { "", "erase my data", "ERASE", "DELETE", "ERASE MY DATA PLEASE" })
        {
            var refused = await PostAsync(user.Client, "/Vault/Reset", new Dictionary<string, string> { ["Input.Confirmation"] = wrong }, tokenFrom: "/Vault/Reset");
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.NotNull(await VaultOfAsync(user.Email));
        }

        var erased = await PostAsync(user.Client, "/Vault/Reset", new Dictionary<string, string> { ["Input.Confirmation"] = "ERASE MY DATA" }, tokenFrom: "/Vault/Reset");
        Assert.Equal(HttpStatusCode.Redirect, erased.StatusCode);
        Assert.StartsWith("/Vault/Setup", PathOf(erased), StringComparison.Ordinal);
        Assert.Null(await VaultOfAsync(user.Email));
        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(0, await context.JobApplications.IgnoreQueryFilters().CountAsync(a => a.UserId == id));
        }

        Assert.Contains(_factory.Mail.Sent, m => m.To == user.Email && m.TextBody.Contains("erased", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);
    }

    [Fact]
    public async Task The_erase_page_does_not_apply_to_an_account_whose_vault_is_its_password()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Keep Co Qv7");

        var page = await user.Client.GetAsync("/Vault/Reset");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/Account/ForgotPassword", PathOf(page));
        var post = await PostAsync(user.Client, "/Vault/Reset", new Dictionary<string, string> { ["Input.Confirmation"] = "ERASE MY DATA" }, tokenFrom: "/Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.NotNull(await VaultOfAsync(user.Email));
        Assert.Contains("Keep Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    // ---- a new recovery key ----

    [Fact]
    public async Task A_new_recovery_key_replaces_the_old_one_only_after_it_is_confirmed()
    {
        var user = await TestUsers.CreateAsync(_factory);

        var wrongPassword = await PostAsync(user.Client, "/Vault/Manage?handler=NewKey", new Dictionary<string, string> { ["Input.Current"] = "wrong" }, tokenFrom: "/Vault/Manage");
        Assert.DoesNotContain("recovery-key", await wrongPassword.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var step1 = await PostAsync(user.Client, "/Vault/Manage?handler=NewKey", new Dictionary<string, string> { ["Input.Current"] = TestUsers.Password }, tokenFrom: "/Vault/Manage");
        var newKey = RecoveryKeyRegex().Match(await step1.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(newKey);
        Assert.NotEqual(user.RecoveryKey, newKey);

        // Until confirmed, the old key is the only one that works.
        var vault = (await VaultOfAsync(user.Email))!;
        Assert.NotNull(VaultService.TryUnlockWithRecoveryKey(vault, user.RecoveryKey));
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, newKey));

        var wrong = await PostAsync(user.Client, "/Vault/Manage?handler=ConfirmNewKey", new Dictionary<string, string> { ["Input.RecoveryKey"] = user.RecoveryKey }, tokenFrom: "/Vault/Manage");
        Assert.Contains("does not match", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.NotNull(VaultService.TryUnlockWithRecoveryKey((await VaultOfAsync(user.Email))!, user.RecoveryKey));

        var confirmed = await PostAsync(user.Client, "/Vault/Manage?handler=ConfirmNewKey", new Dictionary<string, string> { ["Input.RecoveryKey"] = newKey }, tokenFrom: "/Vault/Manage");
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        vault = (await VaultOfAsync(user.Email))!;
        Assert.Null(VaultService.TryUnlockWithRecoveryKey(vault, user.RecoveryKey));
        Assert.NotNull(VaultService.TryUnlockWithRecoveryKey(vault, newKey));
        Assert.Contains(_factory.Mail.Sent, m => m.To == user.Email && m.TextBody.Contains("new vault recovery key", StringComparison.Ordinal));
    }

    // ---- password reset ----

    [Fact]
    public async Task A_reset_without_a_recovery_key_or_the_typed_phrase_changes_nothing()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Reset Co Qv7");
        var code = await ResetCodeAsync(user.Email);

        foreach (var (key, erase) in new (string?, string?)[] { (null, null), ("", ""), (null, "erase my data"), (null, "ERASE"), (null, "DELETE") })
        {
            var response = await ResetAsync(user.Email, code, key, erase);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("Your password has not been changed", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Your password was changed", body, StringComparison.Ordinal);
        }

        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));
        Assert.False(await PasswordWorksAsync(user, NewPassword));
        Assert.Contains("Reset Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_recovery_key_changes_nothing_and_counts_toward_lockout()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var code = await ResetCodeAsync(user.Email);

        var wrong = await ResetAsync(user.Email, code, recoveryKey: "AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA");
        Assert.Contains("recovery key is not correct", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("recovery key is not correct", await (await ResetAsync(user.Email, code, recoveryKey: "garbage")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));
        Assert.False(await PasswordWorksAsync(user, NewPassword));

        for (var i = 0; i < 5; i++)
        {
            await ResetAsync(user.Email, code, recoveryKey: "AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA");
        }

        // The account is now locked: the recovery key cannot be guessed here at speed either.
        Assert.False(await PasswordWorksAsync(user, TestUsers.Password));
    }

    [Fact]
    public async Task A_reset_with_the_recovery_key_changes_the_password_and_keeps_every_bit_of_data()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Survive Co Qv7", title: "Keeper");
        var code = await ResetCodeAsync(user.Email);
        var id = await UserIdAsync(user.Email);
        var vaultBefore = (await VaultOfAsync(user.Email))!;

        var response = await ResetAsync(user.Email, code, recoveryKey: user.RecoveryKey.ToLowerInvariant());

        Assert.Contains("Your password was changed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(await PasswordWorksAsync(user, TestUsers.Password));
        var vaultAfter = (await VaultOfAsync(user.Email))!;
        Assert.True(vaultAfter.TracksPassword);
        Assert.NotEqual(vaultBefore.PassphraseWrappedKey, vaultAfter.PassphraseWrappedKey);
        Assert.Equal(vaultBefore.RecoveryWrappedKey, vaultAfter.RecoveryWrappedKey);
        Assert.Null(VaultService.TryUnlock(vaultAfter, TestUsers.Password));
        Assert.NotNull(VaultService.TryUnlock(vaultAfter, NewPassword));

        // Every unlocked session of the account ended.
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);

        // Signing in with the new password opens the same data, with no further prompt.
        using var again = _factory.CreateBrowser();
        var signedIn = await SignInAsync(again, user, NewPassword);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var list = await again.GetStringAsync("/Applications");
        Assert.Contains("Survive Co Qv7", list, StringComparison.Ordinal);
        Assert.Contains("Keeper", list, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(id));
    }

    [Fact]
    public async Task A_reset_with_the_typed_phrase_changes_the_password_and_erases_the_data()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var other = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Wiped Co Qv7");
        await AddApplicationAsync(other.Client, "Bystander Co Qv7");
        var code = await ResetCodeAsync(user.Email);
        var id = await UserIdAsync(user.Email);

        var response = await ResetAsync(user.Email, code, erase: "ERASE MY DATA", secondFactor: Totp.Code(user.AuthenticatorKey));

        Assert.Contains("Your password was changed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await PasswordWorksAsync(user, NewPassword));
        Assert.Null(await VaultOfAsync(user.Email));
        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(0, await context.JobApplications.IgnoreQueryFilters().CountAsync(a => a.UserId == id));
        }

        // Signing in again leads to a fresh setup, and the other user is untouched.
        using var again = _factory.CreateBrowser();
        await SignInAsync(again, user, NewPassword);
        var landing = await again.GetAsync("/Applications");
        Assert.StartsWith("/Vault/Setup", PathOf(landing), StringComparison.Ordinal);
        Assert.Contains("Bystander Co Qv7", await other.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Someone_with_only_the_mailbox_cannot_erase_the_data_of_an_account_with_an_authenticator_app()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, "Mailbox Co Qv7");
        var code = await ResetCodeAsync(user.Email);

        foreach (var factor in new[] { null, "000000", "not a code" }) // each wrong try also counts toward the lockout, so stay under five
        {
            var response = await ResetAsync(user.Email, code, erase: "ERASE MY DATA", secondFactor: factor);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("also enter a code from your authenticator app", body, StringComparison.Ordinal);
            Assert.Contains("Your password has not been changed", body, StringComparison.Ordinal);
        }

        Assert.NotNull(await VaultOfAsync(user.Email));
        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));
        Assert.Contains("Mailbox Co Qv7", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);

        // A recovery key is a different proof (it keeps the data instead of destroying it), so it needs no code.
        var keep = await ResetAsync(user.Email, code, recoveryKey: user.RecoveryKey);
        Assert.Contains("Your password was changed", await keep.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_authenticator_code_makes_the_erase_possible_and_an_account_without_one_needs_only_the_phrase()
    {
        var withApp = await TestUsers.CreateAsync(_factory);
        var codeA = await ResetCodeAsync(withApp.Email);
        var erased = await ResetAsync(withApp.Email, codeA, erase: "ERASE MY DATA", secondFactor: Totp.Code(withApp.AuthenticatorKey));
        Assert.Contains("Your password was changed", await erased.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(await VaultOfAsync(withApp.Email));

        // A passkey-only account has no authenticator code to ask for.
        var passkeyOnly = await TestUsers.CreateAsync(_factory);
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.SetTwoFactorEnabledAsync((await users.FindByEmailAsync(passkeyOnly.Email))!, false)).Succeeded);
        }

        var codeB = await ResetCodeAsync(passkeyOnly.Email);
        var noApp = await ResetAsync(passkeyOnly.Email, codeB, erase: "ERASE MY DATA");
        Assert.Contains("Your password was changed", await noApp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(await VaultOfAsync(passkeyOnly.Email));
    }

    [Fact]
    public async Task A_bad_or_reused_reset_link_reveals_nothing_about_the_vault_and_changes_nothing()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var code = await ResetCodeAsync(user.Email);

        var forged = await ResetAsync(user.Email, code[..^4] + "AAAA", recoveryKey: user.RecoveryKey, erase: "ERASE MY DATA");
        var forgedBody = await forged.Content.ReadAsStringAsync();
        Assert.Contains("invalid or has expired", forgedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("recovery key is not correct", forgedBody, StringComparison.Ordinal);
        Assert.NotNull(await VaultOfAsync(user.Email));
        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));

        // The same holds when the link was already used.
        await ResetAsync(user.Email, code, recoveryKey: user.RecoveryKey);
        var reused = await ResetAsync(user.Email, code, erase: "ERASE MY DATA", password: "yet another new password", secondFactor: Totp.Code(user.AuthenticatorKey));
        Assert.Contains("invalid or has expired", await reused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.NotNull(await VaultOfAsync(user.Email));
    }

    [Fact]
    public async Task A_reset_for_an_unknown_address_looks_the_same_and_does_nothing()
    {
        var code = await ResetCodeAsync((await TestUsers.CreateAsync(_factory)).Email);

        var response = await ResetAsync($"nobody-{Guid.NewGuid():N}@example.test", code, erase: "ERASE MY DATA");

        Assert.Contains("Your password was changed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reset_for_an_account_that_never_set_up_a_vault_needs_neither_a_key_nor_a_phrase()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);
        var code = await ResetCodeAsync(user.Email);

        var response = await ResetAsync(user.Email, code);

        Assert.Contains("Your password was changed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await PasswordWorksAsync(user, NewPassword));
    }

    [Fact]
    public async Task A_reset_does_not_touch_the_vault_of_an_account_that_uses_a_separate_passphrase()
    {
        var user = await PasswordlessUserAsync();
        await AddApplicationAsync(user.Client, "Separate Co Qv7");
        var before = (await VaultOfAsync(user.Email))!;
        var code = await ResetCodeAsync(user.Email); // giving a passkey account a password by email

        var response = await ResetAsync(user.Email, code);

        Assert.Contains("Your password was changed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var after = (await VaultOfAsync(user.Email))!;
        Assert.Equal(before.PassphraseWrappedKey, after.PassphraseWrappedKey);
        Assert.False(after.TracksPassword);
        Assert.NotNull(VaultService.TryUnlock(after, "my separate vault passphrase"));
    }

    // ---- passwords ----

    [Fact]
    public async Task Passwords_from_known_breaches_are_refused_at_sign_up_and_on_reset()
    {
        _factory.BreachedPasswords.Breached["a password from a breach"] = true;
        using var anonymous = _factory.CreateBrowser();
        var email = $"breach-{Guid.NewGuid():N}@example.test";

        var signUp = await FormHelper.PostFormAsync(anonymous, "/Account/Register", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = "a password from a breach", ["Input.ConfirmPassword"] = "a password from a breach" });
        Assert.Equal(HttpStatusCode.OK, signUp.StatusCode);
        Assert.Contains("data breach", await signUp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using (var scope = _factory.Services.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
        }

        var user = await TestUsers.CreateAsync(_factory);
        var code = await ResetCodeAsync(user.Email);
        var reset = await ResetAsync(user.Email, code, recoveryKey: user.RecoveryKey, password: "a password from a breach");
        Assert.Contains("data breach", await reset.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));
        Assert.NotNull(VaultService.TryUnlock((await VaultOfAsync(user.Email))!, TestUsers.Password)); // a refused reset did not touch the vault
    }

    [Fact]
    public async Task Passwords_are_stored_as_argon2id_and_old_style_hashes_upgrade_at_the_next_sign_in()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var id = await UserIdAsync(user.Email);

        var stored = (await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT PasswordHash FROM AspNetUsers WHERE Id = @id", ("@id", id)))!;
        Assert.StartsWith("$argon2id$v=19$m=1024,t=1,p=1$", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(TestUsers.Password, await RawDb.DumpEverythingAsync(db.ConnectionString), StringComparison.Ordinal);

        // An account from before this change (the old default hasher) still signs in, and is upgraded on the spot.
        var legacy = new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), TestUsers.Password);
        await RawDb.ExecuteAsync(db.ConnectionString, "UPDATE AspNetUsers SET PasswordHash = @h WHERE Id = @id", ("@h", legacy), ("@id", id));
        using var fresh = _factory.CreateBrowser();
        var signedIn = await SignInAsync(fresh, user);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/Applications")).StatusCode);
        var upgraded = (await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT PasswordHash FROM AspNetUsers WHERE Id = @id", ("@id", id)))!;
        Assert.StartsWith("$argon2id$", upgraded, StringComparison.Ordinal);
        Assert.True(await PasswordWorksAsync(user, TestUsers.Password));
        Assert.False(await PasswordWorksAsync(user, "wrong password here"));
    }

    // ---- the cookie, the gate, the account lifecycle ----

    [Fact]
    public async Task The_vault_cookie_is_an_opaque_session_id_that_is_hidden_from_scripts()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);

        var step1 = await PostAsync(user.Client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password });
        var header = step1.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("jt-vault=", StringComparison.Ordinal));

        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires", header, StringComparison.OrdinalIgnoreCase);
        var value = header.Split(';')[0]["jt-vault=".Length..];
        Assert.Matches("^[A-Za-z0-9_-]{43}$", value);
        Assert.DoesNotContain(RecoveryKeyRegex().Match(await step1.Content.ReadAsStringAsync()).Groups[1].Value, header, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_browsers_vault_cookie_does_not_open_my_vault()
    {
        var alice = await TestUsers.CreateAsync(_factory);
        var bob = await TestUsers.CreateAsync(_factory);
        var store = _factory.Services.GetRequiredService<VaultSessionStore>();
        var aliceId = await UserIdAsync(alice.Email);
        var bobId = await UserIdAsync(bob.Email);
        await RestartAsync(alice.Email);
        await RestartAsync(bob.Email);

        // Bob's session id (stolen, or guessed) presented as Alice's: it belongs to Bob, so it opens nothing for her.
        var bobsSession = store.Unlock(bobId, new byte[32]);
        Assert.Null(store.GetKey(bobsSession, aliceId));
        Assert.NotNull(store.GetKey(bobsSession, bobId));
    }

    [Fact]
    public void Only_the_sign_in_security_and_vault_pages_work_without_an_unlocked_vault()
    {
        var provider = _factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>();

        var pages = provider.ActionDescriptors.Items.OfType<PageActionDescriptor>().ToList();
        var open = pages.Where(p => p.EndpointMetadata.OfType<AllowLockedVaultAttribute>().Any()).Select(p => p.ViewEnginePath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var gated = pages.Where(p => !p.EndpointMetadata.OfType<AllowLockedVaultAttribute>().Any()).Select(p => p.ViewEnginePath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        // Adding a page changes one of these lists, so a new page that shows user data is gated unless someone deliberately exempts it.
        Assert.Equal(
        [
            "/Account/AccessDenied", "/Account/ConfirmEmail", "/Account/Deleted", "/Account/ExternalLogin", "/Account/ForgotPassword", "/Account/Login", "/Account/LoginWith2fa",
            "/Account/LoginWithRecoveryCode", "/Account/Logout", "/Account/Manage/DeleteAccount", "/Account/Manage/EnableAuthenticator", "/Account/Manage/ExternalLogins",
            "/Account/Manage/Index", "/Account/Manage/Passkeys", "/Account/Manage/SecondFactor", "/Account/Register", "/Account/RegisterConfirmation", "/Account/ResendConfirmation",
            "/Account/ResetPassword", "/Error", "/Index", "/Privacy", "/Vault/Manage", "/Vault/Reset", "/Vault/Setup", "/Vault/Unlock",
        ], open);
        Assert.Equal(
        [
            "/Account/Manage/Data", "/Applications/Board", "/Applications/Contacts/Edit", "/Applications/Create", "/Applications/Delete", "/Applications/Details", "/Applications/Edit",
            "/Applications/Import", "/Applications/Index", "/Dashboard", "/Settings/CustomFields/Edit", "/Settings/CustomFields/Index",
        ], gated);
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_vault_and_forgets_the_key()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var id = await UserIdAsync(user.Email);
        var store = _factory.Services.GetRequiredService<VaultSessionStore>();
        Assert.NotNull(await VaultOfAsync(user.Email));

        var deleted = await PostAsync(user.Client, "/Account/Manage/DeleteAccount", new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password, ["Input.Confirmation"] = "DELETE" });

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("0", await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT COUNT(*) FROM UserVaults WHERE UserId = @id", ("@id", id)));
        Assert.Null(store.GetKey(null, id));
    }

    [Fact]
    public async Task An_account_from_before_encryption_sets_up_its_vault_and_its_old_data_is_encrypted_in_place()
    {
        var user = await TestUsers.CreateAsync(_factory, setUpVault: false);
        var id = await UserIdAsync(user.Email);
        var app = Guid.NewGuid();
        await RawDb.ExecuteAsync(db.ConnectionString,
            "INSERT INTO JobApplications (Id, UserId, Company, JobTitle, EmploymentType, WorkArrangement, Status, Notes, PayMin, PayMax, CreatedAt, UpdatedAt, StatusChangedAt) " +
            "VALUES (@id, @u, 'Oldworld Corp Lg3', 'Oldworld Title Lg3', 'FullTime', 'Remote', 'Applied', 'old notes Lg3', 5551234, 6661234, NOW(6), NOW(6), NOW(6))",
            ("@id", app.ToString()), ("@u", id));
        Assert.Contains("Oldworld Corp Lg3", await RawDb.DumpEverythingAsync(db.ConnectionString), StringComparison.Ordinal);

        // The first sign in after the upgrade sends the user to set up the vault; finishing it encrypts what was there.
        Assert.StartsWith("/Vault/Setup", PathOf(await user.Client.GetAsync("/Applications")), StringComparison.Ordinal);
        await TestUsers.SetUpVaultAsync(user.Client, TestUsers.Password);

        var details = await user.Client.GetStringAsync($"/Applications/Details?id={app}");
        Assert.Contains("Oldworld Corp Lg3", details, StringComparison.Ordinal);
        Assert.Contains("old notes Lg3", details, StringComparison.Ordinal);
        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);
        foreach (var leaked in new[] { "Oldworld", "old notes Lg3", "5551234", "6661234" })
        {
            Assert.DoesNotContain(leaked, dump, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_vault_pages_are_not_cached_and_have_no_inline_script_or_style()
    {
        var user = await TestUsers.CreateAsync(_factory);
        foreach (var path in new[] { "/Vault/Manage", "/Vault/Unlock", "/Vault/Setup" })
        {
            var response = await user.Client.GetAsync(path);
            if (response.StatusCode == HttpStatusCode.Redirect)
            {
                continue; // Setup is not shown to an account that already has a vault.
            }

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
            Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\son[a-z]+=", html);
        }

        // Unlock for an account with a vault that is already unlocked just goes on to the app.
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Vault/Unlock")).StatusCode);
        // Posting without the antiforgery token is refused everywhere.
        var forged = await user.Client.PostAsync("/Vault/Manage?handler=Lock", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    // ---- the whole point ----

    [Fact]
    public async Task Everything_typed_into_the_pages_is_readable_in_the_app_and_nowhere_in_the_database()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var fields = new Dictionary<string, string>
        {
            ["Input.Company"] = "Quuxcorp Pg9 Holdings",
            ["Input.JobTitle"] = "Principal Quuxsmith Pg9",
            ["Input.PostingUrl"] = "https://quux.example/jobs/pg9",
            ["Input.Source"] = "QuuxBoard Pg9",
            ["Input.Location"] = "Quuxton Pg9",
            ["Input.Notes"] = "Quux private negotiation notes Pg9",
            ["Input.PayMin"] = "9137524",
            ["Input.PayMax"] = "9246813",
            ["Input.PayPeriod"] = "Yearly",
            ["Input.Status"] = "Offer",
            ["Input.EmploymentType"] = "FullTime",
            ["Input.WorkArrangement"] = "Remote",
        };
        var created = await PostAsync(user.Client, "/Applications/Create", fields);
        var id = Guid.Parse(IdRegex().Match(created.Headers.Location!.OriginalString).Groups[1].Value);
        var details = $"/Applications/Details?id={id}";
        await PostAsync(user.Client, $"{details}&handler=AddContact",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Contact.Name"] = "Quux Contact Pg9", ["Contact.Role"] = "Quux Role Pg9", ["Contact.Email"] = "quux.pg9@contact.example", ["Contact.Phone"] = "555-0142-Pg9", ["Contact.LinkedInUrl"] = "https://linkedin.example/in/quux-pg9" }, tokenFrom: details);
        await PostAsync(user.Client, $"{details}&handler=AddInteraction",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Interaction.Type"] = "Interview", ["Interaction.When"] = "2026-03-14T09:30", ["Interaction.TimezoneOffsetMinutes"] = "0", ["Interaction.Summary"] = "Quux interview summary Pg9" }, tokenFrom: details);
        await PostAsync(user.Client, "/Settings/CustomFields?handler=Add", new Dictionary<string, string> { ["Input.Name"] = "Quux Field Pg9", ["Input.Type"] = "Text" }, tokenFrom: "/Settings/CustomFields");

        // Readable through the app...
        var page = await user.Client.GetStringAsync(details);
        foreach (var text in new[] { "Quuxcorp Pg9 Holdings", "Principal Quuxsmith Pg9", "https://quux.example/jobs/pg9", "QuuxBoard Pg9", "Quuxton Pg9", "Quux private negotiation notes Pg9", "Quux Contact Pg9", "Quux Role Pg9", "quux.pg9@contact.example", "Quux interview summary Pg9" })
        {
            Assert.Contains(text, page, StringComparison.Ordinal);
        }

        Assert.Contains("Quux Field Pg9", await user.Client.GetStringAsync("/Settings/CustomFields"), StringComparison.Ordinal);
        Assert.Contains("Quuxcorp Pg9 Holdings", await user.Client.GetStringAsync("/Applications?search=quuxton"), StringComparison.Ordinal);

        // ...and in no table, no column, in any form.
        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);
        foreach (var text in new[] { "Quuxcorp", "Quuxsmith", "quux.example", "QuuxBoard", "Quuxton", "negotiation", "Quux Contact", "Quux Role", "quux.pg9", "555-0142", "quux-pg9", "interview summary Pg9", "Quux Field", "9137524", "9246813" })
        {
            Assert.DoesNotContain(text, dump, StringComparison.OrdinalIgnoreCase);
        }
    }

    [GeneratedRegex(@"id=([0-9a-fA-F-]{36})")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"class=""recovery-key""[^>]*>([^<]+)<")]
    private static partial Regex RecoveryKeyRegex();
}
