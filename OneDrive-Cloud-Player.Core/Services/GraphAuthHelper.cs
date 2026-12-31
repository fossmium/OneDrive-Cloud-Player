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

    private readonly IPublicClientApplication? _publicClientApplication;
    private readonly IUiDispatcher? _uiDispatcher;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _sessionLock = new();
    private readonly Func<Task> _initializeCore;
    private readonly Func<Task<AuthenticationResult>> _acquireTokenSilentCore;
    private readonly Func<Task<AuthenticationResult>> _acquireTokenInteractiveCore;
    private bool _cacheInitialized;
    private long _sessionVersion = 1;
    private long _signOutVersion;
    private string? _sessionUserId;

    public long CurrentSessionId
    {
        get
        {
            lock (_sessionLock)
            {
                return _sessionVersion;
            }
        }
    }

    public GraphAuthHelper(
        string? clientId = null,
        string? cacheDirectory = null,
        IUiDispatcher? uiDispatcher = null,
        Action<PublicClientApplicationBuilder>? configureBuilder = null)
    {
        _uiDispatcher = uiDispatcher;
        _cacheDirectory = cacheDirectory ?? AppStoragePaths.GetAppDataDirectory();
        PublicClientApplicationBuilder builder = PublicClientApplicationBuilder
            .Create(clientId ?? DefaultClientId)
            .WithRedirectUri("http://localhost");

        configureBuilder?.Invoke(builder);
        _publicClientApplication = builder.Build();
        _initializeCore = InitializeCacheAsync;
        _acquireTokenSilentCore = async () =>
        {
            IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
            string? expectedUserId = GetSessionUserId();
            IAccount? account = expectedUserId is not null
                ? accounts.FirstOrDefault(a => string.Equals(GetAccountUserId(a), expectedUserId, StringComparison.Ordinal))
                  ?? accounts.FirstOrDefault()
                : accounts.FirstOrDefault();
            return await _publicClientApplication
                .AcquireTokenSilent(DefaultScopes, account)
                .ExecuteAsync()
                .ConfigureAwait(false);
        };
        _acquireTokenInteractiveCore = () =>
            _publicClientApplication.AcquireTokenInteractive(DefaultScopes).ExecuteAsync();
    }

    internal GraphAuthHelper(
        IUiDispatcher? uiDispatcher,
        Func<Task> initializeCore,
        Func<Task<AuthenticationResult>> acquireTokenSilentCore,
        Func<Task<AuthenticationResult>> acquireTokenInteractiveCore)
    {
        _uiDispatcher = uiDispatcher;
        _cacheDirectory = string.Empty;
        _initializeCore = initializeCore;
        _acquireTokenSilentCore = acquireTokenSilentCore;
        _acquireTokenInteractiveCore = acquireTokenInteractiveCore;
    }

    public Task InitializeAsync() => _initializeCore();

    private async Task InitializeCacheAsync()
    {
        if (_cacheInitialized || _publicClientApplication is null)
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
        if (_publicClientApplication is null)
        {
            return false;
        }

        (long sessionVersionBefore, long signOutVersionBefore) = CaptureSessionVersions();
        IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        IAccount? account = accounts.FirstOrDefault();
        if (account is null)
        {
            return false;
        }

        try
        {
            AuthenticationResult result = await _publicClientApplication
                .AcquireTokenSilent(DefaultScopes, account)
                .WithForceRefresh(true)
                .ExecuteAsync()
                .ConfigureAwait(false);
            return BindAuthenticationResult(result, isInteractive: false, sessionVersionBefore, signOutVersionBefore) is not null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Silent token validation failed: {ex.Message}");
            return false;
        }
    }

    public async Task<string?> GetAccessTokenAsync()
        => (await GetAccessTokenWithSessionAsync().ConfigureAwait(false))?.AccessToken;

    public async Task<AuthTokenResult?> GetAccessTokenWithSessionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        (long sessionVersionBefore, long signOutVersionBefore) = CaptureSessionVersions();

        try
        {
            AuthenticationResult silentResult = await _acquireTokenSilentCore().ConfigureAwait(false);
            return BindAuthenticationResult(silentResult, isInteractive: false, sessionVersionBefore, signOutVersionBefore);
        }
        catch (MsalUiRequiredException ex)
        {
            Debug.WriteLine($"MsalUiRequiredException: {ex.Message}");
            if (GetSignOutVersion() != signOutVersionBefore)
            {
                return null;
            }

            long interactiveSignOutVersionBefore = GetSignOutVersion();
            try
            {
                AuthenticationResult interactiveResult = await ExecuteInteractiveAsync().ConfigureAwait(false);
                return BindAuthenticationResult(
                    interactiveResult,
                    isInteractive: true,
                    sessionVersionBefore: null,
                    interactiveSignOutVersionBefore);
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("Interactive token acquisition canceled.");
                return null;
            }
            catch (MsalException msalEx)
            {
                Debug.WriteLine($"Error acquiring token interactively: {msalEx}");
                return null;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error acquiring token silently: {ex}");
            return null;
        }
    }

    public async Task<string?> AcquireTokenInteractiveAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        long signOutVersionBefore = GetSignOutVersion();

        try
        {
            AuthenticationResult result = await ExecuteInteractiveAsync().ConfigureAwait(false);
            AuthTokenResult? bound = BindAuthenticationResult(
                result,
                isInteractive: true,
                sessionVersionBefore: null,
                signOutVersionBefore);
            return bound?.AccessToken;
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Interactive token acquisition canceled.");
            return null;
        }
        catch (MsalException msalEx)
        {
            Debug.WriteLine($"Error acquiring token interactively: {msalEx}");
            return null;
        }
    }

    private Task<AuthenticationResult> ExecuteInteractiveAsync()
    {
        // WAM requires interactive token acquisition to start on the UI thread.
        return _uiDispatcher is not null
            ? _uiDispatcher.EnqueueAsync(_acquireTokenInteractiveCore)
            : _acquireTokenInteractiveCore();
    }

    public async Task<string?> GetCurrentUserIdAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        string? sessionUserId = GetSessionUserId();
        if (!string.IsNullOrEmpty(sessionUserId))
        {
            return sessionUserId;
        }

        if (_publicClientApplication is null)
        {
            return null;
        }

        IEnumerable<IAccount> accounts = await _publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        return GetAccountUserId(accounts.FirstOrDefault());
    }

    public async Task SignOutAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        AdvanceSessionForSignOut();

        if (_publicClientApplication is null)
        {
            return;
        }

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

        AdvanceSessionForSignOut();
    }

    private static string? GetAccountUserId(IAccount? account)
        => account?.HomeAccountId?.ObjectId ?? account?.HomeAccountId?.Identifier;

    private (long SessionVersion, long SignOutVersion) CaptureSessionVersions()
    {
        lock (_sessionLock)
        {
            return (_sessionVersion, _signOutVersion);
        }
    }

    private long GetSignOutVersion()
    {
        lock (_sessionLock)
        {
            return _signOutVersion;
        }
    }

    private string? GetSessionUserId()
    {
        lock (_sessionLock)
        {
            return _sessionUserId;
        }
    }

    private void AdvanceSessionForSignOut()
    {
        lock (_sessionLock)
        {
            _signOutVersion++;
            _sessionVersion++;
            _sessionUserId = null;
        }
    }

    private AuthTokenResult? BindAuthenticationResult(
        AuthenticationResult? result,
        bool isInteractive,
        long? sessionVersionBefore,
        long signOutVersionBefore)
    {
        if (result is null || string.IsNullOrEmpty(result.AccessToken))
        {
            return null;
        }

        string? userId = GetAccountUserId(result.Account);

        lock (_sessionLock)
        {
            // Discard tokens acquired across a concurrent sign-out.
            if (_signOutVersion != signOutVersionBefore)
            {
                return null;
            }

            if (isInteractive)
            {
                _sessionVersion++;
                _sessionUserId = userId;
            }
            else
            {
                // Discard silent tokens if another sign-out or interactive login started a new session.
                if (sessionVersionBefore.HasValue && _sessionVersion != sessionVersionBefore.Value)
                {
                    return null;
                }

                if (!string.IsNullOrEmpty(userId))
                {
                    if (_sessionUserId is null)
                    {
                        _sessionUserId = userId;
                    }
                    else if (!string.Equals(_sessionUserId, userId, StringComparison.Ordinal))
                    {
                        _sessionVersion++;
                        _sessionUserId = userId;
                    }
                }
            }

            return new AuthTokenResult(result.AccessToken, userId, _sessionVersion);
        }
    }
}
