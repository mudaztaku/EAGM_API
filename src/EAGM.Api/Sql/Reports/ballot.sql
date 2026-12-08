-- Replaces Admin/rptBallot.rpt (rptBallotPrint.aspx?agm=...&HolderNo=...): "AGM Ballot" for one attendee.
-- Parameters: @MeetingId  all_agms.id (NULL = active meeting); @Holder  master.shareholder.
-- Result sets: 1 the attendee (ballot header), 2 resolutions to vote on.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. attendee  ("CDS No.", "Name", "Address", "Proxy", "Shares", "{company} AGM Ballot")
SELECT TOP 1 m.agm_id, m.company, m.shareholder, m.surname, m.forenames, m.address, m.shares,
       m.proxy_name AS Prxy, m.Rep_type, m.vote_code
FROM [master] m
WHERE m.registered = 1 AND m.shareholder = @Holder AND m.agm_id = @Agm;

-- 2. resolutions (For / Against / Abstain columns are blank boxes on the printed ballot)
SELECT r.resolution_no, r.description, r.SEQ
FROM resolutions r
WHERE r.agm_id = @Agm
  AND EXISTS (SELECT 1 FROM [master] m WHERE m.registered = 1 AND m.shareholder = @Holder AND m.agm_id = @Agm)
ORDER BY r.SEQ;
