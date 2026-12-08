# eAGM API

An ASP.NET Core (.NET 9) Web API version of the eAGM WebForms site (`eagmZim_latestTest`). It uses the same SQL Server databases (EAGM_Zim and Kshares), tables and stored procedures, so the old site and the API can run side by side.

## Setup

1. Run `sql/ApiTokens.sql` against EAGM_Zim once. It creates the `ApiTokens` table (`Id` identity, `Username`, `Token`). Alternatively, set `ApiTokens:CreateTableIfMissing` to `true` and the API creates it at startup.
2. Copy `src/EAGM.Api/appsettings.Local.example.json` to `appsettings.Local.json` in the same folder and fill in the connection strings, `App:LoginUrl` (used in approval emails) and `Whereby:ApiKey`. This file is git-ignored.
3. `dotnet run --project src/EAGM.Api`. Swagger is at `/swagger` in Development, or when `Swagger:Enabled` is `true`.

The connection strings use Integrated Security, as the old web.config did. The Windows account the API runs under therefore needs access to both databases.

## Tokens

- `POST /api/auth/login` with `{ "username": "...", "password": "..." }` checks the password, the lock counter and the default-password rule as the old login did. It then creates a random token, stores it in `ApiTokens` with the username and returns it.
- Every other endpoint requires the token, sent as `Authorization: Bearer {token}` or `X-Api-Token: {token}`. The exceptions are `login`, `signup`, `password-policy` and `change-password`.
- The API finds the user from the token (`ApiTokens` joined to `UserManageMent`). Endpoints therefore never take a username or shareholder number for "me"; the token decides who is voting or registering. `GET /api/auth/me` returns the user for the current token. `GET /api/auth/users/by-token?token=` (admin) looks up any token.
- A token stops working when:
  - it is deleted by `POST /api/auth/logout`;
  - the user's password is changed or reset (all of the user's tokens are deleted);
  - the user is locked.

  Tokens do not otherwise expire.
- `/api/admin/*` and `/api/reports/*` require the `ADMIN` role.

## Crystal Reports → SQL

Each `.rpt` in the old `Admin` folder is now a query in `src/EAGM.Api/Sql/Reports/`. The queries are taken from the report files' own SQL and record selection. Each one has `@MeetingId` (NULL = the active meeting) and, where needed, `@Holder` / `@IdNumber`. You can run them in SSMS by declaring those variables. The API runs them at `/api/reports/...` and returns every result set as JSON. `GET /api/reports/queries` lists the SQL.

| Old report | Query | Endpoint |
|---|---|---|
| full_vote.rpt | full_vote.sql | `GET /api/reports/full-vote` |
| no_vote_resolution.rpt | no_vote.sql | `GET /api/reports/no-vote` |
| rptBallot.rpt | ballot.sql | `GET /api/reports/ballot?holder=` |
| rptRegSlip.rpt | registration_slip.sql | `GET /api/reports/registration-slip?holder=` |
| rptRegSlipNon.rpt | registration_slip_non_holder.sql | `GET /api/reports/registration-slip/non-holder?idNumber=` |
| rptSumVoteGraph.rpt | vote_graph.sql | `GET /api/reports/vote-graph` |
| sum_vote.rpt | summary_votes.sql | `GET /api/reports/summary-votes` |
| votingResults.rpt | voting_results.sql | `GET /api/reports/voting-results` |
| votingresultsNumber.rpt | voting_results_numbers.sql | `GET /api/reports/voting-results/numbers` |
| votingresultsNumberH.rpt | voting_results_show_of_hands.sql | `GET /api/reports/voting-results/show-of-hands` |

## Old pages → endpoints

| Old page | Endpoints |
|---|---|
| Login.aspx, ChangePassword.aspx, SignUp.aspx | `/api/auth/*` |
| Dashboard / live meeting pages (quorum, results, Zoom/Whereby, notes, documents, live feeds) | `/api/meeting/*` |
| Voting pages, proxy voting | `/api/voting/*` |
| Attendee self-registration | `/api/me/registration` |
| Admin/ApproveSignups.aspx | `/api/admin/signups` |
| Admin/AttendeeRegistration.aspx | `/api/admin/attendees` |
| Admin/MeetingSetup.aspx, MeetingSetupAuth.aspx, MainPage.aspx | `/api/admin/meetings`, `/api/admin/system-events` |
| Admin/CaptureMeetingIDs.aspx, CaptureQuorum.aspx, CaptureNotes.aspx, LiveMeeting.aspx | `/api/admin/meetings/{id}/zoom`, `/whereby`, `/quorum`, `/api/admin/meetings/notes` |
| Admin/CaptureResolutions.aspx, CaptureVotes.aspx | `/api/admin/resolutions`, `/api/admin/votes` |
| Admin/DocumentUploads.aspx | `/api/admin/documents` |
| Admin/ProxyCapturing.aspx, ProxyCapturing_Doc.aspx | `/api/admin/proxies` |
| Admin/SendBulkMail.aspx, SendBulkMailApproval.aspx | `/api/admin/bulk-mail` |
| Admin/UserAdminManagement.aspx | `/api/admin/users` |
| Crystal report viewer pages | `/api/reports/*` |

## Differences from the old site

- **Admin access.** Admin endpoints check for the ADMIN role. The old admin pages only checked that someone was logged in.
- **Change password.** It now requires the current password. A login with the default password returns 403 `mustChangePassword` instead of a token.
- **SQL.** All SQL is parameterised. The old pages built SQL by concatenating text.
- **Excel uploads.** These are read with ExcelDataReader, so the Jet/ACE OLEDB drivers are no longer needed.
- **Printing.** Server-side printing of registration slips and ballots was dropped. Use the report endpoints instead.
- **No-vote report.** It now excludes only people who voted in *that* meeting. The old report excluded anyone who had voted in any meeting.
- **Whereby.** The API key comes from configuration; it was hard-coded in CaptureMeetingIDs.aspx.vb. The room end date is now a request parameter; it was fixed at 2024.
- **Excel register upload.** Meeting setup from an Excel register no longer uses the `AllUploadsRegister1` staging table. The file is checked against the issued shares and written to `master` in one transaction.

## Known issues carried over (worth fixing in the database or the process)

- `SignUps.Password` is stored in plain text. On approval it is emailed to the user, as before.
- Bulk mail is written to `EAGM_Zim.dbo.BulkEmaill` with `proccessed = 1`, but approval reads `Kshares.dbo.BulkEmaill` where `proccessed IS NULL`. Messages sent from the API (or the old page) therefore never show up for approval. This mirrors the old pages; decide which table and status are right before relying on it.
- Tokens are stored in plain text in `ApiTokens`, as requested, and only stop working as described in "Tokens" above.
