using Microsoft.Extensions.Logging;
using RigCommander.Abstractions;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class RadioIntentLoggingTests
{
    [Theory]
    [InlineData("FTX-1", "FA014250000;")]
    [InlineData("FT-897", "0142500001")]
    [InlineData("IC-7410", "FEFE7CE0050000251400FD")]
    [InlineData("IC-9100", "FEFE7CE0050000251400FD")]
    public void SetFrequency_LogsIntentBeforeCommandEvenWhenWriteFails(string name, string expectedCommand)
    {
        ArgumentNullException.ThrowIfNull(name);
        using var provider = new RecordingProvider();
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));
        using var radio = CreateRadio(name, factory);

        // A closed port exercises the logging boundary without accessing radio hardware.
        Assert.Throws<InvalidOperationException>(() => radio.SetFrequency(14_250_000));

        Assert.Equal(2, provider.Events.Count);
        Assert.All(provider.Events, entry => Assert.Equal(LogLevel.Debug, entry.Level));
        Assert.Contains("Intent on COM22", provider.Events[0].Message, StringComparison.Ordinal);
        Assert.Contains("14250000 Hz", provider.Events[0].Message, StringComparison.Ordinal);
        Assert.Contains(expectedCommand, provider.Events[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FTX-1")]
    [InlineData("FT-897")]
    [InlineData("IC-7410")]
    [InlineData("IC-9100")]
    public void SetMode_LogsRequestedModeAndFilter(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        using var provider = new RecordingProvider();
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));
        using var radio = CreateRadio(name, factory);

        Assert.Throws<InvalidOperationException>(() => radio.SetMode("CW", 3));

        Assert.Contains("CW", provider.Events[0].Message, StringComparison.Ordinal);
        Assert.Contains("3", provider.Events[0].Message, StringComparison.Ordinal);
        Assert.Equal("RadioIntent", provider.Events[0].Event.Name);
        Assert.Equal("CatCommand", provider.Events[1].Event.Name);
        if (name == "FTX-1")
            Assert.Contains("RI0;", provider.Events[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FTX-1")]
    [InlineData("FT-897")]
    [InlineData("IC-7410")]
    [InlineData("IC-9100")]
    public void IntentAndCommandLogging_FollowApplicationLevel(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        using var provider = new RecordingProvider();
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(provider));
        using var radio = CreateRadio(name, factory);

        Assert.Throws<InvalidOperationException>(() => radio.SetFrequency(14_250_000));

        Assert.Empty(provider.Events);
    }

    [Fact]
    public void Ft897_LogsUnsupportedNoiseRequestsWithoutCommands()
    {
        using var provider = new RecordingProvider();
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));
        using var radio = CreateRadio("FT-897", factory);

        radio.SetNoiseReduction(true);
        radio.SetNoiseBlanker(false);

        Assert.Equal(2, provider.Events.Count);
        Assert.All(provider.Events, entry =>
        {
            Assert.Equal("RadioIntent", entry.Event.Name);
            Assert.Contains("unsupported, no CAT command sent", entry.Message, StringComparison.Ordinal);
        });
    }

    private static IRadio CreateRadio(string name, ILoggerFactory factory) =>
        RadioFactory.Create(new RadioProfileSettings
        {
            Name = name,
            Kind = name.StartsWith("IC-", StringComparison.Ordinal) ? RadioProfileKind.Icom : RadioProfileKind.Yaesu,
            Icom = new IcomSettings { PortName = "COM22", BaudRate = 19200, RadioAddress = 0x7C, ControllerAddress = 0xE0 },
            Yaesu = new YaesuSettings { PortName = "COM22", BaudRate = 38400 }
        }, factory);

    private sealed class RecordingProvider : ILoggerProvider
    {
        public List<(LogLevel Level, EventId Event, string Message)> Events { get; } = [];
        public ILogger CreateLogger(string categoryName) => new RecordingLogger(this);
        public void Dispose() {}

        private sealed class RecordingLogger(RecordingProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                provider.Events.Add((logLevel, eventId, formatter(state, exception)));
        }
    }
}
