using System.Net;
using AF0E.Common.Radio;
using AF0E.Common.Utils;
using AF0E.DB;
using AF0E.DB.Models;
using Logbook.Api.Extensions;
using Logbook.Api.Models;
using Logbook.Api.Realtime;
using Logbook.Api.Responses;
using Logbook.Api.Security;
using Logbook.Api.Services;
using Logbook.Api.Validators;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using AF0E.Services.Qrz;

namespace Logbook.Api.Handlers;

public static partial class LogbookHandlers
{
    public static async Task<List<QsoSummary>> GetLogByCall(string call, HrdDbContext dbContext)
    {
        return [.. (await dbContext.Log.Where(x => x.ColCall == call).OrderByDescending(x => x.ColTimeOn).ToListAsync()).Select(x => new QsoSummary(x))];
    }

    public static async Task<List<string>> GetPartialLookup(string call, int maxResults, HrdDbContext dbContext)
    {
        if (string.IsNullOrEmpty(call))
            return [];

        // select top({maxResults * 5}) is a nasty hack, but I can't figure out how to make this work any other way
        return await dbContext.Database.SqlQuery<string>($"""
                                                          select distinct top({maxResults}) COL_CALL
                                                            from (select top({maxResults * 5}) col_call
                                                                    from TABLE_HRD_CONTACTS_V01
                                                                   where COL_CALL like {WebUtility.UrlDecode(call) + "%"}
                                                                   order by COL_TIME_ON desc) as a
                                                          """).ToListAsync();
    }

    public static async Task<LogSearchResponse> GetLog(string? call, int? skip, int? take, string? sort, int? orderBy, string? begin, string? end, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext)
    {
        const int DEFAULT_PAGE_SIZE = 50;
        const int MAX_PAGE_SIZE = 500;

        skip ??= 0;
        if (take is null or > MAX_PAGE_SIZE) take = DEFAULT_PAGE_SIZE;

        var isAdmin = await AuthHelper.HasPolicyAsync(Policies.AdminOnly, authSvc, httpContext);
        var logQuery = ApplyLogFilters(dbContext.Log, call, begin, end);
        if (!isAdmin)
            logQuery = logQuery.Where(x => x.ColQsoComplete != "N");

        var cnt = await logQuery.CountAsync();

        IQueryable<HrdLog> pagedQuery = logQuery.Include(c => c.PotaContacts);
        pagedQuery = orderBy == 1 ? pagedQuery.OrderBy(x => x.ColTimeOn) : pagedQuery.OrderByDescending(x => x.ColTimeOn);
        pagedQuery = pagedQuery.Skip(skip.Value).Take(take.Value);

        var qsoList = await pagedQuery.Select(x => new QsoSummary(x, isAdmin)).ToListAsync();

        return new LogSearchResponse { TotalCount = cnt, Contacts = qsoList };
    }

    public static Task<List<AdifDetails>> GetAdif(string? call, string? begin, string? end, HrdDbContext dbContext)
    {
        var query = ApplyLogFilters(dbContext.Log, call, begin, end)
            .Where(x => x.ColQsoComplete == "Y" && x.ColTimeOn != null && x.ColBand != null && x.ColMode != null);

        return query
            .OrderByDescending(x => x.ColTimeOn)
            .Select(x => x.ToAdifDetails())
            .ToListAsync();
    }

    public static async Task<LotwSyncResponse> SyncLotwQsls(DateOnly since, HrdDbContext dbContext, ILotwService lotwService, CancellationToken ct)
    {
        var qslRecords = await lotwService.GetConfirmedQslRecordsAsync(since, ct);
        if (qslRecords.Count == 0)
            return new LotwSyncResponse(0, 0, []);

        var calls = qslRecords.Select(static x => x.Call).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var minDate = qslRecords.Min(static x => x.QsoDate).ToDateTime(TimeOnly.MinValue);
        var maxExclusive = qslRecords.Max(static x => x.QsoDate).AddDays(1).ToDateTime(TimeOnly.MinValue);

        var candidateLogs = await dbContext.Log
            .AsTracking()
            .Where(x => x.ColTimeOn != null
                        && calls.Contains(x.ColCall)
                        && x.ColTimeOn >= minDate
                        && x.ColTimeOn < maxExclusive)
            .ToListAsync(ct);

        var matched = 0;
        var unmatched = new List<string>();

        foreach (var qsl in qslRecords)
        {
            var log = FindBestLotwMatch(candidateLogs, qsl);
            if (log is null)
            {
                unmatched.Add(FormatLotwUnmatched(qsl));
                continue;
            }

            log.ColLotwQslRcvd = "V";
            if (qsl.QslReceivedDate is { } qslReceivedDate)
            {
                var confirmedAt = qslReceivedDate.ToDateTime(TimeOnly.MinValue);
                log.ColLotwQslrdate = confirmedAt;
                log.ColLotwQslsdate = confirmedAt;
            }

            matched++;
        }

        if (matched > 0)
            await dbContext.SaveChangesAsync(ct);

        return new LotwSyncResponse(qslRecords.Count, matched, unmatched);
    }

    public static async Task<QsoDetails?> GetQsoDetails(int logId, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext)
    {
        var log = await dbContext.Log
            .Include(h => h.PotaHunting)
            .Include(x => x.PotaContacts)
            .ThenInclude(c => c.Activation)
            .ThenInclude(p => p.Park)
            .Include(x => x.HamEventContacts)
            .SingleOrDefaultAsync(x => x.ColPrimaryKey == logId);

        if (log == null)
            return null;

        var isAdmin = await AuthHelper.HasPolicyAsync(Policies.AdminOnly, authSvc, httpContext);

        var qso = new QsoDetails(log, isAdmin);

        return qso;
    }

    public static async Task<QsoDetails> CreateQso(QsoDetails qso, int? activationId, IQrzService qrzSvc,
        IAuthorizationService authSvc, HrdDbContext dbContext, IHttpContextAccessor httpContext, ILogEventsPublisher eventsPublisher, CancellationToken ct)
    {
        QrzResponse? qrz = null;

        QsoDetailsValidator.ValidateAndThrow(qso);

        PotaActivation? activation = null;
        if (activationId is not null)
        {
            activation = await dbContext.PotaActivations
                             .Include(p => p.Park)
                             .SingleOrDefaultAsync(x => x.ActivationId == activationId.Value, ct)
                         ?? throw new ArgumentException("Invalid activation ID", nameof(activationId));

            qso.StationCallsign ??= activation.StationCallsign;
            qso.OperatorCallsign ??= activation.OperatorCallsign;
        }

        //not necessary now, but if other users added...
        //var isAdmin = await AuthHelper.HasPolicyAsync(Policies.AdminOnly, authSvc, httpContext);

        qso.Band = RadioHelper.NormalizeBand(qso.Band)!;
        var log = qso.ToHrdLog(includeAdminFields: true /*isAdmin*/);
        log.ColQsoComplete = "Y";

        if (string.IsNullOrEmpty(log.ColName) || activationId is not null)
        {
            qrz = await QrzHandlers.Lookup(log.ColCall, qrzSvc, ct);
            log.UpdateFromQrzLookup(qrz);
        }

        if (activation is not null)
            AddActivationComment(log, activation.Park);

        var utcToday = DateTime.UtcNow.Date;
        var matchingEventIds = await dbContext.HamEvents
            .Where(x => (x.StartDate != null && x.StartDate <= utcToday)
                        && (x.EndDate != null && x.EndDate >= utcToday)
                        && EF.Functions.Like(x.CallSigns, $"%|{log.ColCall}|%"))
            .Select(x => x.HamEventId)
            .ToListAsync(ct);

        await SyncHamEventContacts(log, qso.HamEventIds.Concat(matchingEventIds), dbContext, ct);

        dbContext.Log.Add(log);
        await dbContext.SaveChangesAsync(ct);

        if (activationId is not null)
            await PotaHandlers.AddActivationQso(activationId.Value, log, qrz, dbContext, ct);

        await eventsPublisher.PublishAsync(new LogChangedEvent(
            Operation: "created",
            LogId: log.ColPrimaryKey,
            ActivationId: activationId,
            Call: log.ColCall,
            Source: ResolveSource(httpContext.HttpContext),
            OccurredUtc: DateTime.UtcNow,
            Version: CreateEventVersion()), ct);

        return (await GetQsoDetails(log.ColPrimaryKey, dbContext, authSvc, httpContext))!;
    }

    public static async Task<QsoDetails?> UpdateQsoDetails(QsoDetails qso, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext, ILogEventsPublisher eventsPublisher, CancellationToken ct)
    {
        QsoDetailsValidator.ValidateAndThrow(qso);

        var log = await dbContext.Log
            .AsTracking()
            .Include(x => x.HamEventContacts)
            .SingleOrDefaultAsync(x => x.ColPrimaryKey == qso.Id, ct);

        if (log == null)
            return null;

        var isAdmin = await AuthHelper.HasPolicyAsync(Policies.AdminOnly, authSvc, httpContext);

        qso.Band = RadioHelper.NormalizeBand(qso.Band)!;
        log.UpdateFromQsoDetails(qso, includeAdminFields: isAdmin);
        await SyncHamEventContacts(log, qso.HamEventIds, dbContext, ct);

        await dbContext.SaveChangesAsync(ct);

        await eventsPublisher.PublishAsync(new LogChangedEvent(
            Operation: "updated",
            LogId: log.ColPrimaryKey,
            ActivationId: null,
            Call: log.ColCall,
            Source: ResolveSource(httpContext.HttpContext),
            OccurredUtc: DateTime.UtcNow,
            Version: CreateEventVersion()), ct);

        return await GetQsoDetails(log.ColPrimaryKey, dbContext, authSvc, httpContext);
    }

    public static async Task DeleteQso(int id, HrdDbContext dbContext, CancellationToken ct)
    {
        var log = dbContext.Log.AsTracking().SingleOrDefault(x => x.ColPrimaryKey == id);

        if (log == null)
            return;

        // Remove dependent contacts first (FK to HrdLog uses ClientSetNull).
        await dbContext.PotaContacts
            .Where(x => x.LogId == log.ColPrimaryKey)
            .ExecuteDeleteAsync(ct);
        await dbContext.HamEventContacts
            .Where(x => x.LogId == log.ColPrimaryKey)
            .ExecuteDeleteAsync(ct);

        dbContext.Log.Remove(log);
        await dbContext.SaveChangesAsync(ct);
    }

    public static async Task<AdifImportResponse> UploadAdif(IFormFile file, int? activationId, IQrzService qrzSvc, HrdDbContext dbContext, ILogEventsPublisher eventsPublisher, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);

        PotaActivation? activation = null;

        if (activationId is not null)
        {
            activation = await dbContext.PotaActivations
                .Include(p => p.Park)
                .SingleOrDefaultAsync(x => x.ActivationId == activationId.Value, ct)
                         ?? throw new ArgumentException("Invalid activation ID", nameof(activationId));
        }

        string content;
        await using (var stream = file.OpenReadStream())
        using (var reader = new StreamReader(stream))
        {
            content = await reader.ReadToEndAsync(ct);
        }

        var records = AdifParser.Parse(content);
        if (records.Count == 0)
            return new AdifImportResponse(0, 0, [], 0);

        var importedLogs = new List<HrdLog>(records.Count);
        var uploadedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();

        var i = 1;
        foreach (var record in records)
        {
            ct.ThrowIfCancellationRequested();

            if (!TryCreateLogEntry(logger, i++, record, activation, out var log))
            {
                var skippedCall = record["CALL"]?.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(skippedCall))
                    skipped.Add(skippedCall);
                continue;
            }

            var key = CreateLogDedupKey(log);
            if (!uploadedKeys.Add(key))
            {
                skipped.Add(log.ColCall);
                LogDupAdifRecord(logger, log.ColCall);
                continue;
            }

            importedLogs.Add(log);
        }

        if (importedLogs.Count == 0)
            return new AdifImportResponse(records.Count, 0, SortSkipped(skipped), 0);

        var calls = importedLogs.Select(x => x.ColCall).Distinct().ToList();
        var minTime = importedLogs.Min(x => x.ColTimeOn)!.Value;
        var maxTime = importedLogs.Max(x => x.ColTimeOn)!.Value;

        var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var existingLogs = await dbContext.Log
            .Where(x => calls.Contains(x.ColCall) && x.ColTimeOn != null && x.ColTimeOn >= minTime && x.ColTimeOn <= maxTime)
            .Select(x => new { x.ColCall, x.ColTimeOn, x.ColBand, x.ColMode })
            .ToListAsync(ct);

        foreach (var existing in existingLogs)
        {
            if (existing.ColTimeOn is null)
                continue;

            existingKeys.Add(CreateLogDedupKey(existing.ColCall, existing.ColTimeOn.Value, existing.ColBand, existing.ColMode));
        }

        var newLogs = importedLogs
            .Where(log => !existingKeys.Contains(CreateLogDedupKey(log)))
            .ToList();

        var duplicateLogs = importedLogs
            .Where(log => existingKeys.Contains(CreateLogDedupKey(log)))
            .ToList();

        foreach (var log in duplicateLogs)
            LogDupLogRecord(logger, log.ColCall, log.ColTimeOn!.Value, log.ColBand, log.ColMode);

        skipped.AddRange(duplicateLogs.Select(log => log.ColCall));

        if (activation is not null)
        {
            //adif could have a log for multiple days, but we need activation day only
            var activationDate = activation.StartDate.Date;
            var logsOnActivationDate = newLogs
                .Where(log => log.ColTimeOn.HasValue && log.ColTimeOn.Value.Date == activationDate)
                .ToList();
            var outOfActivationDateLogs = newLogs
                .Where(log => !log.ColTimeOn.HasValue || log.ColTimeOn.Value.Date != activationDate)
                .ToList();
            skipped.AddRange(outOfActivationDateLogs.Select(log => log.ColCall));

            foreach (var log in outOfActivationDateLogs)
                LogOutOfActivationDateRecord(logger, log.ColCall, log.ColTimeOn!.Value);

            //keep only the latest qso (remove dups) for each call/band/mode combination
            var deduplicatedLogs = logsOnActivationDate
                .GroupBy(log => (log.ColCall, log.ColBand, log.ColMode))
                .Select(grp => grp.OrderByDescending(log => log.ColTimeOn).First())
                .ToList();

            var deduplicatedKeys = new HashSet<string>(deduplicatedLogs.Select(CreateLogDedupKey), StringComparer.OrdinalIgnoreCase);
            var duplicateByCallBandMode = logsOnActivationDate
                .Where(log => !deduplicatedKeys.Contains(CreateLogDedupKey(log)))
                .ToList();
            skipped.AddRange(duplicateByCallBandMode.Select(log => log.ColCall));
            newLogs = deduplicatedLogs;

            foreach (var log in duplicateByCallBandMode)
                LogDupActivationRecord(logger, log.ColCall);
        }

        if (newLogs.Count == 0)
            return new AdifImportResponse(records.Count, 0, SortSkipped(skipped), 0);

        var qrzLookup = await QrzLookup(newLogs, qrzSvc, ct);

        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        dbContext.Log.AddRange(newLogs);
        await dbContext.SaveChangesAsync(ct);

        if (activationId is not null)
        {
            var contacts = newLogs.Select(log =>
            {
                var contact = new PotaContact
                {
                    ActivationId = activationId.Value,
                    LogId = log.ColPrimaryKey
                };

                if (!qrzLookup.TryGetValue(log.ColCall, out var qrzInfo))
                    return contact;

                contact.Lat = qrzInfo.lat;
                contact.Long = qrzInfo.lon;
                contact.QrzGeoLoc = qrzInfo.geoloc;

                return contact;
            });

            dbContext.PotaContacts.AddRange(contacts);
            await dbContext.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);

        await eventsPublisher.PublishAsync(new LogChangedEvent(
            Operation: "imported",
            LogId: null,
            ActivationId: activationId,
            Call: null,
            Source: "adif",
            OccurredUtc: DateTime.UtcNow,
            Version: CreateEventVersion()), ct);

        return new AdifImportResponse(records.Count, newLogs.Count, SortSkipped(skipped), qrzLookup.Count);
    }

    private static string ResolveSource(HttpContext? httpContext)
    {
        if (string.Equals(httpContext?.User.Identity?.AuthenticationType, ApiKeyAuthenticationDefaults.Scheme, StringComparison.OrdinalIgnoreCase))
            return "rigcommander";

        return httpContext?.User.Identity?.IsAuthenticated == true ? "ui" : "system";
    }

    private static long CreateEventVersion() => DateTime.UtcNow.Ticks;

    private static List<string> SortSkipped(List<string> skipped)
        => [.. skipped.OrderBy(call => call, StringComparer.OrdinalIgnoreCase)];

    private static async Task SyncHamEventContacts(HrdLog log, IEnumerable<int>? requestedIds, HrdDbContext dbContext, CancellationToken ct)
    {
        var eventIds = requestedIds?.Distinct().ToArray() ?? [];
        var validIds = await dbContext.HamEvents
            .Where(x => eventIds.Contains(x.HamEventId))
            .Select(x => x.HamEventId)
            .ToListAsync(ct);

        var invalidIds = eventIds.Except(validIds).Order().ToArray();
        if (invalidIds.Length > 0)
            throw new ArgumentException($"Invalid Ham Event IDs: {string.Join(", ", invalidIds)}", nameof(requestedIds));

        var requested = validIds.ToHashSet();
        var removed = log.HamEventContacts.Where(x => !requested.Contains(x.HamEventId)).ToList();
        dbContext.HamEventContacts.RemoveRange(removed);

        var existing = log.HamEventContacts.Select(x => x.HamEventId).ToHashSet();
        foreach (var eventId in requested.Except(existing))
        {
            log.HamEventContacts.Add(new HamEventContact
            {
                HamEventId = eventId,
                Log = log
            });
        }
    }

    private static bool TryCreateLogEntry(ILogger logger, int idx, AdifRecord record, PotaActivation? activation, out HrdLog log)
    {
        log = null!;

        var call = record["CALL"]?.Trim().ToUpperInvariant();
        var band = RadioHelper.NormalizeBand(record["BAND"]);
        var mode = NormalizeUpper(record["MODE"]);

        if (string.IsNullOrWhiteSpace(call) || string.IsNullOrWhiteSpace(band) || string.IsNullOrWhiteSpace(mode))
        {
            LogMissingAdifInfo(logger, idx, call, band, mode);
            return false;
        }

        if (!TryParseAdifDateTime(record["QSO_DATE"], record["TIME_ON"], out var timeOn))
        {
            LogInvalidAdifData(logger, idx, record["QSO_DATE"], record["TIME_ON"]);
            return false;
        }

        DateTime? timeOff = null;
        if (TryParseAdifDateTime(record["QSO_DATE_OFF"] ?? record["QSO_DATE"], record["TIME_OFF"], out var parsedTimeOff))
            timeOff = parsedTimeOff;

        log = new HrdLog
        {
            ColCall = call,
            ColTimeOn = timeOn,
            ColTimeOff = timeOff ?? timeOn,
            ColBand = band,
            ColBandRx = RadioHelper.NormalizeBand(record["BAND_RX"]),
            ColFreq = ParseDouble(record["FREQ"], 0),
            ColFreqRx = ParseDouble(record["FREQ_RX"]),
            ColMode = mode,
            ColSubmode = NormalizeUpper(record["SUBMODE"]),
            ColRstSent = NormalizeText(record["RST_SENT"]),
            ColRstRcvd = NormalizeText(record["RST_RCVD"]),
            ColName = NormalizeText(record["NAME"]),
            ColCnty = NormalizeText(record["CNTY"]),
            ColState = NormalizeUpper(record["STATE"]),
            ColCountry = NormalizeText(record["COUNTRY"]),
            ColGridsquare = NormalizeUpper(record["GRIDSQUARE"]),
            ColCqz = ParseDouble(record["CQZ"], 0),
            ColItuz = ParseDouble(record["ITUZ"], 0),
            ColDxcc = NormalizeIntString(record["DXCC"], "0"),
            ColComment = NormalizeText(record["COMMENT"]),
            ColNotes = NormalizeText(record["NOTES"]),
            ColMyCity = NormalizeText(record["MY_CITY"]),
            ColMyCnty = NormalizeText(activation?.County ?? record["MY_CNTY"]),
            ColMyState = NormalizeUpper(activation?.State ?? record["MY_STATE"]),
            ColMyCountry = NormalizeText(record["MY_COUNTRY"], "United States"),
            ColMyCqZone = ParseDouble(record["MY_CQ_ZONE"], 4),
            ColMyItuZone = ParseDouble(record["MY_ITU_ZONE"], 7),
            ColMyGridsquare = NormalizeUpper(activation?.Grid ?? record["MY_GRIDSQUARE"]),
            ColQslSent = NormalizeQslStatus(record["QSL_SENT"]),
            ColQslsdate = ParseAdifDate(record["QSLSDATE"]),
            ColQslSentVia = NormalizeQslVia(record["QSL_SENT_VIA"]) ?? "D",
            ColQslRcvd = NormalizeQslStatus(record["QSL_RCVD"]),
            ColQslrdate = ParseAdifDate(record["QSLRDATE"]),
            ColQslRcvdVia = NormalizeQslVia(record["QSL_RCVD_VIA"]),
            ColQslVia = NormalizeText(record["QSL_VIA"]),
            ColEqslQslSent = NormalizeQslStatus(record["EQSL_QSL_SENT"]),
            ColEqslQslsdate = ParseAdifDate(record["EQSL_QSLSDATE"]),
            ColEqslQslRcvd = NormalizeQslStatus(record["EQSL_QSL_RCVD"]),
            ColEqslQslrdate = ParseAdifDate(record["EQSL_QSLRDATE"]),
            ColLotwQslSent = NormalizeQslStatus(record["LOTW_QSL_SENT"]),
            ColLotwQslsdate = ParseAdifDate(record["LOTW_QSLSDATE"]),
            ColLotwQslRcvd = NormalizeQslStatus(record["LOTW_QSL_RCVD"]),
            ColLotwQslrdate = ParseAdifDate(record["LOTW_QSLRDATE"]),
            ColOperator = NormalizeUpper(record["OPERATOR"], "AF0E"),
            ColStationCallsign = NormalizeUpper(record["STATION_CALLSIGN"], "AF0E"),
            ColOwnerCallsign = NormalizeUpper(record["OWNER_CALLSIGN"]),
            ColContestId = NormalizeText(record["CONTEST_ID"]),
            ColPropMode = NormalizeUpper(record["PROP_MODE"]),
            ColSatName = NormalizeUpper(record["SAT_NAME"]),
            ColSatMode = NormalizeUpper(record["SAT_MODE"]),
            ColSig = NormalizeUpper(record["SIG"]),
            ColSigInfo = NormalizeText(record["SIG_INFO"]),
            ColMySig = NormalizeUpper(record["MY_SIG"]),
            ColMySigInfo = NormalizeText(record["MY_SIG_INFO"]),
            ColQth = NormalizeText(record["QTH"]),
            ColRig = NormalizeText(record["RIG"]),
            ColMyRig = NormalizeText(record["MY_RIG"]),
            ColTxPwr = ParseDouble(record["TX_PWR"], 0),
            SiteComment = NormalizeText(record["APP_AF0E_SITE_COMMENT"])
        };

        if (log.ColFreq is < 1000)
            log.ColFreq *= 1000000.0;

        if (log.ColFreqRx is < 1000)
            log.ColFreqRx *= 1000000.0;

        if (activation is null)
            return true;

        log.ColMyGridsquare = activation.Grid;
        log.ColMyCnty = activation.County;
        log.ColMyState = activation.State;
        log.ColMyCity = activation.City;
        log.ColMyLat = (double)activation.Lat;
        log.ColMyLon = (double)activation.Long;

        AddActivationComment(log, activation.Park);

        return true;
    }

    private static async Task<Dictionary<string, (decimal lat, decimal lon, string? geoloc)>> QrzLookup(List<HrdLog> newLogs, IQrzService qrzSvc, CancellationToken ct)
    {
        var ret = new Dictionary<string, (decimal lat, decimal lon, string? geoloc)>(newLogs.Count);

        foreach (var log in newLogs.Where(l => l.ColLat == 0 || l.ColLon == null))
        {
            var res = (await qrzSvc.QueryCallsignAsync(log.ColCall, ct)).response;
            if (res is null)
                continue;

            log.ColLat = (double)res.Callsign.lat;
            log.ColLon = (double)res.Callsign.lon;
            log.ColName = res.Callsign.name;
            log.ColCnty = res.Callsign.county;
            log.ColState = res.Callsign.state;
            log.ColCountry = res.Callsign.country;

            ret.TryAdd(log.ColCall, (res.Callsign.lat, res.Callsign.lon, res.Callsign.geoloc));
        }

        return ret;
    }

    private static void AddActivationComment(HrdLog log, PotaPark park)
    {
        var cmt = log.ColComment;
        if (cmt is not null && cmt.StartsWith("POTA activation", StringComparison.OrdinalIgnoreCase))
            return;

        log.ColComment = $"POTA activation {park.ParkNum} ({Utils.AbbreviateParkName(park.ParkName)})";
        if (cmt != null)
            log.ColComment += $". {cmt}";
    }

    private static string CreateLogDedupKey(HrdLog log) => CreateLogDedupKey(log.ColCall, log.ColTimeOn!.Value, log.ColBand, log.ColMode);

    private static string CreateLogDedupKey(string? call, DateTime timeOn, string? band, string? mode)
        => $"{call?.Trim().ToUpperInvariant()}|{timeOn:O}|{band?.Trim().ToUpperInvariant()}|{mode?.Trim().ToUpperInvariant()}";

    private static bool TryParseAdifDateTime(string? dateText, string? timeText, out DateTime value)
    {
        value = default;

        if (!TryParseAdifDate(dateText, out var date))
            return false;

        if (!TryParseAdifTime(timeText, out var time))
            return false;

        value = date.Add(time);
        return true;
    }

    private static DateTime? ParseAdifDate(string? dateText)
        => TryParseAdifDate(dateText, out var value) ? value : null;

    private static bool TryParseAdifDate(string? dateText, out DateTime value)
        => DateTime.TryParseExact(dateText?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

    private static bool TryParseAdifTime(string? timeText, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        var raw = timeText?.Trim();
        if (string.IsNullOrWhiteSpace(raw) || raw.Length < 4)
            return false;

        raw = raw.Length >= 6 ? raw[..6] : raw[..4] + "00";

        if (!int.TryParse(raw.AsSpan(0, 2), out var hours) || !int.TryParse(raw.AsSpan(2, 2), out var minutes) || !int.TryParse(raw.AsSpan(4, 2), out var seconds))
            return false;

        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59)
            return false;

        value = new TimeSpan(hours, minutes, seconds);
        return true;
    }

    private static double? ParseDouble(string? value, double? defaultValue = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        var normalized = value.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : defaultValue;
    }

    private static string? NormalizeText(string? value, string? defaultValue = null)
        => string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();

    private static string? NormalizeUpper(string? value, string? defaultValue = null)
        => NormalizeText(value, defaultValue)?.ToUpperInvariant();

    private static string? NormalizeIntString(string? value, string? defaultValue = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static string NormalizeQslStatus(string? value)
    {
        var normalized = NormalizeUpper(value);
        return normalized is "N" or "V" or "Q" or "R" or "Y" or "I" ? normalized : "N";
    }

    private static string? NormalizeQslVia(string? value)
    {
        var normalized = NormalizeUpper(value);
        return normalized is "B" or "D" or "E" or "M" ? normalized : null;
    }

    private static IQueryable<HrdLog> ApplyLogFilters(IQueryable<HrdLog> query, string? call, string? begin, string? end)
    {
        call = WebUtility.UrlDecode(call);
        if (!string.IsNullOrWhiteSpace(call))
            query = query.Where(x => x.ColCall == call);

        if (TryParseDateRange(begin, end, out var beginDate, out var endExclusive))
            query = query.Where(x => x.ColTimeOn >= beginDate && x.ColTimeOn < endExclusive);

        return query;
    }

    private static bool TryParseDateRange(string? begin, string? end, out DateTime beginDate, out DateTime endExclusive)
    {
        beginDate = default;
        endExclusive = default;

        if (string.IsNullOrWhiteSpace(begin) || string.IsNullOrWhiteSpace(end))
            return false;

        beginDate = DateTime.Parse(begin, CultureInfo.InvariantCulture);
        endExclusive = DateTime.Parse(end, CultureInfo.InvariantCulture).AddDays(1);
        return true;
    }

    private static HrdLog? FindBestLotwMatch(List<HrdLog> candidateLogs, LotwQslRecord qsl)
    {
        var sameDayCandidates = candidateLogs
            .Where(log => string.Equals(log.ColCall, qsl.Call, StringComparison.OrdinalIgnoreCase)
                          && log.ColTimeOn is not null
                          && DateOnly.FromDateTime(log.ColTimeOn.Value) == qsl.QsoDate
                          && LotwBandsMatch(log.ColBand, qsl.Band)
                          && LotwModesMatch(log, qsl)
                          && LotwStationCallsignMatches(log.ColStationCallsign, qsl.StationCallsign))
            .ToList();

        if (sameDayCandidates.Count == 0)
            return null;

        if (qsl.QsoTimeUtc is null)
            return sameDayCandidates.OrderBy(log => log.ColTimeOn).First();

        var exactOrNear = sameDayCandidates
            .Select(log => new
            {
                Log = log,
                Delta = log.ColTimeOn is null ? long.MaxValue : Math.Abs((log.ColTimeOn.Value - qsl.QsoTimeUtc.Value).Ticks),
            })
            .OrderBy(x => x.Delta)
            .ToList();

        var best = exactOrNear.First();
        if (best.Delta <= TimeSpan.FromMinutes(30).Ticks || sameDayCandidates.Count == 1)
            return best.Log;

        return null;
    }

    private static bool LotwBandsMatch(string? left, string? right)
        => string.Equals(RadioHelper.NormalizeBand(left), RadioHelper.NormalizeBand(right), StringComparison.OrdinalIgnoreCase);

    private static bool LotwModesMatch(HrdLog log, LotwQslRecord qsl)
    {
        var logMode = !string.IsNullOrWhiteSpace(log.ColSubmode) ? log.ColSubmode : log.ColMode;
        return RadioHelper.ModesMatch(logMode, qsl.Mode);
    }

    private static bool LotwStationCallsignMatches(string? logStationCallsign, string? qslStationCallsign)
    {
        if (string.IsNullOrWhiteSpace(qslStationCallsign))
            return true;

        if (string.IsNullOrWhiteSpace(logStationCallsign))
            return true;

        return string.Equals(logStationCallsign.Trim(), qslStationCallsign.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatLotwUnmatched(LotwQslRecord qsl)
    {
        var parts = new List<string>
        {
            qsl.Call,
            qsl.QsoDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };

        if (qsl.QsoTimeUtc is not null)
            parts.Add(qsl.QsoTimeUtc.Value.ToString("HH:mm'Z'", CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(qsl.Band))
            parts.Add(qsl.Band);

        if (!string.IsNullOrWhiteSpace(qsl.Mode))
            parts.Add(qsl.Mode!);

        if (!string.IsNullOrWhiteSpace(qsl.StationCallsign))
            parts.Add($"@{qsl.StationCallsign}");

        return string.Join(" ", parts);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dup in the ADIF file: {Call}")]
    private static partial void LogDupAdifRecord(ILogger logger, string call);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invalid ADIF line {Idx}: Call={Call}, Band={Band}, Mode={Mode}")]
    private static partial void LogMissingAdifInfo(ILogger logger, int idx, string? call, string? band, string? mode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invalid ADIF line {Idx}: QSO_DATE={QsoDate}, TIME_ON={TimeOn}")]
    private static partial void LogInvalidAdifData(ILogger logger, int idx, string? qsoDate, string? timeOn);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dup in the log: {Call} at {TimeOn:O} on {Band}/{Mode}")]
    private static partial void LogDupLogRecord(ILogger logger, string call, DateTime timeOn, string? band, string? mode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dup in the activation: {Call}")]
    private static partial void LogDupActivationRecord(ILogger logger, string call);

    [LoggerMessage(Level = LogLevel.Warning, Message = "QSO for {Call} at {ColTimeOn:O} is outside the activation date")]
    private static partial void LogOutOfActivationDateRecord(ILogger logger, string call, DateTime colTimeOn);
}
