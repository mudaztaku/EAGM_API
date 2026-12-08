using System.Data;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers;

public sealed record LiveFeedRequest(string Feed);

/// <summary>
/// Data shown on the attendee dashboard (CDN/rptDashBoard.aspx, CDN/eAGMLive.aspx) and the
/// read-only methods of DashboardData.asmx.
/// </summary>
[Route("api/meeting")]
public sealed class MeetingController(IDbConnectionFactory db, MeetingService meetings) : ApiControllerBase
{
    /// <summary>The active meeting (all_agms where locked = 0).</summary>
    [HttpGet("active")]
    public async Task<IActionResult> Active()
    {
        var m = await meetings.GetActiveAsync(Ct);
        return m is null ? NoActiveMeeting() : Ok(m);
    }

    /// <summary>Registration totals by category with quorum colour (DashboardData.GetRegData).</summary>
    [HttpGet("registration-stats")]
    public async Task<IActionResult> RegistrationStats()
    {
        const string sql = """
            DECLARE @Quorum numeric(18,0) = (SELECT TOP 1 Quorum FROM dbo.udf_GetQuorum());
            DECLARE @agm_id numeric(18,0) = (SELECT TOP 1 id FROM all_agms WHERE locked = 0);
            DECLARE @TotalAll numeric(18,0) = (SELECT ISNULL(SUM(shares), 0) FROM master WHERE agm_id = @agm_id);
            DECLARE @TotalAllCount numeric(18,0) = (SELECT COUNT(shareholder) FROM master WHERE agm_id = @agm_id AND shares > 0);
            SELECT 'Shareholders' AS Category, '#000080' AS colorA, COUNT(shareholder) AS CountHolders,
                   REPLACE(CONVERT(varchar, CONVERT(money, COUNT(shareholder)), 1), '.00', '') AS CF,
                   REPLACE(CONVERT(varchar, CONVERT(money, ISNULL(SUM(shares), 0)), 1), '.00', '') AS SS,
                   ISNULL(SUM(shares), 0) AS Shares,
                   CAST((ISNULL(COUNT(shareholder), 0) / NULLIF(@TotalAllCount, 0)) * 100 AS numeric(18,6)) AS PercShareholder,
                   CAST((ISNULL(SUM(shares), 0) / NULLIF(@TotalAll, 0)) * 100 AS numeric(36,2)) AS PercShares
            FROM master WHERE agm_id = @agm_id AND registered = 1 AND Rep_type = 'SHAREHOLDER'
            UNION
            SELECT 'Proxies', '#000080', COUNT(shareholder),
                   REPLACE(CONVERT(varchar, CONVERT(money, COUNT(shareholder)), 1), '.00', ''),
                   REPLACE(CONVERT(varchar, CONVERT(money, ISNULL(SUM(shares), 0)), 1), '.00', ''),
                   ISNULL(SUM(shares), 0),
                   CAST((ISNULL(COUNT(shareholder), 0) / NULLIF(@TotalAllCount, 0)) * 100 AS numeric(18,6)),
                   CAST((ISNULL(SUM(shares), 0) / NULLIF(@TotalAll, 0)) * 100 AS numeric(36,2))
            FROM master WHERE agm_id = @agm_id AND registered = 1 AND Rep_type = 'PROXY'
            UNION
            SELECT 'Non-Holders', '#000080', COUNT(shareholder),
                   REPLACE(CONVERT(varchar, CONVERT(money, COUNT(shareholder)), 1), '.00', ''),
                   REPLACE(CONVERT(varchar, CONVERT(money, ISNULL(SUM(shares), 0)), 1), '.00', ''),
                   ISNULL(SUM(shares), 0), CAST(0 AS numeric(18,6)), 0
            FROM master WHERE agm_id = @agm_id AND registered = 1 AND Rep_type = 'NON HOLDER'
            UNION
            SELECT 'Total Attendees',
                   CASE WHEN ((ISNULL(SUM(shares), 0) / NULLIF(@TotalAll, 0)) * 100) >= @Quorum THEN '#F16E20' ELSE '#000080' END,
                   COUNT(shareholder),
                   REPLACE(CONVERT(varchar, CONVERT(money, COUNT(shareholder)), 1), '.00', ''),
                   REPLACE(CONVERT(varchar, CONVERT(money, ISNULL(SUM(shares), 0)), 1), '.00', ''),
                   ISNULL(SUM(shares), 0),
                   CAST((ISNULL(COUNT(shareholder), 0) / NULLIF(@TotalAllCount, 0)) * 100 AS numeric(18,6)),
                   CAST((ISNULL(SUM(shares), 0) / NULLIF(@TotalAll, 0)) * 100 AS numeric(36,2))
            FROM master WHERE agm_id = @agm_id AND registered = 1
            """;
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(sql, ct: Ct)));
    }

    /// <summary>Per-resolution voting results for the active meeting (DashboardData.GetResultsData).</summary>
    [HttpGet("results")]
    public async Task<IActionResult> Results()
    {
        const string sql = """
            DECLARE @agm_id numeric(18,0) = (SELECT TOP 1 id FROM all_agms WHERE locked = 0);
            SELECT REPLACE(CONVERT(varchar, CONVERT(money, sharesFor), 1), '.00', '') AS SF,
                   REPLACE(CONVERT(varchar, CONVERT(money, sharesAgainst), 1), '.00', '') AS SA,
                   REPLACE(CONVERT(varchar, CONVERT(money, sharesAbstain), 1), '.00', '') AS SAB,
                   sharesFor, sharesAgainst, sharesAbstain, resNum, restext AS Resolution, sharesFor AS regCount, agmNumber,
                   '#F16E20' AS SForColor, '#005AA9' AS SAgainstColor, '#4CAF50' AS SAbtainColor
            FROM AGMResultsReport WHERE agmNumber = @agm_id ORDER BY resNum
            """;
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(sql, ct: Ct)));
    }

    /// <summary>Current quorum figures (DashboardData.GetQuorumDetails).</summary>
    [HttpGet("quorum")]
    public async Task<IActionResult> Quorum()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("SELECT * FROM [dbo].[udf_CurrentGetQuorum]()", ct: Ct)));
    }

    /// <summary>Latest Zoom meeting details for the active meeting (DashboardData.getZoommetingDetails). API keys are not returned.</summary>
    [HttpGet("zoom")]
    public async Task<IActionResult> Zoom()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            DECLARE @meetingID numeric(18,0) = (SELECT TOP 1 A.id FROM all_agms A WHERE A.locked = 0);
            SELECT TOP 2 B.ID, B.Company, B.agmID, B.ZoomID, B.ZoomPassword, B.ZoomURL, B.DateCreated
            FROM MeetingIDs B WHERE B.agmID = @meetingID ORDER BY ID DESC
            """, ct: Ct)));
    }

    /// <summary>
    /// What eAGMLive.aspx needed to join the meeting: display name, email, Zoom number/password/URL
    /// and the meeting roles this user may join as (0 = attendee, 1 = host, 5 = assistant).
    /// </summary>
    [HttpGet("join-details")]
    public async Task<IActionResult> JoinDetails()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var zoom = await cn.QueryFirstOrDefaultAsync(Cmd("""
            DECLARE @meetingID numeric(18,0) = (SELECT TOP 1 A.id FROM all_agms A WHERE A.locked = 0);
            SELECT TOP 1 B.ZoomID AS MeetingNumber, B.ZoomPassword AS MeetingPassword, B.ZoomURL AS WebinarUrl
            FROM MeetingIDs B WHERE B.agmID = @meetingID ORDER BY ID DESC
            """, ct: Ct));
        var user = await cn.QueryFirstOrDefaultAsync(Cmd(
            "SELECT TOP 1 name AS DisplayName, Email FROM usermanagement WHERE userid = @u", new { u = CurrentUsername }, Ct));

        var roles = new List<object> { new { value = 0, text = "Attendee" } };
        if (CurrentRole == Roles.Admin)
        {
            roles.Add(new { value = 1, text = "Host" });
            if (CurrentUsername.Equals("ADMIN", StringComparison.OrdinalIgnoreCase))
                roles.Add(new { value = 5, text = "Assistant" });
        }

        return Ok(new { user, zoom, meetingRoles = roles });
    }

    /// <summary>Whereby participant link for the active meeting.</summary>
    [HttpGet("whereby")]
    public async Task<IActionResult> Whereby()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var row = await cn.QueryFirstOrDefaultAsync(Cmd("""
            DECLARE @meetingID numeric(18,0) = (SELECT TOP 1 A.id FROM all_agms A WHERE A.locked = 0);
            SELECT TOP 1 B.agm_id, B.participant_url, B.viewer_url FROM whereby_meetings B
            WHERE B.agm_id = @meetingID ORDER BY ID DESC
            """, ct: Ct));
        return row is null ? Fail("No Whereby meeting has been created for the active meeting.", 404) : Ok(row);
    }

    /// <summary>Meeting notes posted for the active meeting.</summary>
    [HttpGet("notes")]
    public async Task<IActionResult> Notes()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT *, FORMAT(CreatedDate, 'dd MMMM yyyy HH:mm:ss', 'en-US') AS DatePosted FROM MeetingNotes
            WHERE MeetingID IN (SELECT DISTINCT l.ID FROM all_agms l WHERE l.locked = 0) ORDER BY ID DESC
            """, ct: Ct)));
    }

    /// <summary>Documents uploaded for the active meeting's company (file bytes not included).</summary>
    [HttpGet("documents")]
    public async Task<IActionResult> Documents()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT ID, DOC_FILENAME, DOC_TYPE, DOC_DESC, DOC_EXT, Company, CreatedBy
            FROM Micro_DOCUMENTS WHERE company IN (SELECT DISTINCT l.company FROM all_agms l WHERE l.locked = 0)
            ORDER BY ID DESC
            """, ct: Ct)));
    }

    /// <summary>Downloads one of the active meeting's documents.</summary>
    [HttpGet("documents/{id}")]
    [Produces("application/octet-stream")]
    public async Task<IActionResult> Document(long id)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var doc = await cn.QueryFirstOrDefaultAsync<(byte[]? Data, string? Type, string? Name)>(Cmd("""
            SELECT DOC_DATA, DOC_TYPE, DOC_FILENAME FROM Micro_DOCUMENTS
            WHERE ID = @id AND company IN (SELECT DISTINCT l.company FROM all_agms l WHERE l.locked = 0)
            """, new { id }, Ct));
        if (doc.Data is null) return Fail("Document not found.", 404);
        return File(doc.Data, string.IsNullOrWhiteSpace(doc.Type) ? "application/octet-stream" : doc.Type, doc.Name ?? $"document-{id}");
    }

    /// <summary>Live feed messages for the active meeting (DashboardData.getLatestLiveFeeds).</summary>
    [HttpGet("live-feeds")]
    public async Task<IActionResult> LiveFeeds()
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            DECLARE @agm_id numeric(18,0) = (SELECT TOP 1 h.id FROM all_agms h WHERE h.locked = 0);
            SELECT W.*, FORMAT(W.[TimeStamp], 'HH:mm:ss tt', 'en-us') AS feedTm FROM LiveFeeds W
            WHERE agm_id = @agm_id ORDER BY W.[TimeStamp] DESC
            """, ct: Ct)));
    }

    /// <summary>Admin: post a live feed message (DashboardData.SendLiveFeed / udf_SendmyFeed).</summary>
    [HttpPost("live-feeds")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> SendLiveFeed(LiveFeedRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Feed)) return Fail("Enter the feed text.");
        await using var cn = await db.OpenEagmAsync(Ct);
        var p = new DynamicParameters();
        p.Add("@myFeed", req.Feed);
        p.Add("@myFeedStatus", dbType: DbType.String, size: 500, direction: ParameterDirection.Output);
        await cn.ExecuteAsync(Cmd("udf_SendmyFeed", p, Ct, type: CommandType.StoredProcedure));
        return Ok(new { myFeedStatus = p.Get<string?>("@myFeedStatus") });
    }
}
