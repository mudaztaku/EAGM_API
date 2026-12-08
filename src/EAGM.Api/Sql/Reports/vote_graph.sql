-- Replaces Admin/rptSumVoteGraph.rpt (graphVote.aspx?meeting_id=...): "GRAPHICAL SUMMARISED VOTING STATISTICS".
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting.
-- Result sets: 1 meeting, 2 vote rows, 3 chart data (per resolution and vote).
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT id AS agm_id, company, agm_no, issued_shares, fnam, ISNULL(meeting_type, '') AS M_Type
FROM all_agms WHERE id = @Agm;

-- 2. rows   PercIssued = {@perctotshare} = shares / issued shares * 100
SELECT v.ResNum,
       CASE v.Vote WHEN '1' THEN 'For' WHEN '2' THEN 'Against' WHEN '3' THEN 'Abstain' END AS Vote,
       r.description,
       LTRIM(RTRIM(ISNULL(m.forenames, '') + ' ' + ISNULL(m.surname, '')))              AS RepName,
       m.shareholder,
       m.shares,
       CAST(m.shares / NULLIF(a.issued_shares, 0) * 100 AS numeric(18,4))                AS PercIssued
FROM Voters v
JOIN [master] m    ON v.ShareholderNum = m.shareholder AND v.AgmNum = m.agm_id
JOIN resolutions r ON v.AgmNum = r.agm_id AND v.ResNum = r.resolution_no
JOIN all_agms a    ON a.id = m.agm_id
WHERE m.agm_id = @Agm
ORDER BY CONVERT(numeric(18,4), v.ResNum), Vote DESC;

-- 3. chart data (group footers: voters, shares and % of issued shares per resolution and vote)
SELECT v.ResNum,
       r.description,
       CASE v.Vote WHEN '1' THEN 'For' WHEN '2' THEN 'Against' WHEN '3' THEN 'Abstain' END AS Vote,
       COUNT(DISTINCT m.shareholder)                                                      AS Voters,
       SUM(m.shares)                                                                      AS Shares,
       CAST(SUM(m.shares) / NULLIF(MAX(a.issued_shares), 0) * 100 AS numeric(18,4))       AS PercIssued
FROM Voters v
JOIN [master] m    ON v.ShareholderNum = m.shareholder AND v.AgmNum = m.agm_id
JOIN resolutions r ON v.AgmNum = r.agm_id AND v.ResNum = r.resolution_no
JOIN all_agms a    ON a.id = m.agm_id
WHERE m.agm_id = @Agm
GROUP BY v.ResNum, r.description, v.Vote
ORDER BY CONVERT(numeric(18,4), v.ResNum), Vote DESC;
