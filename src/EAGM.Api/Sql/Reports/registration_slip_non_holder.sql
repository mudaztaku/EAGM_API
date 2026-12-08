-- Replaces Admin/rptRegSlipNon.rpt (rptSilentPrint.aspx?HolderType=Non): "ATTENDANCE CONFIRMATION SLIP" for a non-shareholder.
-- Parameters: @MeetingId  all_agms.id (NULL = active meeting); @IdNumber  master.short (national ID).
-- Result sets: 1 meeting, 2 attendee.
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT id AS agm_id, company, fnam, agm_no, issued_shares, [date], Meeting_Type,
       CASE WHEN Meeting_Type = 'AGM' THEN 'ANNUAL GENERAL MEETING'
            WHEN Meeting_Type = 'EGM' THEN 'EXTRAORDINARY GENERAL MEETING' ELSE Meeting_Type END AS M_Typpo
FROM all_agms WHERE id = @Agm;

-- 2. attendee  ("Your ID No. is {Short}", "Company {forenames}")
SELECT TOP 1 m.Short, m.forenames, m.agm_id, m.surname, m.shares, m.shareholder, ISNULL(m.proxy_name, '') AS Proxy_Name
FROM master m
WHERE m.short = @IdNumber AND m.agm_id = @Agm AND m.shareholder = '999999';
