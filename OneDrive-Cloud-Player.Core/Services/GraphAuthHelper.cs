using System.Diagnostics;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

public class GraphAuthHelper : IGraphAuthService
{
    public const string DefaultClientId = "cfc49d19-b88e-4986-8862-8b5de253d0fd";

    private static readonly string[] DefaultScopes =
    [
        "offline_access",
        "openid",
        "profile",
        "user.read",
        "Files.Read.All"
    ];

    private const string CacheFileName = "msal_cache.dat";
    private const string LinuxKeyringSchemaName = "com.fossmium.onedrivecloudplayer.tokencache";
    private const string LinuxKeyringCollection = MsalCacheHelper.LinuxKeyRingDefaultCollection;
    private const string LinuxKeyringLabel = "MSAL token cache for OneDrive Cloud Player";
    private static readonly KeyValuePair<string, string> LinuxKeyringAttr1 = new("Version", "1");
    private static readonly KeyValuePair<string, string> LinuxKeyringAttr2 = new("ProductGroup", "OneDriveCloudPlayer");

    private readonly IPublicClientApplication _publicClientApplication;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _cacheInitialized;

    public GraphAuthHelper(
        string? clientId = null,
        string? cacheDirectory = null,
        Action<PublicClientApplicationBuilder>? configureBuilder = null)
    {
        _cacheDirectory = cacheDirectory ?? AppStoragePaths.GetAppDataDirectory();
        PublicClientApplicationBuilder builder = PublicClientApplicationBuilder
            .Create(clientId ?? DefaultClientId)
            .WithRedirectUri("http://localhost");

        configureBuilder?.Invoke(builder);
        _publicClientApplication = builder.Build();
    }

    public async Task InitializeAsync()
    {
        if (_cacheInitialized)
        {
            return;
        }

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cacheInitialized)
            {
                return;
            }

            Directory.CreateDirectory(_cacheDirectory);

            StorageCreationProperties storageProperties = new StorageCreationPropertiesBuilder(
                    CacheFileName,
                    _cacheDirectory)
                .WithLinuxKeyring(
                    LinuxKeyringSchemaName,
                    LinuxKeyringCollection,
                    LinuxKeyringLabel,
                    LinuxKeyringAttr1,
                    LinuxKeyringAttr2)
                .WithMacKeyChain(
                    "OneDriveCloudPlayer_MSAL",
                    "MSALCache")
                .Build();

            MsalCacheHelper cacheHelper = await MsalCacheHelper.CreateAsync(storageProperties).ConfigureAwait(false);
            try
            {
                cacheHelper.VerifyPersistence();
            }
            catch (MsalCachePersistenceException ex)
            {
                Debug.WriteLine($"MSAL token cache persistence verification warning: {ex.Message}");
            }

            cacheHelper.RegisterCache(_publicClientApplication.UserTokenCache);
            _cacheInitialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<bool> IsLoggedInAsync()
    {
        await InitializeAsync().ConfigureAwait(false);

        IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        IAccount? account = accounts.FirstOrDefault();
        if (account is null)
        {
            return false;
        }

        try
        {
            await _publicClientApplication
                .AcquireTokenSilent(DefaultScopes, account)
                .WithForceRefresh(true)
                .ExecuteAsync()
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Silent token validation failed: {ex.Message}");
            return false;
        }
    }

    public async Task<string?> GetAccessTokenAsync()
    {
        await InitializeAsync().ConfigureAwait(false);

        AuthenticationResult? result = null;
        try
        {
            IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
            result = await _publicClientApplication
                .AcquireTokenSilent(DefaultScopes, accounts.FirstOrDefault())
                .ExecuteAsync()
                .ConfigureAwait(false);
        }
        catch (MsalUiRequiredException ex)
        {
            Debug.WriteLine($"MsalUiRequiredException: {ex.Message}");
            try
            {
                result = await _publicClientApplication
                    .AcquireTokenInteractive(DefaultScopes)
                    .ExecuteAsync()
                    .ConfigureAwait(false);
            }
            catch (MsalException msalEx)
            {
                Debug.WriteLine($"Error acquiring token interactively: {msalEx}");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error acquiring token silently: {ex}");
            return null;
        }

        return result?.AccessToken;
    }

    public async Task<string?> AcquireTokenInteractiveAsync()
    {
        await InitializeAsync().ConfigureAwait(false);

        try
        {
            AuthenticationResult result = await _publicClientApplication
                .AcquireTokenInteractive(DefaultScopes)
                .ExecuteAsync()
                .ConfigureAwait(false);
            return result?.AccessToken;
        }
        catch (MsalException msalEx)
        {
            Debug.WriteLine($"Error acquiring token interactively: {msalEx}");
            return null;
        }
    }

    public async Task<string?> GetCurrentUserIdAsync()
    {
        await InitializeAsync().ConfigureAwait(false);

        IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        IAccount? account = accounts.FirstOrDefault();
        return account?.HomeAccountId?.ObjectId ?? account?.HomeAccountId?.Identifier;
    }

    public async Task SignOutAsync()
    {
        await InitializeAsync().ConfigureAwait(false);

        IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        foreach (IAccount account in accounts.ToList())
        {
            try
            {
                await _publicClientApplication.RemoveAsync(account).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error while trying to sign out: {ex}");
            }
        }
    }
}
