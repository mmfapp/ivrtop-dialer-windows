using System.Runtime.InteropServices;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;
using Windows.Devices.Enumeration;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Media.Playback;

namespace IVRTOP.Dialer.Audio;

/// <summary>
/// Audio device orchestration:
///  - Call audio (mic / speaker) is rendered by the SIP engine (PJMEDIA). Devices are matched by name.
///  - Ringer is played independently with a WinRT MediaPlayer bound to a chosen render endpoint, so the
///    ring can go to the PC speakers while the conversation stays on the headset.
///  - DeviceWatchers detect plug/unplug (USB / Bluetooth headsets); the engine device list is refreshed
///    and, if the selected device vanished during a call, audio falls back to the Windows default.
/// </summary>
public sealed partial class AudioDeviceManager(ISipEngine engine, ISettingsStore settings, ILogger<AudioDeviceManager> log) : IAudioDeviceManager, IDisposable
{
    private DeviceWatcher? _renderWatcher, _captureWatcher;
    private readonly List<RingerDevice> _ringers = [];
    private MediaPlayer? _ringPrimary, _ringSecondary;
    private CancellationTokenSource? _debounce;
    private readonly string _toneDir = Path.Combine(Path.GetTempPath(), "IVRTOP-Dialer-tones");
    private IReadOnlyList<EngineAudioDevice> _engineDevices = [];

    public event EventHandler? DevicesChanged;
    public event EventHandler<string>? DeviceLost;

    public IReadOnlyList<EngineAudioDevice> CaptureDevices => _engineDevices.Where(d => d.InputChannels > 0).ToArray();
    public IReadOnlyList<EngineAudioDevice> PlaybackDevices => _engineDevices.Where(d => d.OutputChannels > 0).ToArray();
    public IReadOnlyList<RingerDevice> RingerDevices { get { lock (_ringers) return _ringers.ToArray(); } }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_toneDir);
        foreach (var id in ToneSynth.Ringtones.Keys)
        {
            var p = Path.Combine(_toneDir, $"{id}.wav");
            if (!File.Exists(p)) await File.WriteAllBytesAsync(p, ToneSynth.Ringtone(id));
        }

        await ReloadRingersAsync();
        _engineDevices = engine.GetAudioDevices();

        _renderWatcher = DeviceInformation.CreateWatcher(DeviceClass.AudioRender);
        _captureWatcher = DeviceInformation.CreateWatcher(DeviceClass.AudioCapture);
        foreach (var w in new[] { _renderWatcher, _captureWatcher })
        {
            w.Added += (_, _) => ScheduleRefresh();
            w.Removed += (_, _) => ScheduleRefresh();
            w.Updated += (_, _) => ScheduleRefresh();
            w.Start();
        }
        MediaDevice.DefaultAudioRenderDeviceChanged += (_, _) => ScheduleRefresh();
        MediaDevice.DefaultAudioCaptureDeviceChanged += (_, _) => ScheduleRefresh();

        await ApplySettingsAsync(settings.Current.Audio);
    }

    public async Task ApplySettingsAsync(AudioSettings s)
    {
        if (!engine.IsRunning) return;
        await engine.ApplyAudioProcessingAsync(s);
        await SelectCallDevicesAsync(s.CaptureDevice, s.PlaybackDevice);
    }

    public async Task SelectCallDevicesAsync(string? captureName, string? playbackName)
    {
        if (!engine.IsRunning) return;
        var cap = captureName is null ? -1 : CaptureDevices.FirstOrDefault(d => d.Name == captureName)?.Index ?? -1;
        var play = playbackName is null ? -2 : PlaybackDevices.FirstOrDefault(d => d.Name == playbackName)?.Index ?? -2;
        try { await engine.SetAudioDevicesAsync(cap, play); }
        catch (Exception ex)
        {
            log.LogWarning("Selecting audio devices failed ({Error}); using Windows defaults", ex.Message);
            await engine.SetAudioDevicesAsync(-1, -2);
        }
    }

    // ---------------- ringer ----------------
    public async Task StartRingingAsync(string? ringtoneId)
    {
        await StopRingingAsync();
        var s = settings.Current.Audio;
        var id = ringtoneId is not null && ToneSynth.Ringtones.ContainsKey(ringtoneId) ? ringtoneId : "default";
        var file = Path.Combine(_toneDir, $"{id}.wav");
        if (!File.Exists(file)) await File.WriteAllBytesAsync(file, ToneSynth.Ringtone(id));

        _ringPrimary = await CreatePlayerAsync(file, s.RingerDeviceId, s.RingerVolume);
        if (s.RingOnBothDevices && s.PlaybackDevice is not null)
        {
            var headset = RingerDevices.FirstOrDefault(r => r.Name.Contains(s.PlaybackDevice, StringComparison.OrdinalIgnoreCase)
                                                          || s.PlaybackDevice.Contains(r.Name, StringComparison.OrdinalIgnoreCase));
            if (headset is not null && headset.Id != s.RingerDeviceId)
                _ringSecondary = await CreatePlayerAsync(file, headset.Id, s.RingerVolume * 0.6);
        }
        _ringPrimary?.Play();
        _ringSecondary?.Play();
    }

    public Task StopRingingAsync()
    {
        foreach (var p in new[] { _ringPrimary, _ringSecondary })
        {
            if (p is null) continue;
            try { p.Pause(); p.Dispose(); } catch { }
        }
        _ringPrimary = _ringSecondary = null;
        return Task.CompletedTask;
    }

    public async Task PlayTestToneAsync(bool onRinger)
    {
        if (onRinger)
        {
            await StartRingingAsync(null);
            await Task.Delay(3000);
            await StopRingingAsync();
        }
        else if (engine.IsRunning)
        {
            // Echo test through the engine: mic → speaker loopback via the conference bridge.
            // The engine refuses it during a call (as on the Mac): nothing to play then.
            try { await engine.StartEchoTestAsync(); }
            catch (Exception ex)
            {
                log.LogInformation("Echo test not started: {Reason}", ex.Message);
                return;
            }
            await Task.Delay(5000);
            await engine.StopEchoTestAsync();
        }
    }

    public double GetMicrophoneLevel() => engine.GetCaptureLevel();

    public Task PlayKeypadToneAsync(char key)
    {
        if (!settings.Current.Audio.KeypadTones) return Task.CompletedTask;
        var wav = ToneSynth.KeypadTone(key);
        if (wav.Length == 0) return Task.CompletedTask;
        // PlaySound(SND_MEMORY|SND_ASYNC) needs the buffer alive while playing: keep a pinned copy per key.
        KeypadCache.Play(key, wav);
        return Task.CompletedTask;
    }

    private async Task<MediaPlayer?> CreatePlayerAsync(string file, string? deviceId, double volume)
    {
        try
        {
            var p = new MediaPlayer
            {
                IsLoopingEnabled = true,
                Volume = Math.Clamp(volume, 0, 1),
                AudioCategory = MediaPlayerAudioCategory.Alerts,
                Source = MediaSource.CreateFromUri(new Uri(file)),
            };
            if (deviceId is not null)
            {
                var dev = await DeviceInformation.CreateFromIdAsync(deviceId);
                if (dev?.IsEnabled == true) p.AudioDevice = dev;
            }
            return p;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Ringer device {Device} unavailable", deviceId);
            return null;
        }
    }

    // ---------------- device change handling ----------------
    private void ScheduleRefresh()
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(700, cts.Token); // devices often arrive in bursts (BT profile switch)
                await RefreshAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogWarning(ex, "Audio device refresh failed"); }
        });
    }

    private async Task RefreshAsync()
    {
        await ReloadRingersAsync();
        if (!engine.IsRunning) { DevicesChanged?.Invoke(this, EventArgs.Empty); return; }

        await engine.RefreshAudioDevicesAsync();
        var before = _engineDevices;
        _engineDevices = engine.GetAudioDevices();
        // DeviceWatcher "Updated" fires for property changes (volume, jack state, ...) with the same device list.
        // Nothing to re-apply then; re-selecting devices for no reason is what used to keep touching the microphone.
        if (before.SequenceEqual(_engineDevices)) { DevicesChanged?.Invoke(this, EventArgs.Empty); return; }
        var s = settings.Current.Audio;
        var capMissing = s.CaptureDevice is not null && CaptureDevices.All(d => d.Name != s.CaptureDevice);
        var playMissing = s.PlaybackDevice is not null && PlaybackDevices.All(d => d.Name != s.PlaybackDevice);
        if ((capMissing || playMissing) && s.FallbackOnDeviceLoss)
        {
            log.LogWarning("Selected audio device disconnected - falling back to Windows default");
            DeviceLost?.Invoke(this, (capMissing ? s.CaptureDevice : s.PlaybackDevice)!);
            await SelectCallDevicesAsync(capMissing ? null : s.CaptureDevice, playMissing ? null : s.PlaybackDevice);
        }
        else
        {
            // Device indexes may have shifted after refresh: re-apply by name.
            await SelectCallDevicesAsync(s.CaptureDevice, s.PlaybackDevice);
        }
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task ReloadRingersAsync()
    {
        var defaultId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
        var devs = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector());
        lock (_ringers)
        {
            _ringers.Clear();
            _ringers.AddRange(devs.Where(d => d.IsEnabled).Select(d => new RingerDevice(d.Id, d.Name, d.Id == defaultId)));
        }
    }

    public void Dispose()
    {
        _ = StopRingingAsync();
        foreach (var w in new[] { _renderWatcher, _captureWatcher })
            if (w is not null && w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop();
    }

    private static partial class KeypadCache
    {
        private const uint SndAsync = 0x0001, SndMemory = 0x0004, SndNoDefault = 0x0002;
        private static readonly Dictionary<char, nint> Buffers = [];

        [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PlaySound(nint sound, nint module, uint flags);

        public static void Play(char key, byte[] wav)
        {
            nint buf;
            lock (Buffers)
            {
                if (!Buffers.TryGetValue(key, out buf))
                {
                    buf = Marshal.AllocHGlobal(wav.Length); // lives for the app lifetime (12 tiny buffers)
                    Marshal.Copy(wav, 0, buf, wav.Length);
                    Buffers[key] = buf;
                }
            }
            PlaySound(buf, 0, SndAsync | SndMemory | SndNoDefault);
        }
    }
}
