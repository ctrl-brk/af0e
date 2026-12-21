using FluentAssertions;
using RigCommander.Presentation;
using RigCommander.Tests.TestDoubles;
using System.Windows.Forms;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class MainFormPresenterTests
{
    [Fact]
    public void BuildServerLabel_ShowsAndRefreshesRuntimeMulticastInterface()
    {
        var settings = new RigCommanderSettings
        {
            AdifUdp = new AdifUdpSettings { Forwarding = new AdifForwardingSettings { Enabled = true } }
        };
        string? selected = null;
        var presenter = new MainFormPresenter(settings, null, () => selected);
        var url = new Uri("http://localhost:5050");
        presenter.BuildServerLabel(url).Should().Contain("automatic, awaiting multicast join");

        selected = "Loopback Pseudo-Interface 1 (127.0.0.1)";
        presenter.BuildServerLabel(url).Should().Contain(selected);
        selected = "Ethernet (192.0.2.10)";
        presenter.BuildServerLabel(url).Should().Contain(selected).And.NotContain("Loopback");

        selected = null;
        presenter.BuildServerLabel(url).Should().Contain("automatic, awaiting multicast join").And.NotContain("192.0.2.10");
    }

    [Fact]
    public void BuildInitialState_ShowsConfiguredMulticastInterface()
    {
        var settings = new RigCommanderSettings
        {
            AdifUdp = new AdifUdpSettings
            {
                Forwarding = new AdifForwardingSettings { Enabled = true },
                Multicast = new AdifMulticastSettings { InterfaceName = "Radio LAN" }
            }
        };
        var state = new MainFormPresenter(settings, null).BuildInitialState(new Uri("http://localhost:5050"));
        state.ServerLabelText.Should().Contain("multicast 224.0.0.1:2237 (Radio LAN)");
    }

    [Theory]
    [InlineData(true, true, "multicast 224.0.0.1:2237 (automatic, awaiting multicast join), unicast 0.0.0.0:2238, unicast 0.0.0.0:2239")]
    [InlineData(true, false, "multicast 224.0.0.1:2237 (automatic, awaiting multicast join)")]
    [InlineData(false, true, "unicast 0.0.0.0:2238, unicast 0.0.0.0:2239")]
    public void BuildInitialState_ShowsEnabledUdpTransports(bool multicast, bool unicast, string expected)
    {
        var settings = new RigCommanderSettings
        {
            AdifUdp = new AdifUdpSettings
            {
                Forwarding = new AdifForwardingSettings { Enabled = true },
                Multicast = new AdifMulticastSettings { Enabled = multicast },
                Unicast = new AdifUnicastSettings { Enabled = unicast, Ports = [2238, 2239] }
            }
        };
        var state = new MainFormPresenter(settings, null).BuildInitialState(new Uri("http://localhost:5050"));
        state.ServerLabelText.Should().EndWith($"Forwarding: {expected}");
    }

    [Fact]
    public void BuildInitialState_UsesServerAndProfile_AndReadsStartupRegistration()
    {
        var startupSpy = new StartupRegistrationSpy { IsEnabledResult = true };
        var settings = new RigCommanderSettings { ActiveProfile = "IC-9100" };
        var presenter = new MainFormPresenter(settings, startupSpy);

        var state = presenter.BuildInitialState(new Uri("http://localhost:5050"));

        state.ServerLabelText.Should().Be($"Server: http://localhost:5050/{Environment.NewLine}Radio: IC-9100{Environment.NewLine}Forwarding: disabled");
        state.RunAtStartupEnabled.Should().BeTrue();
        startupSpy.IsEnabledCalls.Should().Be(1);
    }

    [Fact]
    public void BuildInitialState_DefaultsStartupToFalse_WhenRegistrationMissing()
    {
        var settings = new RigCommanderSettings { ActiveProfile = "IC-7410" };
        var presenter = new MainFormPresenter(settings, startupRegistration: null);

        var state = presenter.BuildInitialState(new Uri("http://localhost:5050"));

        state.RunAtStartupEnabled.Should().BeFalse();
    }

    [Fact]
    public void ShouldStartMinimizedOnShown_ReturnsSettingOnFirstCall_ThenFalse()
    {
        var settings = new RigCommanderSettings { Ui = new Ui { StartMinimized = true } };
        var presenter = new MainFormPresenter(settings, startupRegistration: null);

        var first = presenter.ShouldStartMinimizedOnShown();
        var second = presenter.ShouldStartMinimizedOnShown();

        first.Should().BeTrue();
        second.Should().BeFalse();
    }

    [Fact]
    public void ShouldHideToTrayOnResize_ReturnsTrueOnlyForMinimized()
    {
        MainFormPresenter.ShouldHideToTrayOnResize(FormWindowState.Minimized).Should().BeTrue();
        MainFormPresenter.ShouldHideToTrayOnResize(FormWindowState.Normal).Should().BeFalse();
        MainFormPresenter.ShouldHideToTrayOnResize(FormWindowState.Maximized).Should().BeFalse();
    }

    [Fact]
    public void OnRunAtStartupToggled_CallsRegistration_WhenInteractive()
    {
        var startupSpy = new StartupRegistrationSpy();
        var presenter = new MainFormPresenter(new RigCommanderSettings(), startupSpy);

        presenter.OnRunAtStartupToggled(enabled: true, suppressChange: false, isDesignTime: false);

        startupSpy.SetEnabledCalls.Should().ContainSingle().Which.Should().BeTrue();
    }

    [Fact]
    public void OnRunAtStartupToggled_DoesNothing_WhenSuppressedOrDesignTime()
    {
        var startupSpy = new StartupRegistrationSpy();
        var presenter = new MainFormPresenter(new RigCommanderSettings(), startupSpy);

        presenter.OnRunAtStartupToggled(enabled: true, suppressChange: true, isDesignTime: false);
        presenter.OnRunAtStartupToggled(enabled: false, suppressChange: false, isDesignTime: true);

        startupSpy.SetEnabledCalls.Should().BeEmpty();
    }

}
