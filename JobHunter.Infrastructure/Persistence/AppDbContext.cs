using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IAppDbContext
{
    public DbSet<JobSource> JobSources => Set<JobSource>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<SearchExecutionLog> SearchExecutionLogs => Set<SearchExecutionLog>();
    public DbSet<UserJobState> UserJobStates => Set<UserJobState>();
    public DbSet<UserMailbox> UserMailboxes => Set<UserMailbox>();
    public DbSet<UserJobLead> UserJobLeads => Set<UserJobLead>();
    public DbSet<UserCV> UserCVs => Set<UserCV>();
    public DbSet<CVProfile> CVProfiles => Set<CVProfile>();
    public DbSet<UserJobPreference> UserJobPreferences => Set<UserJobPreference>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<RecruitmentPost> RecruitmentPosts => Set<RecruitmentPost>();
    public DbSet<JobMatchResult> JobMatchResults => Set<JobMatchResult>();
    public DbSet<JobApplication> JobApplications => Set<JobApplication>();
    public DbSet<ApplicationLog> ApplicationLogs => Set<ApplicationLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
