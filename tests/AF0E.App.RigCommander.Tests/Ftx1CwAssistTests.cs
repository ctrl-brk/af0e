using FluentAssertions;
using RigCommander.Radios.Yaesu;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class Ftx1CwAssistTests
{
    [Theory]
    [InlineData("RI00000000;", "RX")]
    [InlineData("RI00010000;", "TX")]
    [InlineData("RI00020000;", "TX INHIBIT")]
    public void GetTransmitState_ReadsRadioStateWithoutSendingSettings(string reply, string expected)
    {
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command =>
        {
            queries.Add(command);
            return reply;
        });

        Assert.Equal(expected, cat.GetTransmitState());
        Assert.Equal(["RI0;"], queries);
    }

    [Theory]
    [InlineData("RI00030000;")]
    [InlineData("RI000X0000;")]
    [InlineData("RI10000000;")]
    [InlineData("RI0000000;")]
    public void GetTransmitState_RejectsInvalidReplies(string reply)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), _ => reply);

        Assert.Throws<InvalidDataException>(() => cat.GetTransmitState());
    }

    [Theory]
    [InlineData('3', false, "CO020000;")]
    [InlineData('3', true, "CO020001;")]
    [InlineData('7', false, "CO020000;")]
    [InlineData('7', true, "CO020001;")]
    public void SetAudioPeakFilter_OnlyChangesMainApfOnOff(char mode, bool enabled, string expected)
    {
        var commands = new List<string>();
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
        {
            queries.Add(command);
            return command switch
            {
                "MD0;" => $"MD0{mode};",
                "CO02;" => expected,
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            };
        });

        cat.SetAudioPeakFilter(enabled);

        commands.Should().Equal(expected);
        queries.Should().Equal("MD0;", "CO02;");
    }

    [Theory]
    [InlineData("CO020000;", false)]
    [InlineData("CO020001;", true)]
    public void GetAudioPeakFilter_ReadsActualState(string reply, bool enabled)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command => command switch
        {
            "MD0;" => "MD03;",
            "CO02;" => reply,
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        cat.GetAudioPeakFilter().Should().Be(enabled);
    }

    [Theory]
    [InlineData('2')]
    [InlineData('4')]
    [InlineData('C')]
    public void CwAssist_RejectsOtherModesWithoutWriting(char mode)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command == "MD0;"
            ? $"MD0{mode};"
            : throw new InvalidOperationException($"Unexpected query '{command}'."));
        Action[] actions =
        [
            () => cat.GetAudioPeakFilter(),
            () => cat.SetAudioPeakFilter(true),
            cat.AutoZeroBeat
        ];

        foreach (var action in actions)
            action.Should().Throw<InvalidOperationException>();

        commands.Should().BeEmpty();
    }

    [Fact]
    public void CwAssist_RejectsInvalidModeReplies()
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), _ => "MD0Z;");
        Action[] actions =
        [
            () => cat.GetAudioPeakFilter(),
            () => cat.SetAudioPeakFilter(true),
            cat.AutoZeroBeat
        ];

        foreach (var action in actions)
            action.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData("CO020002;")]
    [InlineData("CO02001;")]
    [InlineData("CO120001;")]
    [InlineData("CO030001;")]
    [InlineData("CO02000X;")]
    public void GetAudioPeakFilter_RejectsInvalidReplies(string reply)
    {
        var cat = new Ftx1CatProtocol(_ => throw new InvalidOperationException("Unexpected write."), command =>
            command == "MD0;" ? "MD03;" : reply);

        var action = cat.GetAudioPeakFilter;

        action.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(true, "CO020000;")]
    [InlineData(false, "CO020001;")]
    public void SetAudioPeakFilter_RejectsUnappliedChanges(bool enabled, string reply)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command == "MD0;" ? "MD03;" : reply);

        var action = () => cat.SetAudioPeakFilter(enabled);

        action.Should().Throw<IOException>();
        commands.Should().HaveCount(1);
    }

    [Theory]
    [InlineData('3')]
    [InlineData('7')]
    public void AutoZeroBeat_TriggersMainReceiverAndChecksCommunication(char mode)
    {
        var commands = new List<string>();
        var queries = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command =>
        {
            queries.Add(command);
            return command switch
            {
                "MD0;" => $"MD0{mode};",
                "RI0;" => "RI00000000;",
                "FA;" => "FA014250000;",
                _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
            };
        });

        cat.AutoZeroBeat();

        commands.Should().Equal("ZI0;");
        queries.Should().Equal("MD0;", "RI0;", "FA;");
    }

    [Theory]
    [InlineData("RI00010000;")]
    [InlineData("RI00020000;")]
    public void AutoZeroBeat_RejectsTransmitAndInhibitStates(string reply)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command == "MD0;" ? "MD03;" : reply);

        var action = cat.AutoZeroBeat;

        action.Should().Throw<InvalidOperationException>();
        commands.Should().BeEmpty();
    }

    [Theory]
    [InlineData("RI00030000;")]
    [InlineData("RI000X0000;")]
    [InlineData("RI10000000;")]
    [InlineData("RI0000000;")]
    public void AutoZeroBeat_RejectsInvalidRadioStates(string reply)
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command == "MD0;" ? "MD03;" : reply);

        var action = cat.AutoZeroBeat;

        action.Should().Throw<InvalidDataException>();
        commands.Should().BeEmpty();
    }

    [Fact]
    public void AutoZeroBeat_SurfacesCatFailureAfterTrigger()
    {
        var commands = new List<string>();
        var cat = new Ftx1CatProtocol(commands.Add, command => command switch
        {
            "MD0;" => "MD03;",
            "RI0;" => "RI00000000;",
            "FA;" => throw new IOException("Radio rejected ZI."),
            _ => throw new InvalidOperationException($"Unexpected query '{command}'.")
        });

        var action = cat.AutoZeroBeat;

        action.Should().Throw<IOException>();
        commands.Should().Equal("ZI0;");
    }
}
