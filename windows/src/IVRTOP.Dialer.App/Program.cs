using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;

namespace IVRTOP.Dialer.App;

/// <summary>
/// Custom entry point:
///  1. Velopack install/update/uninstall hooks (must run first, exits early for those).
///  2. Single-instance: a second launch (or a tel:/ivrtop-dialer:// link) is REDIRECTED to the running
///     instance (AppInstance key), so there is never a duplicate SIP stack registering twice.
///  3. Starts the WinUI application.
/// </summary>
public static partial class Program
{
    public const string InstanceKey = "IVRTOP.Dialer.Windows.Main";

    [STAThread]
    private static int Main(string[] args)
    {
#if UNPACKAGED
        VelopackApp.Build()
            .OnFirstRun(v => Services.FirstRunTasks.Run(isUpdate: false))
            .OnAfterUpdateFastCallback(v => Services.FirstRunTasks.Run(isUpdate: true))
            .OnBeforeUninstallFastCallback(v => Services.FirstRunTasks.Uninstall())
            .Run();
#endif
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (TryRedirectToRunningInstance()) return 0;

        Application.Start(_ignored =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static bool TryRedirectToRunningInstance()
    {
        var args = AppInstance.GetCurrent().GetActivatedEventArgs();
        var main = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (main.IsCurrent)
        {
            main.Activated += (_, e) => App.Current?.OnRedirectedActivation(e);
            return false;
        }

        // Let the primary instance bring its window to the foreground.
        AllowSetForegroundWindow(main.ProcessId);

        // RedirectActivationToAsync must not block the STA: wait on a COM-friendly wait.
        var done = CreateEvent(0, true, false, null);
        Task.Run(() =>
        {
            try { main.RedirectActivationToAsync(args).AsTask().Wait(TimeSpan.FromSeconds(10)); }
            finally { SetEvent(done); }
        });
        _ = CoWaitForMultipleObjects(0, 0xFFFFFFFF, 1, [done], out _);
        CloseHandle(done);
        return true;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateEvent(nint attributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset, [MarshalAs(UnmanagedType.Bool)] bool initialState, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("ole32.dll")]
    private static partial uint CoWaitForMultipleObjects(uint flags, uint timeout, uint count, nint[] handles, out uint index);
}
