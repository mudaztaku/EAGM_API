-- Replaces Admin/rptRegSlip.rpt (rptSilentPrint.aspx?HolderType=Holder): "ATTENDANCE CONFIRMATION SLIP" for a shareholder/proxy.
-- Parameters: @MeetingId  all_agms.id (NULL = active meeting); @Holder  master.shareholder.
-- Result sets: 1 meeting, 2 attendee, 3 resolutions (the "resol" subreport).
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting  ("WELCOME TO {fnam} {M_Typpo} No. {agm_no}")
SELECT id AS agm_id, company, fnam, agm_no, issued_shares, [date], Meeting_Type,
       CASE WHEN Meeting_Type = 'AGM' THEN 'ANNUAL GENERAL MEETING'
            WHEN Meeting_Type = 'EGM' THEN 'EXTRAORDINARY GENERAL MEETING' ELSE Meeting_Type END AS M_Typpo
FROM all_agms WHERE id = @Agm;

-- 2. attendee  ("Your CDS No. is", "No. of Shares", "Proxy")
SELECT TOP 1 m.forenames, m.agm_id, m.surname, m.shares, m.shareholder, ISNULL(m.proxy_name, '') AS Proxy_Name
FROM master m
WHERE m.shareholder = @Holder AND m.agm_id = @Agm;

-- 3. resolutions
SELECT r.resolution_no, r.description
FROM resolutions r
WHERE r.agm_id = @Agm
ORDER BY r.SEQ;
