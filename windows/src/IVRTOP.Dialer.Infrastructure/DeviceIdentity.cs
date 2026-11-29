using System.Reflection;
using System.Runtime.InteropServices;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Security;

namespace IVRTOP.Dialer.Infrastructure;

/// <summary>Random per-installation UUID (privacy: no hardware fingerprinting).</summary>
public sealed class DeviceIdentity : IDeviceIdentity
{
    public DeviceIdentity()
    {
        var path = Path.Combine(AppPaths.Root, "instance.id");
        if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path).Trim(), out var g)) InstanceId = g.ToString();
        else
        {
            InstanceId = Guid.NewGuid().ToString();
            File.WriteAllText(path, InstanceId);
        }
    }

    public string InstanceId { get; }
    public string DeviceName => Environment.MachineName;
    public string AppVersion { get; } =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";
    public string Platform => $"windows-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}-{Environment.OSVersion.Version}";
}
