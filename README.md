# EAGM API

A C# (ASP.NET Core, .NET 9) Web API for the eAGM system: online annual and extraordinary general meetings, with registration, live voting, proxies, meeting documents and results reports.

It replaces the VB.NET WebForms site (`eagmZim_latestTest`) and works on the **same SQL Server databases**: `EAGM_Zim` and `Kshares`. It uses the same tables, views and stored procedures, so the old site and the API can run side by side while clients move over.

- Every endpoint is protected by a **token** issued at login and stored in the `ApiTokens` table.
- The token also identifies the user. Nobody can vote or register as someone else by changing a number in the request.
- The old **Crystal Reports** are now plain **SQL queries**. The API returns their data as JSON, and the queries can also be run directly in SSMS.

**Documentation**
- [docs/API.md](docs/API.md): full API reference, with requests, responses and error codes
- [docs/IIS-Hosting.md](docs/IIS-Hosting.md): server requirements and step-by-step IIS hosting
- [docs/openapi.json](docs/openapi.json): OpenAPI spec (import into Postman or Swagger tools)

---

## Contents

1. [Requirements](#requirements)
2. [Getting started](#getting-started)
3. [Configuration](#configuration)
4. [Authentication (tokens)](#authentication-tokens)
5. [Using the API: examples](#using-the-api-examples)
6. [Endpoint reference](#endpoint-reference)
7. [Reports (former Crystal Reports)](#reports-former-crystal-reports)
8. [Old pages → new endpoints](#old-pages--new-endpoints)
9. [Deploying to IIS](#deploying-to-iis)
10. [Project structure](#project-structure)
11. [Differences from the old site](#differences-from-the-old-site)
12. [Known issues](#known-issues)

---

## Requirements

- .NET 9 SDK (to build), or the ASP.NET Core 9 Hosting Bundle (to run under IIS)
- SQL Server with the `EAGM_Zim` and `Kshares` databases
- A Windows account with access to both databases. The connection strings use Integrated Security, as the old `web.config` did.

## Getting started

```powershell
git clone https://github.com/mudaztaku/EAGM_API.git
cd EAGM_API
```

1. **Create the token table.** Run [`sql/ApiTokens.sql`](sql/ApiTokens.sql) once against `EAGM_Zim`:

   ```sql
   CREATE TABLE dbo.ApiTokens (
       Id       INT IDENTITY(1,1) PRIMARY KEY,   -- auto-increment
       Username NVARCHAR(500) NOT NULL,          -- UserManageMent.UserId
       Token    NVARCHAR(200) NOT NULL UNIQUE
   );
   ```

   The API does not create this table itself; run the script before first use.

2. **Add your settings.** Copy `src/EAGM.Api/appsettings.Local.example.json` to `src/EAGM.Api/appsettings.Local.json` and fill in the values (see [Configuration](#configuration)). This file is git-ignored, so passwords and keys never reach GitHub.

3. **Run it:**

   ```powershell
   dotnet run --project src/EAGM.Api
   ```

   It listens on http://localhost:5241 (and https://localhost:7295). In Development, open http://localhost:5241/swagger to browse and try every endpoint. Use the **Authorize** button to paste your token.

## Configuration

Where the database connection strings go:

- **On IIS:** in the published **`web.config`**, as `ConnectionStrings__Eagm` and `ConnectionStrings__Kshares` (see [docs/IIS-Hosting.md §6](docs/IIS-Hosting.md#6-configure-settings)). The `web.config` in this repository holds placeholders only. The repository is public, so never commit real values.
- **Local development (`dotnet run`):** in `src/EAGM.Api/appsettings.Local.json`, which git ignores.

Settings are read from `appsettings.json`, then `appsettings.Local.json`, then environment variables (which is what `web.config` sets under IIS). Later sources override earlier ones.

| Setting | Purpose |
|---|---|
| `ConnectionStrings:Eagm` | `EAGM_Zim` database (was `connpath` in the old site's web.config). On IIS: `ConnectionStrings__Eagm` in web.config. |
| `ConnectionStrings:Kshares` | `Kshares` share register database (was `CONKSHARES`). On IIS: `ConnectionStrings__Kshares` in web.config. |
| `App:LoginUrl` | Link to the portal, included in account-approval emails |
| `App:UploadsPath` | Folder for bulk-mail attachments (default: `uploads` next to the app) |
| `Whereby:ApiKey` | Whereby API key used to create meeting rooms |
| `Whereby:BaseUrl` | Whereby API address (default `https://api.whereby.dev/`) |
| `Cors:AllowedOrigins` | Origins of browser front ends allowed to call the API, e.g. `["https://eagm.example.com"]` |
| `Swagger:Enabled` | `true` shows Swagger outside Development |

Example `appsettings.Local.json`:

```json
{
  "ConnectionStrings": {
    "Eagm": "Server=YOUR_SQL_SERVER;Database=EAGM_Zim;Integrated Security=True;TrustServerCertificate=True",
    "Kshares": "Server=YOUR_SQL_SERVER;Database=Kshares;Integrated Security=True;TrustServerCertificate=True"
  },
  "App": { "LoginUrl": "https://your-eagm-site/Login.aspx" },
  "Whereby": { "ApiKey": "your Whereby API key" }
}
```

## Authentication (tokens)

1. **Log in** with `POST /api/auth/login`. The API checks the password and the lock rules from `LoginParameters`, as the old login page did. Several wrong passwords lock the account.
2. On success it creates a random token, **inserts it into `ApiTokens` (Username, Token)** and returns it.
3. **Send the token with every request**, in either header:

   ```
   Authorization: Bearer <token>
   X-Api-Token: <token>
   ```

4. On each request the API looks the token up in `ApiTokens`, joined to `UserManageMent`. That tells it **who the user is and their role**. A missing or unknown token gets `401`. A non-admin calling an admin endpoint gets `403`.

| Situation | Result |
|---|---|
| Unknown user or wrong password | `401`; a wrong password also returns `attemptsRemaining` |
| Account locked (or just locked by this attempt) | `403` "Your Account has been locked" |
| User still has the default password | `403` with `mustChangePassword: true` and no token. Call `change-password` first. |
| `POST /api/auth/logout` | That token is deleted |
| Password changed or reset, or user locked by an admin | All of that user's tokens are deleted |

Tokens do not otherwise expire. A user can be logged in on several devices; each login has its own token.

**Find the user for a token:** `GET /api/auth/me` returns the current token's user. Admins can look up any token with `GET /api/auth/users/by-token?token=...`. In SQL:

```sql
SELECT u.* FROM dbo.ApiTokens t JOIN dbo.UserManageMent u ON u.UserId = t.Username WHERE t.Token = @Token;
```

**Roles** come from `UserManageMent.Role`: `ADMIN`, `SHAREHOLDER`, `NON-SHAREHOLDER`, `BOARDMEMBER`, `PROXY`, `DIRECTOR`. Everything under `/api/admin/*` and `/api/reports/*` requires `ADMIN`.

## Using the API: examples

**Log in**

```bash
curl -X POST http://localhost:5241/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{ "username": "jdoe", "password": "MyPassword1" }'
```

```json
{
  "token": "0f3Jx...",
  "tokenType": "Bearer",
  "user": { "id": 12, "username": "jdoe", "fullName": "John Doe", "role": "SHAREHOLDER", "shareholder": "102345" }
}
```

**Call an endpoint with the token**

```bash
TOKEN=0f3Jx...
curl http://localhost:5241/api/meeting/active -H "Authorization: Bearer $TOKEN"
```

**Register for the active meeting, then vote**

```bash
curl -X POST http://localhost:5241/api/me/registration -H "Authorization: Bearer $TOKEN"

curl http://localhost:5241/api/voting/resolutions -H "Authorization: Bearer $TOKEN"

curl -X POST http://localhost:5241/api/voting/vote \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{ "seq": "3", "vote": "For" }'
```

`vote` is `For`, `Against` or `Abstain` (or 1, 2, 3).

**Log out**

```bash
curl -X POST http://localhost:5241/api/auth/logout -H "Authorization: Bearer $TOKEN"
```

**JavaScript**

```js
const res = await fetch("/api/auth/login", {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ username, password }),
});
const { token } = await res.json();

const meeting = await fetch("/api/meeting/active", {
  headers: { Authorization: `Bearer ${token}` },
}).then(r => r.json());
```

**Errors** come back as JSON: `{ "message": "..." }`, with a suitable status code:

- `400` invalid input
- `401` no or bad token
- `403` not allowed
- `404` not found, or no active meeting
- `409` duplicate or conflict

## Endpoint reference

The full reference, with request bodies, responses and status codes, is in **[docs/API.md](docs/API.md)**. Summary:

| Area | Base path | Who |
|---|---|---|
| Login, logout, sign-up, change password, current user | `/api/auth` | anyone / logged in |
| Active meeting, results, quorum, Zoom/Whereby, notes, documents, live feeds | `/api/meeting` | logged in |
| Register myself (or my holders, as a proxy) | `/api/me/registration` | logged in |
| Voting and proxy voting | `/api/voting` | logged in |
| Reports (former Crystal Reports) | `/api/reports` | admin |
| Sign-ups, attendees, meetings, resolutions, votes, documents, proxies, bulk mail, users | `/api/admin/...` | admin |

## Reports (former Crystal Reports)

Each `.rpt` from the old `Admin` folder is now a SQL file in [`src/EAGM.Api/Sql/Reports`](src/EAGM.Api/Sql/Reports). The SQL was taken from each report's own query and record selection.

**In the API**, each report is an endpoint under `/api/reports` (admin only). It returns every result set by name, for example `{ "meeting": {...}, "rows": [...], "totals": [...] }`. The client does the layout. `GET /api/reports/queries` returns the SQL text of every report.

**In SSMS**, declare the parameters and run the file:

```sql
DECLARE @MeetingId numeric(18,0) = NULL;   -- NULL = active meeting
DECLARE @Holder nvarchar(50) = '102345';   -- ballot / registration slip only
DECLARE @IdNumber nvarchar(50) = NULL;     -- non-holder slip only
-- paste the contents of the .sql file here
```

| Old report | Query file | Endpoint |
|---|---|---|
| full_vote.rpt | `full_vote.sql` | `GET /api/reports/full-vote` |
| no_vote_resolution.rpt | `no_vote.sql` | `GET /api/reports/no-vote` |
| rptBallot.rpt | `ballot.sql` | `GET /api/reports/ballot?holder=` |
| rptRegSlip.rpt | `registration_slip.sql` | `GET /api/reports/registration-slip?holder=` |
| rptRegSlipNon.rpt | `registration_slip_non_holder.sql` | `GET /api/reports/registration-slip/non-holder?idNumber=` |
| rptSumVoteGraph.rpt | `vote_graph.sql` | `GET /api/reports/vote-graph` |
| sum_vote.rpt | `summary_votes.sql` | `GET /api/reports/summary-votes` |
| votingResults.rpt | `voting_results.sql` | `GET /api/reports/voting-results` |
| votingresultsNumber.rpt | `voting_results_numbers.sql` | `GET /api/reports/voting-results/numbers` |
| votingresultsNumberH.rpt | `voting_results_show_of_hands.sql` | `GET /api/reports/voting-results/show-of-hands` |

Every report endpoint also accepts `?meetingId=` to report on a meeting other than the active one.

## Old pages → new endpoints

| Old page | New endpoints |
|---|---|
| Login.aspx, ChangePassword.aspx, SignUp.aspx | `/api/auth/*` |
| Dashboard / live meeting pages | `/api/meeting/*` |
| Voting and proxy voting | `/api/voting/*` |
| Attendee self-registration | `/api/me/registration` |
| Admin/ApproveSignups.aspx | `/api/admin/signups` |
| Admin/AttendeeRegistration.aspx | `/api/admin/attendees` |
| Admin/MeetingSetup.aspx, MeetingSetupAuth.aspx, MainPage.aspx | `/api/admin/meetings`, `/api/admin/system-events` |
| Admin/CaptureMeetingIDs.aspx, CaptureQuorum.aspx, CaptureNotes.aspx, LiveMeeting.aspx | `/api/admin/meetings/...` |
| Admin/CaptureResolutions.aspx, CaptureVotes.aspx | `/api/admin/resolutions`, `/api/admin/votes` |
| Admin/DocumentUploads.aspx | `/api/admin/documents` |
| Admin/ProxyCapturing.aspx, ProxyCapturing_Doc.aspx | `/api/admin/proxies` |
| Admin/SendBulkMail.aspx, SendBulkMailApproval.aspx | `/api/admin/bulk-mail` |
| Admin/UserAdminManagement.aspx | `/api/admin/users` |
| Crystal report viewer pages | `/api/reports/*` |

## Deploying to IIS

See **[docs/IIS-Hosting.md](docs/IIS-Hosting.md)** for the full requirements and steps. In short:

1. Install IIS and the **ASP.NET Core 9.0 Hosting Bundle**.
2. Run `dotnet publish src/EAGM.Api -c Release -o C:\inetpub\EAGM_API_publish`.
3. Create an application pool with **No Managed Code**, running as an account with access to both databases.
4. Create a site on HTTPS pointing at the **publish folder**, never at the source folder.
5. Put the connection strings in the publish folder's **`web.config`** (`ConnectionStrings__Eagm`, `ConnectionStrings__Kshares`).
6. Run `sql/ApiTokens.sql`.

## Project structure

```
EAGM.Api.sln
sql/ApiTokens.sql                 creates the ApiTokens table
docs/                             API reference, IIS hosting guide, OpenAPI spec
src/EAGM.Api/
  Program.cs                      startup: services, token authentication, Swagger
  Controllers/                    auth, meeting, voting, my registration, reports
  Controllers/Admin/              admin endpoints
  Security/                       token service, authentication handler, password hashing, roles
  Services/                       active meeting, login parameters, notifications/audit, Excel reader
  Data/                           SQL connection factory (Dapper)
  Models/                         request/response models
  Sql/Reports/*.sql               report queries (embedded in the build)
  web.config                      IIS settings: connection strings (placeholders), in-process hosting, 100 MB upload limit
  appsettings.json                settings with placeholders
  appsettings.Local.example.json  template for your local settings
```

Data access uses **Dapper** with parameterised SQL. Excel files are read with **ExcelDataReader**. Passwords are SHA1 hex, the same format the old site stored, so existing logins keep working.

## Differences from the old site

- **Admin access.** Admin endpoints require the ADMIN role. The old admin pages only checked that someone was logged in.
- **Change password.** It requires the current password. The default password cannot be used to get a token.
- **SQL.** All SQL is parameterised. The old pages built SQL by joining text.
- **Excel uploads.** They no longer need the Jet/ACE OLEDB drivers.
- **No-vote report.** It now excludes only people who voted in *that* meeting. The old report excluded anyone who had voted in any meeting.
- **Printing.** Server-side printing of slips and ballots was dropped. Use the report endpoints instead.
- **Whereby.** The API key comes from configuration instead of being in the code. The room end date is a request parameter instead of being fixed at 2024.
- **Excel register upload.** Meeting setup from an Excel register no longer uses the `AllUploadsRegister1` staging table. The file is checked against the issued shares and written to `master` in one transaction.

## Known issues

These were carried over from the old system and are worth fixing:

- **Plain-text sign-up passwords.** `SignUps.Password` is stored as plain text, and approval emails it to the user.
- **Bulk mail never reaches approval.** Sending writes to `EAGM_Zim.dbo.BulkEmaill` with `proccessed = 1`, but approval reads `Kshares.dbo.BulkEmaill` where `proccessed IS NULL`, so sent messages never appear for approval. Decide which table and status are correct before relying on bulk mail.
- **Exposed Whereby key.** The old `CaptureMeetingIDs.aspx.vb` contains a Whereby API key in plain text. Replace that key.
- **Plain-text tokens.** Tokens are stored as plain text in `ApiTokens` and do not expire on their own.
