using System.IO.Ports;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RigCommander.Abstractions;
using RigCommander.Contracts;

namespace RigCommander.Radios.Yaesu;

// ReSharper disable once InconsistentNaming
public sealed class FTX_1 : IRadio, ICwAssistRadio, IAttenuatorRadio
{
    private readonly SerialPort _port;
    private readonly Lock _lock = new();
    private readonly Ftx1CatProtocol _cat;
    private readonly int _replyDelayMs;
    private readonly int _readTimeoutMs;
    private readonly ILogger<FTX_1> _logger;
    private static readonly Action<ILogger, string, string, Exception?> LogCommand =
        LoggerMessage.Define<string, string>(LogLevel.Debug, new EventId(1, "CatCommand"),
            "[FTX-1] CAT TX on {PortName}: {Command}");
    private static readonly Action<ILogger, string, string, Exception?> LogIntent =
        LoggerMessage.Define<string, string>(LogLevel.Debug, new EventId(2, "RadioIntent"),
            "[FTX-1] Intent on {PortName}: {Intent}");
    private static readonly Action<ILogger, string, string, string, Exception?> LogReply =
        LoggerMessage.Define<string, string, string>(LogLevel.Debug, new EventId(3, "CatReply"),
            "[FTX-1] CAT RX on {PortName} while awaiting {Command}: {Reply}");
    private static readonly Action<ILogger, string, string, Exception?> LogTransmitState =
        LoggerMessage.Define<string, string>(LogLevel.Debug, new EventId(4, "RadioTransmitState"),
            "[FTX-1] State on {PortName} before mode change: {State}");

    public FTX_1(string portName, int baudRate, bool? dtrEnable = null, bool? rtsEnable = null,
        int replyDelayMs = 40, int readTimeoutMs = 1000, int stopBits = 2, ILogger<FTX_1>? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(replyDelayMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readTimeoutMs);
        if (stopBits is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(stopBits), "Stop bits must be 1 or 2.");

        _replyDelayMs = replyDelayMs;
        _readTimeoutMs = readTimeoutMs;
        _logger = logger ?? NullLogger<FTX_1>.Instance;
        _port = new SerialPort(portName, baudRate, Parity.None, 8, stopBits == 1 ? StopBits.One : StopBits.Two)
        {
            Handshake = Handshake.None,
            Encoding = Encoding.ASCII,
            ReadTimeout = readTimeoutMs,
            WriteTimeout = readTimeoutMs,
            DtrEnable = dtrEnable ?? false,
            RtsEnable = rtsEnable ?? false
        };
        _cat = new Ftx1CatProtocol(Send, Query);
    }

    public T WithConnection<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_lock)
        {
            try
            {
                if (!_port.IsOpen)
                    _port.Open();

                _port.DiscardInBuffer();
                LogIntent(_logger, _port.PortName, "Disable automatic CAT information before polling", null);
                Send("AI0;");
                return action();
            }
            finally
            {
                if (_port.IsOpen)
                    _port.Close();
            }
        }
    }

    public long GetFrequency()
    {
        LogIntent(_logger, _port.PortName, "Read MAIN frequency", null);
        return _cat.GetFrequency();
    }

    public void SetFrequency(long frequencyHz)
    {
        LogIntent(_logger, _port.PortName, $"Set MAIN frequency to {frequencyHz} Hz", null);
        _cat.SetFrequency(frequencyHz);
    }

    /// <summary>
    /// Sets the MAIN-side mode. CW filter presets are 1: 1200 Hz, 2: 500 Hz, 3: 250 Hz.
    /// Other modes retain their bandwidth.
    /// </summary>
    public void SetMode(string modeText, byte filter)
    {
        LogIntent(_logger, _port.PortName,
            $"Set MAIN mode to {modeText}; CW preset {filter} (1=1200 Hz, 2=500 Hz, 3=250 Hz), ignored for other modes; verify CW mode and bandwidth", null);
        if (_logger.IsEnabled(LogLevel.Debug))
            LogTransmitState(_logger, _port.PortName, _cat.GetTransmitState(), null);

        _cat.SetMode(modeText, filter);
    }

    public void SetNoiseReduction(bool enabled)
    {
        LogIntent(_logger, _port.PortName, enabled
            ? "Enable MAIN noise reduction; preserve an active level or enable level 1; verify readback"
            : "Disable MAIN noise reduction (level 0); verify readback", null);
        _cat.SetNoiseReduction(enabled);
    }

    public void SetNoiseBlanker(bool enabled)
    {
        LogIntent(_logger, _port.PortName, enabled
            ? "Enable MAIN noise blanker; preserve an active level or enable level 1; verify readback"
            : "Disable MAIN noise blanker (level 0); verify readback", null);
        _cat.SetNoiseBlanker(enabled);
    }

    public bool GetAttenuator()
    {
        LogIntent(_logger, _port.PortName, "Read MAIN attenuator state", null);
        return _cat.GetAttenuator();
    }

    public void SetAttenuator(bool enabled)
    {
        LogIntent(_logger, _port.PortName, $"Set MAIN attenuator enabled={enabled}", null);
        _cat.SetAttenuator(enabled);
    }

    public bool GetAudioPeakFilter()
    {
        LogIntent(_logger, _port.PortName, "Check CW mode and read MAIN audio peak filter state", null);
        return _cat.GetAudioPeakFilter();
    }

    public void SetAudioPeakFilter(bool enabled)
    {
        LogIntent(_logger, _port.PortName, $"Set MAIN audio peak filter enabled={enabled}; preserve width and center; check CW mode and verify readback", null);
        _cat.SetAudioPeakFilter(enabled);
    }

    public void AutoZeroBeat()
    {
        LogIntent(_logger, _port.PortName, "Trigger MAIN automatic CW zero-beat after checking CW mode and RX state; read frequency to check communication, not lock success", null);
        _cat.AutoZeroBeat();
    }

    public RadioStatus GetStatus()
    {
        LogIntent(_logger, _port.PortName, "Read MAIN frequency, mode, CW filter, noise reduction, noise blanker and split status", null);
        return _cat.GetStatus();
    }

    private void Send(string command)
    {
        LogCommand(_logger, _port.PortName, command, null);
        _port.Write(command);
        if (_replyDelayMs > 0)
            Thread.Sleep(_replyDelayMs);
    }

    private string Query(string command)
    {
        Send(command);
        var deadline = Environment.TickCount64 + _readTimeoutMs;
        var reply = new StringBuilder();

        try
        {
            while (reply.Length < 128)
            {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                    throw new TimeoutException($"FTX-1 timed out waiting for a reply to '{command}'.");

                _port.ReadTimeout = (int)remaining;
                var character = _port.ReadChar();
                if (character is < 0x20 or > 0x7E)
                    throw new InvalidDataException($"FTX-1 returned a non-ASCII CAT reply to '{command}'.");

                reply.Append((char)character);
                if (character != ';')
                    continue;

                var response = reply.ToString();
                LogReply(_logger, _port.PortName, command, response, null);
                if (response == "?;")
                    throw new IOException($"FTX-1 rejected CAT command '{command}'.");

                return response;
            }

            throw new InvalidDataException($"FTX-1 CAT reply to '{command}' exceeded 128 characters.");
        }
        finally
        {
            _port.ReadTimeout = _readTimeoutMs;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _port.Dispose();
        }
    }
}
