-- Replaces Admin/sum_vote.rpt: "Summarised Voting Statistics".
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting.
-- Result sets: 1 meeting, 2 vote rows, 3 summary per resolution and vote.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT id AS agm_id, company, agm_no, issued_shares, fnam, ISNULL(meeting_type, '') AS M_Type
FROM all_agms WHERE id = @Agm;

-- 2. rows
SELECT v.ResNum,
       LTRIM(RTRIM(ISNULL(m.forenames, '') + ' ' + ISNULL(m.surname, ''))) AS RepName,
       m.shareholder,
       m.shares,
       v.Vote
FROM Voters v
JOIN master m ON v.AgmNum = m.agm_id AND v.ShareholderNum = m.shareholder
WHERE m.agm_id = @Agm
ORDER BY CONVERT(numeric(18,4), v.ResNum), v.Vote DESC;

-- 3. summary ("Voters", "Shares", "% Total Shares" per resolution and vote)
SELECT v.ResNum,
       v.Vote,
       CASE v.Vote WHEN '1' THEN 'For' WHEN '2' THEN 'Against' WHEN '3' THEN 'Abstain' END AS VoteText,
       COUNT(DISTINCT m.shareholder)                                                      AS Voters,
       SUM(m.shares)                                                                      AS Shares,
       CAST(SUM(m.shares) / NULLIF(MAX(a.issued_shares), 0) * 100 AS numeric(18,4))       AS PercIssued
FROM Voters v
JOIN master m   ON v.AgmNum = m.agm_id AND v.ShareholderNum = m.shareholder
JOIN all_agms a ON a.id = m.agm_id
WHERE m.agm_id = @Agm
GROUP BY v.ResNum, v.Vote
ORDER BY CONVERT(numeric(18,4), v.ResNum), v.Vote DESC;
