using JobHunter.Application.Applications;
using JobHunter.Application.Cvs;
using JobHunter.Application.Dashboard;
using JobHunter.Application.Jobs;
using JobHunter.Application.Mailboxes;
using JobHunter.Application.Notifications;
using JobHunter.Application.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace JobHunter.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<ICvParser, CvParser>();
        services.AddScoped<CvService>();
        services.AddScoped<PreferenceService>();
        services.AddScoped<JobIngestionService>();
        services.AddScoped<JobDiscoveryService>();
        services.AddScoped<JobQueryService>();
        services.AddScoped<ManualJobService>();
        services.AddScoped<JobStateService>();
        services.AddScoped<MailboxService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<AlertSyncService>();
        services.AddScoped<IJobMatchingService, JobMatchingService>();
        services.AddScoped<MatchRunService>();
        services.AddScoped<MatchQueryService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<ApplicationDraftService>();
        services.AddScoped<JobApplicationService>();
        services.AddScoped<IJobApplicationService>(sp => sp.GetRequiredService<JobApplicationService>());
        return services;
    }
}
