using Hangfire;
using JobHunter.Application.Applications;
using Hangfire.Dashboard;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobHunter.Infrastructure.BackgroundJobs;

public class BackgroundJobsOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Cron expression for discovery. Default: every 5 minutes.</summary>
    public string DiscoveryCron { get; set; } = "*/5 * * * *";
    public int WorkerCount { get; set; } = 2;
}

public static class BackgroundJobsSetup
{
    public static IServiceCollection AddBackgroundProcessing(this IServiceCollection services, IConfiguration config)
    {
        var options = config.GetSection("BackgroundJobs").Get<BackgroundJobsOptions>() ?? new();
        services.Configure<BackgroundJobsOptions>(config.GetSection("BackgroundJobs"));
        if (!options.Enabled)
        {
            // Web-only mode: pages work, but nothing is discovered or sent.
            services.AddSingleton<IApplicationSendQueue, DisabledSendQueue>();
            return services;
        }

        services.AddScoped<DiscoveryJob>();
        services.AddScoped<MatchingJob>();
        services.AddScoped<AlertSyncJob>();
        services.AddScoped<ApplicationPrepJob>();
        services.AddScoped<SendApplicationJob>();
        services.AddSingleton<IApplicationSendQueue, HangfireSendQueue>();

        services.AddHangfire(h => h
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseSqlServerStorage(config.GetConnectionString("DefaultConnection"), new SqlServerStorageOptions
            {
                CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                QueuePollInterval = TimeSpan.Zero,
                UseRecommendedIsolationLevel = true,
                DisableGlobalLocks = true,
                SchemaName = "HangFire"
            }));
        services.AddHangfireServer(o =>
        {
            o.WorkerCount = Math.Clamp(options.WorkerCount, 1, 8);
            o.ServerName = $"jobhunter-{Environment.MachineName}";
        });
        return services;
    }

    /// <summary>Registers recurring jobs (idempotent: safe on every start) and maps the secured dashboard.</summary>
    public static WebApplication UseBackgroundProcessing(this WebApplication app)
    {
        var options = app.Configuration.GetSection("BackgroundJobs").Get<BackgroundJobsOptions>() ?? new();
        if (!options.Enabled) return app;

        app.UseHangfireDashboard("/hangfire", new DashboardOptions
        {
            Authorization = new[] { new DashboardAuthFilter(app.Environment.IsDevelopment()) },
            DashboardTitle = "JobHunter background jobs",
            IsReadOnlyFunc = _ => !app.Environment.IsDevelopment()
        });

        var recurring = app.Services.GetRequiredService<IRecurringJobManager>();
        recurring.AddOrUpdate<DiscoveryJob>(
            DiscoveryJob.RecurringJobId,
            j => j.RunAsync(CancellationToken.None),
            options.DiscoveryCron,
            new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc, MisfireHandling = MisfireHandlingMode.Ignorable });

        return app;
    }

    /// <summary>Dashboard shows job arguments and failures, so it is limited to signed-in users in Development and to Admins elsewhere.</summary>
    private class DashboardAuthFilter(bool isDevelopment) : IDashboardAuthorizationFilter
    {
        public bool Authorize(DashboardContext context)
        {
            var user = context.GetHttpContext().User;
            if (user.Identity?.IsAuthenticated != true) return false;
            return isDevelopment || user.IsInRole("Admin");
        }
    }
}
