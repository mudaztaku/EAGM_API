# EAGM API reference

This reference is for developers building a website, mobile app or integration on the EAGM API.

- **Base URL:** wherever the API is hosted, for example `https://your-server` or `https://your-server/eagm-api`. All paths below start with `/api`.
- **Format:** JSON in and out (UTF-8). File uploads use `multipart/form-data`. Downloads return the file.
- **Machine-readable spec:** [`openapi.json`](openapi.json) (OpenAPI 3). Import it into Postman (**Import → File**) or any OpenAPI tool. When `Swagger:Enabled` is on, the live interactive version is at `/swagger`.

---

## Contents

1. [Authentication](#1-authentication)
2. [Conventions](#2-conventions)
3. [Auth](#3-auth--apiauth)
4. [Meeting](#4-meeting--apimeeting)
5. [My registration](#5-my-registration--apimeregistration)
6. [Voting](#6-voting--apivoting)
7. [Reports](#7-reports--apireports-admin)
8. [Admin endpoints](#8-admin-endpoints--apiadmin)

---

## 1. Authentication

1. Call `POST /api/auth/login` with a username and password.
2. The API creates a token, saves it in the `ApiTokens` table (`Id`, `Username`, `Token`) and returns it.
3. Send the token on **every** other request:

   ```
   Authorization: Bearer <token>
   ```

   or

   ```
   X-Api-Token: <token>
   ```

4. The API identifies the user from the token. It never trusts a username or shareholder number in the request for "who am I", so voting and registration always act for the token's owner.

The following endpoints need **no** token: `POST /api/auth/login`, `POST /api/auth/signup`, `POST /api/auth/change-password` and `GET /api/auth/password-policy`.

**Admin only:** everything under `/api/admin/*` and `/api/reports/*`, plus these:
- `GET /api/auth/users/by-token`
- `POST /api/meeting/live-feeds`
- `POST /api/voting/resolutions/{seq}/toggle`

**Token lifetime.** A token is valid until one of these happens:
- logout;
- the user's password is changed or reset;
- an admin locks the user.

Several tokens per user are allowed, one per login.

## 2. Conventions

### Status codes

| Code | Meaning |
|---|---|
| 200 | OK |
| 400 | Invalid input (missing field, wrong format, rule broken) |
| 401 | No token, unknown token, or wrong login |
| 403 | Logged in but not allowed (not admin, account locked, must change password) |
| 404 | Not found, **or there is no active meeting** |
| 409 | Duplicate or conflict (already exists, already voted, already registered) |
| 500 | Server error |

### Error body

```json
{ "message": "Resolution has already been added" }
```

Validation errors (400) use the standard ASP.NET format:

```json
{ "title": "One or more validation errors occurred.", "status": 400, "errors": { "Password": ["The Password field is required."] } }
```

### Other conventions

- **Active meeting:** the `all_agms` row with `locked = 0`. Most endpoints work on it and return `404` if there is none.
- **Vote values:** `"For"`, `"Against"`, `"Abstain"` (or `1`, `2`, `3`).
- **Data shapes:** list endpoints return rows with the database's column names, for example `shareholder`, `surname`, `ResNum`. Exact fields are in `openapi.json` or Swagger.

---

## 3. Auth: `/api/auth`

### POST `/api/auth/login` (no token)

Request:

```json
{ "username": "jdoe", "password": "MyPassword1" }
```

200:

```json
{
  "token": "0f3Jx8w...",
  "tokenType": "Bearer",
  "user": {
    "id": 12, "username": "jdoe", "fullName": "John Doe", "role": "SHAREHOLDER",
    "email": "jdoe@example.com", "mobile": "0771234567", "shareholder": "102345",
    "nationalId": "63-123456A78", "department": null
  }
}
```

Failures:

| Status | Body | When |
|---|---|---|
| 401 | `{ "message": "Invalid password", "attemptsRemaining": 2 }` | Wrong password |
| 401 | `{ "message": "..." }` | Unknown user, or sign-up not yet approved |
| 403 | `{ "message": "Your Account has been locked, ..." }` | Too many wrong passwords |
| 403 | `{ "message": "Please renew your password", "mustChangePassword": true }` | Still on the default password; call change-password |

### GET `/api/auth/me`

Returns the `user` object (as in login) for the current token.

### POST `/api/auth/logout`

Deletes the current token. Returns 200 `{ "message": "..." }`.

### GET `/api/auth/password-policy` (no token)

Returns the password rules text from `LoginParameters`.

### POST `/api/auth/change-password` (no token)

```json
{ "username": "jdoe", "oldPassword": "password1234", "newPassword": "NewPass#2026", "confirmPassword": "NewPass#2026" }
```

The new password:
- must be within the minimum and maximum length from `LoginParameters`;
- must not be the default password.

Changing it deletes all of the user's tokens.

### POST `/api/auth/signup` (no token)

```json
{
  "userType": "Shareholder",
  "preferredUsername": "jdoe",
  "password": "MyPassword1",
  "confirmPassword": "MyPassword1",
  "idNumber": "63-123456A78",
  "email": "jdoe@example.com",
  "mobileNumber": "0771234567",
  "shareholderNumber": "102345",
  "fullNames": null,
  "company": null,
  "location": "Harare"
}
```

- `userType` is `Shareholder`, `Non-Shareholder` or `Proxy`.
- Shareholders give `shareholderNumber`; the others give `fullNames` and `company`.
- The account works after an admin approves it (`/api/admin/signups`).

### GET `/api/auth/users/by-token?token=...` (admin)

Returns the user that owns a token, or 404.

---

## 4. Meeting: `/api/meeting`

All of these are for any logged-in user.

| Endpoint | Returns |
|---|---|
| `GET /active` | Active meeting: id, company, full name, AGM number, date, type, time, issued shares, title |
| `GET /registration-stats` | Registered holders, shares and percentages |
| `GET /results` | Live For/Against/Abstain totals per resolution |
| `GET /quorum` | Quorum status (`udf_CurrentGetQuorum`) |
| `GET /zoom` | Zoom meeting ID, password and URL (no API keys) |
| `GET /join-details` | `{ user, zoom, meetingRoles }` for the join screen |
| `GET /whereby` | Whereby room link for the user's role (host / viewer / participant) |
| `GET /notes` | Meeting notes, newest first |
| `GET /documents` | Documents for the active meeting's company (no file content) |
| `GET /documents/{id}` | Downloads the document file |
| `GET /live-feeds` | Live feed messages for the active meeting |
| `POST /live-feeds` (admin) | Body `{ "feed": "Voting on resolution 3 is now open" }`. Returns `{ "myFeedStatus": "..." }`. |

---

## 5. My registration: `/api/me/registration`

### GET `/api/me/registration`

Shows whether the caller is registered for the active meeting:

```json
{ "role": "SHAREHOLDER", "onRegister": true, "registered": false, "meeting": { ... }, "rows": [ ... ] }
```

For a proxy, `rows` lists every shareholder it represents.

### POST `/api/me/registration`

Registers the caller. No body is needed.

| Role | What happens |
|---|---|
| SHAREHOLDER | Registers the linked holder. `404` if not on the active meeting's register; `409` if a proxy name is set on the holding (the proxy attends instead). |
| NON-SHAREHOLDER, BOARDMEMBER | Registers the caller as an attendee. Board members must have permission for the company's register (`403` otherwise). |
| PROXY | Registers every holder it represents. `409` if any of them has no proxy name. |

---

## 6. Voting: `/api/voting`

### GET `/api/voting/resolutions`

Resolutions of the active meeting with the caller's current vote:

```json
[
  { "ResolutionNo": "1", "Description": "To receive the financial statements...", "Seq": 1,
    "ResStatus": "De-Activate", "IsVotingActive": true, "IsElection": false, "MyVote": 0 }
]
```

- `MyVote` is `0` when the caller has not voted, otherwise 1 For, 2 Against, 3 Abstain.
- Admins see every resolution. Other users see only resolutions open for voting (`IsVotingActive`).
- For a shareholder, resolutions with a shareholding range (`VotingCriteria = 'RANGE'`) appear only if the holding is within the range.

### POST `/api/voting/vote`

Votes as the token's shareholder:

```json
{ "seq": "1", "vote": "For" }
```

200 returns `{ "voteStatus": "..." }`, the message from `udf_SendVote`.

### Proxy voting

| Endpoint | Body | Description |
|---|---|---|
| `GET /proxy/resolutions/{seq}/holders` | | Holders this proxy represents, with their vote on that resolution (`tid` identifies each one) |
| `POST /proxy/vote` | `{ "seq": "1", "tid": "5531", "vote": "Against" }` | Vote for one holder. The `tid` must belong to this proxy. |
| `POST /proxy/vote-all` | `{ "seq": "1", "vote": "For" }` | Same vote for every holder this proxy represents |

All three return `{ "voteStatus": "..." }` where applicable.

### POST `/api/voting/resolutions/{seq}/toggle` (admin)

Opens or closes voting on a resolution. Returns the new state.

---

## 7. Reports: `/api/reports` (admin)

These replace the Crystal Reports. Each returns named result sets; the client does the layout.

| Endpoint | Result sets | Replaces |
|---|---|---|
| `GET /full-vote` | `meeting`, `rows`, `totals` | full_vote.rpt |
| `GET /no-vote` | `meeting`, `rows`, `totals` | no_vote_resolution.rpt |
| `GET /ballot?holder=` | `attendee`, `resolutions` | rptBallot.rpt |
| `GET /registration-slip?holder=` | `meeting`, `attendee`, `resolutions` | rptRegSlip.rpt |
| `GET /registration-slip/non-holder?idNumber=` | `meeting`, `attendee` | rptRegSlipNon.rpt |
| `GET /vote-graph` | `meeting`, `rows`, `chart` | rptSumVoteGraph.rpt |
| `GET /summary-votes` | `meeting`, `rows`, `summary` | sum_vote.rpt |
| `GET /voting-results` | `meeting`, `results` | votingResults.rpt |
| `GET /voting-results/numbers` | `meeting`, `results` | votingresultsNumber.rpt |
| `GET /voting-results/show-of-hands` | `meeting`, `results` | votingresultsNumberH.rpt |
| `GET /queries` | `{ name: sql }` | The SQL of every report, to run in SSMS |

- All of these accept `?meetingId=` (an `all_agms.id`); the default is the active meeting.
- `meeting` and `attendee` are single objects; the other sets are arrays.

Example:

```json
{ "report": "voting_results", "meeting": { "id": 7, "company": "ABC", ... }, "results": [ { "ResNum": "1", ... } ] }
```

---

## 8. Admin endpoints: `/api/admin`

All require an ADMIN token.

### Sign-ups: `/api/admin/signups`

| Endpoint | Body | Description |
|---|---|---|
| `GET /` | | Pending sign-ups |
| `GET /{id}/matches` | | Register entries matching the sign-up's member number |
| `POST /{id}/select-holder` | `{ "shareholder": "102345", "names": "JOHN DOE" }` | Choose the holder when several match |
| `POST /{id}/approve` | `{ "comment": "ok" }` | Creates the login and emails the user. `409` with `matches` if several holders match and none was chosen. |
| `POST /{id}/reject` | `{ "comment": "ID does not match" }` | A comment is required. Emails the user. |

### Attendees (venue registration): `/api/admin/attendees`

| Endpoint | Body | Description |
|---|---|---|
| `GET /?search=doe&type=Shareholder` | | Search the register (`type`: Shareholder or Proxy) |
| `POST /register` | `{ "shareholders": ["102345","102346"], "repType": "Shareholder" }` | Registers each holder. The result for each one includes a `slip` report link. |
| `POST /{holder}/unregister` | | Cancels a registration |
| `GET /{holder}/proxy-name` | | Current proxy name |
| `PUT /{holder}/proxy-name` | `{ "proxyName": "Jane Smith" }` | Sets the proxy name |
| `GET /non-holders` | | Non-shareholders registered |
| `POST /non-holders` | `{ "name": "Jane Smith", "idNumber": "63-1A", "company": "Auditors", "email": "", "tel": "" }` | Adds one. `409` if the ID number is already captured. |
| `PUT /non-holders/{idNumber}` | `{ "name": "...", "idNumber": "...", "company": "..." }` | Edit |
| `DELETE /non-holders/{idNumber}` | | Remove |

### Meetings: `/api/admin/meetings`

| Endpoint | Body | Description |
|---|---|---|
| `GET /` | | All meetings, active first |
| `POST /{id}/activate` | | Makes this the active meeting |
| `GET /register-companies` | | Companies on the Kshares register |
| `GET /register-companies/{company}` | | Full name and issued shares |
| `POST /from-register` | `{ "company": "ABC", "meetingType": "AGM", "date": "2027-03-30", "meetingTime": "10:00 AM" }` | Creates an inactive meeting and copies holders from Kshares |
| `POST /from-upload` | form: `company`, `fullName`, `issuedShares`, `meetingType`, `date`, `meetingTime`, `file` | Creates a meeting from an Excel register |
| `GET /zoom` | | Captured Zoom details |
| `POST /{id}/zoom` | `{ "zoomId": "...", "password": "...", "apiKey": "...", "apiSecret": "...", "url": "https://zoom.us/j/..." }` | Saves Zoom details |
| `POST /{id}/whereby` | `{ "endDate": "2027-03-31T00:00:00Z" }` (optional) | Creates a Whereby room (needs `Whereby:ApiKey`) |
| `GET /quorum` | | Quorum history |
| `POST /{id}/quorum` | `{ "quorum": 51 }` | Quorum, as a percentage of issued shares (0–100) |
| `GET /notes` | | Notes for the active meeting |
| `POST /notes` | `{ "notes": "..." }` | Adds a note |
| `PUT /notes/{noteId}` | `{ "notes": "..." }` | Edits a note |
| `GET /api/admin/system-events` | | Upcoming system events |

- `meetingType` is `AGM`, `EGM`, `CreditorMeeting` or `ShareholderMeeting`.
- The Excel register has no header row. Its columns are holder no., name, shares, email and ID/registration no.
- The shares must add up to `issuedShares`.

### Resolutions and vote capture: `/api/admin`

| Endpoint | Body | Description |
|---|---|---|
| `GET /resolutions?search=` | | Resolutions of the active meeting |
| `GET /resolutions/{no}` | | One resolution |
| `POST /resolutions` | `{ "resolutionNo": "4", "description": "...", "descriptionSwahili": "..." }` | The number must be numeric. `409` if it already exists. |
| `PUT /resolutions/{no}` | `{ "description": "...", "descriptionSwahili": "..." }` | Edit |
| `DELETE /resolutions/{no}` | | Delete |
| `GET /votes/attendees?search=` | | Registered attendees |
| `GET /votes/attendees/{holder}/open-resolutions` | | Resolutions the attendee has not voted on |
| `POST /votes` | `{ "shareholder": "102345", "resolutionNo": "1", "vote": "For" }` | Captures a vote, e.g. from a paper ballot. `409` if the attendee already voted. |

### Documents: `/api/admin/documents`

| Endpoint | Body | Description |
|---|---|---|
| `GET /` | | All documents |
| `GET /companies` | | Companies for the upload |
| `GET /{id}` | | Download |
| `POST /` | form: `description`, `company`, `file` | Upload. Allowed types: jpg, jpeg, png, gif, doc, docx, xls, xlsx, pdf. |
| `DELETE /{id}` | | Delete |

### Proxies: `/api/admin/proxies`

| Endpoint | Body | Description |
|---|---|---|
| `GET /users?search=` | | Proxy logins (role PROXY) |
| `GET /holders?search=` | | Holders in the active meeting |
| `GET /list` | | Your working list of holders |
| `POST /list` | `{ "shareholders": ["102345"] }` | Adds holders to the list |
| `DELETE /list/{id}` | | Removes one holder from the list |
| `DELETE /list` | | Clears the list |
| `POST /list/save` | `{ "proxyUserId": "proxy01" }` | Assigns every holder on the list to the proxy |
| `DELETE /holders/{shareholder}` | | Removes the proxy from a holder |
| `POST /upload` | form: `file` | Bulk upload. Returns counts and per-row errors. |

The bulk upload file has a header row and the columns `ProxyId, ProxyName, Holder, Category, Mobile, Email`. `Category` is one of:
- `SHAREHOLDER PROXY`
- `NON-SHAREHOLDER PROXY`
- `GUEST`

The same file name cannot be uploaded twice.

### Bulk mail: `/api/admin/bulk-mail`

| Endpoint | Body | Description |
|---|---|---|
| `GET /companies` | | Companies to mail |
| `POST /batches` | | Returns `{ "batchRef": "..." }` |
| `GET /batches/{ref}/attachments` | | Attachments in a batch |
| `POST /batches/{ref}/attachments` | form: `file` | Adds an attachment |
| `GET /attachments/{id}` | | Downloads an attachment |
| `POST /` | form: `subject`, `body`, `batchRef`, and `company` **or** `file` | Queues mail to a company's holders or to an Excel list (column A holder, column B email; the first row is skipped) |
| `GET /pending` | | Subjects awaiting approval |
| `GET /pending/message?subject=` | | Body, author, batch and attachments |
| `POST /pending/approve` | `{ "subject": "..." }` | Approve. You cannot approve your own message. |
| `POST /pending/reject` | `{ "subject": "..." }` | Reject |

See the README's "Known issues" for a table mismatch between sending and approval inherited from the old site.

### Users: `/api/admin/users`

| Endpoint | Body | Description |
|---|---|---|
| `GET /roles` | | Roles (MASTER_ROLES) |
| `GET /registers` | | Registers a board member can be given |
| `GET /?search=` | | Search users |
| `GET /{username}` | | User and register permissions |
| `POST /` | `{ "username": "jdoe", "fullName": "John Doe", "role": "SHAREHOLDER", "email": "...", "nationalId": "...", "locked": false, "registers": [] }` | Creates the user with the default password and emails the details |
| `PUT /{username}` | `{ "fullName": "...", "role": "PROXY", "email": "...", "nationalId": "...", "locked": false, "renewPassword": false, "registers": ["ABC"] }` | Updates the user. `locked: true` or `renewPassword: true` also deletes the user's tokens. |

`registers` is required for `BOARDMEMBER`. On update, `null` leaves register permissions unchanged.
