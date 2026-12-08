using System.ComponentModel.DataAnnotations;
using System.Data;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using EAGM.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers;

/// <summary>Vote values as stored in Voters.Vote.</summary>
public enum VoteChoice
{
    For = 1,
    Against = 2,
    Abstain = 3,
}

public sealed record VoteRequest([Required] string Seq, [Required] VoteChoice Vote);

/// <param name="Tid">master.tid of the shareholder the proxy is voting for (from GET proxy/resolutions/{seq}/holders).</param>
public sealed record ProxyVoteRequest([Required] string Seq, [Required] string Tid, [Required] VoteChoice Vote);

/// <summary>
/// Voting during the meeting (the vote buttons on CDN/rptDashBoard.aspx and the voting methods of
/// DashboardData.asmx). The shareholder or proxy is always taken from the token, never from the request.
/// </summary>
[Route("api/voting")]
public sealed class VotingController(IDbConnectionFactory db, MeetingService meetings) : ApiControllerBase
{
    /// <summary>
    /// Resolutions for the active meeting as the caller's role sees them (DashboardData.getResolutionsAll):
    /// admins see all with their activation state; shareholders see activated ones within their voting range;
    /// others see activated ones. MyVote is the caller's current vote (0 = none, 1 For, 2 Against, 3 Abstain).
    /// </summary>
    [HttpGet("resolutions")]
    public async Task<IActionResult> Resolutions()
    {
        var holderNo = (await meetings.GetRegisteredShareholderNumberAsync(CurrentUsername, Ct)).ToString();
        var role = CurrentRole;

        var filter = role switch
        {
            Roles.Admin => "",
            Roles.Shareholder => """
                AND ISNULL(T.AtivateVoting, 0) = 1
                AND CASE WHEN T.VotingCriteria = 'RANGE'
                          AND (@SharesPerc < ISNULL(T.RangeFrom, 0) OR @SharesPerc > ISNULL(T.RangeTo, 0)) THEN 0 ELSE 1 END = 1
                """,
            _ => "AND ISNULL(T.AtivateVoting, 0) = 1",
        };

        var sql = $"""
            DECLARE @agm_id numeric(18,0) = (SELECT TOP 1 h.id FROM all_agms h WHERE h.locked = 0);
            DECLARE @SharesPerc numeric(18,4) =
                ((SELECT TOP 1 h.shares FROM [MASTER] h WHERE h.agm_id = @agm_id AND CONVERT(nvarchar(50), h.shareholder) = @holderNo)
                 / NULLIF((SELECT TOP 1 h.issued_shares FROM all_agms h WHERE h.locked = 0), 0)) * 100;
            SELECT a.resolution_no AS ResolutionNo, a.ResEnglish AS Description, a.SEQ AS Seq,
                   a.ResStatus, a.IsVotingActive, a.IsElection, CONVERT(int, ISNULL(b.Vote, 0)) AS MyVote
            FROM (
                SELECT T.resolution_no, T.[DESCRIPTION] AS ResEnglish, T.SEQ, T.agm_id,
                       CASE ISNULL(T.AtivateVoting, 0) WHEN 0 THEN 'Activate' ELSE 'De-Activate' END AS ResStatus,
                       CONVERT(bit, ISNULL(T.AtivateVoting, 0)) AS IsVotingActive,
                       CONVERT(bit, CASE WHEN T.Votecategory = 'Election' THEN 1 ELSE 0 END) AS IsElection
                FROM resolutions T
                WHERE T.agm_id = @agm_id {filter}
            ) a
            LEFT OUTER JOIN (SELECT H.AgmNum, H.ResNum, H.ShareholderNum, H.Vote FROM Voters H WHERE H.ShareholderNum = @holderNo) b
                ON a.resolution_no = b.ResNum AND CONVERT(nvarchar, a.agm_id) = b.AgmNum
            ORDER BY a.SEQ
            """;

        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(sql, new { holderNo }, Ct)));
    }

    /// <summary>
    /// A shareholder votes on a resolution (DashboardData.VoteForRes / VoteAgainstRes / VoteAbstainRes,
    /// all of which call udf_SendVote). The shareholder number is the one linked to the token's user and
    /// registered for the active meeting.
    /// </summary>
    [HttpPost("vote")]
    public async Task<IActionResult> Vote(VoteRequest req)
    {
        var holder = await meetings.GetRegisteredShareholderNumberAsync(CurrentUsername, Ct);
        if (holder == 0)
            return Fail("You are not registered as a shareholder for the active meeting.", 403);

        var status = await RunVoteProcAsync("udf_SendVote", new() { ["@ResSEQ"] = req.Seq, ["@ResSHAREHOLDER"] = holder.ToString(), ["@ResVote"] = ((int)req.Vote).ToString() });
        return Ok(new { voteStatus = status });
    }

    /// <summary>
    /// The shareholders this proxy represents, with their current vote on one resolution
    /// (DashboardData.getResProxyVoting).
    /// </summary>
    [HttpGet("proxy/resolutions/{seq}/holders")]
    public async Task<IActionResult> ProxyHolders(string seq)
    {
        const string sql = """
            DECLARE @agm_id numeric(18,0) = (SELECT TOP 1 h.id FROM all_agms h WHERE h.locked = 0);
            SELECT W.*, a.*, CONVERT(int, ISNULL(b.Vote, 0)) AS myVote
            FROM (SELECT T.shareholder, T.surname, T.agm_id AS holder_agm_id, T.shares, T.tid FROM [master] T WHERE T.ProxyUserid = @ProxyUserid) W
            JOIN (
                SELECT resolution_no, [DESCRIPTION] AS ResEnglish, ResSwahili, SEQ,
                       CASE ISNULL(AtivateVoting, 0) WHEN 0 THEN 'Activate' ELSE 'De-Activate' END AS ResStatus, agm_id
                FROM resolutions WHERE agm_id = @agm_id
            ) a ON CONVERT(nvarchar, a.agm_id) = CONVERT(nvarchar, W.holder_agm_id)
            LEFT OUTER JOIN (SELECT H.AgmNum, H.ResNum, H.ShareholderNum, H.Vote FROM Voters H) b
                ON a.resolution_no = b.ResNum AND CONVERT(nvarchar, a.agm_id) = b.AgmNum
               AND b.ShareholderNum = CONVERT(nvarchar, W.shareholder)
            WHERE CONVERT(nvarchar, a.SEQ) = @Seq
            ORDER BY W.shares DESC
            """;
        await using var cn = await db.OpenEagmAsync(Ct);
        return Ok(await cn.QueryAsync(Cmd(sql, new { ProxyUserid = CurrentUsername, Seq = seq }, Ct)));
    }

    /// <summary>
    /// A proxy votes for one of the shareholders it represents (DashboardData.VoteForProxyRes etc. → udf_SendProxyVote).
    /// The shareholder row must belong to this proxy in the active meeting.
    /// </summary>
    [HttpPost("proxy/vote")]
    public async Task<IActionResult> ProxyVote(ProxyVoteRequest req)
    {
        await using (var cn = await db.OpenEagmAsync(Ct))
        {
            var owns = await cn.ExecuteScalarAsync<int>(Cmd("""
                SELECT COUNT(1) FROM [master] WHERE CONVERT(nvarchar(50), tid) = @tid AND ProxyUserid = @proxy
                  AND agm_id IN (SELECT id FROM all_agms WHERE locked = 0)
                """, new { tid = req.Tid, proxy = CurrentUsername }, Ct));
            if (owns == 0) return Fail("That shareholder is not represented by you in the active meeting.", 403);
        }

        var status = await RunVoteProcAsync("udf_SendProxyVote", new() { ["@ResSEQ"] = req.Seq, ["@ResSHAREHOLDER"] = req.Tid, ["@ResVote"] = ((int)req.Vote).ToString() });
        return Ok(new { voteStatus = status });
    }

    /// <summary>A proxy casts the same vote for every shareholder it represents (udf_SendProxyVoteALL).</summary>
    [HttpPost("proxy/vote-all")]
    public async Task<IActionResult> ProxyVoteAll(VoteRequest req)
    {
        var status = await RunVoteProcAsync("udf_SendProxyVoteALL", new() { ["@ResSEQ"] = req.Seq, ["@ResPROXY"] = CurrentUsername, ["@ResVote"] = ((int)req.Vote).ToString() });
        return Ok(new { voteStatus = status });
    }

    /// <summary>Admin: switch voting on/off for a resolution (DashboardData.ActionResolution).</summary>
    [HttpPost("resolutions/{seq}/toggle")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> ToggleVoting(string seq)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        var row = await cn.QueryFirstOrDefaultAsync(Cmd("""
            UPDATE Resolutions SET AtivateVoting = CASE WHEN ISNULL(AtivateVoting, 0) = 0 THEN 1 ELSE 0 END WHERE SEQ = @seq;
            SELECT CASE ISNULL(AtivateVoting, 0) WHEN 0 THEN 'Activate' ELSE 'De-Activate' END AS ResStatus,
                   CONVERT(bit, ISNULL(AtivateVoting, 0)) AS IsVotingActive
            FROM Resolutions WHERE SEQ = @seq
            """, new { seq }, Ct));
        return row is null ? Fail("Resolution not found.", 404) : Ok(row);
    }

    private async Task<string?> RunVoteProcAsync(string proc, Dictionary<string, string> inputs)
    {
        var p = new DynamicParameters();
        foreach (var (name, value) in inputs) p.Add(name, value);
        p.Add("@VoteStatus", dbType: DbType.String, size: 500, direction: ParameterDirection.Output);
        await using var cn = await db.OpenEagmAsync(Ct);
        await cn.ExecuteAsync(Cmd(proc, p, Ct, type: CommandType.StoredProcedure));
        return p.Get<string?>("@VoteStatus");
    }
}
