using System.Collections.ObjectModel;
using Microsoft.Extensions.Options;
using RigCommander.Abstractions;

namespace RigCommander;

public sealed class RadioRegistry : IDisposable
{
    private bool _disposed;
    public IReadOnlyDictionary<string, IRadio> Radios { get; }
    public string DefaultName { get; }
    public IRadio DefaultRadio => Radios[DefaultName];

    public RadioRegistry(IOptions<RigCommanderSettings> options, ILoggerFactory loggerFactory)
    {
        var settings = options.Value;
        DefaultName = RadioProfileResolver.Resolve(settings).EffectiveRadioName;
        var radios = new Dictionary<string, IRadio>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var profile in settings.Profiles)
                radios.Add(profile.EffectiveRadioName, RadioFactory.Create(profile, loggerFactory));
        }
        catch
        {
            foreach (var radio in radios.Values)
                radio.Dispose();

            throw;
        }

        Radios = new ReadOnlyDictionary<string, IRadio>(radios);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var radio in Radios.Values)
            radio.Dispose();
    }
}
