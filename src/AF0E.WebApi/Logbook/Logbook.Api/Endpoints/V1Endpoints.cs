using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using AF0E.Common.Qrz;
using AF0E.DB;
using AF0E.Services.DxCluster;
using AF0E.Services.Pota;
using AF0E.Services.Qrz;
using Logbook.Api.Handlers;
using Logbook.Api.Models;
using Logbook.Api.Realtime;
using Logbook.Api.Requests;
using Logbook.Api.Responses;
using Logbook.Api.Security;
using Logbook.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Logbook.Api.Endpoints;

[SuppressMessage("ReSharper", "RouteTemplates.RouteParameterConstraintNotResolved")]
public static class V1Endpoints
{
    public static void RegisterV1Endpoints(this WebApplication app)
    {
        var builder = app.MapGroup("api/v1");

        RegisterLogbookEndpoints(builder);
        RegisterPotaEndpoints(builder);
        RegisterGridTrackerEndpoints(builder);
        RegisterDxClusterEndpoints(builder);
        RegisterQrzEndpoints(builder);
        RegisterHamEventsEndpoints(builder);
        RegisterToolsEndpoints(builder);
    }

    private static void RegisterLogbookEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("logbook").WithTags("Logbook");

        builder.MapGet("lookup/{call}", async (string call, HrdDbContext dbContext) =>
                TypedResults.Ok(await LogbookHandlers.GetLogByCall(WebUtility.UrlDecode(call), dbContext)))
            .WithName("LookupCall1");

        builder.MapGet("lookup/{prefix}/{call}", async (string prefix, string call, HrdDbContext dbContext) =>
                TypedResults.Ok(await LogbookHandlers.GetLogByCall($"{WebUtility.UrlDecode(prefix)}/{WebUtility.UrlDecode(call)}", dbContext)))
            .WithName("LookupCall2");

        builder.MapGet("lookup/{prefix}/{call}/{suffix}", async (string prefix, string call, string suffix, HrdDbContext dbContext) =>
                TypedResults.Ok(await LogbookHandlers.GetLogByCall($"{WebUtility.UrlDecode(prefix)}/{WebUtility.UrlDecode(call)}/{WebUtility.UrlDecode(suffix)}", dbContext)))
            .WithName("LookupCall3");

        builder.MapGet("partial-lookup/{call}", async (string call, [FromQuery(Name = "max-results")] int? maxResults, HrdDbContext dbContext) =>
                TypedResults.Ok(await LogbookHandlers.GetPartialLookup(call, maxResults ?? 50, dbContext)))
            .WithName("LookupPartialCall");

        builder.MapGet("qso/{id:int}", async Task<Results<NotFound, Ok<QsoDetails>>> (int id, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext) =>
            {
                var res = await LogbookHandlers.GetQsoDetails(id, dbContext, authSvc, httpContext);
                return res is null ? TypedResults.NotFound() : TypedResults.Ok(res);
            })
            .WithName("QsoDetails");

        builder.MapPut("qso", async Task<Results<BadRequest<string>, NotFound, Ok<QsoDetails>>> (QsoDetails qso, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext, ILogEventsPublisher eventsPublisher, CancellationToken ct) =>
            {
                try
                {
                    var res = await LogbookHandlers.UpdateQsoDetails(qso, dbContext, authSvc, httpContext, eventsPublisher, ct);
                    return res is null ? TypedResults.NotFound() : TypedResults.Ok(res);
                }
                catch (ArgumentException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("QsoUpdate");

        builder.MapPost("qso", async Task<Results<BadRequest<string>, Created<QsoDetails>>> (QsoRequest req, IQrzService qrzSvc, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext, ILogEventsPublisher eventsPublisher, CancellationToken ct) =>
            {
                try
                {
                    var result = await LogbookHandlers.CreateQso(req.Qso, req.PotaActivationId, qrzSvc, authSvc, dbContext, httpContext, eventsPublisher, ct);

                    return TypedResults.Created($"/api/v1/logbook/qso/{result.Id}", result);
                }
                catch (ArgumentException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("QsoCreate");

        builder.MapDelete("qso/{id:int}", async Task<Results<BadRequest<string>, NoContent>> (int id, HrdDbContext dbContext, CancellationToken ct) =>
            {
                try
                {
                    await LogbookHandlers.DeleteQso(id, dbContext, ct);

                    return TypedResults.NoContent();
                }
                catch (ArgumentException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("QsoDelete");

        builder.MapGet("adif/{call?}", async (string? call, string? begin, string? end, HrdDbContext dbContext) =>
                TypedResults.Ok(await LogbookHandlers.GetAdif(call, begin, end, dbContext)))
            .WithName("LogbookAdif");

        // could be run as GET "logbook/lotw/qsls?date=yyyy-mm-dd" or POST with {"date":"yyyy-mm-dd"}
        builder.MapPost("lotw/qsls", async Task<Results<BadRequest<string>, Ok<LotwSyncResponse>>> ([FromQuery] DateOnly? date, [FromBody] LotwQslSyncRequest? request, HrdDbContext dbContext, ILotwService lotwService, CancellationToken ct) =>
            {
                try
                {
                    var since = request?.Date ?? date;
                    if (since is null)
                        return TypedResults.BadRequest("Provide date either as query (?date=YYYY-MM-DD) or JSON body {\"date\":\"YYYY-MM-DD\"}.");

                    return TypedResults.Ok(await LogbookHandlers.SyncLotwQsls(since.Value, dbContext, lotwService, ct));
                }
                catch (ArgumentException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithRequestTimeout("lotw")
            .WithName("LogbookLotwQsls");

        builder.MapGet("{call?}", async (string? call, int? skip, int? take, string? sort, int? orderBy, string? begin, string? end, HrdDbContext dbContext, IAuthorizationService authSvc, IHttpContextAccessor httpContext) =>
                TypedResults.Ok(await LogbookHandlers.GetLog(call, skip, take, sort, orderBy, begin, end, dbContext, authSvc, httpContext)))
            .WithName("Logbook");

        builder.MapPost("upload", async Task<Results<BadRequest<string>, Ok<AdifImportResponse>>> ([FromForm] UploadAdifRequest request, IQrzService qrzSvc, HrdDbContext dbContext, ILogEventsPublisher eventsPublisher, ILoggerFactory loggerFactory, CancellationToken ct) =>
            {
                if (request.File is null || request.File.Length == 0)
                    return TypedResults.BadRequest("A non-empty .adif file is required");

                if (!request.File.FileName.EndsWith(".adi", StringComparison.OrdinalIgnoreCase) &&
                    !request.File.FileName.EndsWith(".adif", StringComparison.OrdinalIgnoreCase))
                    return TypedResults.BadRequest("File must be an ADIF file (.adi or .adif)");

                try
                {
                    var logger = loggerFactory.CreateLogger(typeof(LogbookHandlers).FullName!);
                    return TypedResults.Ok(await LogbookHandlers.UploadAdif(request.File, request.ActivationId, qrzSvc, dbContext, eventsPublisher, logger, ct));
                }
                catch (ArgumentException ex)
                {
                    return TypedResults.BadRequest(ex.Message);
                }
            })
            .Accepts<UploadAdifRequest>("multipart/form-data")
            .RequireAuthorization(Policies.AdminOnly)
            .DisableAntiforgery()
            .WithName("LogbookUpload");
    }

    private static void RegisterPotaEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("pota").WithTags("Pota");

        builder.MapGet("activations", async (HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetActivations(dbContext)))
            .WithName("PotaActivations");

        builder.MapGet("activations/{id:int}", async Task<Results<NotFound, Ok<PotaActivationDetails>>> (int id, HrdDbContext dbContext) =>
            {
                var res = await PotaHandlers.GetActivation(id, dbContext);
                return res is null ? TypedResults.NotFound() : TypedResults.Ok(res);
            })
            .WithName("PotaActivation");

        builder.MapGet("activations/{id:int}/log", async (int id, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetActivationLog(id, dbContext)))
            .WithName("PotaActivationLog");

        builder.MapPost("activations", async Task<Results<BadRequest<string>, Created<int>>> (NewActivationRequest req, HrdDbContext dbContext) =>
            {
                try
                {
                    var result = await PotaHandlers.CreateActivation(req, dbContext);
                    return TypedResults.Created($"/api/v1/pota/activations/{result}", result);
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }

            })
            .WithName("CreateActivation")
            .RequireAuthorization(Policies.AdminOnly);

        builder.MapPut("activations", async Task<Results<BadRequest<string>, Ok<PotaActivationDetails>>> (UpdateActivationRequest req, HrdDbContext dbContext) =>
            {
                try
                {
                    var result = await PotaHandlers.UpdateActivation(req, dbContext);
                    return TypedResults.Ok(result);
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }

            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("UpdateActivation");

        builder.MapPost("activations/copy", async Task<Results<BadRequest<string>, Created<int>>> (CopyActivationRequest req, HrdDbContext dbContext) =>
            {
                try
                {
                    var newId = await PotaHandlers.CopyActivation(req, dbContext);
                    return TypedResults.Created($"/api/v1/pota/activations/{newId}", newId);
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("CopyActivation");

        builder.MapPost("activations/clone", async Task<Results<BadRequest<string>, Created<int>>> (CloneActivationRequest req, HrdDbContext dbContext) =>
            {
                try
                {
                    var newId = await PotaHandlers.CloneActivation(req, dbContext);
                    return TypedResults.Created($"/api/v1/pota/activations/{newId}", newId);
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("CloneActivation");

        builder.MapPut("activations/{activationId:int}/unlinkqso/{logId:int}", async Task<Results<BadRequest<string>, NoContent>> (int activationId, int logId, HrdDbContext dbContext) =>
            {
                try
                {
                    await PotaHandlers.UnlinkActivationQso(activationId, logId, dbContext);
                    return TypedResults.NoContent();
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("UnlinkActivationQso");

        builder.MapDelete("activations/{activationId:int}", async Task<Results<BadRequest<string>, NoContent>> (int activationId, HrdDbContext dbContext) =>
            {
                try
                {
                    await PotaHandlers.DeleteActivation(activationId, dbContext);
                    return TypedResults.NoContent();
                }
                catch (ArgumentException e)
                {
                    return TypedResults.BadRequest(e.Message);
                }
            })
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("DeleteActivation");

        builder.MapGet("parks/search/{parkNum}", async (string parkNum, [FromQuery(Name = "max-results")] int? maxResults, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetParks(parkNum, maxResults ?? 25, dbContext)))
            .WithName("ParkList");

        builder.MapGet("park/{parkNum}", async (string parkNum, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetPark(parkNum, dbContext)))
            .WithName("ParkDetails");

        builder.MapGet("park/{parkNum}/stats/hunting/log", async (string parkNum, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetParkHuntingLog(parkNum, dbContext)))
            .WithName("ParkHuntingLog");

        builder.MapGet("log/unconfirmed", async (HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaHandlers.GetUnconfirmedContacts(dbContext)))
            .WithName("PotaUnconfirmed");

        builder.MapGet("activity/{call}", async (string call, IPotaApiService potaApiService) =>
                TypedResults.Ok(await PotaHandlers.CheckActivity(WebUtility.UrlDecode(call), potaApiService)))
            .WithName("PotaActivityCall");

        builder.MapGet("activity", async Task<Results<BadRequest<string>, Ok<List<PotaActivityWithStats>>>> (string? activationId, string? band, string? mode, string? dups, IPotaApiService potaApiService, HrdDbContext dbContext) =>
            {
                int? parsedActivationId = null;

                if (string.IsNullOrWhiteSpace(activationId))
                    return TypedResults.Ok(await PotaHandlers.CheckActivity(parsedActivationId, band, mode, !string.IsNullOrEmpty(dups), potaApiService, dbContext));

                if (!int.TryParse(activationId, out var value) || value <= 0)
                    return TypedResults.BadRequest("Invalid activationId");

                parsedActivationId = value;

                return TypedResults.Ok(await PotaHandlers.CheckActivity(parsedActivationId, band, mode, !string.IsNullOrEmpty(dups), potaApiService, dbContext));
            })
            .WithName("PotaActivity");


        builder = v1Builder.MapGroup("pota").WithTags("Pota GeoJson");

        // Returns points of activations. Can filter by state(s)
        builder.MapGet("geojson/activations/{states}", async (string states, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaGeoHandlers.GetActivationPoints(states, dbContext)))
            .WithName("GeoJsonActivations");

        // Returns activated parks with pota.app locations, not the activation locations like the method above
        builder.MapGet("geojson/parks/activated", async (HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaGeoHandlers.GetActivatedParks(dbContext)))
            .WithName("GeoJsonActivatedParks");

        // Returns locations for not yet activated parks by boundary
        builder.MapGet("geojson/parks/not-activated/boundary", async (double swLat, double swLong, double neLat, double neLong, HrdDbContext dbContext) =>
                TypedResults.Ok(await PotaGeoHandlers.GetNotActivatedParks(swLat, swLong, neLat, neLong, dbContext)))
            .WithName("GeoJsonSpatialParks");
    }

    private static void RegisterGridTrackerEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("gridtracker").WithTags("GridTracker");

        builder.MapGet("{call}", async (string call, HrdDbContext dbContext) =>
                TypedResults.Ok(await GridTrackerHandlers.GetGridTrackerLog(WebUtility.UrlDecode(call), dbContext)))
            .WithName("GridTrackerCallLookup1");

        builder.MapGet("{prefix}/{call}", async (string prefix, string call, HrdDbContext dbContext) =>
                TypedResults.Ok(await GridTrackerHandlers.GetGridTrackerLog($"{WebUtility.UrlDecode(prefix)}/{WebUtility.UrlDecode(call)}", dbContext)))
            .WithName("GridtrackerCallLookup2");

        builder.MapGet("{prefix}/{call}/{suffix}", async (string prefix, string call, string suffix, HrdDbContext dbContext) =>
                TypedResults.Ok(await GridTrackerHandlers.GetGridTrackerLog($"{WebUtility.UrlDecode(prefix)}/{WebUtility.UrlDecode(call)}/{WebUtility.UrlDecode(suffix)}", dbContext)))
            .WithName("GridtrackerCallLookup3");

        builder.MapGet("pota/{parkNum}", async (string parkNum, HrdDbContext dbContext) =>
                TypedResults.Ok(await GridTrackerHandlers.GetGridTrackerParkStats(parkNum, dbContext)))
            .WithName("GridtrackerParkStats");
    }

    private static void RegisterDxClusterEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("dxcluster").WithTags("DX Cluster");

        builder.MapGet("spots", async (DateTimeOffset? since, [FromQuery(Name = "filter")] string? filterName, IDxClusterService dxClusterService, CancellationToken ct) =>
                TypedResults.Ok(await DxClusterHandlers.GetSpots(since, filterName, dxClusterService, ct)))
            .WithName("DxClusterSpots");

        builder.MapGet("status", async (IDxClusterService dxClusterService, CancellationToken ct) =>
                TypedResults.Ok(await DxClusterHandlers.GetStatus(dxClusterService, ct)))
            .WithName("DxClusterStatus");
    }

    private static void RegisterQrzEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("qrz").WithTags("qrz.com");

        builder.MapGet("{call}", async Task<Results<NotFound, Ok<QrzCallsign>, ProblemHttpResult>> (string call, IQrzService qrzService, CancellationToken ct) =>
        {
            var (response, notFound) = await QrzHandlers.Lookup(call, qrzService, ct);

            if (notFound)
                return TypedResults.NotFound();

            return response is null ? TypedResults.Problem("QRZ lookup failed") : TypedResults.Ok(response.Callsign);
        })
        .RequireAuthorization(Policies.AdminOnly)
        .WithName("QrzCallLookup");
    }

    private static void RegisterHamEventsEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("hamevents").WithTags("HAM events");

        builder.MapGet("list", async ([FromQuery]DateTimeOffset? since, HrdDbContext dbContext, CancellationToken ct) =>
                TypedResults.Ok(await HamEventHandlers.GetEvents(since, dbContext, ct)))
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("HamEvents");

        builder.MapGet("active", async (HrdDbContext dbContext, CancellationToken ct) =>
                TypedResults.Ok(await HamEventHandlers.GetActiveEvents(dbContext, ct)))
            .RequireAuthorization(Policies.AdminOnly)
            .WithName("ActiveHamEvents");
    }

    private static void RegisterToolsEndpoints(IEndpointRouteBuilder v1Builder)
    {
        var builder = v1Builder.MapGroup("tools").WithTags("tools");

        builder.MapGet("grid", Results<BadRequest<string>, Ok<string>> (string? latitude, string? longitude) =>
        {
            if (string.IsNullOrWhiteSpace(latitude) || string.IsNullOrWhiteSpace(longitude))
                return TypedResults.BadRequest("Both latitude and longitude parameters are required");

            if (!double.TryParse(latitude, CultureInfo.InvariantCulture, out var lat))
                return TypedResults.BadRequest($"Invalid latitude value: {latitude}");

            if (!double.TryParse(longitude, CultureInfo.InvariantCulture, out var lon))
                return TypedResults.BadRequest($"Invalid longitude value: {longitude}");

            var square = UtilsHandlers.CoordinatesToGridSquare(lat, lon);

            if (square.Length != 6)
                return TypedResults.BadRequest(square);

            return TypedResults.Ok(square);
        })
        .WithName("GridLookup");
    }
}
