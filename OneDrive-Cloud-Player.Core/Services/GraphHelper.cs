using System.Net.Http.Headers;
using Microsoft.Graph;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Wraps Microsoft Graph API calls for OneDrive browsing and media retrieval.
/// </summary>
public class GraphHelper : IGraphService
{
    private readonly IGraphAuthService _auth;
    private readonly GraphServiceClient _graphClient;

    public GraphHelper(IGraphAuthService auth)
    {
        _auth = auth;
        _graphClient = new GraphServiceClient(new DelegateAuthenticationProvider(async requestMessage =>
        {
            string? accessToken = await _auth.GetAccessTokenAsync().ConfigureAwait(false);
            if (!string.IsNullOrEmpty(accessToken))
            {
                requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            }
        }));
    }

    public Task<Drive> GetDriveInformationAsync(string driveId)
        => _graphClient.Me.Drives[driveId].Request().GetAsync();

    public Task<User> GetOneDriveUserInformationAsync()
        => _graphClient.Me.Request().GetAsync();

    public async Task<IDriveItemChildrenCollectionPage?> GetChildrenOfItemAsync(string driveId, string itemId)
    {
        try
        {
            return await _graphClient.Me.Drives[driveId].Items[itemId].Children.Request().GetAsync().ConfigureAwait(false);
        }
        catch (ServiceException)
        {
            return null;
        }
    }

    public Task<DriveItem> GetUserRootDriveAsync()
        => _graphClient.Me.Drive.Root.Request().GetAsync();

    public Task<IDriveSharedWithMeCollectionPage> GetSharedDrivesAsync()
        => _graphClient.Me.Drive.SharedWithMe().Request().GetAsync();

    public Task<Stream> GetOneDriveOwnerPhotoAsync()
        => _graphClient.Me.Photo.Content.Request().GetAsync();

    public Task<DriveItem> GetItemInformationAsync(string driveId, string itemId)
        => _graphClient.Me.Drives[driveId].Items[itemId].Request().GetAsync();
}
