using System.Text.RegularExpressions;
using JobHunter.Application.Matching;

namespace JobHunter.Application.Cvs;

/// <summary>
/// Checks an AI extraction against the CV text it came from. The AI can invent or "round up" things, so nothing
/// it lists is kept unless it can be found in the CV, and its experience estimate is cross-checked against the
/// CV's own dates. The result is flagged with how much had to be removed.
/// </summary>
public static partial class CvValidator
{
    [GeneratedRegex(@"ignore (all |any )?(the )?(previous|prior|above|earlier) (instructions|prompts?)|disregard (all |any )?(previous|prior|above)|system prompt|you are (now )?(an? )?(ai|assistant|language model)|score (this|me|the candidate) (as )?\d+",
        RegexOptions.IgnoreCase)]
    private static partial Regex InjectionPhrases();

    private static readonly HashSet<string> Stop = new() { "of", "and", "the", "in", "at", "for", "with", "from", "to", "a", "an", "on" };
    private const int MaxExamples = 8;

    public static CvData Validate(CvData d, string cvText, DateTime now)
    {
        var verification = new CvVerification { AiExperienceYears = d.TotalExperienceYears };
        var dropped = new List<string>();
        var kept = 0;

        List<string> Ground(List<string> items)
        {
            var result = new List<string>();
            foreach (var item in items)
            {
                if (IsGrounded(cvText, item)) { result.Add(item); kept++; }
                else dropped.Add(item);
            }
            return result;
        }

        d.Skills = Ground(d.Skills);
        d.TechnicalSkills = Ground(d.TechnicalSkills);
        d.ProgrammingLanguages = Ground(d.ProgrammingLanguages);
        d.Frameworks = Ground(d.Frameworks);
        d.Certifications = Ground(d.Certifications);
        d.Education = d.Education.Where(e =>
        {
            var ok = MostTokensPresent(cvText, e);
            if (ok) kept++; else dropped.Add(e);
            return ok;
        }).ToList();

        d.Projects = d.Projects.Where(p =>
        {
            var ok = !string.IsNullOrWhiteSpace(p.Name) && IsGrounded(cvText, p.Name!);
            if (ok) { kept++; p.Technologies = Ground(p.Technologies); }
            else dropped.Add(p.Name ?? "(project)");
            return ok;
        }).ToList();

        d.PreviousPositions = d.PreviousPositions.Where(p =>
        {
            var titleOk = !string.IsNullOrWhiteSpace(p.Title) && IsGrounded(cvText, p.Title!);
            var companyOk = !string.IsNullOrWhiteSpace(p.Company) && IsGrounded(cvText, p.Company!);
            if (!companyOk) p.Company = null;
            if (titleOk || companyOk) { kept++; return true; }
            dropped.Add(p.Title ?? "(position)");
            return false;
        }).ToList();

        // Contact details must literally be in the CV; a name must have every part in it.
        if (d.Email is not null && !cvText.Contains(d.Email, StringComparison.OrdinalIgnoreCase)) { dropped.Add("email"); d.Email = null; }
        if (d.Phone is not null && !PhoneInText(cvText, d.Phone)) { dropped.Add("phone"); d.Phone = null; }
        if (d.FullName is not null && !Tokens(d.FullName).All(t => TermIn(cvText, t))) { dropped.Add("name"); d.FullName = null; }
        if (d.Location is not null && !Tokens(d.Location).Any(t => TermIn(cvText, t))) { dropped.Add(d.Location); d.Location = null; }

        // Preferences are the AI's reading of what the candidate is after, so they cannot be required to appear verbatim.
        d.PreferredJobTitles = d.PreferredJobTitles.Where(NoLinks).ToList();
        d.PreferredLocations = d.PreferredLocations.Where(NoLinks).ToList();

        // Experience: trust the CV's dates over the AI's arithmetic.
        var (years, source) = ExperienceEstimator.Reconcile(
            d.TotalExperienceYears, d.PreviousPositions.Select(p => p.Period), cvText, now);
        if (source != "ai") verification.Notes.Add($"Years of experience set from the CV's {(source == "dates" ? "job dates" : "own statement")} ({years}) instead of the AI's estimate ({d.TotalExperienceYears}).");
        d.TotalExperienceYears = Math.Clamp(years, 0m, 60m);
        verification.ExperienceSource = source;

        if (InjectionPhrases().IsMatch(cvText))
            verification.Notes.Add("The CV contains text that looks like instructions to an AI. It was ignored.");

        // Nothing usable survived: better to say so than to save an empty or invented profile.
        var hasContent = d.AllSkills().Count > 0 || d.PreviousPositions.Count > 0 || d.Education.Count > 0;
        if (!hasContent)
            throw new InvalidOperationException("The CV could not be analyzed reliably. Check that the file contains readable text.");

        verification.DroppedCount = dropped.Count;
        verification.DroppedExamples = dropped.Take(MaxExamples).ToList();
        if (dropped.Count > 0)
            verification.Notes.Add($"{dropped.Count} item(s) the AI listed were removed because they could not be found in the CV.");
        verification.Confidence = ConfidenceOf(kept, dropped.Count, d, InjectionPhrases().IsMatch(cvText));
        d.Verification = verification;
        return d;
    }

    private static string ConfidenceOf(int kept, int dropped, CvData d, bool injection)
    {
        var total = kept + dropped;
        var ratio = total == 0 ? 0 : dropped / (double)total;
        if (d.PreviousPositions.Count == 0 || ratio > 0.3 || injection) return "low";
        return ratio > 0.1 ? "medium" : "high";
    }

    /// <summary>True when the item appears in the CV: as a whole term, or (for several words) with every word present.</summary>
    public static bool IsGrounded(string cvText, string item)
    {
        item = item.Trim();
        if (item.Length < 2 || !NoLinks(item)) return false;
        if (DeterministicScorer.ContainsTerm(cvText, item)) return true;
        var tokens = Tokens(item);
        return tokens.Count > 1 && tokens.All(t => TermIn(cvText, t));
    }

    private static bool MostTokensPresent(string cvText, string item)
    {
        var tokens = Tokens(item);
        if (tokens.Count == 0 || !NoLinks(item)) return false;
        return tokens.Count(t => TermIn(cvText, t)) >= Math.Ceiling(tokens.Count * 0.6);
    }

    private static List<string> Tokens(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}#+.]+")
            .Select(t => t.Trim('.')).Where(t => t.Length > 1 && !Stop.Contains(t)).ToList();

    private static bool TermIn(string text, string term) => DeterministicScorer.ContainsTerm(text, term);

    private static bool PhoneInText(string text, string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length < 7) return false;
        var textDigits = Regex.Replace(text, @"\D", "");
        return textDigits.Contains(digits[^Math.Min(9, digits.Length)..]);
    }

    private static bool NoLinks(string s) => !Regex.IsMatch(s, @"https?://|www\.", RegexOptions.IgnoreCase);
}
