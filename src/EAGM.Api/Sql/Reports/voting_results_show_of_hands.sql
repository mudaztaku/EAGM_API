-- Replaces Admin/votingresultsNumberH.rpt (sumVoteRepNumberH.aspx): "Summarized Vote Report (Show of hands)".
-- One hand per person: a proxy counts once however many shareholders it represents.
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting.
-- Result sets: 1 meeting, 2 hands For / Against / Abstain per resolution.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT TOP 1 * FROM all_agms WHERE id = @Agm;

-- 2. results
SELECT D.agm_id, D.ResNum, D.ResText, D.CountF, D.CountA, D.CountAbs
FROM (
    SELECT C.agm_id, C.ResNum, C.ResText, SUM(C.cf) AS CountF, SUM(C.ca) AS CountA, SUM(C.cab) AS CountAbs
    FROM (
        SELECT agm_id, ResNum, ResText, Vote, COUNT(DISTINCT pList) AS votes,
               CASE WHEN Vote = '1' THEN COUNT(DISTINCT pList) ELSE 0 END AS cf,
               CASE WHEN Vote = '2' THEN COUNT(DISTINCT pList) ELSE 0 END AS ca,
               CASE WHEN Vote = '3' THEN COUNT(DISTINCT pList) ELSE 0 END AS cab
        FROM (
            SELECT ShareholderNum, ResNum, AgmNum, ResText, RTRIM(LTRIM(Vote)) AS Vote
            FROM Voters
            WHERE ResultsCommitted = 1
            GROUP BY ResNum, AgmNum, Vote, ResText, ShareholderNum
        ) A
        JOIN (
            SELECT shareholder, Rep_type, agm_id,
                   CASE WHEN Rep_type = 'PROXY' THEN ProxyUserid ELSE CONVERT(nvarchar(50), shareholder) END AS pList
            FROM [MASTER]
        ) B ON CONVERT(nvarchar(50), B.agm_id) = A.AgmNum AND A.ShareholderNum = CONVERT(nvarchar(50), B.shareholder)
        GROUP BY agm_id, ResNum, ResText, Vote
    ) C
    GROUP BY C.agm_id, C.ResNum, C.ResText
) D
WHERE D.agm_id = @Agm
ORDER BY CONVERT(numeric(18,10), D.ResNum);
