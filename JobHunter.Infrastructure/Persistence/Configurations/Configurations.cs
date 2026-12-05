using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobHunter.Infrastructure.Persistence.Configurations;

public class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> b) => b.Property(x => x.FullName).HasMaxLength(200);
}

public class UserCVConfiguration : IEntityTypeConfiguration<UserCV>
{
    public void Configure(EntityTypeBuilder<UserCV> b)
    {
        b.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.FilePath).HasMaxLength(500).IsRequired();
        b.Property(x => x.FileType).HasMaxLength(100).IsRequired();
        b.HasOne(x => x.User).WithMany(u => u.CVs).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.IsActive });
    }
}

public class CVProfileConfiguration : IEntityTypeConfiguration<CVProfile>
{
    public void Configure(EntityTypeBuilder<CVProfile> b)
    {
        b.Property(x => x.FullName).HasMaxLength(200);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.Phone).HasMaxLength(50);
        b.Property(x => x.TotalExperienceYears).HasPrecision(4, 1);
        b.Property(x => x.ExtractedDataJson).IsRequired();
        b.HasOne(x => x.UserCV).WithOne(c => c.Profile).HasForeignKey<CVProfile>(x => x.UserCVId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.UserCVId).IsUnique();
    }
}

public class UserJobPreferenceConfiguration : IEntityTypeConfiguration<UserJobPreference>
{
    public void Configure(EntityTypeBuilder<UserJobPreference> b)
    {
        b.Property(x => x.JobTitle).HasMaxLength(200).IsRequired();
        b.Property(x => x.Keywords).HasMaxLength(1000);
        b.Property(x => x.ExcludedKeywords).HasMaxLength(1000);
        b.Property(x => x.PreferredLocation).HasMaxLength(200);
        b.Property(x => x.MinimumExperience).HasPrecision(4, 1);
        b.HasOne(x => x.User).WithMany(u => u.JobPreferences).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.IsActive });
    }
}

public class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> b)
    {
        b.Property(x => x.ExternalId).HasMaxLength(200);
        b.Property(x => x.Source).HasMaxLength(50).IsRequired();
        b.Property(x => x.Title).HasMaxLength(300).IsRequired();
        b.Property(x => x.CompanyName).HasMaxLength(200);
        b.Property(x => x.Location).HasMaxLength(200);
        b.Property(x => x.JobUrl).HasMaxLength(1000);
        b.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
        // Primary dedup: Source + ExternalId when the source provides an id.
        b.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique().HasFilter("[ExternalId] IS NOT NULL");
        // Fallback dedup: content hash for jobs without an external id.
        b.HasIndex(x => x.ContentHash).IsUnique().HasFilter("[ExternalId] IS NULL");
        b.HasIndex(x => x.DiscoveredAt);
    }
}

public class RecruitmentPostConfiguration : IEntityTypeConfiguration<RecruitmentPost>
{
    public void Configure(EntityTypeBuilder<RecruitmentPost> b)
    {
        b.Property(x => x.ExternalId).HasMaxLength(200);
        b.Property(x => x.Source).HasMaxLength(50).IsRequired();
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.Author).HasMaxLength(200);
        b.Property(x => x.CompanyName).HasMaxLength(200);
        b.Property(x => x.PostUrl).HasMaxLength(1000);
        b.Property(x => x.ExtractedJobTitle).HasMaxLength(300);
        b.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique().HasFilter("[ExternalId] IS NOT NULL");
    }
}

public class JobMatchResultConfiguration : IEntityTypeConfiguration<JobMatchResult>
{
    public void Configure(EntityTypeBuilder<JobMatchResult> b)
    {
        b.Property(x => x.MatchingSkillsJson).IsRequired();
        b.Property(x => x.MissingSkillsJson).IsRequired();
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.CVProfile).WithMany().HasForeignKey(x => x.CVProfileId).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => new { x.UserId, x.JobId, x.CVProfileId }).IsUnique();
        b.HasIndex(x => new { x.UserId, x.MatchScore });
    }
}

public class JobApplicationConfiguration : IEntityTypeConfiguration<JobApplication>
{
    public void Configure(EntityTypeBuilder<JobApplication> b)
    {
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ApplicationChannel).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.RecipientEmail).HasMaxLength(256);
        b.Property(x => x.EmailSubject).HasMaxLength(500);
        b.Property(x => x.ExternalReference).HasMaxLength(200);
        b.Property(x => x.FailureReason).HasMaxLength(2000);
        b.HasOne(x => x.User).WithMany(u => u.Applications).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne(x => x.MatchResult).WithMany().HasForeignKey(x => x.MatchResultId).OnDelete(DeleteBehavior.NoAction);
        // No duplicate applications per user and job.
        b.HasIndex(x => new { x.UserId, x.JobId }).IsUnique();
        b.HasIndex(x => new { x.UserId, x.Status });
    }
}

public class ApplicationLogConfiguration : IEntityTypeConfiguration<ApplicationLog>
{
    public void Configure(EntityTypeBuilder<ApplicationLog> b)
    {
        b.Property(x => x.Action).HasMaxLength(100).IsRequired();
        b.Property(x => x.Details).HasMaxLength(4000);
        b.HasOne(x => x.JobApplication).WithMany(a => a.Logs).HasForeignKey(x => x.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.JobApplicationId);
    }
}

public class UserMailboxConfiguration : IEntityTypeConfiguration<UserMailbox>
{
    public void Configure(EntityTypeBuilder<UserMailbox> b)
    {
        b.Property(x => x.Provider).HasMaxLength(30).IsRequired();
        b.Property(x => x.Host).HasMaxLength(200).IsRequired();
        b.Property(x => x.Username).HasMaxLength(256).IsRequired();
        b.Property(x => x.EncryptedPassword).IsRequired();
        b.Property(x => x.Folder).HasMaxLength(100).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(500);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.UserId).IsUnique();   // one mailbox per user
        b.HasIndex(x => x.IsEnabled);
    }
}

public class UserJobLeadConfiguration : IEntityTypeConfiguration<UserJobLead>
{
    public void Configure(EntityTypeBuilder<UserJobLead> b)
    {
        b.Property(x => x.Origin).HasMaxLength(30).IsRequired();
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.JobId }).IsUnique();
    }
}

public class JobSourceConfiguration : IEntityTypeConfiguration<JobSource>
{
    public void Configure(EntityTypeBuilder<JobSource> b)
    {
        b.Property(x => x.Key).HasMaxLength(50).IsRequired();
        b.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(500);
        b.HasIndex(x => x.Key).IsUnique();

        // Known sources. Tavily stays off until its provider exists.
        b.HasData(
            new JobSource { Id = 1, Key = "Greenhouse", DisplayName = "Greenhouse job boards", Kind = JobSourceKind.Api },
            new JobSource { Id = 2, Key = "Adzuna", DisplayName = "Adzuna", Kind = JobSourceKind.Api },
            new JobSource { Id = 3, Key = "Jooble", DisplayName = "Jooble", Kind = JobSourceKind.Api },
            new JobSource { Id = 4, Key = "Tavily", DisplayName = "Tavily web search", Kind = JobSourceKind.Search, IsEnabled = false },
            new JobSource { Id = 5, Key = "LinkedIn", DisplayName = "LinkedIn (alert emails)", Kind = JobSourceKind.AlertEmail },
            new JobSource { Id = 6, Key = "Indeed", DisplayName = "Indeed (alert emails)", Kind = JobSourceKind.AlertEmail },
            new JobSource { Id = 7, Key = "Bayt", DisplayName = "Bayt (alert emails)", Kind = JobSourceKind.AlertEmail },
            new JobSource { Id = 8, Key = "Wuzzuf", DisplayName = "Wuzzuf (alert emails)", Kind = JobSourceKind.AlertEmail },
            new JobSource { Id = 9, Key = "Manual", DisplayName = "Added by hand", Kind = JobSourceKind.Manual });
    }
}

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Message).HasMaxLength(1000);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt });
        // One notification per user, job and type, so a job never notifies twice.
        b.HasIndex(x => new { x.UserId, x.Type, x.JobId }).IsUnique().HasFilter("[JobId] IS NOT NULL");
    }
}

public class SearchExecutionLogConfiguration : IEntityTypeConfiguration<SearchExecutionLog>
{
    public void Configure(EntityTypeBuilder<SearchExecutionLog> b)
    {
        b.Property(x => x.SourceKey).HasMaxLength(50).IsRequired();
        b.Property(x => x.Query).HasMaxLength(500);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Error).HasMaxLength(500);
        // Plain columns (no foreign keys): logs must survive deleted profiles and users' jobs cleanups.
        b.HasIndex(x => new { x.PreferenceId, x.SourceKey, x.StartedAt });
        b.HasIndex(x => x.StartedAt);
        b.HasIndex(x => new { x.UserId, x.StartedAt });
    }
}

public class UserJobStateConfiguration : IEntityTypeConfiguration<UserJobState>
{
    public void Configure(EntityTypeBuilder<UserJobState> b)
    {
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.JobId }).IsUnique();
        b.HasIndex(x => new { x.UserId, x.IsSaved });
        b.HasIndex(x => new { x.UserId, x.IsDismissed });
    }
}
