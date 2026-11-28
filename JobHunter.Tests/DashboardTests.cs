using JobHunter.Application.Dashboard;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JobHunter.Tests;

public class DashboardTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(AppDbContext Db, Job J1, Job J2, Job J3)> Seed()
    {
        var db = NewDb();
        var j1 = new Job { Source = "S", ExternalId = "1", Title = "A", CompanyName = "Acme", ContentHash = "1", DiscoveredAt = DateTime.UtcNow };
        var j2 = new Job { Source = "S", ExternalId = "2", Title = "B", CompanyName = "Beta", ContentHash = "2", DiscoveredAt = DateTime.UtcNow.AddDays(-5) };
        var j3 = new Job { Source = "S", ExternalId = "3", Title = "C", CompanyName = "Acme", ContentHash = "3", DiscoveredAt = DateTime.UtcNow.AddDays(-5) };
        db.Jobs.AddRange(j1, j2, j3);
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u", JobTitle = "x", MinimumMatchScore = 70, IsActive = true });
        await db.SaveChangesAsync();

        db.JobMatchResults.AddRange(
            new JobMatchResult { UserId = "u", JobId = j1.Id, CVProfileId = 1, MatchScore = 90 },
            new JobMatchResult { UserId = "u", JobId = j2.Id, CVProfileId = 1, MatchScore = 60 },
            new JobMatchResult { UserId = "other", JobId = j3.Id, CVProfileId = 2, MatchScore = 99 });
        db.JobApplications.AddRange(
            new JobApplication { UserId = "u", JobId = j1.Id, Status = ApplicationStatus.Applied, AppliedAt = DateTime.UtcNow },
            new JobApplication { UserId = "u", JobId = j2.Id, Status = ApplicationStatus.PendingApproval },
            new JobApplication { UserId = "u", JobId = j3.Id, Status = ApplicationStatus.Failed },
            new JobApplication { UserId = "other", JobId = j1.Id, Status = ApplicationStatus.Interview, AppliedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return (db, j1, j2, j3);
    }

    [Fact]
    public async Task Stats_are_scoped_to_the_user()
    {
        var (db, _, _, _) = await Seed();
        var s = await new DashboardService(db).GetAsync("u");

        Assert.Equal(3, s.TotalDiscovered);          // jobs are shared
        Assert.Equal(1, s.NewJobs);                  // only the one found in the last 24h
        Assert.Equal(70, s.MatchThreshold);
        Assert.Equal(1, s.MatchingJobs);             // 90 counts, 60 does not, other user's 99 does not
        Assert.Equal(1, s.ApplicationsSent);
        Assert.Equal(1, s.PendingApproval);
        Assert.Equal(1, s.FailedApplications);
        Assert.Equal(0, s.Interviews);               // the interview belongs to another user
        Assert.Equal(90, s.TopMatches[0].MatchScore);
        Assert.Single(s.AwaitingApproval);
    }

    [Fact]
    public async Task Stats_for_a_new_user_are_zero_with_default_threshold()
    {
        var (db, _, _, _) = await Seed();
        var s = await new DashboardService(db).GetAsync("nobody");
        Assert.Equal(0, s.MatchingJobs);
        Assert.Equal(0, s.ApplicationsSent);
        Assert.Equal(80, s.MatchThreshold);
        Assert.Empty(s.TopMatches);
    }

    [Fact]
    public async Task Job_list_filters_by_match_score_and_application_status()
    {
        var (db, j1, j2, _) = await Seed();
        var svc = new JobQueryService(db);

        var high = await svc.ListForUserAsync("u", new UserJobFilter(MinScore: 80));
        Assert.Equal(new[] { j1.Id }, high.Items.Select(i => i.Job.Id));
        Assert.Equal(90, high.Items[0].MatchScore);
        Assert.Equal(ApplicationStatus.Applied, high.Items[0].ApplicationStatus);

        var pending = await svc.ListForUserAsync("u", new UserJobFilter(ApplicationStatus: ApplicationStatus.PendingApproval));
        Assert.Equal(new[] { j2.Id }, pending.Items.Select(i => i.Job.Id));

        var acme = await svc.ListForUserAsync("u", new UserJobFilter(Company: "Acme"));
        Assert.Equal(2, acme.Total);

        var recent = await svc.ListForUserAsync("u", new UserJobFilter(Since: DateTime.UtcNow.AddDays(-1)));
        Assert.Single(recent.Items);
    }

    [Fact]
    public async Task Job_list_never_shows_other_users_scores()
    {
        var (db, _, _, j3) = await Seed();
        var item = (await new JobQueryService(db).ListForUserAsync("u", new UserJobFilter(Search: "C"))).Items.Single();
        Assert.Equal(j3.Id, item.Job.Id);
        Assert.Null(item.MatchScore);                // only "other" matched this job
    }
}
