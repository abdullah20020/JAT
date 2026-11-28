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
| `Llm:ApiKey` / `Llm:Model` | AI provider (Anthropic Messages API). Without a key CV parsing is unavailable, matching uses rules only, and drafts use a template. |
| `Smtp:*` | `Host`, `Port`, `Security` (`StartTls`/`SslOnConnect`/`None`), `User`, `Password`, `FromAddress`, `FromName`. Required to send applications. |
| `JobSources:Greenhouse:Boards` | Greenhouse board tokens to watch (the part after `boards.greenhouse.io/`). |
| `JobSources:Adzuna:*` | `AppId`, `AppKey` (free key at developer.adzuna.com) and `Countries` (e.g. `["gb","us","de"]`). See "Job sources". |
| `JobSources:LinkedInAlerts:*` | `Enabled`, `Host`, `Port`, `User`, `Password` (app password), `Folder`, `LookbackDays`. See "Job sources". |
| `BackgroundJobs:Enabled` / `DiscoveryCron` / `WorkerCount` | Hangfire worker. Default: every 5 minutes, UTC. `Enabled=false` runs the web UI only. |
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
2. **Matching** (`MatchingJob`, after discovery): weighted score - skills 35, experience 20, requirements 20, title 15,
   location/work mode 10. Deterministic rules first; the AI may adjust each criterion by at most 25 points and cannot add
   skills the CV does not list. Results are stored once per user, job and CV.
3. **Applications** (`ApplicationPrepJob`): for matches at or above the profile's minimum score, a draft is created.
   - Email: only when an address is explicitly written in the posting. Waits for **your approval** unless you enabled
     automatic sending in **Settings** (email only, max 10 per day).
   - Career site / LinkedIn: JobHunter never submits. It prepares a cover letter and sends you to the official page.
   - Sending runs in `SendApplicationJob` with an atomic claim and no automatic retries, so an email is never sent twice.

## Job sources

| Source | How it works | Setup |
|---|---|---|
| Greenhouse | Public job-board API of the companies you list. | Add board tokens to `JobSources:Greenhouse:Boards`. |
| Adzuna | Adzuna's official search API, cached for 1 hour. Adzuna covers only: AT, AU, BE, BR, CA, CH, DE, ES, FR, GB, IN, IT, MX, NL, NZ, PL, SG, US, ZA. It does **not** cover Egypt or the Gulf. | Free key, then `user-secrets` for `AppId`/`AppKey`, and set `Countries`. |
| LinkedIn job alerts | You create Job Alerts on LinkedIn; JobHunter reads the alert emails from your mailbox over IMAP, **read-only**, and only from `linkedin.com` senders. Gives title, company, location and the official link (no full description). | App password for your mailbox, then `Enabled=true`. |
| Add a job (page) | Paste the details of a job you found yourself. Nothing is fetched from the link. | None. **Discovered Jobs -> Add a job**. |

LinkedIn itself is never scraped and no LinkedIn credentials are stored. LinkedIn applications are always completed by you on linkedin.com.
Jobs are shared by everyone using the same installation, and the IMAP mailbox is configured once for the whole installation.

```powershell
cd src/JobHunter.Web
dotnet user-secrets set "JobSources:Adzuna:AppId" "<id>"
dotnet user-secrets set "JobSources:Adzuna:AppKey" "<key>"
dotnet user-secrets set "JobSources:LinkedInAlerts:User" "<mailbox>"
dotnet user-secrets set "JobSources:LinkedInAlerts:Password" "<app password>"
dotnet user-secrets set "JobSources:LinkedInAlerts:Enabled" "true"
```

## Adding things

- **A job source**: implement `IJobSource` (Application) and register it in `Infrastructure/DependencyInjection.cs`.
  A failing source never stops the others.
- **An application channel**: add a value to `ApplicationChannel`, extend `JobApplicationService.EvaluateChannel`.

## Security notes

- Every query for CVs, matches and applications is filtered by the signed-in user's id.
- CV files are stored outside the web root under random names; uploads are checked for extension, MIME type, file header and size (5 MB).
- The Hangfire dashboard (`/hangfire`) is for signed-in users in Development and for the `Admin` role elsewhere (no admin role is created automatically).
- Logs never contain CV text, email bodies, recipients or credentials.
- LinkedIn: no scraping and no stored credentials. A LinkedIn source needs an authorized integration and is not implemented.

## Not implemented

LinkedIn recruitment-post tracking (`RecruitmentPost` table exists), user notifications, and
FluentValidation/AutoMapper (data annotations and manual mapping are used instead).
