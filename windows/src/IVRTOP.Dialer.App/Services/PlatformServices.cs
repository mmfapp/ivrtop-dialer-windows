using System.Runtime.InteropServices;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.Windows.Globalization;

namespace IVRTOP.Dialer.App.Services;

/// <summary>Marshals work onto the UI thread. Engine/pump threads use this before touching ViewModels.</summary>
public sealed class UiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread()
        ?? throw new InvalidOperationException("UiDispatcher must be created on the UI thread");

    public bool HasThreadAccess => _queue.HasThreadAccess;

    public void Post(Action action)
    {
        if (_queue.HasThreadAccess) action();
        else _queue.TryEnqueue(() => action());
    }

    public Task InvokeAsync(Func<Task> action)
    {
        if (_queue.HasThreadAccess) return action();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.TryEnqueue(async () =>
        {
            try { await action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>.resw string lookup (Strings/he-IL, Strings/en-US). Missing keys show as [key] so they are caught in QA.</summary>
public sealed class Localizer : ILocalizer
{
    private readonly ResourceLoader _loader = new();

    public string this[string key]
    {
        get
        {
            try { var s = _loader.GetString(key.Replace('.', '/')); return string.IsNullOrEmpty(s) ? $"[{key}]" : s; }
            catch { return $"[{key}]"; }
        }
    }

    public string Format(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, this[key], args);

    public string Language
    {
        get
        {
            var o = ApplicationLanguages.PrimaryLanguageOverride;
            return string.IsNullOrEmpty(o) ? System.Globalization.CultureInfo.CurrentUICulture.Name : o;
        }
    }

    public bool IsRightToLeft => Language.StartsWith("he", StringComparison.OrdinalIgnoreCase) || Language.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
    public FlowDirection FlowDirection => IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

public static partial class CommandLine
{
    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CommandLineToArgv(string cmd, out int count);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint mem);

    public static string[] Split(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];
        var p = CommandLineToArgv("x " + commandLine, out var n); // dummy argv[0]
        if (p == 0) return [];
        try
        {
            var result = new string[Math.Max(0, n - 1)];
            for (var i = 1; i < n; i++) result[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(p); }
    }
}

/// <summary>Applies Light / Dark / System theme to every window root.</summary>
public sealed class ThemeService(ISettingsStore settings)
{
    public ElementTheme Current => settings.Current.Theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public void Apply(Window w)
    {
        if (w.Content is FrameworkElement fe) fe.RequestedTheme = Current;
    }
}

/// <summary>Generic SIP providers: no PBX-specific API. Voicemail still works via MWI + dialing the voicemail number.</summary>
public sealed class NullPbxProvider : IPbxIntegrationProvider
{
    public string Name => "none";
    public bool IsAvailableFor(SipAccount account) => false;
    public Task<IReadOnlyList<VoicemailMessage>> GetVoicemailsAsync(SipAccount account, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VoicemailMessage>>([]);
    public Task<Stream> OpenVoicemailAudioAsync(SipAccount account, string messageId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task DeleteVoicemailAsync(SipAccount account, string messageId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task MarkVoicemailHeardAsync(SipAccount account, string messageId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<CallRecord>> GetCdrAsync(SipAccount account, DateTimeOffset since, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CallRecord>>([]);
    public Task<IReadOnlyList<ExtensionEntry>> GetExtensionsAsync(SipAccount account, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ExtensionEntry>>([]);
    public Task SetServerDndAsync(SipAccount account, bool enabled, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<BlockRule>> GetServerBlocklistAsync(SipAccount account, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BlockRule>>([]);
}
