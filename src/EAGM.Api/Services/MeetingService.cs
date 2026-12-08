using Dapper;
using EAGM.Api.Data;
using static EAGM.Api.Data.DbExtensions;

namespace EAGM.Api.Services;

public sealed class ActiveMeeting
{
    public long Id { get; set; }
    public string Company { get; set; } = "";
    public string? Fnam { get; set; }
    public string? AgmNo { get; set; }
    public DateTime? Date { get; set; }
    public string? DateText { get; set; }
    public string? MeetingType { get; set; }
    public string? MeetingTypeText { get; set; }
    public string? MeetingTime { get; set; }
    public decimal? IssuedShares { get; set; }
    public string? Title { get; set; }
}

/// <summary>
/// The "active meeting" is the all_agms row with locked = 0 (the old pages all looked it up the same way).
/// Also holds the holder/proxy lookups that several old pages repeated.
/// </summary>
public sealed class MeetingService(IDbConnectionFactory db)
{
    public async Task<ActiveMeeting?> GetActiveAsync(CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        return await cn.QueryFirstOrDefaultAsync<ActiveMeeting>(Cmd("""
            SELECT TOP 1
                   CONVERT(bigint, id)                          AS Id,
                   company                                      AS Company,
                   fnam                                         AS Fnam,
                   CONVERT(nvarchar(50), agm_no)                AS AgmNo,
                   [date]                                       AS [Date],
                   FORMAT([date], 'dd MMM yyyy', 'en-US')       AS DateText,
                   Meeting_type                                 AS MeetingType,
                   CASE WHEN Meeting_type = 'AGM' THEN 'ANNUAL GENERAL MEETING'
                        WHEN Meeting_Type = 'CreditorMeeting' THEN 'Creditor Meeting'
                        WHEN Meeting_Type = 'ShareholderMeeting' THEN 'Shareholder Meeting'
                        ELSE 'EXTRA ORDINARY GENERAL MEETING' END AS MeetingTypeText,
                   CONVERT(nvarchar(50), MeetingTime)           AS MeetingTime,
                   CONVERT(decimal(38, 0), issued_shares)       AS IssuedShares,
                   'WELCOME TO ' + ISNULL(fnam, '') + ' '
                     + CASE WHEN Meeting_type = 'AGM' THEN 'ANNUAL GENERAL MEETING'
                            WHEN Meeting_Type = 'CreditorMeeting' THEN 'Creditor Meeting'
                            WHEN Meeting_Type = 'ShareholderMeeting' THEN 'Shareholder Meeting'
                            ELSE 'EXTRA ORDINARY GENERAL MEETING' END
                     + ' No. ' + CONVERT(nvarchar(50), agm_no) + ' on ' + FORMAT([date], 'dd MMM yyyy', 'en-US')
                     + ' at ' + ISNULL(CONVERT(nvarchar(50), MeetingTime), '') AS Title
            FROM all_agms
            WHERE locked = 0
            """, ct: ct));
    }

    public async Task<long?> GetActiveIdAsync(CancellationToken ct) => (await GetActiveAsync(ct))?.Id;

    /// <summary>
    /// The shareholder number linked to a login that is registered for the active meeting
    /// (getLoggedINShareholderNumberToVote). Returns 0 when there is none, like the old code.
    /// </summary>
    public async Task<long> GetRegisteredShareholderNumberAsync(string username, CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        var holder = await cn.QueryFirstOrDefaultAsync<long?>(Cmd("""
            SELECT TOP 1 CONVERT(bigint, A.Shareholder)
            FROM usermanagement A
            JOIN [master] B ON A.Shareholder = B.shareholder
            WHERE A.userid = @username
              AND B.agm_id IN (SELECT C.id FROM all_agms C WHERE C.locked = 0)
              AND B.registered = 1
            """, new { username }, ct));
        return holder ?? 0;
    }

    /// <summary>UserManageMent.Shareholder for a login (getLoggedInShareholderNoREG).</summary>
    public async Task<long> GetLinkedShareholderNumberAsync(string username, CancellationToken ct)
    {
        await using var cn = await db.OpenEagmAsync(ct);
        var holder = await cn.QueryFirstOrDefaultAsync<long?>(Cmd(
            "SELECT TOP 1 CONVERT(bigint, Shareholder) FROM usermanagement WHERE userid = @username",
            new { username }, ct));
        return holder ?? 0;
    }
}
