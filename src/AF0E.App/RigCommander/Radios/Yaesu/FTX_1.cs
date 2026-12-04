using System.IO.Ports;
using System.Text;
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

    public FTX_1(string portName, int baudRate, bool? dtrEnable = null, bool? rtsEnable = null,
        int replyDelayMs = 40, int readTimeoutMs = 1000, int stopBits = 2)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(replyDelayMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readTimeoutMs);
        if (stopBits is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(stopBits), "Stop bits must be 1 or 2.");

        _replyDelayMs = replyDelayMs;
        _readTimeoutMs = readTimeoutMs;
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

    public long GetFrequency() => _cat.GetFrequency();

    public void SetFrequency(long frequencyHz) => _cat.SetFrequency(frequencyHz);

    /// <summary>
    /// Sets the MAIN-side mode. CW filter presets are 1: 1200 Hz, 2: 500 Hz, 3: 250 Hz.
    /// Other modes retain their bandwidth.
    /// </summary>
    public void SetMode(string modeText, byte filter) => _cat.SetMode(modeText, filter);

    public void SetNoiseReduction(bool enabled) => _cat.SetNoiseReduction(enabled);

    public void SetNoiseBlanker(bool enabled) => _cat.SetNoiseBlanker(enabled);

    public bool GetAttenuator() => _cat.GetAttenuator();

    public void SetAttenuator(bool enabled) => _cat.SetAttenuator(enabled);

    public bool GetAudioPeakFilter() => _cat.GetAudioPeakFilter();

    public void SetAudioPeakFilter(bool enabled) => _cat.SetAudioPeakFilter(enabled);

    public void AutoZeroBeat() => _cat.AutoZeroBeat();

    public RadioStatus GetStatus() => _cat.GetStatus();

    private void Send(string command)
    {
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
