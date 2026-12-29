using FluentAssertions;
using RigCommander.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RigCommander.Radios.Icom;
using RigCommander.Radios.Yaesu;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class RadioFactoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Registry_CreatesAllProfilesOnceAndSelectsDefaultCaseInsensitively(bool useRadioNames)
    {
        var settings = new RigCommanderSettings
        {
            ActiveProfile = "ftx-1",
            Profiles =
            [
                new RadioProfileSettings
                {
                    Name = "IC-9100", RadioName = useRadioNames ? "desk" : null, Kind = RadioProfileKind.Icom,
                    Icom = new IcomSettings { PortName = "COM20", BaudRate = 19200 }
                },
                new RadioProfileSettings
                {
                    Name = "FTX-1", RadioName = useRadioNames ? "portable" : null, Kind = RadioProfileKind.Yaesu,
                    Yaesu = new YaesuSettings { PortName = "COM21", BaudRate = 38400 }
                }
            ]
        };
        using var registry = new RadioRegistry(Options.Create(settings), NullLoggerFactory.Instance);

        var firstName = useRadioNames ? "desk" : "IC-9100";
        var secondName = useRadioNames ? "portable" : "FTX-1";
        registry.Radios.Keys.Should().Equal(firstName, secondName);
        registry.Radios[firstName].Should().BeOfType<IC_9100>();
        registry.DefaultName.Should().Be(secondName);
        registry.DefaultRadio.Should().BeOfType<FTX_1>();
        registry.DefaultRadio.Should().BeSameAs(registry.Radios[secondName.ToUpperInvariant()]);
        registry.Radios[firstName].Should().NotBeSameAs(registry.DefaultRadio);
    }

    [Fact]
    public void Create_ReturnsIcomRadio()
    {
        var profile = new RadioProfileSettings
        {
            Name = "IC-9100",
            Kind = RadioProfileKind.Icom,
            Icom = new IcomSettings
            {
                PortName = "COM20",
                BaudRate = 115200,
                RadioAddress = 0x7C,
                ControllerAddress = 0xE0
            }
        };

        using var radio = RadioFactory.Create(profile);

        radio.Should().BeOfType<IC_9100>();
        radio.Should().BeAssignableTo<IAttenuatorRadio>();
    }

    [Fact]
    public void Create_ReturnsIc7410WithAttenuatorSupport()
    {
        var profile = new RadioProfileSettings
        {
            Name = "IC-7410",
            Kind = RadioProfileKind.Icom,
            Icom = new IcomSettings
            {
                PortName = "COM20",
                BaudRate = 19200,
                RadioAddress = 0x80,
                ControllerAddress = 0xE0
            }
        };

        using var radio = RadioFactory.Create(profile);

        radio.Should().BeOfType<IC_7410>();
        radio.Should().BeAssignableTo<IAttenuatorRadio>();
    }

    [Fact]
    public void Create_ReturnsYaesuRadio()
    {
        var profile = new RadioProfileSettings
        {
            Name = "field",
            Kind = RadioProfileKind.Yaesu,
            Yaesu = new YaesuSettings
            {
                PortName = "COM21",
                BaudRate = 38400
            }
        };

        using var radio = RadioFactory.Create(profile);

        radio.Should().BeOfType<FT_897>();
        radio.Should().NotBeAssignableTo<IAttenuatorRadio>();
    }

    [Theory]
    [InlineData("FTX-1", 1)]
    [InlineData("ftx-1", 2)]
    public void Create_ReturnsFtx1Radio(string name, int stopBits)
    {
        var profile = new RadioProfileSettings
        {
            Name = name,
            Kind = RadioProfileKind.Yaesu,
            Yaesu = new YaesuSettings { PortName = "COM22", BaudRate = 38400, StopBits = stopBits }
        };

        using var radio = RadioFactory.Create(profile);

        radio.Should().BeOfType<FTX_1>();
        radio.Should().BeAssignableTo<IAttenuatorRadio>();
    }
}
