using System.Net;
using System.Net.Http.Headers;
using System.Text;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Activation;
using Microsoft.Extensions.Logging;
using Windows.Services.Store;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// Automatic setup after a Microsoft Store install (MSIX only). On a normal launch with no accounts it reads the
/// Store campaign ID (the <c>cid</c> the setup page added to the Store link), redeems it once at
/// <see cref="StoreInstallCode.RedeemUrl"/> and opens the usual setup confirmation. Nothing is saved without the user.
///
/// <see cref="Domain.AppSettings.StoreInstallCodeHandled"/> becomes true once the server answered (any status) or when
/// accounts already exist. A network failure leaves it false, so the next launch tries again.
/// The code and the server's answer are never logged.
/// </summary>
public sealed class StoreInstallSetup(
    ISettingsStore settings,
    ISipAccountManager accounts,
    WindowManager windows,
    ActivationRouter router,
    HttpClient http,
    ILogger<StoreInstallSetup> log)
{
    private int _started;

    /// <summary>Call on the UI thread, after the window is shown, for an OpenMain launch only.</summary>
    public async Task RunAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        try
        {
            if (settings.Current.StoreInstallCodeHandled) return;
            if (accounts.Accounts.Count > 0)
            {
                await settings.SaveAsync(s => s.StoreInstallCodeHandled = true);
                return;
            }

            var code = await ReadCampaignIdAsync();
            if (!StoreInstallCode.IsValidCode(code)) return; // not a Store install with a setup code (or the Store was unreachable)

            var (answered, json) = await RedeemAsync(code!);
            if (!answered) return; // network failure: retry on the next launch

            await settings.SaveAsync(s => s.StoreInstallCodeHandled = true);
            if (json is null) { log.LogInformation("Store install code: not redeemed"); return; }

            if (!StoreInstallCode.TryReadSetup(json, out var p))
            {
                log.LogWarning("Store install code: unusable setup in the server answer");
                return;
            }
            if (accounts.Accounts.Count > 0) return; // the user set up an account meanwhile
            log.LogInformation("Store install code: redeemed, asking the user to confirm the setup");
            await router.HandleAsync(new ActivationRequest(ActivationKind.Setup, p, "store")); // user confirms as usual
        }
        catch (Exception ex)
        {
            log.LogWarning("Store install setup failed ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Microsoft's documented way to read the campaign ID: the SKU in the user's collection → CollectionData.CampaignId,
    /// otherwise the app license's ExtendedJsonData → "customPolicyField1".
    /// </summary>
    private async Task<string?> ReadCampaignIdAsync()
    {
        var context = StoreContext.GetDefault();
        var window = (Microsoft.UI.Xaml.Window?)windows.Main ?? windows.Compact;
        if (window is not null) InitializeWithWindow.Initialize(context, WindowNative.GetWindowHandle(window));

        string? campaignId = null;
        try
        {
            var result = await context.GetStoreProductForCurrentAppAsync();
            if (result.ExtendedError is null && result.Product is { } product)
            {
                foreach (var sku in product.Skus)
                {
                    if (sku.IsInUserCollection) campaignId = sku.CollectionData?.CampaignId;
                }
            }
        }
        catch (Exception ex) { log.LogInformation("Store product query failed ({Error})", ex.GetType().Name); }

        if (string.IsNullOrEmpty(campaignId))
        {
            try
            {
                var license = await context.GetAppLicenseAsync();
                campaignId = StoreInstallCode.ReadCampaignIdFromLicenseJson(license?.ExtendedJsonData);
            }
            catch (Exception ex) { log.LogInformation("Store license query failed ({Error})", ex.GetType().Name); }
        }
        return campaignId;
    }

    /// <summary>
    /// POSTs the code. Returns answered=false on a network failure or timeout; answered=true for any HTTP status,
    /// with the body only for 200 (404 = invalid, already used or expired).
    /// </summary>
    private async Task<(bool Answered, string? Json)> RedeemAsync(string code)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, StoreInstallCode.RedeemUrl)
            {
                Content = new StringContent(StoreInstallCode.BuildRequestJson(code), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.OK) return (true, null);
            try { return (true, await response.Content.ReadAsStringAsync()); }
            catch (HttpRequestException) { return (true, null); } // answered, but the body was too large or broken
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) // includes the 15 s timeout
        {
            log.LogInformation("Store install code: server unreachable, will retry next launch ({Error})", ex.GetType().Name);
            return (false, null);
        }
    }
}
