# JobHunter

Discovers new job postings, scores them against your CV, drafts applications and (with your approval) sends them.
ASP.NET Core MVC (.NET 8), Clean Architecture, SQL Server, Hangfire, ASP.NET Core Identity.

## Solution layout

| Project | Contents |
|---|---|
| `JobHunter.Domain` | Entities and enums. No dependencies. |
| `JobHunter.Application` | Use cases and interfaces: CVs, jobs, matching, applications, dashboard. |
| `JobHunter.Infrastructure` | EF Core + migrations, Identity, CV parsing, LLM client, Greenhouse source, SMTP, Hangfire jobs. |
| `JobHunter.Web` | MVC controllers, Razor views, DI composition root. |
| `JobHunter.Tests` | xUnit tests (`dotnet test`). |

## Run it

Prerequisites: .NET 8 runtime (SDK 8+), SQL Server (LocalDB or full).

```powershell
cd src
dotnet ef database update -p JobHunter.Infrastructure -s JobHunter.Web
dotnet run --project JobHunter.Web
```

Register an account, then: **My CVs** (upload) -> **Job Preferences** (add a search profile) -> wait for the next
discovery run (every 5 minutes) -> **Matches** -> **Applications**.

## Configuration

Non-secret defaults live in `JobHunter.Web/appsettings.json`. **Never commit secrets**; use user-secrets
(development) or environment variables (`Section__Key`) in production.

| Setting | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | SQL Server. Default: `localhost`, database `JobHunterDb`, Windows authentication. |
| `Llm:Provider` | `Anthropic` (default) or `Gemini`. |
| `Gemini:ApiKey` / `Gemini:Model` / `Gemini:RequestsPerMinute` | Gemini settings. **`Model` is empty on purpose**: set it to a model your key can use. Lower `RequestsPerMinute` if you see 429 errors. |
| `JobSources:Tavily:*` | `ApiKey`, `IncludeDomains`, `ExcludeDomains`, `TimeRange`, `UseAiExtraction`, `RequestsPerMinute`. The source is **off** until you enable it (see "Job sources"). |
| `Llm:ApiKey` / `Llm:Model` | AI provider (Anthropic Messages API). Without a key CV parsing is unavailable, matching uses rules only, and drafts use a template. |
| `Smtp:*` | `Host`, `Port`, `Security` (`StartTls`/`SslOnConnect`/`None`), `User`, `Password`, `FromAddress`, `FromName`. Required to send applications. |
| `JobSources:Greenhouse:Boards` | Greenhouse board tokens to watch (the part after `boards.greenhouse.io/`). |
| `JobSources:Jooble:*` | `ApiKey` and `Locations` (e.g. `["Egypt","United Arab Emirates"]`). See "Job sources". |
| `JobSources:Adzuna:*` | `AppId`, `AppKey` (free key at developer.adzuna.com) and `Countries` (e.g. `["gb","us","de"]`). See "Job sources". |
| `BackgroundJobs:Enabled` / `DiscoveryCron` / `WorkerCount` | Hangfire worker. Default: every 5 minutes, UTC. `Enabled=false` runs the web UI only. |
| `Storage:KeysRoot` | Where Data Protection keys live (they encrypt users' mailbox passwords). Back this folder up and keep it outside source control and `wwwroot`. On Windows the keys are also DPAPI-protected; on other hosts protect the folder with disk permissions or configure a certificate. Default `App_Data/keys`. |
| `Storage:CvRoot` | Folder for uploaded CVs. Keep it outside `wwwroot`. Default `App_Data/cvs`. |

```powershell
cd src/JobHunter.Web
dotnet user-secrets init
dotnet user-secrets set "Llm:ApiKey" "<key>"
dotnet user-secrets set "Smtp:Host" "<host>"
dotnet user-secrets set "Smtp:User" "<user>"
dotnet user-secrets set "Smtp:Password" "<password>"
dotnet user-secrets set "Smtp:FromAddress" "<from address>"
```

## How it works

1. **Discovery** (`DiscoveryJob`, every 5 minutes, SQL distributed lock): each `IJobSource` is searched for each active search
   profile. Jobs are normalized and de-duplicated (`Source + ExternalId`, else a content hash).
2. **Matching** (`MatchingJob`, after discovery): weighted score over five criteria: technical skills 40, experience 25, job responsibilities 20, location/work mode 10, education 5 (all configurable, see below). The old "job title" criterion now feeds responsibilities. Deterministic rules first; the AI may adjust each criterion by at most 25 points and cannot add
   skills the CV does not list. Results are stored once per user, job and CV.
3. **Applications** (`ApplicationPrepJob`): for matches at or above the profile's minimum score, a draft is created.
   - Email: only when an address is explicitly written in the posting. Waits for **your approval** unless you enabled
     automatic sending in **Settings** (email only, max 10 per day).
   - Career site / LinkedIn: JobHunter never submits. It prepares a cover letter and sends you to the official page.
   - Sending runs in `SendApplicationJob` with an atomic claim and no automatic retries, so an email is never sent twice.

## How a CV is read

The AI extracts: name, contact details, skills, programming languages, frameworks, tools, years of experience, previous positions,
education, certifications, projects, preferred job titles and preferred locations. It is treated as a reader, not as a source of facts:

- Anything it lists that cannot be found in the CV text is **removed** (skills, languages, frameworks, certifications, education,
  projects, positions; contact details and the name must appear in the CV). The CV page shows what was removed and a confidence level.
- **Years of experience** are cross-checked against the job date ranges in the CV (overlaps counted once). If the AI's number
  disagrees by more than 1.5 years, the dates win; without dates, an explicit "N years of experience" statement is used.
- A CV with almost no text (for example a scanned image) is refused before any AI call.
- Text in a CV that tries to instruct the AI is ignored and noted.
- Profiles analyzed before these checks keep working; use **Re-analyze** to run them.

## Job sources

| Source | How it works | Setup |
|---|---|---|
| Greenhouse | Public job-board API of the companies you list. | Add board tokens to `JobSources:Greenhouse:Boards`. |
| Adzuna | Adzuna's official search API, cached for 1 hour. Adzuna covers only: AT, AU, BE, BR, CA, CH, DE, ES, FR, GB, IN, IT, MX, NL, NZ, PL, SG, US, ZA. It does **not** cover Egypt or the Gulf. | Free key, then `user-secrets` for `AppId`/`AppKey`, and set `Countries`. |
| Job alert emails (per user) | LinkedIn, Indeed, Bayt and Wuzzuf do not offer job data to apps, but all email job alerts. Each user creates alerts on those sites and connects their own mailbox in **Settings** (Gmail, Yahoo, iCloud or Zoho, with an app password). A background job reads it every 15+ minutes over IMAP, **read-only**, opening only mail sent by those four sites. Gives title, company, location and the official link (no full description). Jobs found this way are scored for that user even if the title does not fit a search profile. | Nothing in config. Users connect their mailbox in **Settings**. Outlook / Microsoft 365 need OAuth and are not supported. |
| Jooble | Jooble's job-search API (aggregator). Covers Egypt, the UAE, Saudi Arabia and other countries; cached for 1 hour. | Request a free key at jooble.org/api/about, then `user-secrets` for `JobSources:Jooble:ApiKey` and set `JobSources:Jooble:Locations`. |
| Tavily web search | Searches job boards and career pages through Tavily's API (query like `.NET Developer OR C# Developer jobs in Egypt remote`). Returns web pages with a short excerpt, not structured jobs, so each hit is checked and read heuristically (optionally by the AI). Only the **link and excerpt are stored; pages are never opened.** Results are cached for an hour. Relevance to a profile is judged later by matching. | Key from tavily.com, `user-secrets` for `JobSources:Tavily:ApiKey`, then `UPDATE JobSources SET IsEnabled = 1 WHERE [Key] = 'Tavily'`. Remove `linkedin.com` from `IncludeDomains` to leave LinkedIn links out. |
| Add a job (page) | Paste the details of a job you found yourself. Nothing is fetched from the link. | None. **Discovered Jobs -> Add a job**. |

No job site is scraped and no site credentials are stored. LinkedIn applications are always completed by you on linkedin.com.
Jobs are shared by everyone using the same installation, but each user's alert mailbox and the jobs found through it ("leads") belong to that user, and are scored only for them.

```powershell
cd src/JobHunter.Web
dotnet user-secrets set "JobSources:Adzuna:AppId" "<id>"
dotnet user-secrets set "JobSources:Adzuna:AppKey" "<key>"
dotnet user-secrets set "JobSources:Jooble:ApiKey" "<key>"
```

## Places

Wanted places are matched with a small built-in knowledge of country abbreviations and main cities (Egypt, UAE, Saudi Arabia, Qatar,
Kuwait, Bahrain, Oman, Jordan, UK, USA, Germany): "UAE" fits "United Arab Emirates" and "Dubai"; "Egypt" fits "Cairo, EG". A wanted city
fits itself and country-wide postings, but not a different city ("Dubai" does not fit "Abu Dhabi"). Other places use plain text matching.
The list is in `Jobs/LocationAliases.cs`.

## How a match is scored

Each criterion is scored 0-100 by rules first (skills found in the job text vs the CV, years required vs years of experience,
how the job title and requirements fit the candidate's roles, location and work mode, the degree level asked for vs the CV).
The AI, when configured, may move each criterion by at most `Matching:MaxAiDeviation` points, and it can never add a skill the
CV does not list. The final percentage is always computed in code from the weights; the AI's own opinion of the total is never used.

Each result stores the per-criterion scores, the weights it was made with, `experienceMatch`, `locationMatch`, an education note and a
`recommendation` (`Recommended` from `Matching:RecommendAt`, `Consider` from `Matching:ConsiderAt`, otherwise `Not recommended`;
an excluded keyword always gives `Not recommended`). Results made with an older scoring method are re-scored in place (up to 15 per
user per run), so their ids, and any application that points at them, stay valid.

| Setting | Default | Meaning |
|---|---|---|
| `Matching:Weights:*` | 40 / 25 / 20 / 10 / 5 | Technical / Experience / Responsibilities / Location / Education. Any positive numbers: they are scaled to 100. Invalid values fall back to the defaults. |
| `Matching:MaxAiDeviation` | 25 | Most points the AI may move a criterion (0-50). |
| `Matching:DeterministicShare` | 0.6 | Share of each criterion that comes from the rules (0.3-1.0). |
| `Matching:RecommendAt` / `ConsiderAt` | 80 / 60 | Thresholds for the recommendation. |

## Dashboard, saved and dismissed

- The dashboard shows: total discovered jobs, new jobs (24 h), matching jobs (at or above your lowest active profile threshold),
  strong matches (>= 80%), saved jobs, applications sent / pending approval / failed / interviews, your top 5 matches (source, percentage,
  matched and missing skills, link to the original posting, Save and Dismiss buttons) and recent search activity.
- **Recent search activity** lists only searches run for your own profiles (matched by their criteria); nothing about other users appears.
- **Saved / dismissed** are personal. A dismissed job is hidden from your Jobs list, Matches list and dashboard counts (use the filter
  "Dismissed" to see or restore it); saving a dismissed job restores it, dismissing a saved job unsaves it.
- **Notify me from** sets the minimum match score on all of your search profiles at once (1-100).
- **Automated searches** can be paused and resumed from the dashboard or Settings. While paused, nothing is searched, read from your
  alert mailbox or matched for you.
- Buttons that return you to a page only accept local addresses, so a crafted link cannot send you to another site.

## Searching, throttling and notifications

The worker wakes every 5 minutes, but the same search is not repeated before its interval has passed, so provider quotas are not
spent every cycle. A search is one source plus one set of profile criteria; users with the same criteria share one run.

| Setting (`Discovery:*`) | Default | Meaning |
|---|---|---|
| `DefaultIntervalMinutes` | 60 | Minutes before the same search may run again. |
| `SourceIntervals` | `Greenhouse: 5` | Per-source override (0 = every cycle). Greenhouse is cached and cheap. |
| `FailedRetryMinutes` | 10 | A failed search is retried after this long. |
| `LogRetentionDays` | 30 | Older search logs are deleted. |

- Every search is written to `SearchExecutionLogs` (source, criteria text, result and new-job counts, duration, status, a short error with
  links and keys removed). The `JobSources` row of each source shows its last run, last success and consecutive failures.
- Jobs a user's own search found are linked to that user ("leads") and scored for them even if the title is not an exact fit.
- `Jobs.LastSeenAt` is refreshed (at most hourly) whenever a source lists a job again.
- **Notifications:** when a new match reaches the *minimum match score of the search profile it was scored against*, the user gets one in-app
  notification for that job (never two), at most 10 per run plus a summary. Re-scored old results never notify. The bell in the top bar
  shows the unread count; the Notifications page lists them and opens the match. (Email notifications are not implemented.)
- The matching job runs one at a time (Hangfire lock) and results are unique per user, job and CV, so the same job is never scored
  twice for the same user, even with several workers.

## Reliability of outside calls

Every outgoing HTTP client (AI providers and job sources) goes through one policy: retry with exponential back-off and jitter on
429/5xx/timeouts/network errors, a circuit breaker, per-attempt and total timeouts, and a requests-per-minute budget per provider.
HTTP request URLs are not logged (some providers take keys in the URL), only warnings and errors.

## Switches

- **Per source:** the `JobSources` table has one row per source. Set `IsEnabled = 0` to stop searching that source for everyone
  (for example `UPDATE JobSources SET IsEnabled = 0 WHERE [Key] = 'Jooble'`). `Tavily` starts disabled.
- **Per user:** `AspNetUsers.SearchEnabled = 0` pauses background searching, alert-mailbox reading and matching for that user.
  (A toggle for it in the UI comes with the dashboard changes.)

## Adding things

- **A job source**: implement `IJobSource` (Application) and register it in `Infrastructure/DependencyInjection.cs`.
  A failing source never stops the others.
- **An application channel**: add a value to `ApplicationChannel`, extend `JobApplicationService.EvaluateChannel`.

## Security notes

- Every query for CVs, matches and applications is filtered by the signed-in user's id.
- CV files are stored outside the web root under random names; uploads are checked for extension, MIME type, file header and size (5 MB).
- The Hangfire dashboard (`/hangfire`) is for signed-in users in Development and for the `Admin` role elsewhere (no admin role is created automatically).
- Mailbox app passwords are encrypted with Data Protection, are never shown again or logged, and are deleted when the user disconnects. Mail hosts come from a fixed provider list, so users cannot make the server connect to arbitrary addresses.
- Logs never contain CV text, email bodies, recipients or credentials.
- LinkedIn: no scraping and no stored credentials. A LinkedIn source needs an authorized integration and is not implemented.

## Not implemented

LinkedIn recruitment-post tracking (`RecruitmentPost` table exists), user notifications, and
FluentValidation/AutoMapper (data annotations and manual mapping are used instead).

## Known limits of the alert-email reader

The parser recognizes the job links in alert emails from LinkedIn, Indeed, Bayt and Wuzzuf. It was written and tested against
synthetic examples, not real emails. If a site wraps its links in a tracking redirect, or changes its layout, jobs from that
site will be missed or have a wrong company/location until the parser is adjusted (see `JobAlertParser.cs`, `SourcesTests.cs`).
