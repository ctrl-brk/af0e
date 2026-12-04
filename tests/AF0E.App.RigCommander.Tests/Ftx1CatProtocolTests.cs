using FluentAssertions;
using RigCommander.Radios.Yaesu;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class Ftx1CatProtocolTests
{
    [Theory]
    [InlineData(false, "RA00;")]
    [InlineData(true, "RA01;")]
    public void Attenuator_WritesAndReadsOnOffWithoutChangingOtherSettings(bool enabled, string expected)
    {
        var commands = new List<string>();
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
        {
            queries.Add(command);
            return expected;
        });

        cat.SetAttenuator(enabled);
        var actual = cat.GetAttenuator();

        commands.Should().Equal(expected);
        queries.Should().Equal("RA0;");
        actual.Should().Be(enabled);
    }

    [Theory]
    [InlineData("RA02;")]
    [InlineData("RA0X;")]
    [InlineData("RA001;")]
    [InlineData("RA11;")]
    [InlineData("RA01")]
    [InlineData("?;")]
    public void GetAttenuator_RejectsInvalidReplies(string reply)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), _ => reply);

        var action = () => cat.GetAttenuator();

        action.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(30_000, "FA000030000;")]
    [InlineData(14_250_000, "FA014250000;")]
    [InlineData(470_000_000, "FA470000000;")]
    public void SetFrequency_WritesNineDigitHertz(long frequency, string expected)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, _ => throw new InvalidOperationException("Unexpected query."));

        cat.SetFrequency(frequency);

        commands.Should().Equal(expected);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(29_999)]
    [InlineData(470_000_001)]
    [InlineData(long.MaxValue)]
    public void SetFrequency_RejectsOutOfRangeWithoutWriting(long frequency)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, _ => throw new InvalidOperationException("Unexpected query."));

        var action = () => cat.SetFrequency(frequency);

        action.Should().Throw<ArgumentOutOfRangeException>();
        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData("LSB", '1')]
    [InlineData("USB", '2')]
    [InlineData("CW", '3')]
    [InlineData("CW-U", '3')]
    [InlineData("FM", '4')]
    [InlineData("AM", '5')]
    [InlineData("RTTY", '6')]
    [InlineData("CWR", '7')]
    [InlineData("LSB-D", '8')]
    [InlineData("DIGL", '8')]
    [InlineData("RTTYR", '9')]
    [InlineData("DATA-FM", 'A')]
    [InlineData("PKT", 'A')]
    [InlineData("FMN", 'B')]
    [InlineData("USB-D", 'C')]
    [InlineData(" ft8 ", 'C')]
    [InlineData("FT4", 'C')]
    [InlineData("FT2", 'C')]
    [InlineData("DIGU", 'C')]
    [InlineData("AMN", 'D')]
    [InlineData("PSK", 'E')]
    [InlineData("DATA-FM-N", 'F')]
    [InlineData("C4FM-DN", 'H')]
    [InlineData("C4FM-VW", 'I')]
    public void SetMode_WritesMainSideMode(string mode, char code)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "MD0;" => $"MD0{code};",
            "NA0;" => "NA00;",
            "SH0;" => "SH0013;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        cat.SetMode(mode);

        if (code is '3' or '7')
            commands.Should().Equal($"MD0{code};", "NA00;", "SH0013;");
        else
            commands.Should().Equal($"MD0{code};");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("WFM")]
    [InlineData("USB;TX1;")]
    public void SetMode_RejectsUnsupportedModeWithoutWriting(string mode)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, _ => throw new InvalidOperationException("Unexpected query."));

        var action = () => cat.SetMode(mode);

        action.Should().Throw<ArgumentException>();
        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData('1', "LSB", false)]
    [InlineData('2', "USB", false)]
    [InlineData('3', "CW", false)]
    [InlineData('4', "FM", false)]
    [InlineData('5', "AM", false)]
    [InlineData('6', "RTTY", false)]
    [InlineData('7', "CWR", false)]
    [InlineData('8', "LSB-D", true)]
    [InlineData('9', "RTTYR", false)]
    [InlineData('A', "DATA-FM", true)]
    [InlineData('B', "FMN", false)]
    [InlineData('C', "USB-D", true)]
    [InlineData('D', "AMN", false)]
    [InlineData('E', "PSK", true)]
    [InlineData('F', "DATA-FM-N", true)]
    [InlineData('H', "C4FM-DN", false)]
    [InlineData('I', "C4FM-VW", false)]
    public void GetStatus_ReadsMainSideAndSplit(char code, string mode, bool dataOn)
    {
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command =>
        {
            queries.Add(command);
            return command switch
            {
                "FA;" => "FA014250000;",
                "MD0;" => $"MD0{code};",
                "NA0;" => "NA00;",
                "SH0;" => "SH0012;",
                "RL0;" => "RL007;",
                "NL0;" => "NL0003;",
                "ST;" => "ST1;",
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            };
        });

        var status = cat.GetStatus();

        if (code is '3' or '7')
            queries.Should().Equal("FA;", "MD0;", "NA0;", "SH0;", "RL0;", "NL0;", "ST;");
        else
            queries.Should().Equal("FA;", "MD0;", "RL0;", "NL0;", "ST;");
        status.FrequencyHz.Should().Be(14_250_000);
        status.Mode.Should().Be(mode);
        status.DataModeOn.Should().Be(dataOn);
        status.Filter.Should().BeNull();
        status.NoiseReductionOn.Should().BeTrue();
        status.NoiseBlankerOn.Should().BeTrue();
        status.SplitOn.Should().BeTrue();
    }

    [Theory]
    [InlineData("CW", '3', 1, "SH0013;")]
    [InlineData("CW", '3', 2, "SH0010;")]
    [InlineData("CW", '3', 3, "SH0005;")]
    [InlineData("CW-U", '3', 3, "SH0005;")]
    [InlineData("CWR", '7', 1, "SH0013;")]
    [InlineData("CWR", '7', 2, "SH0010;")]
    [InlineData("CWR", '7', 3, "SH0005;")]
    [InlineData("CW-L", '7', 3, "SH0005;")]
    public void SetMode_AppliesAndVerifiesCwPreset(string mode, char code, byte filter, string widthReply)
    {
        var commands = new List<string>();
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
        {
            queries.Add(command);
            return command switch
            {
                "MD0;" => $"MD0{code};",
                "NA0;" => "NA00;",
                "SH0;" => widthReply,
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            };
        });

        cat.SetMode(mode, filter);

        commands.Should().Equal($"MD0{code};", "NA00;", widthReply);
        queries.Should().Equal("MD0;", "NA0;", "SH0;");
    }

    [Theory]
    [InlineData("CW", 0)]
    [InlineData("CW", 4)]
    [InlineData("CWR", 255)]
    public void SetMode_RejectsInvalidCwFilterBeforeWriting(string mode, byte filter)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, _ => throw new InvalidOperationException("Unexpected query."));

        var action = () => cat.SetMode(mode, filter);

        action.Should().Throw<ArgumentOutOfRangeException>();
        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData("USB", 2, "MD02;")]
    [InlineData("USB-D", 3, "MD0C;")]
    [InlineData("FM", 3, "MD04;")]
    public void SetMode_LeavesOtherModeBandwidthsUnchanged(string mode, byte filter, string expected)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, _ => throw new InvalidOperationException("Unexpected query."));

        cat.SetMode(mode, filter);

        commands.Should().Equal(expected);
    }

    [Theory]
    [InlineData("MD0;", "MD02;")]
    [InlineData("NA0;", "NA01;")]
    [InlineData("SH0;", "SH0010;")]
    [InlineData("SH0;", "SH0000;")]
    public void SetMode_RejectsUnappliedCwModeOrFilter(string invalidCommand, string invalidReply)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
            command == invalidCommand ? invalidReply : command switch
            {
                "MD0;" => "MD03;",
                "NA0;" => "NA00;",
                "SH0;" => "SH0013;",
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            });

        var action = () => cat.SetMode("CW", 1);

        action.Should().Throw<IOException>();
        if (invalidCommand == "MD0;")
            commands.Should().Equal("MD03;");
    }

    [Theory]
    [InlineData('3', "SH0013;", (byte)1)]
    [InlineData('3', "SH0010;", (byte)2)]
    [InlineData('3', "SH0005;", (byte)3)]
    [InlineData('7', "SH0013;", (byte)1)]
    [InlineData('7', "SH0010;", (byte)2)]
    [InlineData('7', "SH0005;", (byte)3)]
    [InlineData('3', "SH0000;", (byte)2)]
    [InlineData('7', "SH0000;", (byte)2)]
    [InlineData('3', "SH0012;", null)]
    [InlineData('7', "SH0021;", null)]
    public void GetStatus_ReportsPresetFromActualCwWidth(char code, string widthReply, byte? filter)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command => command switch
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

        var status = cat.GetStatus();

        status.Filter.Should().Be(filter);
    }

    [Theory]
    [InlineData('3')]
    [InlineData('7')]
    public void GetStatus_DoesNotReportWidthPresetWhenNarrowOverridesIt(char code)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command => command switch
        {
            "FA;" => "FA014250000;",
            "MD0;" => $"MD0{code};",
            "NA0;" => "NA01;",
            "RL0;" => "RL000;",
            "NL0;" => "NL0000;",
            "ST;" => "ST0;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        var status = cat.GetStatus();

        status.Filter.Should().BeNull();
    }

    [Theory]
    [InlineData("NA0;", "NA02;")]
    [InlineData("SH0;", "SH1013;")]
    [InlineData("SH0;", "SH0113;")]
    [InlineData("SH0;", "SH001;")]
    [InlineData("SH0;", "SH00XX;")]
    [InlineData("SH0;", "SH0022;")]
    [InlineData("SH0;", "SH0023;")]
    public void GetStatus_RejectsInvalidCwWidthReplies(string invalidCommand, string invalidReply)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command =>
            command == invalidCommand ? invalidReply : command switch
            {
                "FA;" => "FA014250000;",
                "MD0;" => "MD03;",
                "NA0;" => "NA00;",
                "SH0;" => "SH0013;",
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            });

        var action = () => cat.GetStatus();

        action.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void GetStatus_ReadsDisabledFlags()
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command => command switch
        {
            "FA;" => "FA000030000;",
            "MD0;" => "MD02;",
            "RL0;" => "RL000;",
            "NL0;" => "NL0000;",
            "ST;" => "ST0;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        var status = cat.GetStatus();

        status.NoiseReductionOn.Should().BeFalse();
        status.NoiseBlankerOn.Should().BeFalse();
        status.SplitOn.Should().BeFalse();
    }

    [Theory]
    [InlineData("FA;", "FA14250000;")]
    [InlineData("FA;", "FB014250000;")]
    [InlineData("FA;", "FA014250000")]
    [InlineData("FA;", "FA01425X000;")]
    [InlineData("FA;", "FA000029999;")]
    [InlineData("FA;", "FA470000001;")]
    [InlineData("MD0;", "MD00;")]
    [InlineData("MD0;", "MD0G;")]
    [InlineData("MD0;", "MD12;")]
    [InlineData("RL0;", "RL011;")]
    [InlineData("NL0;", "NL0011;")]
    [InlineData("ST;", "ST2;")]
    public void GetStatus_RejectsInvalidReplies(string invalidCommand, string invalidReply)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command =>
            command == invalidCommand ? invalidReply : command switch
            {
                "FA;" => "FA014250000;",
                "MD0;" => "MD02;",
                "RL0;" => "RL000;",
                "NL0;" => "NL0000;",
                "ST;" => "ST0;",
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            });

        var action = () => cat.GetStatus();

        action.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(true, true, "RL001;")]
    [InlineData(true, false, "RL000;")]
    [InlineData(false, true, "NL0001;")]
    [InlineData(false, false, "NL0000;")]
    public void SetNoise_WritesLevelWithCorrectWidth(bool reduction, bool enabled, string expected)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "RL0;" => commands.Count == 0 ? "RL000;" : expected,
            "NL0;" => commands.Count == 0 ? "NL0000;" : expected,
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        if (reduction)
            cat.SetNoiseReduction(enabled);
        else
            cat.SetNoiseBlanker(enabled);

        commands.Should().Equal(expected);
    }

    [Fact]
    public void SetNoise_PreservesAlreadyEnabledLevels()
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "RL0;" => "RL010;",
            "NL0;" => "NL0008;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        cat.SetNoiseReduction(true);
        cat.SetNoiseBlanker(true);

        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetNoise_RejectsUnappliedChange(bool reduction)
    {
        var cat = new Ftx1CatProtocol(_ => {}, command => command switch
        {
            "RL0;" => "RL000;",
            "NL0;" => "NL0000;",
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });
        var action = () =>
        {
            if (reduction)
                cat.SetNoiseReduction(true);
            else
                cat.SetNoiseBlanker(true);
        };

        action.Should().Throw<IOException>();
    }

    [Fact]
    public void GetFrequency_PropagatesCommunicationErrors()
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."),
            _ => throw new TimeoutException("No CAT response."));

        var action = () => cat.GetFrequency();

        action.Should().Throw<TimeoutException>();
    }
}
