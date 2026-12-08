# Hosting the EAGM API on IIS

This guide covers what the server needs and the steps to host the EAGM API on IIS. It is written for whoever sets up and runs the server.

## 1. Requirements checklist

### Server

| Item | Requirement |
|---|---|
| Operating system | Windows Server 2016 or later (Windows 10/11 for testing) |
| IIS | IIS 10 with the **Web Server (IIS)** role. The ASP.NET 4.x features are **not** needed. |
| .NET | **ASP.NET Core 9.0 Hosting Bundle**. It installs the .NET 9 runtime and the ASP.NET Core Module (ANCM v2) for IIS. |
| HTTPS certificate | Required in production. Tokens are sent in a header on every request, so plain HTTP would expose them. |
| Disk | About 100 MB for the app, plus space for bulk-mail attachments |

Download the Hosting Bundle from https://dotnet.microsoft.com/download/dotnet/9.0. Under "ASP.NET Core Runtime", choose **Windows → Hosting Bundle**.

### Network

| From the IIS server to | Port | Why |
|---|---|---|
| SQL Server (`EAGM_Zim` and `Kshares`) | TCP 1433, or your instance's port | All data |
| `api.whereby.dev` | HTTPS 443 outbound | Only for creating Whereby rooms (`POST /api/admin/meetings/{id}/whereby`) |
| Clients to the IIS server | HTTPS 443 | API calls |

### Database

| Item | Requirement |
|---|---|
| Databases | The existing `EAGM_Zim` and `Kshares` databases used by the old eAGM site |
| New table | `dbo.ApiTokens` in `EAGM_Zim`. Create it once with [`sql/ApiTokens.sql`](../sql/ApiTokens.sql); the API does not create it. |
| Login | A SQL login for the account the IIS application pool runs as (see §4) |
| Permissions on `EAGM_Zim` | `db_datareader`, `db_datawriter`, and `EXECUTE` (for the stored procedures and functions) |
| Permissions on `Kshares` | `db_datareader`, `db_datawriter` (bulk-mail approval updates `BulkEmaill`), and `EXECUTE` |

The API also uses these existing objects; they must be present.

**Tables in `EAGM_Zim`:**
- all_agms, master, resolutions, Voters, rep_vote
- UserManageMent, UserManagementAudit, LoginParameters, Logindetail, permissions, registerPermissions, MASTER_ROLES
- SignUps, CregNotifications
- MeetingIDs, whereby_meetings, MeetingQuorum, MeetingNotes, LiveFeeds, Micro_DOCUMENTS
- ProxyAddList, BulkEmaill, BulkEmailFiles, SystemEvents

**Views in `EAGM_Zim`:** AGMResults, AGMResultsReport

**Stored procedures and functions in `EAGM_Zim`:**
- udf_SendVote, udf_SendProxyVote, udf_SendProxyVoteALL, udf_SendmyFeed
- udf_GetQuorum, udf_CurrentGetQuorum
- ProxyGuestUploads

**Tables in `Kshares`:** para_company, mast, names, BulkEmaill, BulkEmailFiles

## 2. Install IIS and the Hosting Bundle

1. Install IIS. In Server Manager, use **Add Roles and Features → Web Server (IIS)**. Or run this in an Administrator PowerShell:

   ```powershell
   # Windows Server
   Install-WindowsFeature Web-Server, Web-Mgmt-Console
   # Windows 10/11
   Enable-WindowsOptionalFeature -Online -FeatureName IIS-WebServerRole, IIS-ManagementConsole -All
   ```

2. Install the **ASP.NET Core 9.0 Hosting Bundle**. Install it *after* IIS. If IIS was added later, run the bundle installer again and choose **Repair**.
3. Restart IIS so it loads the module:

   ```powershell
   net stop was /y
   net start w3svc
   ```

4. Check that the module is installed. The following command should list `AspNetCoreModuleV2`:

   ```powershell
   & "$env:windir\system32\inetsrv\appcmd.exe" list modules | findstr AspNetCore
   ```

## 3. Publish the API

Run this on a machine with the .NET 9 SDK, from the repository folder:

```powershell
dotnet publish src/EAGM.Api -c Release -o C:\inetpub\EAGM_API_publish
```

Copy the output folder to the server if you published elsewhere. The output already contains a `web.config` that:
- runs the API in-process under IIS;
- sets `ASPNETCORE_ENVIRONMENT=Production`;
- raises the IIS upload limit to 100 MB, for Excel registers and documents. The IIS default is 30 MB.

**Important:** point IIS at the **publish folder**, never at the source folder (for example `C:\inetpub\wwwroot\EAGM_API`). The source folder contains settings files that IIS would serve to anyone. In the publish folder every request goes to the API, so the files are not exposed.

## 4. Create the application pool

1. Open IIS Manager → **Application Pools** → **Add Application Pool**.
   - Name: `EAGM_API`
   - .NET CLR version: **No Managed Code**
   - Managed pipeline mode: Integrated
2. Open **Advanced Settings** and set:
   - **Identity**: the account that connects to SQL Server. The connection strings use Windows authentication (Integrated Security), as the old site did. Choose one:
     - **A domain service account** (recommended), for example `CORPSERVE\svc_eagm`. Give it a SQL login and the database permissions from §1.
     - **ApplicationPoolIdentity**. SQL Server then sees the server's computer account, `DOMAIN\SERVERNAME$`. Create a SQL login for that.
   - **Start Mode**: `AlwaysRunning` (optional; avoids a slow first request)
   - **Idle Time-out**: `0` (optional; keeps it warm during meetings)

Alternatively, use a SQL login instead of Windows authentication. Put `User ID=...;Password=...` in the connection string instead of `Integrated Security=True`.

## 5. Create the site

1. IIS Manager → **Sites** → **Add Website**. You can also right-click an existing site and choose **Add Application**, for example to serve it at `/eagm-api`.
   - Application pool: `EAGM_API`
   - Physical path: `C:\inetpub\EAGM_API_publish`
   - Binding: **https**, port 443, with your certificate
2. Give the pool identity access to the folders:

   ```powershell
   icacls C:\inetpub\EAGM_API_publish /grant "IIS AppPool\EAGM_API:(OI)(CI)RX"
   # Bulk-mail attachments (App:UploadsPath, default: uploads inside the publish folder)
   New-Item -ItemType Directory -Force C:\inetpub\EAGM_API_publish\uploads
   icacls C:\inetpub\EAGM_API_publish\uploads /grant "IIS AppPool\EAGM_API:(OI)(CI)M"
   ```

   If the pool runs as a domain account, use that account's name instead of `IIS AppPool\EAGM_API`.

## 6. Configure settings

### Database connections: `web.config`

The connection strings are set in the publish folder's **`web.config`**, as environment variables of the ASP.NET Core module. Replace `YOUR_SQL_SERVER` with your SQL Server name or address:

```xml
<aspNetCore processPath="dotnet" arguments=".\EAGM.Api.dll" ... hostingModel="inprocess">
  <environmentVariables>
    <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" />
    <environmentVariable name="ConnectionStrings__Eagm" value="Server=YOUR_SQL_SERVER;Database=EAGM_Zim;Integrated Security=True;TrustServerCertificate=True" />
    <environmentVariable name="ConnectionStrings__Kshares" value="Server=YOUR_SQL_SERVER;Database=Kshares;Integrated Security=True;TrustServerCertificate=True" />
  </environmentVariables>
</aspNetCore>
```

- **Integrated Security:** the database login is the IIS application pool account (§4).
- **SQL login:** use `Server=...;Database=...;User ID=...;Password=...;TrustServerCertificate=True` instead.
- **Is it safe?** IIS never serves `web.config` to browsers, so the strings are not exposed.
- **Keep the real values out of git.** The `web.config` in the repository holds placeholders only, because the repository is public. Fill in the real values on the server.
- **Updates.** Each `dotnet publish` writes the placeholder `web.config` again. When you update (§10), keep the server's `web.config`, or put the values back in.
- **Placeholders left in?** If the values are still placeholders, every request that needs the database fails. The log (§9) then says *"ConnectionStrings:Eagm is not configured. On IIS set ConnectionStrings__Eagm in web.config"*.

Settings in `web.config` take priority over the `appsettings` files.

### Other settings

Any other setting can go in `web.config` the same way, with `__` in place of `:`. For example:

```xml
<environmentVariable name="App__LoginUrl" value="https://your-eagm-site/Login.aspx" />
<environmentVariable name="Whereby__ApiKey" value="your Whereby API key" />
<environmentVariable name="Cors__AllowedOrigins__0" value="https://your-frontend-site" />
<environmentVariable name="Swagger__Enabled" value="false" />
```

Alternatively, they can go in the publish folder's `appsettings.json`.

| Setting | Notes |
|---|---|
| `ConnectionStrings:Eagm`, `Kshares` | **Required.** Set in `web.config`. |
| `App:LoginUrl` | Portal link included in account-approval emails |
| `App:UploadsPath` | Folder for bulk-mail attachments; the pool identity needs Modify on it |
| `Whereby:ApiKey` | Only needed to create Whereby rooms |
| `Cors:AllowedOrigins` | Required if a **browser** app on another site calls the API. List its origins (scheme + host + port). Server-to-server and mobile clients don't need it. |
| `Swagger:Enabled` | `true` publishes the interactive docs at `/swagger`. Keep it `false` on public servers unless needed. |

Recycle the application pool after changing settings.

## 7. Create the token table

Run once against `EAGM_Zim` (SSMS or `sqlcmd`):

```powershell
sqlcmd -S YOUR_SQL_SERVER -d EAGM_Zim -E -i sql\ApiTokens.sql
```

## 8. Check it works

```powershell
# Expect 401 with {"message":"A valid token is required..."}: the API is running and protected
curl.exe -i https://your-server/api/meeting/active

# Log in with a real account and expect 200 with a token
curl.exe -X POST https://your-server/api/auth/login -H "Content-Type: application/json" -d "{\"username\":\"USER\",\"password\":\"PASS\"}"
```

Then check that a row was added:

```sql
SELECT TOP 5 * FROM dbo.ApiTokens ORDER BY Id DESC;
```

## 8a. Alternative: run IIS straight from the source folder

Instead of publishing, IIS can point at the project folder itself, `...\EAGM_API\src\EAGM.Api`, the folder that contains `web.config` and `EAGM.Api.csproj`. Its `web.config` runs the built DLL from `bin\Release\net9.0`.

1. Install the Hosting Bundle (§2). This is needed either way.
2. Build in Release mode, from the repository folder:

   ```powershell
   dotnet build src\EAGM.Api -c Release
   ```

3. In IIS, set the application's physical path to `...\EAGM_API\src\EAGM.Api`. Use an app pool with **No Managed Code** (§4).
4. Put the real connection strings in **`src\EAGM.Api\web.config`** (§6). The repository is public, so stop git from committing your local values:

   ```powershell
   git update-index --skip-worktree src/EAGM.Api/web.config
   ```

   If `web.config` changes on GitHub later, undo this with `git update-index --no-skip-worktree src/EAGM.Api/web.config`, save your values, pull, then set the values and skip-worktree again.

5. **To update:** run `git pull`, then `dotnet build src\EAGM.Api -c Release`.
   - The build drops an `app_offline.htm` into the folder. IIS then unloads the app and releases the DLL, and the build removes the file when it finishes, so IIS loads the new version.
   - If the build fails, the site shows "being updated" until the next successful build.

This setup is safe in one respect: IIS sends every request in that folder to the API, so source and settings files are not served. Do not point IIS at the repository root (`EAGM_API`) or at `docs`. Those folders have no `web.config` routing requests to the API, so IIS would serve their files.

## 9. Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| **HTTP 500.19** | Hosting Bundle not installed, or IIS not restarted after installing it. Install or repair, then run `net stop was /y` and `net start w3svc`. |
| **HTTP 500.30 / 500.31** (app failed to start) | .NET 9 runtime missing, or a startup error. Turn on logging (below). |
| **HTTP 500** on every call that uses data, with "Login failed for user" in the log | The pool identity has no SQL login or permissions. See §1 and §4. |
| **HTTP 500**, with "ConnectionStrings:... is not configured" in the log | The connection strings in `web.config` are missing or still placeholders. See §6. |
| **HTTP 404.13 / 413** on uploads | File over 100 MB. Raise `maxAllowedContentLength` in `web.config` (and the `[RequestSizeLimit]` in the code). |
| **HTTP 503** | The application pool stopped. Check Event Viewer → Windows Logs → Application. |
| Browser shows a **CORS** error | Add the front end's origin to `Cors:AllowedOrigins` and recycle the pool. |
| `401` with a token that worked before | The token was deleted: logout, password change or reset, or the user was locked. Log in again. |

**Turning on startup logs:** in the publish folder's `web.config`, set `stdoutLogEnabled="true"`, create a `logs` folder the pool identity can write to, and recycle the pool. Turn it off again afterwards, because the logs grow without limit. Errors also appear in Event Viewer → Windows Logs → Application (source "IIS AspNetCore Module V2").

## 10. Updating to a new version

1. Publish the new version (§3).
2. Stop the site, or drop an `app_offline.htm` file into the publish folder. This releases the DLL locks.
3. Copy the new files over. Keep the server's **`web.config`**, which holds the connection strings, and the `uploads` folder. Do not overwrite them with the placeholder copies from the new publish.
4. Delete `app_offline.htm`, or start the site again.
