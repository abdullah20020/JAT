using System.Text.RegularExpressions;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;

namespace JobHunter.Application.Matching;

/// <summary>Rule-based scoring. Same input always gives the same score; the AI may only adjust it within bounds.</summary>
public static class DeterministicScorer
{
    private static readonly string[] Vocabulary =
    {
        "c#", ".net", "asp.net", "entity framework", "sql server", "sql", "postgresql", "mysql", "mongodb", "redis",
        "azure", "aws", "gcp", "docker", "kubernetes", "terraform", "python", "java", "javascript", "typescript",
        "react", "angular", "vue", "node.js", "golang", "rust", "kotlin", "swift", "php", "laravel", "django", "flask",
        "spring", "microservices", "rest", "graphql", "grpc", "kafka", "rabbitmq", "elasticsearch", "linux", "git",
        "ci/cd", "jenkins", "github actions", "devops", "machine learning", "tensorflow", "pytorch", "pandas", "spark",
        "hadoop", "airflow", "snowflake", "power bi", "tableau", "excel", "html", "css", "sass", "tailwind", "bootstrap",
        "figma", "selenium", "cypress", "jest", "xunit", "nunit", "unit testing", "tdd", "agile", "scrum", "jira",
        "c++", "scala", "ruby", "rails", "salesforce", "sap", "oracle", "firebase", "flutter", "react native",
        "android", "ios", "unity", "blazor", "signalr", "hangfire", "redux", "next.js", "nestjs", "express", "oauth",
        "openid", "design patterns", "clean architecture", "ddd", "cqrs", "nosql", "etl", "data warehouse", "dbt"
    };

    private static readonly HashSet<string> DotNetFamily = new()
    {
        "c#", "f#", "vb.net", "asp.net", "asp.net core", ".net core", ".net framework", "dotnet", "entity framework", "ef core",
        "blazor", "wpf", "wcf", "xamarin", ".net maui", "maui"
    };

    private static readonly HashSet<string> TitleStopWords = new() { "and", "the", "for", "with", "of", "in", "at", "to" };

    /// <summary>Rule-based result. Scores are 0-100 per criterion; the Met flags feed the spec's experienceMatch / locationMatch.</summary>
    public record Result(
        int Technical, int Experience, int Responsibilities, int Location, int Education,
        List<string> Matching, List<string> Missing, List<string> RequiredTerms,
        decimal? RequiredYears, string ExperienceCompat, string LocationCompat, string EducationCompat,
        bool Excluded, bool ExperienceMet, bool LocationMet)
    {
        public int OverallWith(MatchWeights w) => Excluded ? 0 : w.Overall(Technical, Experience, Responsibilities, Location, Education);
        public int Overall => OverallWith(MatchWeights.Default);
    }

    public static Result Score(CvData cv, JobDto job, UserJobPreference? pref)
    {
        var jobText = $"{job.Title}\n{job.Description}".ToLowerInvariant();
        var cvSkills = cv.AllSkills();

        // Excluded keywords are a hard no.
        var excluded = JobFilter.SplitList(pref?.ExcludedKeywords).Any(k => ContainsTerm(jobText, k.ToLowerInvariant()));

        // --- Technical skills ---
        var required = Vocabulary.Where(t => ContainsTerm(jobText, t)).ToList();
        // A job that asks for ".NET" is satisfied by a candidate whose skills are in the .NET family (C#, ASP.NET Core...).
        if (required.Contains(".net") && cvSkills.Any(s => DotNetFamily.Contains(s.ToLowerInvariant()))) required.Remove(".net");
        var matching = new List<string>();
        foreach (var skill in cvSkills)
        {
            var s = skill.ToLowerInvariant();
            if (ContainsTerm(jobText, s)) { matching.Add(skill); continue; }
            // CV says "Microsoft SQL Server", job says "SQL Server" (or vice-versa).
            if (required.Any(r => ContainsTerm(s, r) && ContainsTerm(jobText, r))) matching.Add(skill);
        }
        var missing = required.Where(r => !cvSkills.Any(s => ContainsTerm(s.ToLowerInvariant(), r) || ContainsTerm(r, s.ToLowerInvariant())))
                              .ToList();
        var requiredCount = required.Count + matching.Count(m => !required.Any(r => ContainsTerm(m.ToLowerInvariant(), r)));
        var techRatio = requiredCount == 0 ? 0.5 : Math.Min(1.0, matching.Count / (double)requiredCount);

        // --- Experience ---
        var requiredYears = ParseRequiredYears(jobText) ?? (pref?.MinimumExperience > 0 ? pref.MinimumExperience : (decimal?)null);
        double expRatio;
        string expCompat;
        bool expMet;
        if (requiredYears is null) { expRatio = 0.7; expCompat = "No explicit experience requirement"; expMet = true; }
        else if (cv.TotalExperienceYears >= requiredYears) { expRatio = 1; expCompat = $"Meets requirement ({cv.TotalExperienceYears} yrs vs {requiredYears}+ required)"; expMet = true; }
        else { expRatio = (double)(cv.TotalExperienceYears / requiredYears); expCompat = $"Below requirement ({cv.TotalExperienceYears} yrs vs {requiredYears}+ required)"; expMet = false; }

        // --- Requirements: skill coverage blended with the user's own keywords ---
        var keywords = JobFilter.SplitList(pref?.Keywords);
        double reqRatio = techRatio;
        if (keywords.Count > 0)
        {
            var inJob = keywords.Count(k => ContainsTerm(jobText, k.ToLowerInvariant()));
            var inCv = keywords.Count(k => cvSkills.Any(s => s.Equals(k, StringComparison.OrdinalIgnoreCase)));
            var kwRatio = (inJob + inCv) / (2.0 * keywords.Count);
            reqRatio = 0.5 * techRatio + 0.5 * kwRatio;
        }

        // --- Responsibilities: does the candidate's background fit what this job does?
        //     Half is how the job title compares with the candidate's past and target titles, half is how much of the
        //     job's requirements the candidate covers.
        var titleRatio = TitleScore(job.Title, cv, pref);
        var respRatio = 0.5 * titleRatio + 0.5 * reqRatio;

        // --- Location & work mode ---
        var (locRatio, locCompat, locMet) = LocationScore(job, pref);

        // --- Education ---
        var (eduRatio, eduCompat) = EducationScore(jobText, cv);

        return new Result(
            Pct(techRatio), Pct(expRatio), Pct(respRatio), Pct(locRatio), Pct(eduRatio),
            matching.Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList(),
            missing.Take(20).ToList(), required, requiredYears, expCompat, locCompat, eduCompat,
            excluded, expMet, locMet);
    }

    // ------------------------------------------------------------------ education

    private enum EduLevel { None = 0, Diploma = 1, Bachelor = 2, Master = 3, Doctorate = 4 }

    private static EduLevel? JobEducationLevel(string lowerText)
    {
        if (Regex.IsMatch(lowerText, @"\bph\.?d\b|doctorate|doctoral")) return EduLevel.Doctorate;
        if (Regex.IsMatch(lowerText, @"master'?s( degree)?\b|\bm\.?sc\b|\bmba\b|master of |postgraduate degree")) return EduLevel.Master;
        if (Regex.IsMatch(lowerText, @"bachelor|\bb\.?sc\b|\bb\.?eng\b|\bbs in\b|\bba in\b|university degree|college degree|undergraduate degree|degree in ")) return EduLevel.Bachelor;
        if (Regex.IsMatch(lowerText, @"\bdiploma\b")) return EduLevel.Diploma;
        return null;
    }

    private static EduLevel? CvEducationLevel(IEnumerable<string> education)
    {
        EduLevel? best = null;
        foreach (var e in education.Select(x => x.ToLowerInvariant()))
        {
            EduLevel? lvl =
                Regex.IsMatch(e, @"\bph\.?d\b|doctor") ? EduLevel.Doctorate :
                Regex.IsMatch(e, @"master|\bm\.?sc\b|\bmba\b|\bm\.?eng\b|postgraduate") ? EduLevel.Master :
                Regex.IsMatch(e, @"bachelor|\bb\.?sc\b|\bb\.?eng\b|\bb\.?a\b|\bb\.?s\b|licen[sc]e|undergraduate|degree") ? EduLevel.Bachelor :
                Regex.IsMatch(e, @"diploma|associate") ? EduLevel.Diploma : null;
            if (lvl is { } l && (best is null || l > best)) best = l;
        }
        return best;
    }

    public static (double Ratio, string Compat) EducationScore(string lowerJobText, CvData cv)
    {
        var required = JobEducationLevel(lowerJobText);
        if (required is null) return (0.8, "No education requirement stated");

        var orEquivalent = Regex.IsMatch(lowerJobText, @"or (equivalent|relevant|practical|related) (practical |work |professional )?(experience|qualification)|equivalent (experience|qualification)");
        var have = CvEducationLevel(cv.Education);
        if (have is null) return (0.5, $"Job asks for a {required.ToString()!.ToLowerInvariant()} level; no degree found in the CV");

        var gap = (int)required.Value - (int)have.Value;
        if (gap <= 0) return (1.0, $"Meets the {required.ToString()!.ToLowerInvariant()} level the job asks for");
        if (gap == 1) return (orEquivalent ? 0.7 : 0.5, $"One level below the {required.ToString()!.ToLowerInvariant()} level asked for{(orEquivalent ? " (equivalent experience accepted)" : "")}");
        return (orEquivalent ? 0.5 : 0.2, $"Below the {required.ToString()!.ToLowerInvariant()} level asked for{(orEquivalent ? " (equivalent experience accepted)" : "")}");
    }

    private static int Pct(double ratio) => (int)Math.Round(Math.Clamp(ratio, 0, 1) * 100);

    public static decimal? ParseRequiredYears(string lowerText)
    {
        var m = Regex.Match(lowerText, @"(\d{1,2})\s*\+?\s*(?:-\s*\d{1,2}\s*)?(?:years?|yrs?)(?:\s+of)?\s+(?:[\w/&-]+\s+){0,4}?experience");
        if (!m.Success) m = Regex.Match(lowerText, @"(\d{1,2})\s*\+\s*(?:years?|yrs?)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var y) && y is > 0 and <= 20 ? y : null;
    }

    private static double TitleScore(string jobTitle, CvData cv, UserJobPreference? pref)
    {
        var jt = Words(jobTitle);
        var candidates = new List<(string Title, double Weight)>();
        candidates.AddRange(JobFilter.SplitList(pref?.JobTitle).Select(t => (t, 1.0)));
        candidates.AddRange(cv.PreferredJobTitles.Select(t => (t, 0.95)));
        candidates.AddRange(cv.PreviousPositions.Where(p => p.Title != null).Take(3).Select(p => (p.Title!, 0.85)));
        if (candidates.Count == 0 || jt.Count == 0) return 0.3;

        var best = 0.0;
        foreach (var (title, weight) in candidates)
        {
            var words = Words(title);
            if (words.Count == 0) continue;
            var hit = words.Count(w => jt.Contains(w)) / (double)words.Count;
            best = Math.Max(best, hit * weight);
        }
        return best;
    }

    private static HashSet<string> Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}#+.]+").Where(w => w.Length > 1 && !TitleStopWords.Contains(w))
             .Select(w => w.TrimEnd('.')).ToHashSet();

    private static (double Ratio, string Compat, bool Met) LocationScore(JobDto job, UserJobPreference? pref)
    {
        var wantedMode = pref?.WorkMode ?? WorkMode.Any;
        double mode = wantedMode == WorkMode.Any || job.WorkMode == WorkMode.Any || job.WorkMode == wantedMode ? 1.0
                    : job.WorkMode == WorkMode.Hybrid || wantedMode == WorkMode.Hybrid ? 0.4 : 0.0;

        double loc;
        string compat;
        var wanted = JobFilter.SplitList(pref?.PreferredLocation);
        if (job.WorkMode == WorkMode.Remote) { loc = 1; compat = "Remote role"; }
        else if (wanted.Count == 0) { loc = 0.8; compat = "No location preference set"; }
        else if (string.IsNullOrWhiteSpace(job.Location)) { loc = 0.5; compat = "Job location not stated"; }
        else if (LocationAliases.Matches(job.Location, wanted)) { loc = 1; compat = $"Matches preferred location ({job.Location})"; }
        else { loc = 0; compat = $"Outside preferred locations ({job.Location})"; }

        if (mode < 1) compat += $"; work mode {job.WorkMode} vs wanted {wantedMode}";
        // "Met" means the work mode fits and the place is not known to be outside what the user wants.
        return (0.5 * mode + 0.5 * loc, compat, mode >= 0.99 && loc >= 0.5);
    }

    /// <summary>Whole-term match so "java" does not hit "javascript" and "c#" works.</summary>
    public static bool ContainsTerm(string haystack, string term)
    {
        if (string.IsNullOrWhiteSpace(term)) return false;
        return Regex.IsMatch(haystack, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(term)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase);
    }
}
