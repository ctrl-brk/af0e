using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class RigCommanderSettingsValidatorTests
{
    private readonly RigCommanderSettingsValidator _validator = new();

    [Theory]
    [InlineData("radio/one")]
    [InlineData("{id}")]
    [InlineData("radio?")]
    [InlineData("radio one")]
    [InlineData("radio#1")]
    [InlineData("")]
    [InlineData(" ")]
    public void Validate_RejectsNamesThatCannotBeRadioIds(string radioName)
    {
        var settings = new RigCommanderSettings
        {
            ListenPort = "5050",
            Profiles = [new RadioProfileSettings
            {
                Name = "FTX-1",
                RadioName = radioName,
                Kind = RadioProfileKind.Yaesu,
                Yaesu = new YaesuSettings { PortName = "COM1", BaudRate = 38400 }
            }]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Failures.Should().Contain(f => f.Contains("for radio URLs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Desk", "desk")]
    [InlineData("IC-7410", null)]
    public void Validate_RejectsDuplicateRadioNamesIncludingProfileFallback(string firstName, string? secondName)
    {
        var settings = new RigCommanderSettings
        {
            ListenPort = "5050",
            Profiles =
            [
                new RadioProfileSettings
                {
                    Name = "IC-9100", RadioName = firstName,
                    Icom = new IcomSettings { PortName = "COM1", BaudRate = 19200 }
                },
                new RadioProfileSettings
                {
                    Name = "IC-7410", RadioName = secondName,
                    Icom = new IcomSettings { PortName = "COM2", BaudRate = 19200 }
                }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Failures.Should().Contain(f => f.Contains("duplicate radio names", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AllowsIndependentRadioNamesWhileDefaultUsesProfileName()
    {
        var settings = new RigCommanderSettings
        {
            ListenPort = "5050",
            ActiveProfile = "FTX-1",
            Profiles =
            [
                new RadioProfileSettings
                {
                    Name = "IC-9100", RadioName = "desk",
                    Icom = new IcomSettings { PortName = "COM1", BaudRate = 19200 }
                },
                new RadioProfileSettings
                {
                    Name = "FTX-1", RadioName = "portable", Kind = RadioProfileKind.Yaesu,
                    Yaesu = new YaesuSettings { PortName = "COM2", BaudRate = 38400 }
                }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Binding_RetainsConfiguredInterfaceName()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Multicast:InterfaceName"] = "Radio LAN"
        }).Build();
        var settings = configuration.Get<AdifUdpSettings>()!;
        settings.Multicast.InterfaceName.Should().Be("Radio LAN");
        ValidateAdif(settings).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(2238)]
    [InlineData(7826)]
    public void Binding_UnicastPortsDoesNotAppendDefaults(int port)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Unicast:Ports:0"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }).Build();
        var settings = configuration.Get<AdifUdpSettings>()!;

        settings.Unicast.Ports.Should().Equal(port);
        ValidateAdif(settings).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Binding_UsesDefaultUnicastPortWhenPortsOmitted()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Unicast:Enabled"] = "true"
        }).Build();
        var settings = configuration.Get<AdifUdpSettings>()!;

        settings.Unicast.EffectivePorts.Should().Equal(2238);
        ValidateAdif(settings).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Binding_StillRejectsConfiguredDuplicatePorts()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Unicast:Ports:0"] = "2238",
            ["Unicast:Ports:1"] = "2238"
        }).Build();
        var settings = configuration.Get<AdifUdpSettings>()!;

        ValidateAdif(settings).Failures.Should().Contain(f => f.Contains("must not contain duplicates", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void Validate_Fails_WhenMulticastPortInvalid(int port)
    {
        var result = ValidateAdif(new AdifUdpSettings { Multicast = new AdifMulticastSettings { Port = port } });
        result.Failures.Should().Contain(f => f.Contains("Multicast:Port", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("ff02::1")]
    [InlineData("")]
    public void Validate_Fails_WhenMulticastGroupInvalid(string group)
    {
        var result = ValidateAdif(new AdifUdpSettings { Multicast = new AdifMulticastSettings { Group = group } });
        result.Failures.Should().Contain(f => f.Contains("Multicast:Group", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new int[] { })]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 65536 })]
    [InlineData(new[] { 2238, 2238 })]
    [InlineData(new[] { 2237 })]
    public void Validate_Fails_WhenUnicastPortsInvalid(int[] ports)
    {
        var result = ValidateAdif(new AdifUdpSettings { Unicast = new AdifUnicastSettings { Ports = [.. ports] } });
        result.Failures.Should().Contain(f => f.Contains("Unicast:Ports", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Validate_ChecksEnabledTransports(bool multicast, bool unicast)
    {
        var result = ValidateAdif(new AdifUdpSettings
        {
            Multicast = new AdifMulticastSettings { Enabled = multicast },
            Unicast = new AdifUnicastSettings { Enabled = unicast, Ports = [2238, 2239] }
        });
        result.Succeeded.Should().Be(multicast || unicast);
    }

    [Fact]
    public void Validate_AllowsDisabledReception()
    {
        var result = ValidateAdif(new AdifUdpSettings
        {
            Enabled = false,
            Multicast = new AdifMulticastSettings { Enabled = false },
            Unicast = new AdifUnicastSettings { Enabled = false }
        });
        result.Succeeded.Should().BeTrue();
    }

    private ValidateOptionsResult ValidateAdif(AdifUdpSettings adif) => _validator.Validate(Options.DefaultName,
        new RigCommanderSettings
        {
            ListenPort = "5050",
            Profiles = [new RadioProfileSettings
            {
                Name = "lab",
                Icom = new IcomSettings { PortName = "COM1", BaudRate = 19200 }
            }],
            AdifUdp = adif
        });

    [Fact]
    public void Validate_Fails_WhenProfilesMissing()
    {
        var settings = new RigCommanderSettings { Profiles = [] };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("Profiles"));
    }

    [Fact]
    public void Validate_Fails_WhenDuplicateNamesDetected()
    {
        var settings = new RigCommanderSettings
        {
            Profiles =
            [
                new RadioProfileSettings { Name = "lab", Kind = RadioProfileKind.Icom, Icom = new IcomSettings { PortName = "COM1", BaudRate = 2400 } },
                new RadioProfileSettings { Name = "lab", Kind = RadioProfileKind.Yaesu, Yaesu = new YaesuSettings { PortName = "COM2", BaudRate = 4800 } }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Fails_WhenNegativeDelay()
    {
        var settings = new RigCommanderSettings
        {
            StatusDelayMs = -1,
            Profiles =
            [
                new RadioProfileSettings { Name = "lab", Kind = RadioProfileKind.Icom, Icom = new IcomSettings { PortName = "COM1", BaudRate = 2400 } },
                new RadioProfileSettings { Name = "lab", Kind = RadioProfileKind.Yaesu, Yaesu = new YaesuSettings { PortName = "COM2", BaudRate = 4800 } }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("StatusDelayMs must be zero or greater.", StringComparison.OrdinalIgnoreCase));
    }
    
    [Fact]
    public void Validate_Succeeds_ForWellFormedProfiles()
    {
        var settings = new RigCommanderSettings
        {
            ListenPort = "5050",
            StatusDelayMs = 1000,
            ActiveProfile = "lab",
            Profiles =
            [
                new RadioProfileSettings { Name = "lab", Kind = RadioProfileKind.Icom, Icom = new IcomSettings { PortName = "COM7", BaudRate = 19200, RadioAddress = 0x7C, ControllerAddress = 0xE0 } },
                new RadioProfileSettings { Name = "field", Kind = RadioProfileKind.Yaesu, Yaesu = new YaesuSettings { PortName = "COM8", BaudRate = 38400 } }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(0, false)]
    [InlineData(3, false)]
    public void Validate_ChecksFtx1StopBits(int stopBits, bool valid)
    {
        var settings = new RigCommanderSettings
        {
            ListenPort = "5050",
            ActiveProfile = "FTX-1",
            Profiles =
            [
                new RadioProfileSettings
                {
                    Name = "FTX-1",
                    Kind = RadioProfileKind.Yaesu,
                    Yaesu = new YaesuSettings { PortName = "COM22", BaudRate = 38400, StopBits = stopBits }
                }
            ]
        };

        var result = _validator.Validate(Options.DefaultName, settings);

        result.Succeeded.Should().Be(valid);
        if (!valid)
            result.Failures.Should().Contain(f => f.Contains("StopBits", StringComparison.Ordinal));
    }
}
