using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Jobs;

/// <summary>CRUD for search profiles. Every operation is scoped to the owning user.</summary>
public class PreferenceService(IAppDbContext db)
{
    public const int MaxProfilesPerUser = 20;

    public Task<List<UserJobPreference>> ListAsync(string userId, CancellationToken ct = default) =>
        db.UserJobPreferences.AsNoTracking().Where(p => p.UserId == userId).OrderBy(p => p.Id).ToListAsync(ct);

    public Task<UserJobPreference?> GetAsync(string userId, int id, CancellationToken ct = default) =>
        db.UserJobPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct);

    public async Task<(bool Ok, string? Error)> SaveAsync(string userId, UserJobPreference input, CancellationToken ct = default)
    {
        if (input.Id == 0)
        {
            if (await db.UserJobPreferences.CountAsync(p => p.UserId == userId, ct) >= MaxProfilesPerUser)
                return (false, $"You can have at most {MaxProfilesPerUser} search profiles.");
            input.UserId = userId;
            db.UserJobPreferences.Add(input);
        }
        else
        {
            var existing = await db.UserJobPreferences.FirstOrDefaultAsync(p => p.Id == input.Id && p.UserId == userId, ct);
            if (existing is null) return (false, "Search profile not found.");
            existing.JobTitle = input.JobTitle;
            existing.Keywords = input.Keywords;
            existing.ExcludedKeywords = input.ExcludedKeywords;
            existing.PreferredLocation = input.PreferredLocation;
            existing.WorkMode = input.WorkMode;
            existing.MinimumExperience = input.MinimumExperience;
            existing.MinimumMatchScore = input.MinimumMatchScore;
            existing.IsActive = input.IsActive;
        }
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>Sets the minimum match score (notification and application threshold) on all of the user's profiles.</summary>
    public async Task<(bool Ok, string? Error)> SetThresholdForAllAsync(string userId, int score, CancellationToken ct = default)
    {
        if (score is < 1 or > 100) return (false, "The minimum score must be between 1 and 100.");
        var all = await db.UserJobPreferences.Where(p => p.UserId == userId).ToListAsync(ct);
        if (all.Count == 0) return (false, "Create a search profile first.");
        foreach (var p in all) p.MinimumMatchScore = score;
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<bool> DeleteAsync(string userId, int id, CancellationToken ct = default)
    {
        var p = await db.UserJobPreferences.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (p is null) return false;
        db.UserJobPreferences.Remove(p);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
