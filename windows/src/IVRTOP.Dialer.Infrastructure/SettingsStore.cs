using System.Text.Json;
using System.Text.Json.Serialization;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Security;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Infrastructure;

/// <summary>JSON settings file (no secrets). Atomic writes; a corrupt file falls back to defaults and is kept as .bak.</summary>
public sealed class SettingsStore(ILogger<SettingsStore> log) : ISettingsStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    public AppSettings Current { get; private set; } = new();
    public event EventHandler<AppSettings>? Changed;

    public async Task LoadAsync()
    {
        var path = AppPaths.Settings;
        if (!File.Exists(path)) { await SaveAsync(); return; }
        try
        {
            await using var fs = File.OpenRead(path);
            Current = await JsonSerializer.DeserializeAsync<AppSettings>(fs, Json) ?? new AppSettings();
            Current.Hotkeys = HotkeyRules.Sanitize(Current.Hotkeys);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "settings.json unreadable - using defaults");
            File.Copy(path, path + ".bak", overwrite: true);
            Current = new AppSettings();
        }
    }

    public async Task SaveAsync(Action<AppSettings>? mutate = null)
    {
        await _gate.WaitAsync();
        try
        {
            mutate?.Invoke(Current);
            var tmp = AppPaths.Settings + ".tmp";
            await using (var fs = File.Create(tmp))
                await JsonSerializer.SerializeAsync(fs, Current, Json);
            File.Move(tmp, AppPaths.Settings, overwrite: true);
        }
        finally { _gate.Release(); }
        Changed?.Invoke(this, Current);
    }
}
