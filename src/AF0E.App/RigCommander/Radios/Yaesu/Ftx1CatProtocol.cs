using System.Globalization;
using RigCommander.Contracts;

namespace RigCommander.Radios.Yaesu;

internal sealed class Ftx1CatProtocol(Action<string> send, Func<string, string> query)
{
    public long GetFrequency() => ReadNumber("FA", 9, 30_000, 470_000_000);

    public void SetFrequency(long frequencyHz)
    {
        if (frequencyHz is < 30_000 or > 470_000_000)
            throw new ArgumentOutOfRangeException(nameof(frequencyHz), "FTX-1 frequency must be between 30000 and 470000000 Hz.");

        send($"FA{frequencyHz.ToString("D9", CultureInfo.InvariantCulture)};");
    }

    public void SetMode(string modeText, byte filter = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modeText);
        var token = modeText.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

        var code = token switch
        {
            "LSB" => '1',
            "USB" => '2',
            "CW" or "CWU" => '3',
            "FM" => '4',
            "AM" => '5',
            "RTTY" or "RTTYL" => '6',
            "CWR" or "CWL" => '7',
            "LSBD" or "DIGL" or "DATAL" => '8',
            "RTTYR" or "RTTYU" => '9',
            "DATAFM" or "FMD" or "PKT" or "PACKET" => 'A',
            "FMN" => 'B',
            "USBD" or "DIG" or "DIGU" or "DATAU" or "FT8" or "FT4" or "FT2" => 'C',
            "AMN" => 'D',
            "PSK" => 'E',
            "DATAFMN" or "FMND" => 'F',
            "C4FM" or "C4FMDN" => 'H',
            "C4FMVW" => 'I',
            _ => throw new ArgumentException($"Unsupported mode '{modeText}' for FTX-1.", nameof(modeText))
        };
        int? cwWidth = code is '3' or '7' ? filter switch
        {
            1 => 13,
            2 => 10,
            3 => 5,
            _ => throw new ArgumentOutOfRangeException(nameof(filter), "CW filter must be 1, 2 or 3.")
        } : null;

        send($"MD0{code};");
        if (cwWidth is null)
            return;

        if (ReadParameter("MD0", 1)[0] != code)
            throw new IOException($"FTX-1 did not apply CW mode '{modeText}'.");

        // NAR uses a separate menu width; disable it so WIDTH determines the preset.
        send("NA00;");
        send($"SH00{cwWidth.Value.ToString("D2", CultureInfo.InvariantCulture)};");
        if (ReadNumber("NA0", 1, 0, 1) != 0 || ReadCwWidth() != cwWidth.Value)
            throw new IOException($"FTX-1 did not apply CW filter {filter}.");
    }

    public void SetNoiseReduction(bool enabled) => SetLevel("RL0", 2, enabled);

    public void SetNoiseBlanker(bool enabled) => SetLevel("NL0", 3, enabled);

    public bool GetAttenuator() => ReadNumber("RA0", 1, 0, 1) == 1;

    public void SetAttenuator(bool enabled) => send(enabled ? "RA01;" : "RA00;");

    public bool GetAudioPeakFilter()
    {
        EnsureCwMode();
        return ReadNumber("CO02", 4, 0, 1) == 1;
    }

    public void SetAudioPeakFilter(bool enabled)
    {
        EnsureCwMode();
        send(enabled ? "CO020001;" : "CO020000;");
        if (ReadNumber("CO02", 4, 0, 1) != (enabled ? 1 : 0))
            throw new IOException("FTX-1 did not apply the audio peak filter setting.");
    }

    public void AutoZeroBeat()
    {
        EnsureCwMode();
        if (GetTransmitState() != "RX")
            throw new InvalidOperationException("Automatic zero-beat requires the radio to be receiving.");

        send("ZI0;");
        // ZI has no answer; a subsequent read surfaces CAT errors, not tuning success.
        _ = GetFrequency();
    }

    public string GetTransmitState()
    {
        var state = ReadParameter("RI0", 7);
        if (!state.All(char.IsAsciiDigit) || state[2] is not ('0' or '1' or '2'))
            throw new InvalidDataException($"FTX-1 returned invalid radio state '{state}'.");
        return state[2] switch
        {
            '0' => "RX",
            '1' => "TX",
            _ => "TX INHIBIT"
        };
    }

    public RadioStatus GetStatus()
    {
        var frequencyHz = GetFrequency();
        var (mode, dataOn) = ReadMode();
        var filter = mode is "CW" or "CWR" ? ReadCwFilter() : null;
        var noiseReductionOn = ReadNumber("RL0", 2, 0, 10) > 0;
        var noiseBlankerOn = ReadNumber("NL0", 3, 0, 10) > 0;
        var splitOn = ReadNumber("ST", 1, 0, 1) == 1;

        return new RadioStatus(frequencyHz, mode, Filter: filter, DataModeOn: dataOn,
            NoiseReductionOn: noiseReductionOn, NoiseBlankerOn: noiseBlankerOn, SplitOn: splitOn);
    }

    private void EnsureCwMode()
    {
        var (mode, _) = ReadMode();
        if (mode is not ("CW" or "CWR"))
            throw new InvalidOperationException("APF and automatic zero-beat require CW or CWR mode.");
    }

    private (string Mode, bool DataOn) ReadMode()
    {
        var modeReply = ReadParameter("MD0", 1);
        return modeReply[0] switch
        {
            '1' => ("LSB", false),
            '2' => ("USB", false),
            '3' => ("CW", false),
            '4' => ("FM", false),
            '5' => ("AM", false),
            '6' => ("RTTY", false),
            '7' => ("CWR", false),
            '8' => ("LSB-D", true),
            '9' => ("RTTYR", false),
            'A' => ("DATA-FM", true),
            'B' => ("FMN", false),
            'C' => ("USB-D", true),
            'D' => ("AMN", false),
            'E' => ("PSK", true),
            'F' => ("DATA-FM-N", true),
            'H' => ("C4FM-DN", false),
            'I' => ("C4FM-VW", false),
            _ => throw new InvalidDataException($"FTX-1 returned unsupported mode code '{modeReply}'.")
        };
    }

    private void SetLevel(string command, int digits, bool enabled)
    {
        // Keep an already enabled level rather than resetting the operator's setting.
        if (enabled && ReadNumber(command, digits, 0, 10) > 0)
            return;

        var level = enabled ? 1 : 0;
        send($"{command}{level.ToString($"D{digits}", CultureInfo.InvariantCulture)};");
        if (ReadNumber(command, digits, 0, 10) != level)
            throw new IOException($"FTX-1 did not apply level {level} for '{command}'.");
    }

    private byte? ReadCwFilter()
    {
        if (ReadNumber("NA0", 1, 0, 1) != 0)
            return null;

        return ReadCwWidth() switch
        {
            13 => 1,
            0 or 10 => 2, // CW's default WIDTH (00) is 500 Hz.
            5 => 3,
            _ => null
        };
    }

    private long ReadCwWidth() => ReadNumber("SH0", 2, 0, 21, "SH00");

    private long ReadNumber(string command, int digits, long minimum, long maximum, string? replyPrefix = null)
    {
        var parameter = ReadParameter(command, digits, replyPrefix);
        if (!long.TryParse(parameter, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value < minimum || value > maximum)
            throw new InvalidDataException($"FTX-1 returned invalid value '{parameter}' for '{command}'.");

        return value;
    }

    private string ReadParameter(string command, int digits, string? replyPrefix = null)
    {
        replyPrefix ??= command;
        var reply = query($"{command};");
        if (reply.Length != replyPrefix.Length + digits + 1
            || !reply.StartsWith(replyPrefix, StringComparison.Ordinal)
            || reply[^1] != ';')
            throw new InvalidDataException($"FTX-1 returned invalid CAT reply '{reply}' for '{command}'.");

        return reply.Substring(replyPrefix.Length, digits);
    }
}
