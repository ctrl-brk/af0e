using System.Diagnostics.CodeAnalysis;
using System.Net.Mime;
using Microsoft.AspNetCore.Http.HttpResults;
using RigCommander.Abstractions;
using RigCommander.Contracts;

namespace RigCommander.Endpoints;

[SuppressMessage("Performance", "CA1848:Use the LoggerMessage delegates")]
public static class RadioEndpoints
{
    public static void RegisterRadioEndpoints(this WebApplication app, IRadio radio, RigCommanderSettings settings, ILogger logger)
    {
        MapRadioCommands(app.MapGroup("/radio"), radio, settings, logger);
        app.MapGet("/config", () => Results.Ok(settings))
            .Produces(StatusCodes.Status200OK);
    }

    public static void RegisterRadioEndpoints(this WebApplication app, IReadOnlyDictionary<string, IRadio> radios,
        string defaultRadio, RigCommanderSettings settings, ILogger logger)
    {
        app.RegisterRadioEndpoints(radios[defaultRadio], settings, logger);
        foreach (var (name, radio) in radios)
        {
            var group = app.MapGroup($"/radios/{name}");
            group.AddEndpointFilter(async (context, next) =>
            {
                using var scope = logger.BeginScope(new Dictionary<string, object> { ["Radio"] = name });
                return await next(context);
            });
            MapRadioCommands(group, radio, settings, logger);
        }

        app.MapGet("/radios", () => TypedResults.Ok(new { ok = true, defaultRadio, radios = radios.Keys }));
    }

    private static void MapRadioCommands(RouteGroupBuilder group, IRadio radio, RigCommanderSettings settings, ILogger logger)
    {
        group.MapGet("/att", () => GetAttenuator(radio, logger));
        group.MapPost("/att", (AttenuatorRequest request) => SetAttenuator(request, radio, logger));
        group.MapGet("/apf", () => GetAudioPeakFilter(radio, logger));
        group.MapPost("/apf", (ApfRequest request) => SetAudioPeakFilter(request, radio, logger));
        group.MapPost("/zin", () => AutoZeroBeat(radio, logger));

        group.MapPost("/status", (SetStatusRequest req) =>
            {
                var statusDelayMs = Math.Max(0, settings.StatusDelayMs);

                switch (req.FrequencyHz)
                {
                    case null when string.IsNullOrWhiteSpace(req.Mode):
                        return Results.BadRequest(new { ok = false, error = "Provide FrequencyHz and/or Mode." });
                    case <= 0 or > 3_000_000_000L:
                        return Results.BadRequest(new { ok = false, error = "FrequencyHz must be a positive Hz value in a reasonable range." });
                }

                if (req.Filter is < 1 or > 3)
                    return Results.BadRequest(new { ok = false, error = "Filter must be a value between 1 and 3." });

                try
                {
                    var status = radio.WithConnection(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(req.Mode))
                            radio.SetMode(req.Mode!, req.Filter ?? 1);

                        if (req.FrequencyHz is null)
                            return radio.GetStatus();

                        radio.SetFrequency(req.FrequencyHz.Value);
                        if (statusDelayMs > 0)
                            Thread.Sleep(statusDelayMs);

                        return radio.GetStatus();
                    });

                    return Results.Ok(new
                    {
                        ok = true,
                        applied = new { req.FrequencyHz, req.Mode },
                        current = new
                        {
                            frequencyHz = status.FrequencyHz,
                            mode = status.Mode,
                            filter = status.Filter,
                            data = status.DataModeOn,
                            noiseReduction = status.NoiseReductionOn
                        }
                    });
                }
                catch (ArgumentException ex)
                {
                    logger.LogWarning(ex, "[/radio/status POST] Invalid payload");
                    return Results.BadRequest(new { ok = false, error = ex.Message });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/status POST] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Accepts<SetStatusRequest>(MediaTypeNames.Application.Json)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/frequency", (SetFrequencyRequest req) =>
            {
                var statusDelayMs = Math.Max(0, settings.StatusDelayMs);

                if (req.FrequencyHz is <= 0 or > 3_000_000_000L)
                    return Results.BadRequest(new { ok = false, error = "FrequencyHz must be a positive Hz value in a reasonable range." });

                try
                {
                    var status = radio.WithConnection(() =>
                    {
                        radio.SetFrequency(req.FrequencyHz);
                        if (statusDelayMs > 0)
                            Thread.Sleep(statusDelayMs);
                        return radio.GetStatus();
                    });

                    return Results.Ok(new
                    {
                        ok = true,
                        applied = new { frequencyHz = req.FrequencyHz },
                        current = new
                        {
                            frequencyHz = status.FrequencyHz,
                            mode = status.Mode,
                            filter = status.Filter,
                            data = status.DataModeOn,
                            noiseReduction = status.NoiseReductionOn
                        }
                    });
                }
                catch (ArgumentException ex)
                {
                    logger.LogWarning(ex, "[/radio/frequency POST] Invalid frequency");
                    return Results.BadRequest(new { ok = false, error = ex.Message });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/frequency POST] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Accepts<SetFrequencyRequest>(MediaTypeNames.Application.Json)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/mode", (SetModeRequest req) =>
            {
                if (string.IsNullOrWhiteSpace(req.Mode))
                    return Results.BadRequest(new { ok = false, error = "Mode is required." });

                try
                {
                    var status = radio.WithConnection(() =>
                    {
                        radio.SetMode(req.Mode, 1);
                        return radio.GetStatus();
                    });

                    return Results.Ok(new
                    {
                        ok = true,
                        applied = new { mode = req.Mode },
                        current = new
                        {
                            frequencyHz = status.FrequencyHz,
                            mode = status.Mode,
                            filter = status.Filter,
                            data = status.DataModeOn,
                            noiseReduction = status.NoiseReductionOn
                        }
                    });
                }
                catch (ArgumentException ex)
                {
                    logger.LogWarning(ex, "[/radio/mode POST] Invalid mode");
                    return Results.BadRequest(new { ok = false, error = ex.Message });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/mode POST] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Accepts<SetModeRequest>(MediaTypeNames.Application.Json)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/nr", (NrRequest req) =>
        {
            try
            {
                radio.WithConnection(() =>
                {
                    radio.SetNoiseReduction(req.Enabled);
                    return 0;
                });

                var status = radio.WithConnection(radio.GetStatus);

                return Results.Ok(new
                {
                    ok = true,
                    noiseReduction = status.NoiseReductionOn
                });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[/radio/nr] Failed");
                return Results.Json(new { ok = false, error = "Failed to set noise reduction." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .Accepts<NrRequest>(MediaTypeNames.Application.Json)
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/nb", (NbRequest req) =>
            {
                try
                {
                    radio.WithConnection(() =>
                    {
                        radio.SetNoiseBlanker(req.Enabled);
                        return 0;
                    });

                    var status = radio.WithConnection(radio.GetStatus);

                    return Results.Ok(new
                    {
                        ok = true,
                        noiseBlanker = status.NoiseBlankerOn
                    });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.BadRequest(new { ok = false, error = ex.Message });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/nb] Failed");
                    return Results.Json(new { ok = false, error = "Failed to set noise blanker." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Accepts<NrRequest>(MediaTypeNames.Application.Json)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/status", () =>
            {
                try
                {
                    var status = radio.WithConnection(radio.GetStatus);
                    return Results.Ok(new { ok = true, frequencyHz = status.FrequencyHz, mode = status.Mode, filter = status.Filter, data = status.DataModeOn, noiseReduction = status.NoiseReductionOn, noiseBlanker = status.NoiseBlankerOn, split = status.SplitOn });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/status GET] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/frequency", () =>
            {
                try
                {
                    var hz = radio.WithConnection(radio.GetFrequency);
                    return Results.Ok(new { ok = true, frequencyHz = hz });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/frequency GET] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/mode", () =>
            {
                try
                {
                    var status = radio.WithConnection(radio.GetStatus);
                    return Results.Ok(new { ok = true, mode = status.Mode, filter = status.Filter, data = status.DataModeOn, noiseReduction = status.NoiseReductionOn });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "[/radio/mode GET] Radio unavailable");
                    return Results.Json(new { ok = false, error = "Radio unavailable (CAT/CI-V communication failure)" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status503ServiceUnavailable);
    }

    private static Results<Ok<AttenuatorResponse>, BadRequest<AttenuatorErrorResponse>, JsonHttpResult<AttenuatorErrorResponse>> GetAttenuator(IRadio radio, ILogger logger)
    {
        if (radio is not IAttenuatorRadio attenuator)
        {
            logger.LogWarning("[/radio/att GET] The selected radio does not support attenuator control");
            return TypedResults.BadRequest(new AttenuatorErrorResponse(false, "The selected radio does not support attenuator control."));
        }

        try
        {
            var enabled = radio.WithConnection(attenuator.GetAttenuator);
            return TypedResults.Ok(new AttenuatorResponse(true, enabled));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[/radio/att GET] Radio unavailable");
            return TypedResults.Json(new AttenuatorErrorResponse(false, "Failed to read attenuator."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Results<Ok<AttenuatorResponse>, BadRequest<AttenuatorErrorResponse>, JsonHttpResult<AttenuatorErrorResponse>> SetAttenuator(AttenuatorRequest request, IRadio radio, ILogger logger)
    {
        if (radio is not IAttenuatorRadio attenuator)
        {
            logger.LogWarning("[/radio/att POST] The selected radio does not support attenuator control");
            return TypedResults.BadRequest(new AttenuatorErrorResponse(false, "The selected radio does not support attenuator control."));
        }

        try
        {
            var enabled = radio.WithConnection(() =>
            {
                attenuator.SetAttenuator(request.Enabled);
                var current = attenuator.GetAttenuator();
                if (current != request.Enabled)
                    throw new IOException("The radio did not apply the attenuator setting.");

                return current;
            });
            return TypedResults.Ok(new AttenuatorResponse(true, enabled));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[/radio/att POST] Radio unavailable");
            return TypedResults.Json(new AttenuatorErrorResponse(false, "Failed to set attenuator."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Results<Ok<ApfResponse>, BadRequest<CwErrorResponse>, JsonHttpResult<CwErrorResponse>>
        GetAudioPeakFilter(IRadio radio, ILogger logger)
    {
        try
        {
            var cw = RequireCwAssist(radio);
            var enabled = radio.WithConnection(cw.GetAudioPeakFilter);
            return TypedResults.Ok(new ApfResponse(true, enabled));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "[/radio/apf GET] APF unavailable");
            return TypedResults.BadRequest(new CwErrorResponse(false, ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[/radio/apf GET] Radio unavailable");
            return TypedResults.Json(new CwErrorResponse(false, "Failed to read audio peak filter."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Results<Ok<ApfResponse>, BadRequest<CwErrorResponse>, JsonHttpResult<CwErrorResponse>> SetAudioPeakFilter(ApfRequest request, IRadio radio, ILogger logger)
    {
        try
        {
            var cw = RequireCwAssist(radio);
            var enabled = radio.WithConnection(() =>
            {
                cw.SetAudioPeakFilter(request.Enabled);
                return cw.GetAudioPeakFilter();
            });
            return TypedResults.Ok(new ApfResponse(true, enabled));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "[/radio/apf POST] APF unavailable");
            return TypedResults.BadRequest(new CwErrorResponse(false, ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[/radio/apf POST] Radio unavailable");
            return TypedResults.Json(new CwErrorResponse(false, "Failed to set audio peak filter."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Results<Accepted<ZinResponse>, BadRequest<CwErrorResponse>, JsonHttpResult<CwErrorResponse>> AutoZeroBeat(IRadio radio, ILogger logger)
    {
        try
        {
            var cw = RequireCwAssist(radio);
            radio.WithConnection(() =>
            {
                cw.AutoZeroBeat();
                return 0;
            });
            return TypedResults.Accepted((string?)null, new ZinResponse(true, true));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "[/radio/zin] ZIN unavailable");
            return TypedResults.BadRequest(new CwErrorResponse(false, ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[/radio/zin] Radio unavailable");
            return TypedResults.Json(new CwErrorResponse(false, "Failed to trigger automatic zero-beat."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static ICwAssistRadio RequireCwAssist(IRadio radio) => radio as ICwAssistRadio
        ?? throw new InvalidOperationException("The selected radio does not support APF and ZIN controls.");
}
