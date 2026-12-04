using FluentAssertions;
using RigCommander.Abstractions;
using RigCommander.Radios.Icom;
using RigCommander.Radios.Yaesu;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class RadioFactoryTests
{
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
