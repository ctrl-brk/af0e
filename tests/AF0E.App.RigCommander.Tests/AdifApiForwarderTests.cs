using AF0E.Common.Utils;
using Microsoft.Extensions.Logging;
using RigCommander.Abstractions;
using RigCommander.Services;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class AdifApiForwarderTests
{
    [Theory]
    [InlineData("<band:0><mode:3>SSB", "Missing BAND")]
    [InlineData("<band:4>70cm<mode:0>", "Missing MODE/SUBMODE")]
    public async Task RejectedRecord_LogsReasonSenderAndFullAdifAtWarning(string fields, string expectedError)
    {
        var raw = $"<call:5>T1EST\r\n{fields}\n<comment:500>{new string('x', 500)}<EOR>";
        var parsed = Assert.Single(AdifParser.Parse(raw));
        var logger = new RecordingLogger();
        var activity = new RecordingActivityLog();
        using var forwarder = new AdifApiForwarder("http://127.0.0.1:1/api/v1/",
            new AdifForwardingSettings(), logger, activity);
        await forwarder.StartAsync(CancellationToken.None);
        Assert.True(forwarder.TryEnqueue(new AdifForwardingItem(DateTime.UtcNow, "Raw UDP ADIF",
            "192.0.2.10:50834", raw, parsed.Fields)));

        var warning = await activity.Warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var escaped = raw.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        Assert.Contains(expectedError, warning, StringComparison.Ordinal);
        Assert.Contains("Raw UDP ADIF", warning, StringComparison.Ordinal);
        Assert.Contains("192.0.2.10:50834", warning, StringComparison.Ordinal);
        Assert.Contains(escaped, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", warning, StringComparison.Ordinal);
        Assert.Equal(LogLevel.Warning, logger.Level);
        Assert.Contains(expectedError, logger.Message, StringComparison.Ordinal);
        Assert.Contains("192.0.2.10:50834", logger.Message, StringComparison.Ordinal);
        Assert.Contains(escaped, logger.Message, StringComparison.Ordinal);
    }

    private sealed class RecordingActivityLog : IScriptActivityLog
    {
        public TaskCompletionSource<string> Warning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Log(ActivityLogLevel level, string message)
        {
            if (level == ActivityLogLevel.Warning)
                Warning.TrySetResult(message);
        }
    }

    private sealed class RecordingLogger : ILogger<AdifApiForwarder>
    {
        public LogLevel Level { get; private set; }
        public string Message { get; private set; } = string.Empty;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Message = formatter(state, exception);
        }
    }
}
