-- Replaces Admin/full_vote.rpt (FullVoteReport.aspx?meeting_id=...): "VOTING DETAILS".
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting (locked = 0).
-- Result sets: 1 meeting header, 2 vote rows, 3 totals per resolution.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting (report header: "{fnam} {M_Type} No. {agm_no} VOTING DETAILS", "Total Issued Shares")
SELECT id AS agm_id, company, agm_no, issued_shares, fnam, ISNULL(meeting_type, '') AS M_Type
FROM all_agms WHERE id = @Agm;

-- 2. rows (detail lines, grouped by resolution then vote id)
--    PercAll = {@percshare} = shares / total shares that voted on the resolution * 100
SELECT CONVERT(numeric(18,4), v.ResNum)                                         AS resGrpno,
       v.ResNum,
       v.Vote,
       CASE v.Vote WHEN '1' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END     AS SharesFor,
       CASE v.Vote WHEN '2' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END     AS SharesAgainst,
       CASE v.Vote WHEN '3' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END     AS SharesAbstain,
       LTRIM(RTRIM(ISNULL(m.surname, '') + ' ' + ISNULL(m.forenames, '')))      AS RepName,
       m.shareholder,
       m.shares,
       m.Rep_Type                                                                AS rep_type,
       v.id,
       CASE WHEN m.Rep_Type = 'PROXY' THEN m.proxy_name ELSE '' END              AS ProxyN,
       t.tot_vote_shares,
       CAST(m.shares / NULLIF(t.tot_vote_shares, 0) * 100 AS numeric(18,4))      AS PercAll
FROM Voters v
JOIN master m ON v.AgmNum = m.agm_id AND v.ShareholderNum = m.shareholder
JOIN (SELECT SUM(CONVERT(numeric(18,0), shares)) AS tot_vote_shares, ResNum
      FROM Voters WHERE AgmNum = CONVERT(nvarchar(50), @Agm) GROUP BY ResNum) t ON t.ResNum = v.ResNum
WHERE m.agm_id = @Agm
ORDER BY resGrpno, v.id DESC;

-- 3. totals per resolution (group footer "TOTALS")
SELECT CONVERT(numeric(18,4), v.ResNum)                                              AS resGrpno,
       v.ResNum,
       COUNT(m.shareholder)                                                          AS Voters,
       SUM(CASE v.Vote WHEN '1' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END)    AS SharesFor,
       SUM(CASE v.Vote WHEN '2' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END)    AS SharesAgainst,
       SUM(CASE v.Vote WHEN '3' THEN CONVERT(numeric(18,0), v.Shares) ELSE 0 END)    AS SharesAbstain,
       SUM(m.shares)                                                                 AS TotalShares
FROM Voters v
JOIN master m ON v.AgmNum = m.agm_id AND v.ShareholderNum = m.shareholder
WHERE m.agm_id = @Agm
GROUP BY v.ResNum
ORDER BY resGrpno;
