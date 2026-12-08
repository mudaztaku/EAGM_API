using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers;

/// <summary>
/// Self-registration for the active meeting, per role, as done on page load of CDN/rptDashBoard.aspx:
/// shareholders confirm attendance, non-shareholders and board members add themselves to the register,
/// proxies register all the shareholders they represent.
/// </summary>
[Route("api/me/registration")]
public sealed class MyRegistrationController(IDbConnectionFactory db, MeetingService meetings) : ApiControllerBase
{
    private const string NonHolderGridSql = """
        DECLARE @agmID numeric(18,0) = @agm;
        SELECT ISNULL(B.shareholder, A.holder) AS Holder, ISNULL(B.surname, A.[name]) AS Names,
               ISNULL(B.registered, A.Registered) AS Registered, ISNULL(B.forenames, A.dept) AS Company,
               ISNULL(B.short, A.IDNumber) AS IDNumber, ISNULL(B.Email, A.Email) AS Email, ISNULL(B.Tel, A.Mobile) AS MobileNumber
        FROM (SELECT 999999 AS holder, e.[name], 0 AS Registered, e.dept, e.NationalID AS IDNumber, e.Email, e.Mobile
              FROM [UserManageMent] e WHERE e.UserId = @Username) A
        LEFT OUTER JOIN (SELECT d.shareholder, d.surname, d.registered, d.forenames, d.short, d.Email, d.Tel
                         FROM [master] d WHERE d.shareholder = 999999 AND d.nonHolderUserid = @Username AND d.agm_id = @agmID) B ON 1 = 1
        """;

    /// <summary>
    /// Whether the caller is on the active meeting's register and already registered (the checks
    /// rptDashBoard.aspx ran before showing the registration pop-ups), plus the rows to show.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Status()
    {
        var meeting = await meetings.GetActiveAsync(Ct);
        if (meeting is null) return NoActiveMeeting();

        var u = CurrentUsername;
        await using var cn = await db.OpenEagmAsync(Ct);

        switch (CurrentRole)
        {
            case Roles.Shareholder:
            {
                var holder = await meetings.GetLinkedShareholderNumberAsync(u, Ct);
                var rows = (await cn.QueryAsync(Cmd("""
                    SELECT master.shareholder AS Holder, ISNULL(master.surname, '') + ' ' + ISNULL(master.forenames, '') AS Name,
                           master.address AS Address, master.shares AS Shares, master.proxy_name AS ProxyName, master.registered AS Registered
                    FROM master WHERE master.agm_id = @agm AND shareholder = @holder ORDER BY master.surname
                    """, new { agm = meeting.Id, holder }, Ct))).ToList();
                var registered = await meetings.GetRegisteredShareholderNumberAsync(u, Ct) != 0;
                return Ok(new { role = CurrentRole, onRegister = rows.Count > 0, registered, meeting, rows });
            }
            case Roles.NonShareholder:
            case Roles.BoardMember:
            {
                var onRegister = CurrentRole != Roles.BoardMember || await BoardMemberOnRegisterAsync(cn, u);
                var rows = await cn.QueryAsync(Cmd(NonHolderGridSql, new { agm = meeting.Id, Username = u }, Ct));
                var registered = await cn.ExecuteScalarAsync<int>(Cmd("""
                    SELECT COUNT(1) FROM [master] B WHERE B.nonHolderUserid = @u AND B.agm_id = @agm AND B.registered = 1
                    """, new { u, agm = meeting.Id }, Ct)) > 0;
                return Ok(new { role = CurrentRole, onRegister, registered, meeting, rows });
            }
            case Roles.Proxy:
            {
                var rows = (await cn.QueryAsync(Cmd("""
                    SELECT ROW_NUMBER() OVER (ORDER BY shares DESC) AS RowNum, master.tid, master.shareholder AS Holder,
                           ISNULL(master.surname, '') + ' ' + ISNULL(master.forenames, '') AS Name, master.address AS Address,
                           master.shares AS Shares, master.proxy_name AS ProxyName, master.registered AS Registered
                    FROM master WHERE master.agm_id = @agm AND ProxyUserid = @u ORDER BY master.Shares DESC
                    """, new { agm = meeting.Id, u }, Ct))).ToList();
                var unregistered = rows.Count(r => !Convert.ToBoolean(((IDictionary<string, object?>)r)["Registered"] ?? false));
                return Ok(new { role = CurrentRole, onRegister = rows.Count > 0, registered = rows.Count > 0 && unregistered == 0, meeting, rows });
            }
            default:
                return Ok(new { role = CurrentRole, onRegister = true, registered = true, meeting, rows = Array.Empty<object>() });
        }
    }

    /// <summary>Registers the caller (or, for a proxy, all the shareholders it represents) for the active meeting.</summary>
    [HttpPost]
    public async Task<IActionResult> Register()
    {
        var meeting = await meetings.GetActiveAsync(Ct);
        if (meeting is null) return NoActiveMeeting();

        var u = CurrentUsername;
        await using var cn = await db.OpenEagmAsync(Ct);

        switch (CurrentRole)
        {
            case Roles.Shareholder:
            {
                var holder = await meetings.GetLinkedShareholderNumberAsync(u, Ct);
                var proxyNames = (await cn.QueryAsync<string?>(Cmd(
                    "SELECT proxy_name FROM master WHERE agm_id = @agm AND shareholder = @holder",
                    new { agm = meeting.Id, holder }, Ct))).ToList();
                if (holder == 0 || proxyNames.Count == 0)
                    return Fail("Shareholder not in Register with Active meeting", 404);
                if (!string.IsNullOrWhiteSpace(proxyNames[0]))
                    return Fail("There is a Proxy name indicated", 409);

                await cn.ExecuteAsync(Cmd("""
                    UPDATE master SET Rep_Type = 'SHAREHOLDER', registered = 1, registered_By = @u, regDate = GETDATE(), vote_code = @code
                    WHERE shareholder = @holder AND agm_id = @agm
                    """, new { u, code = CodeGenerator.VoteCode(), holder, agm = meeting.Id }, Ct));
                return Done("Shareholder/Proxy successfully registered.");
            }
            case Roles.NonShareholder:
            case Roles.BoardMember:
            {
                if (CurrentRole == Roles.BoardMember && !await BoardMemberOnRegisterAsync(cn, u))
                    return Fail("Board Member not in Register with Active meeting", 403);

                await cn.ExecuteAsync(Cmd("""
                    IF NOT EXISTS (SELECT 1 FROM [master] p WHERE p.agm_id = @agm AND p.nonHolderUserid = @u)
                        INSERT INTO master (Tel, Email, [Rep_Type], [agm_id], [company], [shareholder], [short], [surname], [forenames],
                                            [shares], [registered], [registered_By], [regDate], [proxy_name], [proxy_id], nonHolderUserid)
                        SELECT A.Mobile, A.Email, 'NON HOLDER', @agm, @company, '999999', A.NationalID, A.[name], A.dept,
                               0, '1', @u, GETDATE(), '', '0', @u
                        FROM [UserManageMent] A WHERE A.UserId = @u
                    ELSE
                        UPDATE [master] SET registered = 1, regDate = GETDATE(), registered_By = @u
                        WHERE agm_id = @agm AND nonHolderUserid = @u
                    """, new { agm = meeting.Id, company = meeting.Company, u }, Ct));
                return Done("Registration Successfull.");
            }
            case Roles.Proxy:
            {
                var holders = (await cn.QueryAsync<(string Shareholder, string? ProxyName)>(Cmd(
                    "SELECT CONVERT(nvarchar(50), shareholder), proxy_name FROM master WHERE agm_id = @agm AND ProxyUserid = @u",
                    new { agm = meeting.Id, u }, Ct))).ToList();
                if (holders.Count == 0) return Fail("Proxy do not have Shareholders in Register with Active meeting", 404);
                if (holders.Any(h => string.IsNullOrWhiteSpace(h.ProxyName))) return Fail("Some shareholders have no proxy names", 409);

                foreach (var h in holders)
                    await cn.ExecuteAsync(Cmd("""
                        UPDATE master SET Rep_Type = 'PROXY', registered = 1, registered_By = @u, regDate = GETDATE(), vote_code = @code
                        WHERE shareholder = @holder AND agm_id = @agm
                        """, new { u, code = CodeGenerator.VoteCode(), holder = h.Shareholder, agm = meeting.Id }, Ct));
                return Done("successfully registered.");
            }
            default:
                return Fail("Your role does not register for meetings.", 403);
        }
    }

    private async Task<bool> BoardMemberOnRegisterAsync(System.Data.IDbConnection cn, string u) =>
        await cn.ExecuteScalarAsync<int>(Cmd("""
            SELECT COUNT(1) FROM UserManageMent A JOIN registerPermissions B ON A.UserId = B.userId
            WHERE A.UserId = @u AND B.Register IN (SELECT C.company FROM all_agms C WHERE C.locked = 0)
            """, new { u }, Ct)) > 0;
}
