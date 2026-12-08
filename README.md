# EAGM API

A C# (ASP.NET Core, .NET 9) Web API for the eAGM system: online annual and extraordinary general meetings, with registration, live voting, proxies, meeting documents and results reports.

It replaces the VB.NET WebForms site (`eagmZim_latestTest`) and works on the **same SQL Server databases**: `EAGM_Zim` and `Kshares`. It uses the same tables, views and stored procedures, so the old site and the API can run side by side while clients move over.

- Every endpoint is protected by a **token** issued at login and stored in the `ApiTokens` table.
- The token also identifies the user. Nobody can vote or register as someone else by changing a number in the request.
- The old **Crystal Reports** are now plain **SQL queries**. The API returns their data as JSON, and the queries can also be run directly in SSMS.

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

   Alternatively, set `ApiTokens:CreateTableIfMissing` to `true` and the API creates the table when it starts.

2. **Add your settings.** Copy `src/EAGM.Api/appsettings.Local.example.json` to `src/EAGM.Api/appsettings.Local.json` and fill in the values (see [Configuration](#configuration)). This file is git-ignored, so passwords and keys never reach GitHub.

3. **Run it:**

   ```powershell
   dotnet run --project src/EAGM.Api
   ```

   It listens on http://localhost:5241 (and https://localhost:7295). In Development, open http://localhost:5241/swagger to browse and try every endpoint. Use the **Authorize** button to paste your token.

## Configuration

Settings are read from `appsettings.json`, then `appsettings.Local.json`, then environment variables (for example `ConnectionStrings__Eagm`). Later sources override earlier ones.

| Setting | Purpose |
|---|---|
| `ConnectionStrings:Eagm` | `EAGM_Zim` database (was `connpath` in web.config) |
| `ConnectionStrings:Kshares` | `Kshares` share register database (was `CONKSHARES`) |
| `App:LoginUrl` | Link to the portal, included in account-approval emails |
| `App:UploadsPath` | Folder for bulk-mail attachments (default: `uploads` next to the app) |
| `Whereby:ApiKey` | Whereby API key used to create meeting rooms |
| `Whereby:BaseUrl` | Whereby API address (default `https://api.whereby.dev/`) |
| `ApiTokens:CreateTableIfMissing` | `true` creates `ApiTokens` at startup if it does not exist |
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

"Active meeting" means the `all_agms` row with `locked = 0`. Full request and response schemas are in Swagger.

### Auth: `/api/auth`

| Method | Path | Token | Body / query | Description |
|---|---|---|---|---|
| POST | `/login` | no | `{ username, password }` | Log in and get a token |
| GET | `/me` | yes | | Current user |
| POST | `/logout` | yes | | Delete the current token |
| GET | `/password-policy` | no | | Password rules text |
| POST | `/change-password` | no | `{ username, oldPassword, newPassword, confirmPassword }` | Change password (deletes the user's tokens) |
| POST | `/signup` | no | `{ userType, preferredUsername, password, confirmPassword, idNumber, email, mobileNumber?, shareholderNumber?, fullNames?, company?, location? }` | Request an account; an admin approves it |
| GET | `/users/by-token?token=` | admin | | Find the user a token belongs to |

`userType` is `Shareholder`, `Non-Shareholder` or `Proxy`. Shareholders give `shareholderNumber`; the others give `fullNames` and `company`.

### Meeting: `/api/meeting` (any logged-in user)

| Method | Path | Description |
|---|---|---|
| GET | `/active` | Active meeting details |
| GET | `/registration-stats` | Registered holders, shares and percentages |
| GET | `/results` | Live voting results per resolution |
| GET | `/quorum` | Quorum status |
| GET | `/zoom` | Zoom meeting ID, password and URL |
| GET | `/join-details` | Join details for the active meeting |
| GET | `/whereby` | Whereby room link for the user's role |
| GET | `/notes` | Meeting notes |
| GET | `/documents` | Meeting documents (list) |
| GET | `/documents/{id}` | Download a document |
| GET | `/live-feeds` | Live feed messages |
| POST | `/live-feeds` | Post a live feed message `{ feed }` (admin) |

### My registration: `/api/me/registration`

| Method | Path | Description |
|---|---|---|
| GET | `/` | Am I registered for the active meeting (and, for proxies, my holders) |
| POST | `/` | Register me. For a proxy, this registers all the shareholders it represents. |

### Voting: `/api/voting`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/resolutions` | | Resolutions open to me, with my vote |
| POST | `/vote` | `{ seq, vote }` | Vote as myself (the shareholder comes from the token) |
| GET | `/proxy/resolutions/{seq}/holders` | | Proxy: holders I represent for a resolution |
| POST | `/proxy/vote` | `{ seq, tid, vote }` | Proxy: vote for one of my holders |
| POST | `/proxy/vote-all` | `{ seq, vote }` | Proxy: same vote for all my holders |
| POST | `/resolutions/{seq}/toggle` | | Admin: open or close voting on a resolution |

### Admin: sign-ups, `/api/admin/signups`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/` | | Pending sign-ups |
| GET | `/{id}/matches` | | Register entries matching the member number |
| POST | `/{id}/select-holder` | `{ shareholder, names }` | Pick the right holder when several match |
| POST | `/{id}/approve` | `{ comment? }` | Create the login and email the user |
| POST | `/{id}/reject` | `{ comment }` | Reject (a comment is required) and email the user |

### Admin: attendees, `/api/admin/attendees`

| Method | Path | Body / query | Description |
|---|---|---|---|
| GET | `/?search=&type=` | | Search the register (`type` = Shareholder or Proxy) |
| POST | `/register` | `{ shareholders: [..], repType }` | Register holders at the venue |
| POST | `/{holder}/unregister` | | Cancel a registration |
| GET / PUT | `/{holder}/proxy-name` | `{ proxyName }` | Read or set the proxy name |
| GET / POST | `/non-holders` | `{ name, idNumber, company?, email?, tel? }` | List or add non-shareholders |
| PUT / DELETE | `/non-holders/{idNumber}` | `{ name, idNumber, company? }` | Edit or remove a non-shareholder |

### Admin: meetings, `/api/admin/meetings`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/` | | All meetings |
| POST | `/{id}/activate` | | Make a meeting the active one |
| GET | `/register-companies` | | Companies on the Kshares register |
| GET | `/register-companies/{company}` | | Company name and issued shares |
| POST | `/from-register` | `{ company, meetingType, date, meetingTime }` | Create a meeting and copy holders from Kshares |
| POST | `/from-upload` | form: `company, fullName, issuedShares, meetingType, date, meetingTime, file` | Create a meeting from an Excel register |
| GET / POST | `/zoom`, `/{id}/zoom` | `{ zoomId, password, apiKey, apiSecret, url }` | Zoom details |
| POST | `/{id}/whereby` | `{ endDate? }` | Create a Whereby room |
| GET / POST | `/quorum`, `/{id}/quorum` | `{ quorum }` (percent) | Quorum |
| GET / POST | `/notes` | `{ notes }` | Meeting notes |
| PUT | `/notes/{noteId}` | `{ notes }` | Edit a note |
| GET | `/api/admin/system-events` | | Upcoming system events |

`meetingType` is `AGM`, `EGM`, `CreditorMeeting` or `ShareholderMeeting`. The Excel register has no header row; its columns are holder number, name, shares, email and ID/registration number. The shares must add up to `issuedShares`.

### Admin: resolutions and vote capture, `/api/admin`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/resolutions?search=` | | Resolutions of the active meeting |
| GET | `/resolutions/{no}` | | One resolution |
| POST | `/resolutions` | `{ resolutionNo, description, descriptionSwahili? }` | Add (the number must be numeric and unique) |
| PUT | `/resolutions/{no}` | `{ description, descriptionSwahili? }` | Edit |
| DELETE | `/resolutions/{no}` | | Delete |
| GET | `/votes/attendees?search=` | | Registered attendees |
| GET | `/votes/attendees/{holder}/open-resolutions` | | Resolutions the attendee has not voted on |
| POST | `/votes` | `{ shareholder, resolutionNo, vote }` | Capture a vote (e.g. from a paper ballot) |

### Admin: documents, `/api/admin/documents`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/` | | All documents |
| GET | `/companies` | | Companies to attach documents to |
| GET | `/{id}` | | Download |
| POST | `/` | form: `description, company, file` | Upload (jpg, jpeg, png, gif, doc, docx, xls, xlsx, pdf) |
| DELETE | `/{id}` | | Delete |

### Admin: proxies, `/api/admin/proxies`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/users?search=` | | Proxy logins |
| GET | `/holders?search=` | | Holders in the active meeting |
| GET / POST / DELETE | `/list` | `{ shareholders: [..] }` | Your working list of holders to assign |
| DELETE | `/list/{id}` | | Remove one holder from the list |
| POST | `/list/save` | `{ proxyUserId }` | Assign every holder on the list to the proxy |
| DELETE | `/holders/{shareholder}` | | Remove the proxy from a holder |
| POST | `/upload` | form: `file` | Bulk upload from Excel |

The bulk upload file has a header row and the columns `ProxyId, ProxyName, Holder, Category, Mobile, Email`. `Category` is `SHAREHOLDER PROXY`, `NON-SHAREHOLDER PROXY` or `GUEST`.

### Admin: bulk mail, `/api/admin/bulk-mail`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/companies` | | Companies to mail |
| POST | `/batches` | | New batch reference |
| GET / POST | `/batches/{ref}/attachments` | form: `file` | Attachments for a batch |
| GET | `/attachments/{id}` | | Download an attachment |
| POST | `/` | form: `subject, body, batchRef, company?, file?` | Queue mail to a company's holders or an Excel list |
| GET | `/pending` | | Subjects awaiting approval |
| GET | `/pending/message?subject=` | | View a pending message |
| POST | `/pending/approve`, `/pending/reject` | `{ subject }` | Approve or reject (not your own) |

### Admin: users, `/api/admin/users`

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/roles` | | Available roles |
| GET | `/registers` | | Registers a board member can be given |
| GET | `/?search=` | | Search users |
| GET | `/{username}` | | User details and register permissions |
| POST | `/` | `{ username, fullName, role, email?, nationalId?, locked?, registers? }` | Create; the default password is emailed to the user |
| PUT | `/{username}` | `{ fullName, role?, email?, nationalId?, locked?, renewPassword?, registers? }` | Update, lock or reset the password |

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

1. Install the **ASP.NET Core 9 Hosting Bundle** on the server.
2. Publish:

   ```powershell
   dotnet publish src/EAGM.Api -c Release -o C:\inetpub\EAGM_API_publish
   ```

3. In IIS, create a site or application pointing at the **publish folder** (not the source folder). Use an application pool with **No Managed Code**. Run the pool as an account that has access to both databases.
4. Put the connection strings and keys in the publish folder's `appsettings.json` or in environment variables. `appsettings.Local.json` is deliberately not published.
5. Run `sql/ApiTokens.sql` against the database if you have not already.

Do not point IIS at the source folder. IIS can serve `.json` files, which would expose the settings.

## Project structure

```
EAGM.Api.sln
sql/ApiTokens.sql                 creates the ApiTokens table
src/EAGM.Api/
  Program.cs                      startup: services, token authentication, Swagger
  Controllers/                    auth, meeting, voting, my registration, reports
  Controllers/Admin/              admin endpoints
  Security/                       token service, authentication handler, password hashing, roles
  Services/                       active meeting, login parameters, notifications/audit, Excel reader
  Data/                           SQL connection factory (Dapper)
  Models/                         request/response models
  Sql/Reports/*.sql               report queries (embedded in the build)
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
