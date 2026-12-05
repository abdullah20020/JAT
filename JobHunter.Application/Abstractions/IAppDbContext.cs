using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Abstractions;

/// <summary>Exposes the data model to use cases without a repository layer.</summary>
public interface IAppDbContext
{
    DbSet<ApplicationUser> Users { get; }
    DbSet<JobSource> JobSources { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<SearchExecutionLog> SearchExecutionLogs { get; }
    DbSet<UserJobState> UserJobStates { get; }
    DbSet<UserMailbox> UserMailboxes { get; }
    DbSet<UserJobLead> UserJobLeads { get; }
    DbSet<UserCV> UserCVs { get; }
    DbSet<CVProfile> CVProfiles { get; }
    DbSet<UserJobPreference> UserJobPreferences { get; }
    DbSet<Job> Jobs { get; }
    DbSet<RecruitmentPost> RecruitmentPosts { get; }
    DbSet<JobMatchResult> JobMatchResults { get; }
    DbSet<JobApplication> JobApplications { get; }
    DbSet<ApplicationLog> ApplicationLogs { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
