using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RigCommander.Abstractions;
using RigCommander.Contracts;
using RigCommander.Endpoints;
using RigCommander.Radios.Yaesu;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class RadioEndpointsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attenuator_ReturnsVerifiedState(bool enabled)
    {
        var commands = new List<string>();
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
        {
            queries.Add(command);
            return enabled ? "RA01;" : "RA00;";
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var setResponse = await client.PostAsJsonAsync("/radio/att", new AttenuatorRequest(enabled));
        using var getResponse = await client.GetAsync(new Uri("/radio/att", UriKind.Relative));

        setResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await setResponse.Content.ReadFromJsonAsync<AttenuatorResponse>()).Should().Be(new AttenuatorResponse(true, enabled));
        (await getResponse.Content.ReadFromJsonAsync<AttenuatorResponse>()).Should().Be(new AttenuatorResponse(true, enabled));
        commands.Should().Equal(enabled ? "RA01;" : "RA00;");
        queries.Should().Equal("RA0;", "RA0;");
        radio.Connections.Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attenuator_RejectsUnsupportedRadioBeforeConnecting(bool post)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new RejectingRadio(false);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = post
            ? await client.PostAsJsonAsync("/radio/att", new AttenuatorRequest(true))
            : await client.GetAsync(new Uri("/radio/att", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await response.Content.ReadFromJsonAsync<AttenuatorErrorResponse>();
        error.Should().NotBeNull();
        error!.Ok.Should().BeFalse();
        error.Error.Should().Contain("does not support attenuator");
        radio.Connections.Should().Be(0);
    }

    [Theory]
    [InlineData(false, "timeout")]
    [InlineData(true, "timeout")]
    [InlineData(false, "invalid")]
    [InlineData(true, "invalid")]
    [InlineData(true, "mismatch")]
    public async Task Attenuator_ReturnsUnavailableForCatFailureOrUnappliedSetting(bool post, string failure)
    {
        var cat = new Ftx1CatProtocol(_ => {}, _ => failure switch
        {
            "timeout" => throw new TimeoutException("No CAT reply."),
            "invalid" => "RA02;",
            "mismatch" => "RA00;",
            _ => throw new InvalidOperationException("Unexpected failure type.")
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = post
            ? await client.PostAsJsonAsync("/radio/att", new AttenuatorRequest(true))
            : await client.GetAsync(new Uri("/radio/att", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<AttenuatorErrorResponse>())!.Ok.Should().BeFalse();
        radio.Connections.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apf_ReturnsActualStateAndPreservesOtherSettings(bool enabled)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "MD0;" => "MD03;",
            "CO02;" => enabled ? "CO020001;" : "CO020000;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var setResponse = await client.PostAsJsonAsync("/radio/apf", new ApfRequest(enabled));
        using var getResponse = await client.GetAsync(new Uri("/radio/apf", UriKind.Relative));

        setResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await setResponse.Content.ReadFromJsonAsync<ApfResponse>()).Should().Be(new ApfResponse(true, enabled));
        (await getResponse.Content.ReadFromJsonAsync<ApfResponse>()).Should().Be(new ApfResponse(true, enabled));
        commands.Should().Equal(enabled ? "CO020001;" : "CO020000;");
    }

    [Fact]
    public async Task Zin_ReturnsTriggeredWithoutClaimingTuningSuccess()
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "MD0;" => "MD03;",
            "RI0;" => "RI00000000;",
            "FA;" => "FA014250000;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = await client.PostAsync(new Uri("/radio/zin", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await response.Content.ReadFromJsonAsync<ZinResponse>()).Should().Be(new ZinResponse(true, true));
        commands.Should().Equal("ZI0;");
    }

    [Theory]
    [InlineData("/radio/apf", false)]
    [InlineData("/radio/apf", true)]
    [InlineData("/radio/zin", true)]
    public async Task CwAssist_RejectsUnsupportedRadiosBeforeConnecting(string endpoint, bool post)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new RejectingRadio(false);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = post
            ? await client.PostAsJsonAsync(endpoint, new ApfRequest(true))
            : await client.GetAsync(new Uri(endpoint, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await response.Content.ReadFromJsonAsync<CwErrorResponse>();
        error.Should().NotBeNull();
        error!.Ok.Should().BeFalse();
        error.Error.Should().Contain("does not support");
        radio.Connections.Should().Be(0);
    }

    [Theory]
    [InlineData("/radio/apf", false, false)]
    [InlineData("/radio/apf", true, false)]
    [InlineData("/radio/zin", true, false)]
    [InlineData("/radio/apf", false, true)]
    [InlineData("/radio/apf", true, true)]
    [InlineData("/radio/zin", true, true)]
    public async Task CwAssist_DistinguishesInvalidModeFromCatFailure(string endpoint, bool post, bool communicationFailure)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => communicationFailure
            ? throw new TimeoutException("No CAT reply.")
            : command == "MD0;" ? "MD02;" : throw new InvalidOperationException($"Unexpected query '{command}'."));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = post
            ? await client.PostAsJsonAsync(endpoint, new ApfRequest(true))
            : await client.GetAsync(new Uri(endpoint, UriKind.Relative));

        response.StatusCode.Should().Be(communicationFailure ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<CwErrorResponse>())!.Ok.Should().BeFalse();
        commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Zin_RejectsTransmittingWithoutTriggering()
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "MD0;" => "MD03;",
            "RI0;" => "RI00010000;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings(), NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = await client.PostAsync(new Uri("/radio/zin", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData("CW", '3', 1, "SH0013;")]
    [InlineData("CW", '3', 2, "SH0010;")]
    [InlineData("CW", '3', 3, "SH0005;")]
    [InlineData("CWR", '7', 3, "SH0005;")]
    public async Task SetStatus_AppliesAndReportsCwPreset(string mode, char code, byte filter, string widthReply)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "FA;" => "FA014250000;",
            "MD0;" => $"MD0{code};",
            "NA0;" => "NA00;",
            "SH0;" => widthReply,
            "RL0;" => "RL000;",
            "NL0;" => "NL0000;",
            "ST;" => "ST0;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new ProtocolRadio(cat);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings { StatusDelayMs = 0 }, NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = await client.PostAsJsonAsync("/radio/status", new SetStatusRequest(null, mode, filter));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>();
        body.Should().NotBeNull();
        body!.RootElement.GetProperty("current").GetProperty("filter").GetByte().Should().Be(filter);
        commands.Should().Equal($"MD0{code};", "NA00;", widthReply);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.BadRequest)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task SetFrequency_DistinguishesInvalidFrequencyFromCommunicationFailure(bool invalidFrequency, HttpStatusCode expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        using var radio = new RejectingRadio(invalidFrequency);
        app.RegisterRadioEndpoints(radio, new RigCommanderSettings { StatusDelayMs = 0 }, NullLogger.Instance);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var response = await client.PostAsJsonAsync("/radio/frequency", new SetFrequencyRequest(500_000_000));

        response.StatusCode.Should().Be(expected);
    }

    private sealed class ProtocolRadio(Ftx1CatProtocol cat) : IRadio, ICwAssistRadio, IAttenuatorRadio
    {
        public int Connections { get; private set; }
        public T WithConnection<T>(Func<T> action)
        {
            Connections++;
            return action();
        }
        public void SetFrequency(long frequencyHz) => cat.SetFrequency(frequencyHz);
        public long GetFrequency() => cat.GetFrequency();
        public void SetMode(string modeText, byte filter) => cat.SetMode(modeText, filter);
        public void SetNoiseReduction(bool enabled) => cat.SetNoiseReduction(enabled);
        public void SetNoiseBlanker(bool enabled) => cat.SetNoiseBlanker(enabled);
        public bool GetAttenuator() => cat.GetAttenuator();
        public void SetAttenuator(bool enabled) => cat.SetAttenuator(enabled);
        public bool GetAudioPeakFilter() => cat.GetAudioPeakFilter();
        public void SetAudioPeakFilter(bool enabled) => cat.SetAudioPeakFilter(enabled);
        public void AutoZeroBeat() => cat.AutoZeroBeat();
        public RadioStatus GetStatus() => cat.GetStatus();
        public void Dispose() {}
    }

    private sealed class RejectingRadio(bool invalidFrequency) : IRadio
    {
        public int Connections { get; private set; }
        public T WithConnection<T>(Func<T> action)
        {
            Connections++;
            return action();
        }
        public void SetFrequency(long frequencyHz)
        {
            if (invalidFrequency)
                throw new ArgumentOutOfRangeException(nameof(frequencyHz));

            throw new TimeoutException("No CAT response.");
        }
        public long GetFrequency() => throw new NotSupportedException();
        public void SetMode(string modeText, byte filter) => throw new NotSupportedException();
        public void SetNoiseReduction(bool enabled) => throw new NotSupportedException();
        public void SetNoiseBlanker(bool enabled) => throw new NotSupportedException();
        public RadioStatus GetStatus() => throw new NotSupportedException();
        public void Dispose() {}
    }
}
