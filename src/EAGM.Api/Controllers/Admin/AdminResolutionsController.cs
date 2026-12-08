using System.ComponentModel.DataAnnotations;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers.Admin;

public sealed record ResolutionRequest([Required] string ResolutionNo, [Required] string Description, string? DescriptionSwahili);
public sealed record ResolutionUpdateRequest([Required] string Description, string? DescriptionSwahili);
public sealed record CaptureVoteRequest([Required] string Shareholder, [Required] string ResolutionNo, [Required] VoteChoice Vote);

/// <summary>
/// Replaces Admin/CaptureResolutions.aspx (resolutions of the active meeting) and Admin/CaptureVotes.aspx
/// (votes captured by an administrator for a registered attendee, e.g. from a paper ballot).
/// </summary>
[Route("api/admin")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminResolutionsController(IDbConnectionFactory db, MeetingService meetings) : ApiControllerBase
{
    /// <summary>Resolutions of the active meeting, optionally filtered by number or text.</summary>
    [HttpGet("resolutions")]
    public async Task<IActionResult> List([FromQuery] string? search)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT resolution_no AS ID, [description] AS Resolution, ResSwahili, SEQ
            FROM resolutions
            WHERE agm_id = @agm
              AND (@search IS NULL OR ISNULL(resolution_no, '') + ' ' + CONVERT(nvarchar(max), ISNULL([description], '')) + ' '
                   + CONVERT(nvarchar(max), ISNULL(ResSwahili, '')) LIKE '%' + @search + '%')
            ORDER BY SEQ ASC
            """, new { agm, search = string.IsNullOrWhiteSpace(search) ? null : search.Trim() }, Ct)));
    }

    [HttpGet("resolutions/{resolutionNo}")]
    public async Task<IActionResult> Get(string resolutionNo)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var row = await cn.QueryFirstOrDefaultAsync(Cmd(
            "SELECT * FROM resolutions WHERE agm_id = @agm AND resolution_no = @resolutionNo", new { agm, resolutionNo }, Ct));
        return row is null ? Fail("Resolution Not Found.", 404) : Ok(row);
    }

    /// <summary>Adds a resolution to the active meeting. The number must be numeric and unique within the meeting.</summary>
    [HttpPost("resolutions")]
    public async Task<IActionResult> Create(ResolutionRequest req)
    {
        var number = req.ResolutionNo.Trim();
        if (!decimal.TryParse(number, out _)) return Fail("Resolution number should be numeric");
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();

        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("""
            IF NOT EXISTS (SELECT 1 FROM resolutions WHERE agm_id = @agm AND resolution_no = @number)
                INSERT INTO resolutions (CreatedBy, agm_id, resolution_no, [description], ResSwahili)
                VALUES (@by, @agm, @number, @description, @swahili);
            """, new { by = CurrentUsername, agm, number, description = req.Description, swahili = req.DescriptionSwahili ?? "" }, Ct));
        return n == 0 ? Fail("Resolution has already been added", 409) : Done("Resolution added");
    }

    [HttpPut("resolutions/{resolutionNo}")]
    public async Task<IActionResult> Update(string resolutionNo, ResolutionUpdateRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("""
            UPDATE resolutions SET ResSwahili = @swahili, [description] = @description WHERE resolution_no = @resolutionNo AND agm_id = @agm
            """, new { swahili = req.DescriptionSwahili ?? "", description = req.Description, resolutionNo, agm }, Ct));
        return n == 0 ? Fail("Resolution Not Found.", 404) : Done("Resolution updated");
    }

    [HttpDelete("resolutions/{resolutionNo}")]
    public async Task<IActionResult> Delete(string resolutionNo)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        var n = await cn.ExecuteAsync(Cmd("DELETE FROM resolutions WHERE agm_id = @agm AND resolution_no = @resolutionNo", new { agm, resolutionNo }, Ct));
        return n == 0 ? Fail("Resolution Not Found.", 404) : Done("Resolution deleted");
    }

    // ---------- vote capture (CaptureVotes.aspx) ----------

    /// <summary>Registered attendees of the active meeting matching a name or holder number.</summary>
    [HttpGet("votes/attendees")]
    public async Task<IActionResult> Attendees([FromQuery, Required] string search)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT DISTINCT shareholder, ISNULL(surname, '') + ' ' + ISNULL(forenames, '') AS namess
            FROM master
            WHERE ISNULL(surname, '') + ' ' + ISNULL(forenames, '') + ' ' + CONVERT(nvarchar, shareholder) LIKE '%' + @search + '%'
              AND registered = 1 AND agm_id = @agm
            """, new { agm, search = search.Trim() }, Ct)));
    }

    /// <summary>Resolutions the attendee has not voted on yet.</summary>
    [HttpGet("votes/attendees/{shareholder}/open-resolutions")]
    public async Task<IActionResult> OpenResolutions(string shareholder)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd("""
            SELECT resolution_no, [description] AS fnam FROM resolutions
            WHERE agm_id = @agm
              AND resolution_no NOT IN (SELECT ResNum FROM Voters WHERE AgmNum = CONVERT(nvarchar(50), @agm) AND ShareholderNum = @shareholder)
            ORDER BY SEQ
            """, new { agm, shareholder }, Ct)));
    }

    /// <summary>Records a vote for a registered attendee (rep_vote + committed Voters row). One vote per resolution.</summary>
    [HttpPost("votes")]
    public async Task<IActionResult> CaptureVote(CaptureVoteRequest req)
    {
        var agm = await meetings.GetActiveIdAsync(Ct);
        if (agm is null) return NoActiveMeeting();
        await using var cn = await db.OpenEagmAsync(Ct);

        var shares = await cn.QueryFirstOrDefaultAsync<string?>(Cmd("""
            SELECT TOP 1 CONVERT(nvarchar(50), shares) FROM master WHERE shareholder = @Shareholder AND agm_id = @agm AND registered = 1
            """, new { req.Shareholder, agm }, Ct));
        if (shares is null) return Fail("Attendee is not registered for the active meeting.", 404);

        var resText = await cn.QueryFirstOrDefaultAsync<string?>(Cmd(
            "SELECT [description] FROM resolutions WHERE agm_id = @agm AND resolution_no = @ResolutionNo", new { agm, req.ResolutionNo }, Ct));
        if (resText is null) return Fail("Resolution Not Found.", 404);

        var vote = ((int)req.Vote).ToString();
        var n = await cn.ExecuteAsync(Cmd("""
            IF NOT EXISTS (SELECT 1 FROM Voters WHERE AgmNum = CONVERT(nvarchar(50), @agm) AND ShareholderNum = @Shareholder
                           AND ResNum = @ResolutionNo AND Vote IS NOT NULL)
            BEGIN
                INSERT INTO rep_vote (meeting_id, shareholder, resolution_no, vote, resolution_text, shares)
                VALUES (@agm, @Shareholder, @ResolutionNo, @vote, @resText, @shares);
                INSERT INTO Voters (ResultsCommitted, [Shares], [Vote], [ShareholderNum], [AgmNum], [ResNum], [ResText])
                VALUES (1, @shares, @vote, @Shareholder, @agm, @ResolutionNo, @resText);
            END
            """, new { agm, req.Shareholder, req.ResolutionNo, vote, resText, shares }, Ct));
        return n == 0 ? Fail("Shareholder has already voted on this resolution", 409) : Done("Vote captured");
    }
}
