using Microsoft.Graph;
using Microsoft.Graph.Drives.Item.SharedWithMe;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Wraps Microsoft Graph API calls for OneDrive browsing and media retrieval.
/// </summary>
public class GraphHelper : IGraphService, IDisposable
{
    private static readonly string[] AllowedGraphHosts =
    [
        "graph.microsoft.com",
        "graph.microsoft.us",
        "dod-graph.microsoft.us",
        "graph.microsoft.de",
        "microsoftgraph.chinacloudapi.cn",
        "canary.graph.microsoft.com"
    ];

    private sealed record CachedUserDrive(long SessionId, string UserId, string DriveId);

    private sealed class SessionChangedException() : Exception("Authentication session changed during the Graph request.");

    private readonly IGraphAuthService _auth;
    private readonly GraphServiceClient _graphClient;
    private readonly AsyncLocal<AuthTokenResult?> _activeRequestToken;
    private readonly object _userDriveLock = new();
    private CachedUserDrive? _cachedUserDrive;
    private bool _disposed;

    public GraphHelper(IGraphAuthService auth)
        : this(auth, new AsyncLocal<AuthTokenResult?>())
    {
    }

    internal GraphHelper(IGraphAuthService auth, HttpClient httpClient)
        : this(auth, httpClient, new AsyncLocal<AuthTokenResult?>())
    {
    }

    private GraphHelper(IGraphAuthService auth, AsyncLocal<AuthTokenResult?> activeRequestToken)
        : this(
            auth,
            new GraphServiceClient(new BaseBearerTokenAuthenticationProvider(new GraphAccessTokenProvider(auth, activeRequestToken))),
            activeRequestToken)
    {
    }

    private GraphHelper(IGraphAuthService auth, HttpClient httpClient, AsyncLocal<AuthTokenResult?> activeRequestToken)
        : this(
            auth,
            new GraphServiceClient(httpClient, new BaseBearerTokenAuthenticationProvider(new GraphAccessTokenProvider(auth, activeRequestToken))),
            activeRequestToken)
    {
    }

    private GraphHelper(
        IGraphAuthService auth,
        GraphServiceClient graphClient,
        AsyncLocal<AuthTokenResult?> activeRequestToken)
    {
        _auth = auth;
        _graphClient = graphClient;
        _activeRequestToken = activeRequestToken;
    }

    public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default)
        => _graphClient.Drives[driveId].GetAsync(cancellationToken: cancellationToken);

    public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default)
        => _graphClient.Me.GetAsync(cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(
        string driveId,
        string itemId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AuthTokenResult? sessionToken = await _auth.GetAccessTokenWithSessionAsync().ConfigureAwait(false);
        if (sessionToken is null || string.IsNullOrEmpty(sessionToken.AccessToken))
        {
            return null;
        }

        AuthTokenResult? previousToken = _activeRequestToken.Value;
        _activeRequestToken.Value = sessionToken;
        try
        {
            var childrenBuilder = _graphClient.Drives[driveId].Items[itemId].Children;
            HashSet<string> visitedLinks = new(StringComparer.Ordinal)
            {
                childrenBuilder.ToGetRequestInformation().URI.AbsoluteUri
            };

            DriveItemCollectionResponse? page = await childrenBuilder
                .GetAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (page is null)
            {
                return null;
            }

            List<DriveItem> allItems = new();

            while (true)
            {
                if (page.Value is not null)
                {
                    allItems.AddRange(page.Value);
                }

                if (string.IsNullOrEmpty(page.OdataNextLink))
                {
                    break;
                }

                if (!visitedLinks.Add(page.OdataNextLink))
                {
                    return null;
                }

                page = await childrenBuilder
                    .WithUrl(page.OdataNextLink)
                    .GetAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (page is null)
                {
                    return null;
                }
            }

            if (!await IsSessionValidAsync(sessionToken).ConfigureAwait(false))
            {
                return null;
            }

            return allItems;
        }
        catch (SessionChangedException)
        {
            return null;
        }
        catch (ApiException)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _activeRequestToken.Value = previousToken;
        }
    }

    public async Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default)
    {
        AuthTokenResult? sessionToken = await _auth.GetAccessTokenWithSessionAsync().ConfigureAwait(false);
        if (sessionToken is null || string.IsNullOrEmpty(sessionToken.AccessToken))
        {
            return null;
        }

        AuthTokenResult? previousToken = _activeRequestToken.Value;
        _activeRequestToken.Value = sessionToken;
        try
        {
            string? userDriveId = await GetUserDriveIdAsync(sessionToken, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(userDriveId))
            {
                return null;
            }

            DriveItem? root = await _graphClient
                .Drives[userDriveId]
                .Root
                .GetAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (!await IsSessionValidAsync(sessionToken).ConfigureAwait(false))
            {
                return null;
            }

            if (root is not null)
            {
                root.ParentReference ??= new ItemReference();
                if (string.IsNullOrEmpty(root.ParentReference.DriveId))
                {
                    root.ParentReference.DriveId = userDriveId;
                }
            }

            return root;
        }
        catch (SessionChangedException)
        {
            return null;
        }
        finally
        {
            _activeRequestToken.Value = previousToken;
        }
    }

    public async Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default)
    {
        AuthTokenResult? sessionToken = await _auth.GetAccessTokenWithSessionAsync().ConfigureAwait(false);
        if (sessionToken is null || string.IsNullOrEmpty(sessionToken.AccessToken))
        {
            throw new InvalidOperationException("Unable to acquire an access token for the current authentication session.");
        }

        AuthTokenResult? previousToken = _activeRequestToken.Value;
        _activeRequestToken.Value = sessionToken;
        try
        {
            string? userDriveId = await GetUserDriveIdAsync(sessionToken, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(userDriveId))
            {
                throw new InvalidOperationException("Failed to resolve the user's OneDrive drive ID for the active session.");
            }

            // Microsoft Graph marks /sharedWithMe obsolete (scheduled for removal Nov 2027) with no
            // replacement endpoint yet for discovering personal OneDrive shared folders.
#pragma warning disable CS0618
            var sharedWithMeBuilder = _graphClient.Drives[userDriveId].SharedWithMe;
            HashSet<string> visitedLinks = new(StringComparer.Ordinal)
            {
                sharedWithMeBuilder.ToGetRequestInformation().URI.AbsoluteUri
            };

            SharedWithMeGetResponse? page = await sharedWithMeBuilder
                .GetAsSharedWithMeGetResponseAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (page is null)
            {
                throw new InvalidOperationException("Microsoft Graph returned a null shared drives response.");
            }

            List<DriveItem> allItems = new();

            while (true)
            {
                if (page.Value is not null)
                {
                    allItems.AddRange(page.Value);
                }

                if (string.IsNullOrEmpty(page.OdataNextLink))
                {
                    break;
                }

                if (!visitedLinks.Add(page.OdataNextLink))
                {
                    throw new InvalidOperationException("Detected a pagination cycle while retrieving shared drives.");
                }

                page = await sharedWithMeBuilder
                    .WithUrl(page.OdataNextLink)
                    .GetAsSharedWithMeGetResponseAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (page is null)
                {
                    throw new InvalidOperationException("Microsoft Graph returned a null shared drives continuation page.");
                }
            }
#pragma warning restore CS0618

            if (!await IsSessionValidAsync(sessionToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Authentication session changed while retrieving shared drives.");
            }

            return allItems;
        }
        catch (SessionChangedException ex)
        {
            throw new InvalidOperationException("Authentication session changed while retrieving shared drives.", ex);
        }
        finally
        {
            _activeRequestToken.Value = previousToken;
        }
    }

    public async Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _graphClient.Me.Photo.Content
                .GetAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            return null;
        }
    }

    public Task<DriveItem?> GetItemInformationAsync(
        string driveId,
        string itemId,
        CancellationToken cancellationToken = default)
        => _graphClient.Drives[driveId].Items[itemId].GetAsync(cancellationToken: cancellationToken);

    private async Task<string?> GetUserDriveIdAsync(AuthTokenResult sessionToken, CancellationToken cancellationToken)
    {
        if (!await IsSessionValidAsync(sessionToken).ConfigureAwait(false))
        {
            return null;
        }

        lock (_userDriveLock)
        {
            if (_cachedUserDrive is not null
                && !string.IsNullOrEmpty(sessionToken.UserId)
                && _cachedUserDrive.SessionId == sessionToken.SessionId
                && string.Equals(_cachedUserDrive.UserId, sessionToken.UserId, StringComparison.Ordinal))
            {
                return _cachedUserDrive.DriveId;
            }
        }

        Drive? userDrive = await _graphClient.Me.Drive
            .GetAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!await IsSessionValidAsync(sessionToken).ConfigureAwait(false))
        {
            return null;
        }

        string? driveId = userDrive?.Id;
        if (!string.IsNullOrEmpty(driveId) && !string.IsNullOrEmpty(sessionToken.UserId))
        {
            lock (_userDriveLock)
            {
                if (_auth.CurrentSessionId == sessionToken.SessionId
                    && (_cachedUserDrive is null || sessionToken.SessionId >= _cachedUserDrive.SessionId))
                {
                    _cachedUserDrive = new CachedUserDrive(sessionToken.SessionId, sessionToken.UserId, driveId);
                }
            }
        }

        return driveId;
    }

    private async Task<bool> IsSessionValidAsync(AuthTokenResult sessionToken)
    {
        if (_auth.CurrentSessionId != sessionToken.SessionId)
        {
            return false;
        }

        if (string.IsNullOrEmpty(sessionToken.UserId))
        {
            return true;
        }

        string? currentUserId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
        return _auth.CurrentSessionId == sessionToken.SessionId
               && string.Equals(currentUserId, sessionToken.UserId, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _graphClient.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class GraphAccessTokenProvider(
        IGraphAuthService auth,
        AsyncLocal<AuthTokenResult?> activeRequestToken) : IAccessTokenProvider
    {
        public AllowedHostsValidator AllowedHostsValidator { get; } = new(AllowedGraphHosts);

        public async Task<string> GetAuthorizationTokenAsync(
            Uri uri,
            Dictionary<string, object>? additionalAuthenticationContext = null,
            CancellationToken cancellationToken = default)
        {
            if (!AllowedHostsValidator.IsUrlHostValid(uri))
            {
                return string.Empty;
            }

            AuthTokenResult? pinnedToken = activeRequestToken.Value;
            if (pinnedToken is not null)
            {
                if (auth.CurrentSessionId != pinnedToken.SessionId)
                {
                    throw new SessionChangedException();
                }

                return pinnedToken.AccessToken;
            }

            AuthTokenResult? token = await auth.GetAccessTokenWithSessionAsync().ConfigureAwait(false);
            return token?.AccessToken ?? string.Empty;
        }
    }
}
