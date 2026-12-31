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

    private sealed record CachedUserDrive(string UserId, string DriveId);

    private readonly IGraphAuthService _auth;
    private readonly GraphServiceClient _graphClient;
    private volatile CachedUserDrive? _cachedUserDrive;
    private bool _disposed;

    public GraphHelper(IGraphAuthService auth)
        : this(auth, new GraphServiceClient(new BaseBearerTokenAuthenticationProvider(new GraphAccessTokenProvider(auth))))
    {
    }

    internal GraphHelper(IGraphAuthService auth, HttpClient httpClient)
        : this(auth, new GraphServiceClient(httpClient, new BaseBearerTokenAuthenticationProvider(new GraphAccessTokenProvider(auth))))
    {
    }

    private GraphHelper(IGraphAuthService auth, GraphServiceClient graphClient)
    {
        _auth = auth;
        _graphClient = graphClient;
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
        try
        {
            DriveItemCollectionResponse? page = await _graphClient
                .Drives[driveId]
                .Items[itemId]
                .Children
                .GetAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (page is null)
            {
                return null;
            }

            List<DriveItem> allItems = new();
            HashSet<string> visitedNextLinks = new(StringComparer.Ordinal);

            while (page is not null)
            {
                if (page.Value is not null)
                {
                    allItems.AddRange(page.Value);
                }

                if (string.IsNullOrEmpty(page.OdataNextLink) || !visitedNextLinks.Add(page.OdataNextLink))
                {
                    break;
                }

                page = await _graphClient
                    .Drives[driveId]
                    .Items[itemId]
                    .Children
                    .WithUrl(page.OdataNextLink)
                    .GetAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }

            return allItems;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    public async Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default)
    {
        string? userDriveId = await GetUserDriveIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(userDriveId))
        {
            return null;
        }

        DriveItem? root = await _graphClient
            .Drives[userDriveId]
            .Root
            .GetAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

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

    public async Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default)
    {
        string? userDriveId = await GetUserDriveIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(userDriveId))
        {
            return Array.Empty<DriveItem>();
        }

        // Microsoft Graph marks /sharedWithMe obsolete (scheduled for removal Nov 2027) with no
        // replacement endpoint yet for discovering personal OneDrive shared folders.
#pragma warning disable CS0618
        SharedWithMeGetResponse? page = await _graphClient
            .Drives[userDriveId]
            .SharedWithMe
            .GetAsSharedWithMeGetResponseAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        List<DriveItem> allItems = new();
        HashSet<string> visitedNextLinks = new(StringComparer.Ordinal);

        while (page is not null)
        {
            if (page.Value is not null)
            {
                allItems.AddRange(page.Value);
            }

            if (string.IsNullOrEmpty(page.OdataNextLink) || !visitedNextLinks.Add(page.OdataNextLink))
            {
                break;
            }

            page = await _graphClient
                .Drives[userDriveId]
                .SharedWithMe
                .WithUrl(page.OdataNextLink)
                .GetAsSharedWithMeGetResponseAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
#pragma warning restore CS0618

        return allItems;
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

    private async Task<string?> GetUserDriveIdAsync(CancellationToken cancellationToken)
    {
        string? currentUserId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
        CachedUserDrive? cached = _cachedUserDrive;
        if (!string.IsNullOrEmpty(currentUserId)
            && cached is not null
            && string.Equals(cached.UserId, currentUserId, StringComparison.Ordinal))
        {
            return cached.DriveId;
        }

        Drive? userDrive = await _graphClient.Me.Drive
            .GetAsync(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrEmpty(userDrive?.Id) && !string.IsNullOrEmpty(currentUserId))
        {
            _cachedUserDrive = new CachedUserDrive(currentUserId, userDrive.Id);
        }

        return userDrive?.Id;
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

    private sealed class GraphAccessTokenProvider(IGraphAuthService auth) : IAccessTokenProvider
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

            return await auth.GetAccessTokenAsync().ConfigureAwait(false) ?? string.Empty;
        }
    }
}
