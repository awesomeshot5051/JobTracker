using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Application.Dashboard;
using JobTracker.Application.DataExport;
using JobTracker.Application.Email;
using JobTracker.Application.Options;
using JobTracker.Application.Reminders;
using JobTracker.Application.Security;
using JobTracker.Application.Vault;
using JobTracker.Data;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Resend;

namespace JobTracker.Application.Identity;

public static class ApplicationServiceCollectionExtensions
{
    /// <summary>Configures ASP.NET Core Identity: hashing defaults, lockout, confirmed email, secure cookies.</summary>
    public static IServiceCollection AddJobTrackerIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddAuthentication(o =>
            {
                o.DefaultScheme = IdentityConstants.ApplicationScheme;
                o.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();

        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.SignIn.RequireConfirmedEmail = true;
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Tokens.AuthenticatorIssuer = AuthenticatorSetup.Issuer;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddPasswordValidator<BreachedPasswordValidator>()
            .AddDefaultTokenProviders();

        // Passwords are stored as Argon2id. Hashes from the older default hasher still verify and are upgraded at the next sign in.
        // Registered after AddIdentityCore so it replaces the default.
        services.AddScoped<IPasswordHasher<ApplicationUser>, Argon2idPasswordHasher>();
        services.AddJobTrackerPasswordSecurity();

        // A passkey must be user-verified (biometric or PIN), which is what lets one count as a second factor.
        // ServerDomain defaults to the request host. Set Authentication:PasskeyServerDomain if the app sits
        // behind a proxy that does not forward the public host name.
        services.Configure<IdentityPasskeyOptions>(o =>
        {
            o.UserVerificationRequirement = "required";
            o.ResidentKeyRequirement = "preferred";
            var serverDomain = configuration["Authentication:PasskeyServerDomain"];
            if (!string.IsNullOrWhiteSpace(serverDomain))
            {
                o.ServerDomain = serverDomain;
            }
        });

        services.ConfigureApplicationCookie(o =>
        {
            o.LoginPath = "/Account/Login";
            o.LogoutPath = "/Account/Logout";
            o.AccessDeniedPath = "/Account/AccessDenied";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromDays(7);
            o.SlidingExpiration = true;
        });

        // Email links (confirmation, password reset) expire after a few hours.
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(3));

        // Secure by default: every page needs a signed-in user whose session completed a second factor.
        // Only endpoints that opt out explicitly ([AllowAnonymous], or plain [Authorize] for 2FA enrollment) differ.
        services.AddSingleton<IAuthorizationHandler, TwoFactorHandler>();
        services.AddAuthorization(o =>
        {
            o.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new TwoFactorRequirement())
                .Build();
        });

        services.AddOptions<RateLimitOptions>()
            .BindConfiguration(RateLimitOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IEmailThrottle, EmailThrottle>();

        services.AddScoped<SecondFactorService>();
        services.AddScoped<ExternalSignInService>();
        services.AddJobTrackerExternalLogins(configuration);

        services.AddScoped<IEmailSender<ApplicationUser>, AppEmailSender>();
        services.AddScoped<AppEmailSender>();
        return services;
    }

    /// <summary>
    /// Registers Resend when "Resend:ApiKey" is configured. Without a key the console transport is used in
    /// Development only; any other environment fails at startup instead of silently dropping mail.
    /// </summary>
    public static IServiceCollection AddJobTrackerEmail(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var apiKey = configuration["Resend:ApiKey"];
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            services.AddResend(o => o.ApiToken = apiKey);
            services.AddTransient<IEmailTransport, ResendEmailTransport>();
        }
        else if (environment.IsDevelopment())
        {
            services.AddSingleton<IEmailTransport, DevConsoleEmailTransport>();
        }
        else
        {
            throw new InvalidOperationException(
                "Resend:ApiKey is not configured. Set it with user-secrets or the Resend__ApiKey environment variable.");
        }

        return services;
    }

    /// <summary>Argon2id settings and the breached-password check (safe to call more than once).</summary>
    public static IServiceCollection AddJobTrackerPasswordSecurity(this IServiceCollection services)
    {
        services.AddOptions<Argon2Options>()
            .BindConfiguration(Argon2Options.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<PasswordSecurityOptions>().BindConfiguration(PasswordSecurityOptions.SectionName);
        services.AddOptions<PrivacyOptions>().BindConfiguration(PrivacyOptions.SectionName);
        services.AddHttpClient<IBreachedPasswordChecker, PwnedPasswordsChecker>(client =>
        {
            client.BaseAddress = new Uri("https://api.pwnedpasswords.com/");
            client.Timeout = TimeSpan.FromSeconds(4);
            // A generic name only: nothing about the user, the site, or the deployment is sent.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("JobTracker-PasswordCheck");
        });
        return services;
    }

    /// <summary>The tracker's own services. They all act for the signed-in user supplied by <see cref="ICurrentUser"/>.</summary>
    public static IServiceCollection AddJobTrackerApplications(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddJobTrackerPasswordSecurity();
        services.AddOptions<VaultOptions>()
            .BindConfiguration(VaultOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<VaultSessionStore>();
        services.AddScoped<VaultService>();
        services.AddOptions<ReminderOptions>().BindConfiguration(ReminderOptions.SectionName).ValidateDataAnnotations();
        services.AddScoped<FollowUpReminders>();
        services.AddScoped<JobApplicationService>();
        services.AddScoped<ContactService>();
        services.AddScoped<InteractionService>();
        services.AddScoped<CustomFieldService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<DataExportService>();
        return services;
    }

    public static IServiceCollection AddJobTrackerRegistration(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RegistrationOptions>(configuration.GetSection(RegistrationOptions.SectionName));
        return services;
    }
}
