using System.Collections.Concurrent;
using Dapper;
using EAGM.Api.Data;
using EAGM.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Controllers;

/// <summary>
/// Data for the reports that were Crystal Reports (.rpt) in the old Admin folder. Each endpoint runs one
/// file from Sql/Reports and returns its result sets by name; the client does the layout.
/// meetingId is all_agms.id and defaults to the active meeting.
/// </summary>
[Route("api/reports")]
[Authorize(Policy = Policies.Admin)]
public sealed class ReportsController(IDbConnectionFactory db) : ApiControllerBase
{
    /// <summary>full_vote.rpt: every vote with For/Against/Abstain shares, plus totals per resolution.</summary>
    [HttpGet("full-vote")]
    public Task<IActionResult> FullVote(long? meetingId) =>
        Run("full_vote", new { MeetingId = meetingId }, "meeting", "rows", "totals");

    /// <summary>no_vote_resolution.rpt: registered attendees who have not voted.</summary>
    [HttpGet("no-vote")]
    public Task<IActionResult> NoVote(long? meetingId) =>
        Run("no_vote", new { MeetingId = meetingId }, "meeting", "rows", "totals");

    /// <summary>rptBallot.rpt: ballot paper for one registered attendee.</summary>
    [HttpGet("ballot")]
    public Task<IActionResult> Ballot(long? meetingId, [FromQuery] string holder) =>
        Run("ballot", new { MeetingId = meetingId, Holder = holder }, "attendee", "resolutions");

    /// <summary>rptRegSlip.rpt: attendance confirmation slip for a shareholder or proxy.</summary>
    [HttpGet("registration-slip")]
    public Task<IActionResult> RegistrationSlip(long? meetingId, [FromQuery] string holder) =>
        Run("registration_slip", new { MeetingId = meetingId, Holder = holder }, "meeting", "attendee", "resolutions");

    /// <summary>rptRegSlipNon.rpt: attendance confirmation slip for a non-shareholder (by ID number).</summary>
    [HttpGet("registration-slip/non-holder")]
    public Task<IActionResult> RegistrationSlipNonHolder(long? meetingId, [FromQuery] string idNumber) =>
        Run("registration_slip_non_holder", new { MeetingId = meetingId, IdNumber = idNumber }, "meeting", "attendee");

    /// <summary>rptSumVoteGraph.rpt: votes per resolution with chart totals.</summary>
    [HttpGet("vote-graph")]
    public Task<IActionResult> VoteGraph(long? meetingId) =>
        Run("vote_graph", new { MeetingId = meetingId }, "meeting", "rows", "chart");

    /// <summary>sum_vote.rpt: summarised voting statistics.</summary>
    [HttpGet("summary-votes")]
    public Task<IActionResult> SummaryVotes(long? meetingId) =>
        Run("summary_votes", new { MeetingId = meetingId }, "meeting", "rows", "summary");

    /// <summary>votingResults.rpt: shares and % For/Against/Abstain per resolution (AGMResults).</summary>
    [HttpGet("voting-results")]
    public Task<IActionResult> VotingResults(long? meetingId) =>
        Run("voting_results", new { MeetingId = meetingId }, "meeting", "results");

    /// <summary>votingresultsNumber.rpt: as voting-results plus the number of people (AGMResultsReport).</summary>
    [HttpGet("voting-results/numbers")]
    public Task<IActionResult> VotingResultsNumbers(long? meetingId) =>
        Run("voting_results_numbers", new { MeetingId = meetingId }, "meeting", "results");

    /// <summary>votingresultsNumberH.rpt: show of hands (a proxy counts once).</summary>
    [HttpGet("voting-results/show-of-hands")]
    public Task<IActionResult> VotingResultsShowOfHands(long? meetingId) =>
        Run("voting_results_show_of_hands", new { MeetingId = meetingId }, "meeting", "results");

    /// <summary>Lists the report queries, so they can be copied into SSMS or another reporting tool.</summary>
    [HttpGet("queries")]
    public IActionResult Queries() =>
        Ok(ReportSql.Names.ToDictionary(n => n, ReportSql.Get));

    private static readonly HashSet<string> SingleRowSets = ["meeting", "attendee"];

    private async Task<IActionResult> Run(string report, object param, params string[] resultNames)
    {
        await using var cn = await db.OpenEagmAsync(Ct);
        await using var grid = await cn.QueryMultipleAsync(Cmd(ReportSql.Get(report), param, Ct, timeout: LongTimeout));

        var result = new Dictionary<string, object?> { ["report"] = report };
        foreach (var name in resultNames)
        {
            var rows = (await grid.ReadAsync()).ToList();
            result[name] = SingleRowSets.Contains(name) ? rows.FirstOrDefault() : rows;
        }
        return Ok(result);
    }
}

/// <summary>Loads the report queries embedded from Sql/Reports/*.sql.</summary>
public static class ReportSql
{
    private const string Prefix = "EAGM.Api.Sql.Reports.";
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static IEnumerable<string> Names =>
        typeof(ReportSql).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix) && n.EndsWith(".sql"))
            .Select(n => n[Prefix.Length..^4])
            .Order();

    public static string Get(string name) => Cache.GetOrAdd(name, static n =>
    {
        using var stream = typeof(ReportSql).Assembly.GetManifestResourceStream(Prefix + n + ".sql")
            ?? throw new InvalidOperationException($"Report query '{n}' is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
