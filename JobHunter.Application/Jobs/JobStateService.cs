using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Jobs;

public enum JobStateAction { Save, Unsave, Dismiss, Restore }

/// <summary>
/// A user's own decision about a job: saved for later or dismissed. The state belongs to that user alone, and a job
/// cannot be both: saving a dismissed job restores it, dismissing a saved job unsaves it.
/// </summary>
public class JobStateService(IAppDbContext db)
{
    /// <returns>False when the job does not exist.</returns>
    public async Task<bool> SetAsync(string userId, int jobId, JobStateAction action, CancellationToken ct = default)
    {
        if (!await db.Jobs.AnyAsync(j => j.Id == jobId, ct)) return false;

        var state = await db.UserJobStates.FirstOrDefaultAsync(s => s.UserId == userId && s.JobId == jobId, ct);
        if (state is null)
        {
            if (action is JobStateAction.Unsave or JobStateAction.Restore) return true;   // nothing to undo
            state = new UserJobState { UserId = userId, JobId = jobId };
            db.UserJobStates.Add(state);
        }

        switch (action)
        {
            case JobStateAction.Save: state.IsSaved = true; state.IsDismissed = false; break;
            case JobStateAction.Dismiss: state.IsDismissed = true; state.IsSaved = false; break;
            case JobStateAction.Unsave: state.IsSaved = false; break;
            case JobStateAction.Restore: state.IsDismissed = false; break;
        }
        state.UpdatedAt = DateTime.UtcNow;

        // A row with nothing set carries no information.
        if (!state.IsSaved && !state.IsDismissed && state.Id != 0) db.UserJobStates.Remove(state);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Two clicks at once created the row twice (unique index). The user's intent is already stored.
        }
        return true;
    }
}
