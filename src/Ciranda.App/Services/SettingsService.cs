using Ciranda.Core.Settings;

namespace Ciranda.App.Services;

/// <summary>Holds the live settings, persists every change and notifies listeners.</summary>
public sealed class SettingsService
{
    private readonly SettingsStore _store;

    public SettingsService(SettingsStore store)
    {
        _store = store;
        Current = store.Load();
    }

    public CirandaSettings Current { get; private set; }

    /// <summary>Raised after a change has been saved (on the thread that made the change).</summary>
    public event Action<CirandaSettings>? Changed;

    public void Update(Action<CirandaSettings> mutate)
    {
        var copy = Current.Clone();
        mutate(copy);
        _store.Save(copy);
        Current = copy;
        Changed?.Invoke(copy);
    }
}
