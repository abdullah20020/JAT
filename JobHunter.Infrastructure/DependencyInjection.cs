using JobHunter.Application.Abstractions;
using JobHunter.Application.Cvs;
using JobHunter.Domain.Entities;
using JobHunter.Infrastructure.Ai;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Infrastructure.BackgroundJobs;
using JobHunter.Application.Applications;
using JobHunter.Infrastructure.Cvs;
using JobHunter.Infrastructure.Http;
using Microsoft.Extensions.Options;
using JobHunter.Application.Mailboxes;
using JobHunter.Infrastructure.Email;
using JobHunter.Infrastructure.Mailboxes;
using Microsoft.AspNetCore.DataProtection;
using JobHunter.Infrastructure.Jobs;
using JobHunter.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobHunter.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(
            config.GetConnectionString("DefaultConnection"),
            sql => sql.EnableRetryOnFailure()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddIdentity<ApplicationUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 8;
                o.Password.RequireNonAlphanumeric = false;
                o.User.RequireUniqueEmail = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        services.Configure<StorageOptions>(config.GetSection("Storage"));
        services.AddSingleton(new ContentRootProvider(contentRoot));
        services.AddSingleton<ICvFileStorage, LocalCvFileStorage>();
        services.AddSingleton<ICvTextExtractor, CvTextExtractor>();
        services.AddMemoryCache();

        // Scoring settings ("Matching" section): weights, AI bound, recommendation thresholds. Bad values are corrected.
        services.AddSingleton((config.GetSection("Matching").Get<MatchingSettings>() ?? new MatchingSettings()).Validated());

        // How often the same search may run again, per source ("Discovery" section).
        services.AddSingleton((config.GetSection("Discovery").Get<DiscoverySettings>() ?? new DiscoverySettings()).Validated());

        // ---- AI provider: "Anthropic" (default) or "Gemini", chosen with Llm:Provider ----
        services.Configure<LlmOptions>(config.GetSection("Llm"));
        services.Configure<GeminiOptions>(config.GetSection("Gemini"));
        var llm = config.GetSection("Llm").Get<LlmOptions>() ?? new();
        var gemini = config.GetSection("Gemini").Get<GeminiOptions>() ?? new();
        services.AddHttpClient<AnthropicLlmClient>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<LlmOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(220);
            })
            .AddProviderResilience(ProviderPolicy.Llm(llm.RequestsPerMinute));
        services.AddHttpClient<GeminiLlmClient>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<GeminiOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(220);
            })
            .AddProviderResilience(ProviderPolicy.Llm(gemini.RequestsPerMinute));
        services.AddTransient<ILlmClient>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<LlmOptions>>().Value.Provider, "Gemini", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<GeminiLlmClient>()
                : sp.GetRequiredService<AnthropicLlmClient>());

        // ---- Job sources: each is independent and gets the same retry / timeout / circuit-breaker policy ----
        services.Configure<GreenhouseOptions>(config.GetSection("JobSources:Greenhouse"));
        services.AddHttpClient<IJobSource, GreenhouseJobSource>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<GreenhouseOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(100);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
            })
            .AddProviderResilience(ProviderPolicy.Api());

        services.Configure<AdzunaOptions>(config.GetSection("JobSources:Adzuna"));
        services.AddHttpClient<IJobSource, AdzunaJobSource>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<AdzunaOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(100);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
            })
            .AddProviderResilience(ProviderPolicy.Api());

        services.Configure<JoobleOptions>(config.GetSection("JobSources:Jooble"));
        services.AddHttpClient<IJobSource, JoobleJobSource>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<JoobleOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(100);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
            })
            .AddProviderResilience(ProviderPolicy.Api());

        services.Configure<TavilyOptions>(config.GetSection("JobSources:Tavily"));
        var tavily = config.GetSection("JobSources:Tavily").Get<TavilyOptions>() ?? new();
        services.AddHttpClient<IJobSource, TavilyJobSource>((sp, http) =>
            {
                http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<TavilyOptions>>().Value.BaseUrl);
                http.Timeout = TimeSpan.FromSeconds(100);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
            })
            .AddProviderResilience(ProviderPolicy.Api(tavily.RequestsPerMinute));

        // Per-user mailboxes: credentials are encrypted with Data Protection; keys live outside the database.
        var keysPath = config["Storage:KeysRoot"] ?? "App_Data/keys";
        keysPath = Path.GetFullPath(Path.IsPathRooted(keysPath) ? keysPath : Path.Combine(contentRoot, keysPath));
        var dp = services.AddDataProtection().SetApplicationName("JobHunter")
            .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IAlertMailboxReader, ImapAlertMailboxReader>();

        services.Configure<SmtpOptions>(config.GetSection("Smtp"));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddBackgroundProcessing(config);

        return services;
    }
}
