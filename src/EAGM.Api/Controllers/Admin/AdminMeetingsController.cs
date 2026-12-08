using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Text.Json;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

/// <param name="MeetingType">AGM, EGM, CreditorMeeting or ShareholderMeeting.</param>
/// <param name="MeetingTime">Free text, e.g. "10:00 AM".</param>
public sealed record SetupFromRegisterRequest([Required] string Company, [Required] string MeetingType, [Required] DateTime Date, [Required] string MeetingTime);

public sealed class SetupFromUploadRequest
{
    [Required] public string Company { get; set; } = "";
    [Required] public string FullName { get; set; } = "";
    [Required] public decimal IssuedShares { get; set; }
    [Required] public string MeetingType { get; set; } = "AGM";
    [Required] public DateTime Date { get; set; }
    [Required] public string MeetingTime { get; set; } = "";
    /// <summary>.xls/.xlsx, no header row. Columns: shareholder no, name, shares, email, ID/reg number.</summary>
    [Required] public IFormFile File { get; set; } = null!;
}

public sealed record ZoomDetailsRequest([Required] string ZoomId, [Required] string Password, [Required] string ApiKey, [Required] string ApiSecret, [Required] string Url);
public sealed record WherebyRequest(DateTimeOffset? EndDate);
public sealed record QuorumRequest([Range(0.0001, 100)] decimal Quorum);
public sealed record NoteRequest([Required] string Notes);

/// <summary>
/// Replaces Admin/MeetingSetup.aspx, MeetingSetupAuth.aspx, CaptureMeetingIDs.aspx, CaptureQuorum.aspx,
/// CaptureNotes.aspx, LiveMeeting.aspx and MainPage.aspx.
/// </summary>
[Route("api/admin/meetings")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminMeetingsController(
    IDbConnectionFactory db,
    MeetingService meetings,
    IHttpClientFactory httpClients,
    IConfiguration config) : ApiControllerBase
{
    /// <summary>All meetings, active first.</summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT id AS agm_id, company, fnam, agm_no, [date], Meeting_type, MeetingTime, issued_shares, locked, RegisterType,
                   company + ' Agm No.' + CONVERT(nvarchar, agm_no) AS disp
            FROM all_agms ORDER BY locked ASC, id DESC
            """, ct: Ct)));
    }

    /// <summary>Makes a meeting the active one (and deactivates the current one).</summary>
    [HttpPost("{id}/activate")]
    public async Task<IActionResult> Activate(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        await using var tx = cn.BeginTransaction();
        var exists = await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(1) FROM all_agms WHERE id = @id", new { id }, Ct, tx));
        if (exists == 0) return Fail("Meeting not found.", 404);
        await cn.ExecuteAsync(Cmd("""
            UPDATE all_agms SET locked = 1 WHERE locked = 0;
            UPDATE all_agms SET locked = 0 WHERE id = @id;
            """, new { id }, Ct, tx));
        await tx.CommitAsync(Ct);
        return Ok(new { message = "Meeting activated", active = await meetings.GetActiveAsync(Ct) });
    }

    /// <summary>Companies on the Kshares register that a meeting can be set up for.</summary>
    [HttpGet("register-companies")]
    public async Task<IActionResult> RegisterCompanies()
    {
        await using var ks = await db.OpenKsharesAsync(Ct);
        return Ok(await ks.QueryAsync(Cmd("SELECT Company, fnam FROM para_company ORDER BY fnam", ct: Ct)));
    }

    /// <summary>Full name and issued shares (excluding the company's own CDS account) of a register company.</summary>
    [HttpGet("register-companies/{company}")]
    public async Task<IActionResult> RegisterCompany(string company)
    {
        var info = await GetRegisterCompanyAsync(company);
        return info is null ? Fail("Company not found.", 404) : Ok(info);
    }

    /// <summary>Creates a meeting (inactive) and copies the company's shareholders from the Kshares register.</summary>
    [HttpPost("from-register")]
    public async Task<IActionResult> SetupFromRegister(SetupFromRegisterRequest req)
    {
        var info = await GetRegisterCompanyAsync(req.Company);
        if (info is null || string.IsNullOrWhiteSpace(info.Fnam)) return Fail("Select company profile to setup please");
        if (info.TotShares <= 0) return Fail("Selected company profile has no shares");

        List<dynamic> holders;
        await using (var ks = await db.OpenKsharesAsync(Ct))
        {
            holders = (await ks.QueryAsync(Cmd("""
                SELECT b.shareholder, b.TotShares, c.Email AS DseEmail, c.email, c.tel, c.Tel AS DsePhone, c.short, c.surname, c.forenames,
                       RTRIM(ISNULL(c.add_1, '') + ' ' + ISNULL(c.add_2, '') + ' ' + ISNULL(c.add_3, '') + ' ' + ISNULL(c.add_4, '') + ' ' + ISNULL(c.add_5, '')) AS add_1
                FROM (SELECT a.shareholder, a.company, SUM(a.shares) AS TotShares FROM mast a
                      WHERE a.company = @company AND a.shareholder NOT IN (SELECT CDS_Ac_No FROM para_company WHERE company = @company)
                      GROUP BY a.shareholder, a.company HAVING SUM(a.shares) > 0) b
                LEFT JOIN names c ON b.shareholder = c.shareholder
                """, new { company = req.Company }, Ct, timeout: LongTimeout))).ToList();
        }
        if (holders.Count == 0) return Fail("The company has no shareholders with shares on the register.");

        var rows = holders.Select(h => new
        {
            shareholder = Convert.ToString(h.shareholder),
            shortName = (string?)h.@short ?? "",
            surname = (string?)h.surname ?? "",
            forenames = (string?)h.forenames ?? "",
            address = (string?)h.add_1 ?? "",
            shares = Convert.ToString(h.TotShares),
            dseEmail = (string?)h.DseEmail ?? "",
            email = (string?)h.email ?? "",
            tel = (string?)h.tel ?? "",
            dsePhone = (string?)h.DsePhone ?? "",
        });

        var id = await CreateMeetingWithHoldersAsync(req.MeetingType, req.Company, info.Fnam!, req.Date, info.TotShares, "C_reg", req.MeetingTime, rows);
        return Ok(new { message = "Meeting Setup Complete", meetingId = id, shareholders = holders.Count });
    }

    /// <summary>
    /// Creates a meeting (inactive) from an uploaded Excel register (multipart/form-data).
    /// The shares in the file must add up to IssuedShares.
    /// </summary>
    [HttpPost("from-upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> SetupFromUpload([FromForm] SetupFromUploadRequest req)
    {
        if (!ExcelReader.IsExcel(req.File)) return Fail("File Type Invalid");

        var table = ExcelReader.ReadFirstSheet(req.File, firstRowIsHeader: false);
        var rows = table.Rows.Cast<System.Data.DataRow>()
            .Select(r => new
            {
                shareholder = ExcelReader.Cell(r, 0).Replace(",", ""),
                name = ExcelReader.Cell(r, 1),
                shares = ExcelReader.Cell(r, 2).Replace(",", ""),
                email = ExcelReader.Cell(r, 3),
                idOrReg = ExcelReader.Cell(r, 4),
            })
            .Where(r => decimal.TryParse(r.shareholder, out _))
            .ToList();
        if (rows.Count == 0) return Fail("No shareholder rows found in the file.");

        var total = rows.Sum(r => decimal.TryParse(r.shares, out var s) ? s : 0);
        if (total != req.IssuedShares) return Fail($"Uploaded Shares ({total:N0}) do not tally with those captured here ({req.IssuedShares:N0})");

        var masterRows = rows.Select(r => new
        {
            r.shareholder,
            shortName = r.name,
            surname = r.name,
            forenames = r.idOrReg,
            address = "",
            r.shares,
            dseEmail = r.email,
            r.email,
            tel = "",
            dsePhone = "",
        });

        var id = await CreateMeetingWithHoldersAsync(req.MeetingType, req.Company.Trim(), req.FullName.Trim(), req.Date, req.IssuedShares, "Upload", req.MeetingTime, masterRows);
        return Ok(new { message = "Company Setup Complete", meetingId = id, shareholders = rows.Count });
    }

    /// <summary>Upcoming system events (MainPage.aspx).</summary>
    [HttpGet("~/api/admin/system-events")]
    public async Task<IActionResult> SystemEvents()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT *, FORMAT(date_payment, 'dd MMM yyyy', 'en-US') AS DatePay FROM SystemEvents
            WHERE CONVERT(date, date_payment) >= CONVERT(date, GETDATE()) ORDER BY date_payment ASC
            """, ct: Ct)));
    }

    // ---------- Zoom / Whereby (CaptureMeetingIDs.aspx) ----------

    /// <summary>All captured Zoom meeting details (API keys are not returned).</summary>
    [HttpGet("zoom")]
    public async Task<IActionResult> ZoomList()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT ID, Company, agmID, ZoomID, ZoomPassword, ZoomURL, DateCreated,
                   FORMAT(DateCreated, 'dd MMMM yyyy HH:mm:ss', 'en-US') AS DatePosted
            FROM MeetingIDs ORDER BY ID DESC
            """, ct: Ct)));
    }

    /// <summary>Captures Zoom details for a meeting.</summary>
    [HttpPost("{id}/zoom")]
    public async Task<IActionResult> AddZoom(long id, ZoomDetailsRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var disp = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT company + ' Agm No.' + CONVERT(nvarchar, agm_no) FROM all_agms WHERE id = @id", new { id }, Ct));
        if (disp is null) return Fail("Meeting not found.", 404);

        await cn.ExecuteAsync(Cmd("""
            INSERT INTO MeetingIDs (ZoomURL, Company, agmID, ZoomID, ZoomPassword, ZoomAPI_KEY, ZoomAPI_SECRET)
            VALUES (@Url, @disp, @id, @ZoomId, @Password, @ApiKey, @ApiSecret)
            """, new { req.Url, disp, id, req.ZoomId, req.Password, req.ApiKey, req.ApiSecret }, Ct));
        return Done("Meeting ID added");
    }

    /// <summary>Creates a Whereby room for a meeting and stores its host/viewer/participant links.</summary>
    [HttpPost("{id}/whereby")]
    public async Task<IActionResult> CreateWhereby(long id, WherebyRequest req)
    {
        var apiKey = config["Whereby:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey)) return Fail("Whereby:ApiKey is not configured.", 500);

        await using var cn = await db.OpenEagmAsync(Ct);
        var fnam = await cn.QueryFirstOrDefaultAsync<string?>(Cmd("SELECT fnam FROM all_agms WHERE id = @id", new { id }, Ct));
        if (fnam is null) return Fail("Meeting not found.", 404);

        var body = new
        {
            endDate = (req.EndDate ?? DateTimeOffset.UtcNow.AddDays(7)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            isLocked = true,
            roomMode = "group",
            roomNamePrefix = fnam.Replace(" ", "").ToLowerInvariant(),
            roomNamePattern = "uuid",
            templateType = "viewerMode",
            fields = new[] { "hostRoomUrl" },
        };

        var http = httpClients.CreateClient("whereby");
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/meetings") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (!response.IsSuccessStatusCode) return Fail($"Whereby returned {(int)response.StatusCode}: {text}", 502);

        using var json = JsonDocument.Parse(text);
        string? Get(string name) => json.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
        var host = Get("hostRoomUrl");
        var viewer = Get("viewerRoomUrl");
        var participant = Get("roomUrl");

        await cn.ExecuteAsync(Cmd("""
            INSERT INTO whereby_meetings (agm_id, host_url, viewer_url, participant_url) VALUES (@id, @host, @viewer, @participant)
            """, new { id, host, viewer, participant }, Ct));
        return Ok(new { message = "Whereby Meeting created", hostRoomUrl = host, viewerRoomUrl = viewer, roomUrl = participant });
    }

    // ---------- Quorum (CaptureQuorum.aspx) ----------

    [HttpGet("quorum")]
    public async Task<IActionResult> QuorumList()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(
            "SELECT *, FORMAT(DateCreated, 'dd MMMM yyyy HH:mm:ss', 'en-US') AS DatePosted FROM MeetingQuorum ORDER BY ID DESC", ct: Ct)));
    }

    /// <summary>Sets the quorum (% of issued shares) for a meeting.</summary>
    [HttpPost("{id}/quorum")]
    public async Task<IActionResult> SetQuorum(long id, QuorumRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var disp = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT company + ' Agm No.' + CONVERT(nvarchar, agm_no) FROM all_agms WHERE id = @id", new { id }, Ct));
        if (disp is null) return Fail("Meeting not found.", 404);
        await cn.ExecuteAsync(Cmd("INSERT INTO MeetingQuorum (Company, agmID, Quorum) VALUES (@disp, @id, @q)",
            new { disp, id, q = req.Quorum }, Ct));
        return Done("Meeting Quorum updated");
    }

    // ---------- Notes (CaptureNotes.aspx, LiveMeeting.aspx) ----------

    /// <summary>Notes for the active meeting.</summary>
    [HttpGet("notes")]
    public async Task<IActionResult> Notes()
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT *, FORMAT(CreatedDate, 'dd MMMM yyyy HH:mm:ss', 'en-US') AS DatePosted FROM MeetingNotes
            WHERE MeetingID = @agm ORDER BY ID DESC
            """, new { agm }, Ct)));
    }

    /// <summary>Posts a note to the active meeting.</summary>
    [HttpPost("notes")]
    public async Task<IActionResult> AddNote(NoteRequest req)
    {
        var meeting = await meetings.GetActiveAsync(Ct);
        if (meeting is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        await cn.ExecuteAsync(Cmd("INSERT INTO MeetingNotes (Company, CreatedBy, MeetingID, Notes) VALUES (@company, @by, @agm, @notes)",
            new { company = meeting.Company, by = CurrentUsername, agm = meeting.Id, notes = req.Notes }, Ct));
        return Done("Notes saved");
    }

    [HttpPut("notes/{noteId}")]
    public async Task<IActionResult> UpdateNote(long noteId, NoteRequest req)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("UPDATE MeetingNotes SET Notes = @notes WHERE ID = @noteId", new { notes = req.Notes, noteId }, Ct));
        return n == 0 ? Fail("Note not found.", 404) : Done("Notes Updated");
    }

    // ---------- helpers ----------

    private sealed class RegisterCompanyInfo
    {
        public string Company { get; set; } = "";
        public string? Fnam { get; set; }
        public decimal TotShares { get; set; }
    }

    private async Task<RegisterCompanyInfo?> GetRegisterCompanyAsync(string company)
    {
        await using var ks = await db.OpenKsharesAsync(Ct);
        return await ks.QueryFirstOrDefaultAsync<RegisterCompanyInfo>(Cmd("""
            SELECT b.Company, b.fnam AS Fnam, CONVERT(decimal(38, 0), ISNULL(a.TotShares, 0)) AS TotShares
            FROM para_company b
            LEFT JOIN (SELECT ISNULL(SUM(shares), 0) AS TotShares, company FROM mast
                       WHERE company = @company AND shareholder NOT IN (SELECT CDS_Ac_No FROM para_company WHERE company = @company)
                       GROUP BY company) a ON a.company = b.company
            WHERE b.company = @company
            """, new { company }, Ct, timeout: LongTimeout));
    }

    /// <summary>Inserts the all_agms row (inactive) and its master rows in one transaction.</summary>
    private async Task<long> CreateMeetingWithHoldersAsync(string meetingType, string company, string fullName, DateTime date,
        decimal issuedShares, string registerType, string meetingTime, IEnumerable<object> masterRows)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        await using var tx = cn.BeginTransaction();

        var id = await cn.QuerySingleAsync<long>(Cmd("""
            DECLARE @num int = (SELECT ISNULL(MAX(agm_no), 0) + 1 FROM all_agms WHERE company = @company);
            INSERT INTO all_agms (Meeting_Type, company, fnam, agm_no, [date], issued_shares, locked, RegisterType, MeetingTime)
            VALUES (@meetingType, @company, @fullName, @num, @date, @issuedShares, 1, @registerType, @meetingTime);
            SELECT CONVERT(bigint, SCOPE_IDENTITY());
            """, new { meetingType, company, fullName, date, issuedShares, registerType, meetingTime }, Ct, tx));

        await cn.ExecuteAsync(Cmd("""
            INSERT INTO master (agm_id, company, shareholder, short, surname, forenames, address, shares, DseEmail, email, tel, DsePhone)
            VALUES (@agm, @company, @shareholder, @shortName, @surname, @forenames, @address, @shares, @dseEmail, @email, @tel, @dsePhone)
            """, masterRows.Select(r => new DynamicParameters(r).Also(p => { p.Add("agm", id); p.Add("company", company); })),
            Ct, tx, timeout: LongTimeout));

        await tx.CommitAsync(Ct);
        return id;
    }
}

internal static class DynamicParametersExtensions
{
    public static DynamicParameters Also(this DynamicParameters p, Action<DynamicParameters> add)
    {
        add(p);
        return p;
    }
}
