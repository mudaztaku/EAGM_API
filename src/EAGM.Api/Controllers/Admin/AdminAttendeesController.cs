using System.ComponentModel.DataAnnotations;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

/// <param name="RepType">"Shareholder" or "Proxy".</param>
public sealed record RegisterAttendeesRequest([Required, MinLength(1)] List<string> Shareholders, string RepType = "Shareholder");
public sealed record ProxyNameRequest(string ProxyName);
public sealed record NonHolderRequest([Required] string Name, [Required] string IdNumber, string? Company, string? Email, string? Tel);
public sealed record NonHolderUpdateRequest([Required] string Name, [Required] string IdNumber, string? Company);

/// <summary>
/// Replaces Admin/AttendeeRegistration.aspx: register shareholders/proxies and non-shareholders at the venue.
/// The registration slip is available from GET /api/reports/registration-slip (server-side printing was dropped).
/// </summary>
[Route("api/admin/attendees")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminAttendeesController(IDbConnectionFactory db, MeetingService meetings) : ApiControllerBase
{
    /// <summary>Search the active meeting's register by name, proxy name or holder number.</summary>
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery, Required] string search, [FromQuery] string type = "Shareholder")
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();

        var order = type.Equals("Shareholder", StringComparison.OrdinalIgnoreCase)
            ? "ORDER BY master.surname"
            : "ORDER BY UpdateDate DESC, ISNULL(master.proxy_name, '') ASC";
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd($"""
            SELECT master.shareholder AS Holder, ISNULL(master.surname, '') + ' ' + ISNULL(master.forenames, '') AS Name,
                   master.address AS Address, master.shares AS Shares, master.proxy_name AS ProxyName,
                   master.registered AS Registered, master.Rep_Type AS RepType
            FROM master
            WHERE master.agm_id = @agm
              AND ISNULL(master.surname, '') + ' ' + ISNULL(master.forenames, '') + ' ' + ISNULL(master.proxy_name, '') + ' '
                  + CONVERT(nvarchar, shareholder) LIKE '%' + @search + '%'
            {order}
            """, new { agm, search = search.Trim() }, Ct)));
    }

    /// <summary>Registers the selected holders as attending (as shareholder or proxy). Already-registered holders are reported, not changed.</summary>
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterAttendeesRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        var repType = req.RepType.Equals("Proxy", StringComparison.OrdinalIgnoreCase) ? "PROXY" : "SHAREHOLDER";

        await using var cn = await db.OpenEagmAsync(Ct);
        var results = new List<object>();
        foreach (var holder in req.Shareholders.Select(h => h.Trim()).Distinct())
        {
            var registered = await cn.QueryFirstOrDefaultAsync<bool?>(Cmd(
                "SELECT TOP 1 CONVERT(bit, ISNULL(registered, 0)) FROM master WHERE shareholder = @holder AND agm_id = @agm",
                new { holder, agm }, Ct));
            if (registered is null) { results.Add(new { holder, status = "Not on the register" }); continue; }
            if (registered == true) { results.Add(new { holder, status = "Shareholder is already registered" }); continue; }

            await cn.ExecuteAsync(Cmd("""
                UPDATE master SET Rep_Type = @repType, registered = 1, registered_By = @by, regDate = GETDATE(), vote_code = @code
                WHERE shareholder = @holder AND agm_id = @agm
                """, new { repType, by = CurrentUsername, code = CodeGenerator.VoteCode(), holder, agm }, Ct));
            results.Add(new { holder, status = "Registered", slip = $"/api/reports/registration-slip?meetingId={agm}&holder={Uri.EscapeDataString(holder)}" });
        }
        return Ok(new { message = "Shareholder/Proxy registration processed.", results });
    }

    /// <summary>Cancels a holder's registration for the active meeting.</summary>
    [HttpPost("{holder}/unregister")]
    public async Task<IActionResult> Unregister(string holder)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("UPDATE master SET registered = 0 WHERE shareholder = @holder AND agm_id = @agm", new { holder, agm }, Ct));
        return n == 0 ? Fail("Error unregistering", 404) : Done("Successfully unregistered");
    }

    /// <summary>Current proxy name for a holder.</summary>
    [HttpGet("{holder}/proxy-name")]
    public async Task<IActionResult> GetProxyName(string holder)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var name = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT TOP 1 proxy_name FROM master WHERE shareholder = @holder AND agm_id IN (SELECT id FROM all_agms WHERE locked = 0)",
            new { holder }, Ct));
        return Ok(new { holder, proxyName = name ?? "" });
    }

    /// <summary>Sets the proxy name written on a holder's record.</summary>
    [HttpPut("{holder}/proxy-name")]
    public async Task<IActionResult> SetProxyName(string holder, ProxyNameRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE master SET proxy_name = @name, UpdateDate = GETDATE()
            WHERE shareholder = @holder AND agm_id IN (SELECT id FROM all_agms WHERE locked = 0)
            """, new { name = req.ProxyName, holder }, Ct));
        return n == 0 ? Fail("Error updating proxy", 404) : Done("Proxy updated");
    }

    /// <summary>Non-shareholders registered for the active meeting.</summary>
    [HttpGet("non-holders")]
    public async Task<IActionResult> NonHolders()
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(
            "SELECT surname, forenames, address, short, Tel, Email FROM master WHERE agm_id = @agm AND shareholder = '999999'",
            new { agm }, Ct)));
    }

    /// <summary>Registers a non-shareholder (stored in master with shareholder 999999, ID number in "short").</summary>
    [HttpPost("non-holders")]
    public async Task<IActionResult> AddNonHolder(NonHolderRequest req)
    {
        var meeting = await meetings.GetActiveAsync(Ct);
        if (meeting is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);

        var exists = await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM master WHERE shareholder = '999999' AND agm_id = @agm AND short = @id",
            new { agm = meeting.Id, id = req.IdNumber.Trim() }, Ct));
        if (exists > 0) return Fail("Non Shareholder already captured", 409);

        await cn.ExecuteAsync(Cmd("""
            INSERT INTO master (Tel, Email, [Rep_Type], [agm_id], [company], [shareholder], [short], [surname], [forenames],
                                [shares], [registered], [registered_By], [regDate], [proxy_name], [proxy_id])
            VALUES (@tel, @email, 'NON HOLDER', @agm, @company, '999999', @id, @name, @org, '0', '1', @by, GETDATE(), '', '0')
            """, new
        {
            tel = req.Tel ?? "",
            email = req.Email ?? "",
            agm = meeting.Id,
            company = meeting.Company,
            id = req.IdNumber.Trim(),
            name = req.Name.Trim(),
            org = req.Company ?? "",
            by = CurrentUsername,
        }, Ct));
        return Ok(new
        {
            message = "Registration Successful",
            slip = $"/api/reports/registration-slip/non-holder?meetingId={meeting.Id}&idNumber={Uri.EscapeDataString(req.IdNumber.Trim())}",
        });
    }

    /// <summary>Edits a non-shareholder (identified by their current ID number).</summary>
    [HttpPut("non-holders/{idNumber}")]
    public async Task<IActionResult> UpdateNonHolder(string idNumber, NonHolderUpdateRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE master SET surname = @name, forenames = @company, short = @newId
            WHERE shareholder = '999999' AND agm_id = @agm AND short = @idNumber
            """, new { name = req.Name, company = req.Company ?? "", newId = req.IdNumber, agm, idNumber }, Ct));
        return n == 0 ? Fail("Error updating record", 404) : Done("Record updated");
    }

    /// <summary>Removes a non-shareholder from the active meeting.</summary>
    [HttpDelete("non-holders/{idNumber}")]
    public async Task<IActionResult> DeleteNonHolder(string idNumber)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd(
            "DELETE FROM master WHERE shareholder = '999999' AND agm_id = @agm AND short = @idNumber", new { agm, idNumber }, Ct));
        return n == 0 ? Fail("Error deleting record", 404) : Done("Record deleted");
    }
}
