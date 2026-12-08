-- Replaces Admin/votingresultsNumber.rpt (sumVoteRepNumber.aspx): "Summarized Vote Report (Numbers)".
-- Parameter: @MeetingId  all_agms.id; NULL = the active meeting.
-- Result sets: 1 meeting, 2 results from the AGMResultsReport view (shares, %, and number of people).
DECLARE @Agm numeric(18,0) = ISNULL(@MeetingId, (SELECT TOP 1 id FROM all_agms WHERE locked = 0));

-- 1. meeting
SELECT TOP 1 * FROM all_agms WHERE id = @Agm;

-- 2. results
SELECT agmNumber, resNum, restext, sharesFor, sharesAgainst, sharesAbstain, voteFor, voteAgainst, voteAbstain,
       ForPeople, AgainstPeople, AbstainPeople
FROM AGMResultsReport
WHERE agmNumber = @Agm
ORDER BY CONVERT(numeric(18,10), resNum);
