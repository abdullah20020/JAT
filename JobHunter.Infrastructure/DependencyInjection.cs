using JobHunter.Application.Abstractions;
using JobHunter.Application.Cvs;
using JobHunter.Domain.Entities;
using JobHunter.Infrastructure.Ai;
using JobHunter.Application.Jobs;
using JobHunter.Infrastructure.BackgroundJobs;
using JobHunter.Application.Applications;
using JobHunter.Infrastructure.Cvs;
using JobHunter.Infrastructure.Email;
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
        services.Configure<LlmOptions>(config.GetSection("Llm"));
        services.AddSingleton(new ContentRootProvider(contentRoot));
        services.AddSingleton<ICvFileStorage, LocalCvFileStorage>();
        services.AddSingleton<ICvTextExtractor, CvTextExtractor>();
        services.AddHttpClient<ILlmClient, AnthropicLlmClient>((sp, http) =>
        {
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LlmOptions>>().Value;
            http.BaseAddress = new Uri(o.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(90);
        });

        services.Configure<GreenhouseOptions>(config.GetSection("JobSources:Greenhouse"));
        services.AddMemoryCache();
        services.AddHttpClient<IJobSource, GreenhouseJobSource>((sp, http) =>
        {
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GreenhouseOptions>>().Value;
            http.BaseAddress = new Uri(o.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(30);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
        });

        services.Configure<AdzunaOptions>(config.GetSection("JobSources:Adzuna"));
        services.AddHttpClient<IJobSource, AdzunaJobSource>((sp, http) =>
        {
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AdzunaOptions>>().Value;
            http.BaseAddress = new Uri(o.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(30);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("JobHunter/1.0");
        });
        services.Configure<LinkedInAlertsOptions>(config.GetSection("JobSources:LinkedInAlerts"));
        services.AddSingleton<IJobSource, LinkedInAlertsJobSource>();

        services.Configure<SmtpOptions>(config.GetSection("Smtp"));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddBackgroundProcessing(config);

        return services;
    }
}
