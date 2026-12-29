insert into HamEvents (EventType, Name, Description, Url, StartDate, EndDate, LogDueDate, QslDueDate, QslInfo, Comments, CallSigns)
values (
 'E' -- C - contest, E - special event, D - DXpedition
 -- Name
,'250th Anniversary BATTLE OF TRENTON'
-- Description
,'To commemorate the 250th Anniversary of the historic Battle of Trenton that saved the American Revolution, the Delaware Valley Radio Association will operate special event stations on the days of those battles from its club station'
-- Url
,'http://www.w2zq.com/w2t'
-- StartDate
,'2026-12-26'
-- EndDate
,'2026-12-31'
-- LogDueDate
,null
-- QslDueDate
,'2027-01-07'
-- QslInfo
,'W2T - PO Box 7024 West Trenton, NJ 08628-0024'
-- Comments
,null
-- CallSigns
,'|W2T|W2P|'
)

/*
select distinct e.* from HamEvents e
inner join HamEventContacts c on e.HamEventId = c.HamEventId
inner join TABLE_HRD_CONTACTS_V01 l on c.LogId = l.COL_PRIMARY_KEY and l.COL_QSL_SENT in ('N','Q')
where qslduedate is not null
and QslDueDate < getdate()
order by QslDueDate
*/

--update HamEvents set QslDueDate = null where HamEventId = 14
