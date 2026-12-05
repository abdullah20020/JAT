using JobHunter.Domain.Enums;

namespace JobHunter.Domain.Entities;

/// <summary>
/// A place jobs come from. The row is an administrative record: it can switch a source off for everyone and shows
/// how it last behaved. <see cref="Key"/> matches <c>Job.Source</c> and <c>IJobSource.Name</c>.
/// </summary>
public class JobSource
{
    public int Id { get; set; }
    public string Key { get; set; } = default!;
    public string DisplayName { get; set; } = default!;
    public JobSourceKind Kind { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime? LastRunAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public string? LastError { get; set; }
    public int ConsecutiveFailures { get; set; }
}

/// <summary>An in-app message for one user, for example "a job reached your match threshold".</summary>
public class Notification
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public NotificationType Type { get; set; }
    public string Title { get; set; } = default!;
    public string? Message { get; set; }
    public int? JobId { get; set; }
    public int? MatchResultId { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
    public Job? Job { get; set; }
}

/// <summary>One search against one source for one search profile. Used to throttle searches and to show recent activity.</summary>
public class SearchExecutionLog
{
    public long Id { get; set; }
    public string? UserId { get; set; }
    public int? PreferenceId { get; set; }
    public string SourceKey { get; set; } = default!;
    /// <summary>The search text sent (job titles only; never personal data).</summary>
    public string? Query { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public int DurationMs { get; set; }
    public int ResultCount { get; set; }
    public int NewJobCount { get; set; }
    public SearchStatus Status { get; set; }
    public string? Error { get; set; }
}

/// <summary>What a user decided about a job: saved for later, or dismissed so it stops showing.</summary>
public class UserJobState
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public int JobId { get; set; }
    public bool IsSaved { get; set; }
    public bool IsDismissed { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
    public Job Job { get; set; } = default!;
}
