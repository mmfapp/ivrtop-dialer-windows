namespace IVRTOP.Dialer.Integrations;

/// <summary>Callbacks the integration layer needs from the UI (implemented by the App, marshalled to the UI thread).</summary>
public interface IIntegrationHost
{
    /// <summary>Asks the user to approve a new local integration. Returns (approved, allowAutoDial).</summary>
    Task<(bool Approved, bool AllowAutoDial)> RequestClientApprovalAsync(string clientId, string displayName, string? processPath);
    Task ShowDialerAsync(string? prefillNumber, Guid? accountId);
    Task ShowContactAsync(string number);
    Task<bool> LaunchUriAsync(Uri uri);
}
