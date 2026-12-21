using RigCommander.Abstractions;

namespace RigCommander.Presentation;

public sealed class MainFormPresenter(RigCommanderSettings settings, IStartupRegistration? startupRegistration,
    Func<string?>? multicastInterface = null)
{
    private bool _shownOnce;

    public MainFormViewState BuildInitialState(Uri serverUrl)
    {
        return new MainFormViewState(
            ServerLabelText: BuildServerLabel(serverUrl),
            RunAtStartupEnabled: startupRegistration?.IsEnabled() ?? false,
            ActivationIdInputEnabled: settings.AdifUdp.Forwarding.Enabled);
    }

    public string BuildServerLabel(Uri serverUrl) =>
        $"Server: {serverUrl}{Environment.NewLine}Radio: {settings.ActiveProfile}{Environment.NewLine}Forwarding: {BuildListeningLabel()}";

    private string BuildListeningLabel()
    {
        if (!settings.AdifUdp.Forwarding.Enabled)
            return "disabled";

        if (!settings.AdifUdp.Enabled)
            return "disabled";

        var endpoints = new List<string>();
        if (settings.AdifUdp.Multicast.Enabled)
        {
            var multicast = settings.AdifUdp.Multicast;
            var selected = multicastInterface?.Invoke();
            var interfaceLabel = !string.IsNullOrWhiteSpace(selected) ? $" ({selected})"
                : !string.IsNullOrWhiteSpace(multicast.InterfaceName) ? $" ({multicast.InterfaceName})"
                : " (automatic, awaiting multicast join)";
            endpoints.Add($"multicast {multicast.Group}:{multicast.Port}{interfaceLabel}");
        }
        if (settings.AdifUdp.Unicast.Enabled)
            endpoints.AddRange(settings.AdifUdp.Unicast.EffectivePorts.Select(port => $"unicast 0.0.0.0:{port}"));
        return string.Join(", ", endpoints);
    }

    public bool ShouldStartMinimizedOnShown()
    {
        if (_shownOnce)
            return false;

        _shownOnce = true;
        return settings.Ui.StartMinimized;
    }

    public static bool ShouldHideToTrayOnResize(FormWindowState windowState)
    {
        return windowState == FormWindowState.Minimized;
    }

    public void OnRunAtStartupToggled(bool enabled, bool suppressChange, bool isDesignTime)
    {
        if (suppressChange || isDesignTime)
            return;

        startupRegistration?.SetEnabled(enabled);
    }
}
