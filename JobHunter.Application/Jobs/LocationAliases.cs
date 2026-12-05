using JobHunter.Application.Matching;

namespace JobHunter.Application.Jobs;

/// <summary>
/// Place-name matching that knows common country abbreviations and the main cities of the countries JobHunter is mostly used
/// for. "UAE" matches "United Arab Emirates" and "Dubai"; "Egypt" matches "Cairo, EG". A wanted city does not match a different
/// city of the same country, and places it does not know fall back to a plain text comparison.
/// </summary>
public static class LocationAliases
{
    private record Country(string[] Names, string[] Cities);

    private static readonly Country[] Countries =
    {
        new(new[] { "egypt", "eg", "arab republic of egypt" },
            new[] { "cairo", "new cairo", "giza", "alexandria", "maadi", "nasr city", "heliopolis", "sheikh zayed", "6th of october", "10th of ramadan", "new capital", "mansoura", "tanta", "ismailia", "suez", "port said", "hurghada", "sharm el sheikh", "assiut", "luxor", "aswan" }),
        new(new[] { "uae", "u.a.e", "united arab emirates", "emirates", "ae" },
            new[] { "dubai", "abu dhabi", "sharjah", "ajman", "ras al khaimah", "fujairah", "umm al quwain", "al ain" }),
        new(new[] { "saudi arabia", "saudi", "ksa", "sa" },
            new[] { "riyadh", "jeddah", "dammam", "khobar", "al khobar", "mecca", "makkah", "medina", "madinah", "neom", "jubail", "tabuk", "abha" }),
        new(new[] { "qatar", "qa" }, new[] { "doha", "lusail", "al wakrah" }),
        new(new[] { "kuwait", "kw" }, new[] { "kuwait city", "salmiya", "hawalli" }),
        new(new[] { "bahrain", "bh" }, new[] { "manama", "riffa" }),
        new(new[] { "oman", "om" }, new[] { "muscat", "salalah", "sohar" }),
        new(new[] { "jordan", "jo" }, new[] { "amman", "irbid", "zarqa", "aqaba" }),
        new(new[] { "united kingdom", "uk", "u.k", "great britain", "gb", "england", "scotland", "wales" },
            new[] { "london", "manchester", "birmingham", "leeds", "bristol", "edinburgh", "glasgow", "cambridge", "oxford" }),
        new(new[] { "united states", "usa", "u.s.a", "united states of america" },
            new[] { "new york", "san francisco", "los angeles", "seattle", "austin", "boston", "chicago" }),
        new(new[] { "germany", "deutschland", "de" }, new[] { "berlin", "munich", "hamburg", "frankfurt", "cologne", "stuttgart" }),
    };

    /// <summary>True when the job's location fits any of the places the user wants.</summary>
    public static bool Matches(string? jobLocation, IEnumerable<string> wantedPlaces)
    {
        if (string.IsNullOrWhiteSpace(jobLocation)) return false;
        var job = jobLocation.ToLowerInvariant();

        foreach (var raw in wantedPlaces)
        {
            var wanted = raw.Trim().ToLowerInvariant();
            if (wanted.Length == 0) continue;
            if (job.Contains(wanted)) return true;                        // plain text, as before

            foreach (var c in Countries)
            {
                var wantsCountry = c.Names.Any(n => Has(wanted, n));
                var wantsCity = c.Cities.Any(n => Has(wanted, n));
                if (!wantsCountry && !wantsCity) continue;

                var jobNamesCountry = c.Names.Any(n => Has(job, n));
                var jobNamesCity = c.Cities.Any(n => Has(job, n));

                // "UAE" fits "United Arab Emirates" and every city of the UAE.
                if (wantsCountry && (jobNamesCountry || jobNamesCity)) return true;

                // "Dubai" fits a posting for the whole country, but not one that names a different city ("Abu Dhabi, UAE").
                if (wantsCity && jobNamesCountry && !jobNamesCity) return true;
            }
        }
        return false;
    }

    private static bool Has(string text, string term) => DeterministicScorer.ContainsTerm(text, term);
}
