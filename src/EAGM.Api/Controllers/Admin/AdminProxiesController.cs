using System.ComponentModel.DataAnnotations;
using System.Data;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

public sealed record AddToProxyListRequest([Required, MinLength(1)] List<string> Shareholders);
public sealed record SaveProxyListRequest([Required] string ProxyUserId);

public sealed class ProxyUploadRequest
{
    /// <summary>
    /// .xls/.xlsx with a header row. Columns: ProxyId, ProxyName, Holder, Category, Mobile, Email.
    /// Category is SHAREHOLDER PROXY, NON-SHAREHOLDER PROXY or GUEST.
    /// </summary>
    [Required] public IFormFile File { get; set; } = null!;
}

/// <summary>
/// Replaces Admin/ProxyCapturing.aspx (assign holders to a proxy login, via a per-admin working list in ProxyAddList)
/// and Admin/ProxyCapturing_Doc.aspx (bulk proxy/guest upload from Excel).
/// </summary>
[Route("api/admin/proxies")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminProxiesController(IDbConnectionFactory db, MeetingService meetings, ILogger<AdminProxiesController> log) : ApiControllerBase
{
    /// <summary>Proxy logins (role PROXY) matching a name or username.</summary>
    [HttpGet("users")]
    public async Task<IActionResult> ProxyUsers([FromQuery, Required] string search)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT ISNULL([name], '') + ' ' + ISNULL(NationalID, '') + ' ' + UserId AS displayname, UserId
            FROM usermanagement WHERE ISNULL([name], '') + ' ' + UserId LIKE '%' + @search + '%' AND [Role] = 'PROXY'
            """, new { search = search.Trim() }, Ct)));
    }

    /// <summary>Holders in the active meeting matching a name or number, largest holdings first.</summary>
    [HttpGet("holders")]
    public async Task<IActionResult> Holders([FromQuery, Required] string search)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT ROW_NUMBER() OVER (ORDER BY shares DESC) AS RowNum, shareholder, ISNULL(surname, '') + ' ' + ISNULL(forenames, '') AS DispNames,
                   shares, proxy_name, ProxyUserid, Rep_Type, registered
            FROM master
            WHERE ISNULL(surname, '') + ' ' + ISNULL(forenames, '') + ' ' + CONVERT(nvarchar, shareholder) LIKE '%' + @search + '%' AND agm_id = @agm
            ORDER BY shares DESC
            """, new { agm, search = search.Trim() }, Ct)));
    }

    /// <summary>The calling admin's working list of holders to assign.</summary>
    [HttpGet("list")]
    public async Task<IActionResult> GetList()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(
            "SELECT ID, Shareholder, HolderName, Shares FROM ProxyAddList WHERE CreatedBy = @by ORDER BY ID DESC", new { by = CurrentUsername }, Ct)));
    }

    /// <summary>Adds holders of the active meeting to the working list (duplicates are ignored).</summary>
    [HttpPost("list")]
    public async Task<IActionResult> AddToList(AddToProxyListRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        await cn.ExecuteAsync(Cmd("""
            IF NOT EXISTS (SELECT 1 FROM ProxyAddList WHERE Shareholder = @holder AND CreatedBy = @by)
                INSERT INTO ProxyAddList (CreatedBy, Shareholder, HolderName, Shares)
                SELECT TOP 1 @by, @holder, ISNULL(surname, '') + ' ' + ISNULL(forenames, ''), ISNULL(shares, 0)
                FROM master WHERE shareholder = @holder AND agm_id = @agm
            """, req.Shareholders.Select(h => new { holder = h.Trim(), by = CurrentUsername, agm }), Ct));
        return Done("Shareholder(s) Added to list");
    }

    [HttpDelete("list/{id}")]
    public async Task<IActionResult> Discard(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("DELETE FROM ProxyAddList WHERE ID = @id AND CreatedBy = @by", new { id, by = CurrentUsername }, Ct));
        return n == 0 ? Fail("Item not found.", 404) : Done("Removed from list");
    }

    [HttpDelete("list")]
    public async Task<IActionResult> ClearList()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        await cn.ExecuteAsync(Cmd("DELETE FROM ProxyAddList WHERE CreatedBy = @by", new { by = CurrentUsername }, Ct));
        return Done("List cleared");
    }

    /// <summary>Assigns every holder on the working list to the proxy login, then clears the list.</summary>
    [HttpPost("list/save")]
    public async Task<IActionResult> SaveList(SaveProxyListRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);

        var proxyName = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT [name] FROM usermanagement WHERE UserId = @id AND [Role] = 'PROXY'", new { id = req.ProxyUserId }, Ct));
        if (string.IsNullOrWhiteSpace(proxyName)) return Fail("Select Proxy");

        await using var tx = cn.BeginTransaction();
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE m SET ProxyUserid = @proxyId, proxy_name = @proxyName, Rep_Type = 'PROXY', UpdateDate = GETDATE()
            FROM master m JOIN ProxyAddList p ON CONVERT(nvarchar(50), m.shareholder) = CONVERT(nvarchar(50), p.Shareholder)
            WHERE p.CreatedBy = @by AND m.agm_id = @agm;
            DELETE FROM ProxyAddList WHERE CreatedBy = @by;
            """, new { proxyId = req.ProxyUserId, proxyName, by = CurrentUsername, agm }, Ct, tx));
        await tx.CommitAsync(Ct);
        return n == 0 ? Fail("The list is empty.") : Done("Proxy details saved");
    }

    /// <summary>Removes the proxy from a holder in the active meeting.</summary>
    [HttpDelete("holders/{shareholder}")]
    public async Task<IActionResult> RemoveProxy(string shareholder)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE master SET ProxyUserid = '', proxy_name = '', Rep_Type = '', UpdateDate = GETDATE() WHERE shareholder = @shareholder AND agm_id = @agm
            """, new { shareholder, agm }, Ct));
        return n == 0 ? Fail("Holder not found.", 404) : Done("Proxy removed");
    }

    /// <summary>
    /// Bulk upload of proxies and guests (multipart/form-data). Proxy rows register the holder with the proxy;
    /// guest rows add a non-holder. ProxyGuestUploads then creates/updates each login with a generated password.
    /// The same file name cannot be uploaded twice.
    /// </summary>
    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> Upload([FromForm] ProxyUploadRequest req)
    {
        if (!ExcelReader.IsExcel(req.File)) return Fail("File Type Invalid");
        var meeting = await meetings.GetActiveAsync(Ct);
        if (meeting is null) return NoActiveMeeting();

        var reference = Path.GetFileName(req.File.FileName);
        await using var cn = await db.OpenEagmAsync(Ct);
        var used = await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(1) FROM [master] WHERE reference = @reference", new { reference }, Ct));
        if (used > 0) return Fail("File already uploaded", 409);

        var table = ExcelReader.ReadFirstSheet(req.File, firstRowIsHeader: true);
        int proxies = 0, guests = 0, skipped = 0;
        var errors = new List<string>();

        foreach (DataRow r in table.Rows)
        {
            var proxyId = ExcelReader.Cell(r, 0);
            var proxyName = ExcelReader.Cell(r, 1).Replace(",", "");
            var holder = ExcelReader.Cell(r, 2);
            var category = ExcelReader.Cell(r, 3).Replace(",", "").ToUpperInvariant();
            var mobile = ExcelReader.Cell(r, 4);
            var email = ExcelReader.Cell(r, 5).Replace(",", "");

            string commitCategory;
            try
            {
                if (category is "SHAREHOLDER PROXY" or "NON-SHAREHOLDER PROXY")
                {
                    if (proxyName == "" && category == "SHAREHOLDER PROXY")
                        proxyName = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
                            "SELECT TOP 1 surname FROM [master] WHERE CONVERT(nvarchar, shareholder) = @proxyId", new { proxyId }, Ct)) ?? "";

                    await cn.ExecuteAsync(Cmd("""
                        UPDATE master SET registered = 1, registered_By = @by, regDate = GETDATE(), ProxyUserid = @proxyId, proxy_name = @proxyName,
                               Rep_Type = 'PROXY', Tel = @mobile, Email = @email, UpdateDate = GETDATE(), reference = @reference
                        WHERE shareholder = @holder AND agm_id = @agm AND ISNULL(registered, 0) = 0
                        """, new { by = CurrentUsername, proxyId, proxyName, mobile, email, reference, holder, agm = meeting.Id }, Ct));
                    commitCategory = "PROXY";
                    proxies++;
                }
                else if (category == "GUEST")
                {
                    await cn.ExecuteAsync(Cmd("""
                        INSERT INTO master (registered, registered_By, regDate, surname, SHORT, forenames, agm_id, company, shareholder, shares,
                                            nonHolderUserid, Rep_type, Tel, Email, reference)
                        VALUES (1, @by, GETDATE(), @proxyName, ' ', ' ', @agm, @company, '999999', 0, @proxyId, 'NON HOLDER', @mobile, @email, @reference)
                        """, new { by = CurrentUsername, proxyName, agm = meeting.Id, company = meeting.Company, proxyId, mobile, email, reference }, Ct));
                    commitCategory = "NON-SHAREHOLDER";
                    guests++;
                }
                else
                {
                    skipped++;
                    continue;
                }

                var password = CodeGenerator.Password();
                await cn.ExecuteAsync(Cmd("ProxyGuestUploads", new
                {
                    ProxyCDS = proxyId,
                    ProxyName = proxyName,
                    ProxyEmail = email,
                    ProxyPhone = mobile,
                    ProxyType = commitCategory,
                    rpassword = password,
                    CapturedBy = CurrentUsername,
                    rpassword_encrpts = PasswordHasher.Hash(password),
                }, Ct, type: CommandType.StoredProcedure));
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Proxy upload row failed (proxy {ProxyId}, holder {Holder})", proxyId, holder);
                errors.Add($"Proxy {proxyId}, holder {holder}: {ex.Message}");
            }
        }

        return Ok(new { message = "Upload complete", proxies, guests, skipped, errors });
    }
}
