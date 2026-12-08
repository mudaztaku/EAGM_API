-- Replaces Admin/no_vote_resolution.rpt (noVoteReport.aspx?meeting_id=...): "NO VOTES REPORT".
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting.
-- Result sets: 1 meeting header, 2 registered attendees who have not voted, 3 totals.
-- Note: the .rpt excluded anyone who had voted in ANY meeting; this only looks at votes in @MeetingId.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT id AS agm_id, company, agm_no, issued_shares, fnam, ISNULL(meeting_type, '') AS M_Type
FROM all_agms WHERE id = @Agm;

-- 2. rows   PercAll = {@percshare} = shares / issued shares * 100
SELECT m.shareholder                                                             AS HolderNo,
       LTRIM(RTRIM(ISNULL(m.forenames, '') + ' ' + ISNULL(m.surname, '')))      AS Holder,
       m.shares,
       m.Rep_Type                                                                AS RepType,
       m.proxy_name,
       CAST(m.shares / NULLIF(a.issued_shares, 0) * 100 AS numeric(18,4))        AS PercAll
FROM master m
JOIN all_agms a ON a.id = m.agm_id
WHERE m.registered = 1
  AND m.agm_id = @Agm
  AND CONVERT(nvarchar(50), m.shareholder) NOT IN
      (SELECT v.ShareholderNum FROM Voters v WHERE v.AgmNum = CONVERT(nvarchar(50), @Agm) AND v.ShareholderNum IS NOT NULL)
ORDER BY Holder;

-- 3. totals
SELECT COUNT(*) AS Holders, SUM(m.shares) AS TotalShares,
       CAST(SUM(m.shares) / NULLIF(MAX(a.issued_shares), 0) * 100 AS numeric(18,4)) AS PercAll
FROM master m
JOIN all_agms a ON a.id = m.agm_id
WHERE m.registered = 1
  AND m.agm_id = @Agm
  AND CONVERT(nvarchar(50), m.shareholder) NOT IN
      (SELECT v.ShareholderNum FROM Voters v WHERE v.AgmNum = CONVERT(nvarchar(50), @Agm) AND v.ShareholderNum IS NOT NULL);
