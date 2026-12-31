using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Core.Tests;

public class GraphHelperTests
{
    [Fact]
    public async Task GetChildrenOfItemAsync_FollowsAllOdataNextLinks_AndAttachesBearerToken()
    {
        const string page1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/folder-1/children";
        const string page2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/folder-1/children?$skiptoken=page2";
        const string page3Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/folder-1/children?$skiptoken=page3";

        List<string> authHeaders = new();
        StubHttpMessageHandler handler = new(request =>
        {
            authHeaders.Add(request.Headers.Authorization?.ToString() ?? string.Empty);

            return request.RequestUri?.AbsoluteUri switch
            {
                page1Url => JsonResponse($$"""
                    {
                      "value": [
                        { "id": "item-1", "name": "ep1.mkv", "file": { "mimeType": "application/octet-stream" } },
                        { "id": "item-2", "name": "ep2.mkv", "file": { "mimeType": "application/octet-stream" } }
                      ],
                      "@odata.nextLink": "{{page2Url}}"
                    }
                    """),
                page2Url => JsonResponse($$"""
                    {
                      "value": [
                        { "id": "item-3", "name": "ep3.mp4", "file": { "mimeType": "video/mp4" } }
                      ],
                      "@odata.nextLink": "{{page3Url}}"
                    }
                    """),
                page3Url => JsonResponse("""
                    {
                      "value": [
                        { "id": "item-4", "name": "ep4.mp4", "file": { "mimeType": "video/mp4" } }
                      ]
                    }
                    """),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(new FakeAuthService("user-1", "test-token"), httpClient);

        IReadOnlyList<DriveItem>? items = await helper.GetChildrenOfItemAsync("drive-1", "folder-1");

        Assert.NotNull(items);
        Assert.Equal(["item-1", "item-2", "item-3", "item-4"], items.Select(i => i.Id ?? string.Empty).ToArray());
        Assert.Equal(3, authHeaders.Count);
        Assert.All(authHeaders, header => Assert.Equal("Bearer test-token", header));
    }

    [Fact]
    public async Task GetChildrenOfItemAsync_ReturnsNullOnRepeatedNextLink_NullContinuationPage_AndGraphErrors()
    {
        const string page1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/loop-folder/children";
        const string page2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/loop-folder/children?$skiptoken=loop";
        const string nullContPage1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/null-cont/children";
        const string nullContPage2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/null-cont/children?$skiptoken=page2";
        const string missingUrl = "https://graph.microsoft.com/v1.0/drives/drive-1/items/missing-folder/children";
        const string partialPage1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/partial-fail/children";
        const string partialPage2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/partial-fail/children?$skiptoken=fail2";

        int page2Hits = 0;
        StubHttpMessageHandler handler = new(request =>
        {
            if (request.RequestUri?.AbsoluteUri == page1Url)
            {
                return JsonResponse($$"""
                    {
                      "value": [{ "id": "item-1", "name": "a.mp4" }],
                      "@odata.nextLink": "{{page2Url}}"
                    }
                    """);
            }

            if (request.RequestUri?.AbsoluteUri == page2Url)
            {
                page2Hits++;
                return JsonResponse($$"""
                    {
                      "value": [{ "id": "item-2", "name": "b.mp4" }],
                      "@odata.nextLink": "{{page2Url}}"
                    }
                    """);
            }

            if (request.RequestUri?.AbsoluteUri == nullContPage1Url)
            {
                return JsonResponse($$"""
                    {
                      "value": [{ "id": "item-1", "name": "a.mp4" }],
                      "@odata.nextLink": "{{nullContPage2Url}}"
                    }
                    """);
            }

            if (request.RequestUri?.AbsoluteUri == nullContPage2Url)
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.RequestUri?.AbsoluteUri == missingUrl)
            {
                return JsonResponse(
                    """{"error":{"code":"itemNotFound","message":"Item does not exist"}}""",
                    HttpStatusCode.NotFound);
            }

            if (request.RequestUri?.AbsoluteUri == partialPage1Url)
            {
                return JsonResponse($$"""
                    {
                      "value": [{ "id": "item-1", "name": "a.mp4" }],
                      "@odata.nextLink": "{{partialPage2Url}}"
                    }
                    """);
            }

            if (request.RequestUri?.AbsoluteUri == partialPage2Url)
            {
                return JsonResponse(
                    """{"error":{"code":"generalException","message":"Transient server failure"}}""",
                    HttpStatusCode.InternalServerError);
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(new FakeAuthService("user-1"), httpClient);

        // A pagination cycle must fail (return null) rather than returning partial/duplicated items.
        IReadOnlyList<DriveItem>? loopItems = await helper.GetChildrenOfItemAsync("drive-1", "loop-folder");
        Assert.Null(loopItems);
        Assert.Equal(1, page2Hits);

        // A null continuation response (e.g. HTTP 204) must fail (return null) rather than returning only earlier pages.
        IReadOnlyList<DriveItem>? nullContinuationItems = await helper.GetChildrenOfItemAsync("drive-1", "null-cont");
        Assert.Null(nullContinuationItems);

        IReadOnlyList<DriveItem>? errorResult = await helper.GetChildrenOfItemAsync("drive-1", "missing-folder");
        Assert.Null(errorResult);

        // A mid-pagination Graph failure must return null rather than a truncated partial folder.
        IReadOnlyList<DriveItem>? partialErrorResult = await helper.GetChildrenOfItemAsync("drive-1", "partial-fail");
        Assert.Null(partialErrorResult);
    }

    [Fact]
    public async Task GetChildrenOfItemAsync_ReturnsNullOnTransportErrorAndHttpTimeout_ButPropagatesCallerCancellation()
    {
        const string offlineUrl = "https://graph.microsoft.com/v1.0/drives/drive-1/items/offline/children";
        const string timeoutUrl = "https://graph.microsoft.com/v1.0/drives/drive-1/items/timeout/children";
        const string midPage1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/mid-offline/children";
        const string midPage2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/items/mid-offline/children?$skiptoken=p2";
        const string canceledUrl = "https://graph.microsoft.com/v1.0/drives/drive-1/items/caller-cancel/children";

        TaskCompletionSource callerCancelRequestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        AsyncStubHttpMessageHandler handler = new(async (request, ct) =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url == offlineUrl || url == midPage2Url)
            {
                throw new HttpRequestException("Network unavailable");
            }

            if (url == timeoutUrl)
            {
                // Simulates HttpClient timeout: TaskCanceledException while caller's CancellationToken is NOT canceled.
                throw new TaskCanceledException("The request timed out.", new TimeoutException());
            }

            if (url == midPage1Url)
            {
                return JsonResponse($$"""
                    {
                      "value": [{ "id": "item-1", "name": "a.mp4" }],
                      "@odata.nextLink": "{{midPage2Url}}"
                    }
                    """);
            }

            if (url == canceledUrl)
            {
                callerCancelRequestStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(new FakeAuthService("user-1"), httpClient);

        Assert.Null(await helper.GetChildrenOfItemAsync("drive-1", "offline"));
        Assert.Null(await helper.GetChildrenOfItemAsync("drive-1", "mid-offline"));
        Assert.Null(await helper.GetChildrenOfItemAsync("drive-1", "timeout"));

        // Pre-canceled token must propagate caller cancellation.
        using CancellationTokenSource preCanceled = new();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => helper.GetChildrenOfItemAsync("drive-1", "caller-cancel", preCanceled.Token));

        // Mid-request caller cancellation must also propagate instead of being treated as a timeout.
        using CancellationTokenSource inFlightCts = new();
        Task<IReadOnlyList<DriveItem>?> inFlightTask = helper.GetChildrenOfItemAsync("drive-1", "caller-cancel", inFlightCts.Token);
        await callerCancelRequestStarted.Task;
        inFlightCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlightTask);
    }

    [Fact]
    public async Task GetSharedDrivesAsync_ThrowsOnNullInitialPage_NullContinuationPage_AndPaginationCycle()
    {
        const string meDriveUrl = "https://graph.microsoft.com/v1.0/me/drive";
        const string sharedPage1Url = "https://graph.microsoft.com/v1.0/drives/drive-1/sharedWithMe()";
        const string sharedPage2Url = "https://graph.microsoft.com/v1.0/drives/drive-1/sharedWithMe()?$skiptoken=p2";

        string mode = "null-initial";
        StubHttpMessageHandler handler = new(request =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url == meDriveUrl)
            {
                return JsonResponse("""{ "id": "drive-1" }""");
            }

            if (url == sharedPage1Url)
            {
                return mode switch
                {
                    "null-initial" => new HttpResponseMessage(HttpStatusCode.NoContent),
                    "null-continuation" => JsonResponse($$"""
                        {
                          "value": [{ "id": "s1", "name": "Shared 1", "folder": { "childCount": 1 } }],
                          "@odata.nextLink": "{{sharedPage2Url}}"
                        }
                        """),
                    "cycle" => JsonResponse($$"""
                        {
                          "value": [{ "id": "s1", "name": "Shared 1", "folder": { "childCount": 1 } }],
                          "@odata.nextLink": "{{sharedPage2Url}}"
                        }
                        """),
                    _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
                };
            }

            if (url == sharedPage2Url)
            {
                return mode switch
                {
                    "null-continuation" => new HttpResponseMessage(HttpStatusCode.NoContent),
                    "cycle" => JsonResponse($$"""
                        {
                          "value": [{ "id": "s2", "name": "Shared 2", "folder": { "childCount": 1 } }],
                          "@odata.nextLink": "{{sharedPage2Url}}"
                        }
                        """),
                    _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(new FakeAuthService("user-1"), httpClient);

        mode = "null-initial";
        await Assert.ThrowsAsync<InvalidOperationException>(() => helper.GetSharedDrivesAsync());

        mode = "null-continuation";
        await Assert.ThrowsAsync<InvalidOperationException>(() => helper.GetSharedDrivesAsync());

        mode = "cycle";
        await Assert.ThrowsAsync<InvalidOperationException>(() => helper.GetSharedDrivesAsync());
    }

    [Fact]
    public async Task GetUserRootDriveAsync_DiscardsLookupWhenSessionChangesMidFlight_AndDoesNotCacheWrongDrive()
    {
        const string meDriveUrl = "https://graph.microsoft.com/v1.0/me/drive";
        const string rootAUrl = "https://graph.microsoft.com/v1.0/drives/drive-a/root";
        const string rootBUrl = "https://graph.microsoft.com/v1.0/drives/drive-b/root";

        TaskCompletionSource userADriveLookupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> userADriveResponseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool firstLookup = true;
        int rootCalls = 0;

        FakeAuthService auth = new("user-a", "token-a");

        AsyncStubHttpMessageHandler handler = new(async (request, _) =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            string bearer = request.Headers.Authorization?.Parameter ?? string.Empty;

            if (url == meDriveUrl)
            {
                if (firstLookup)
                {
                    firstLookup = false;
                    // Must send user A's pinned token, never a later user's token.
                    Assert.Equal("token-a", bearer);
                    userADriveLookupStarted.SetResult();
                    return await userADriveResponseGate.Task;
                }

                string driveId = bearer switch
                {
                    "token-b" => "drive-b",
                    "token-a2" => "drive-a",
                    _ => throw new InvalidOperationException($"Unexpected token: {bearer}")
                };
                return JsonResponse($$"""{ "id": "{{driveId}}" }""");
            }

            if (url == rootAUrl)
            {
                rootCalls++;
                Assert.Equal("token-a2", bearer);
                return JsonResponse("""{ "id": "root-a", "folder": { "childCount": 3 } }""");
            }

            if (url == rootBUrl)
            {
                rootCalls++;
                Assert.Equal("token-b", bearer);
                return JsonResponse("""{ "id": "root-b", "folder": { "childCount": 1 } }""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(auth, httpClient);

        // Background refresh starts for user A and pauses inside GET /me/drive.
        Task<DriveItem?> staleUserATask = helper.GetUserRootDriveAsync();
        await userADriveLookupStarted.Task;

        // User A signs out and User B signs in while user A's /me/drive lookup is still in flight.
        await auth.SignOutAsync();
        auth.SignIn("user-b", "token-b");

        // Even if the stale lookup finishes (even with a mismatched drive), it must be discarded and not cached.
        userADriveResponseGate.SetResult(JsonResponse("""{ "id": "drive-b" }"""));
        DriveItem? staleResult = await staleUserATask;
        Assert.Null(staleResult);
        Assert.Equal(0, rootCalls);

        // User B resolves its own drive cleanly.
        DriveItem? rootB = await helper.GetUserRootDriveAsync();
        Assert.NotNull(rootB);
        Assert.Equal("drive-b", rootB.ParentReference?.DriveId);

        // User A signs back in; must re-resolve drive-a instead of reusing any stale cached entry.
        await auth.SignOutAsync();
        auth.SignIn("user-a", "token-a2");
        DriveItem? rootA = await helper.GetUserRootDriveAsync();
        Assert.NotNull(rootA);
        Assert.Equal("root-a", rootA.Id);
        Assert.Equal("drive-a", rootA.ParentReference?.DriveId);
    }

    [Fact]
    public async Task GetUserRootDriveAndSharedDrives_CachesDriveIdPerUser_AndPaginatesSharedWithMe()
    {
        const string meDriveUrl = "https://graph.microsoft.com/v1.0/me/drive";
        const string userADriveRootUrl = "https://graph.microsoft.com/v1.0/drives/drive-a/root";
        const string userASharedPage1Url = "https://graph.microsoft.com/v1.0/drives/drive-a/sharedWithMe()";
        const string userASharedPage2Url = "https://graph.microsoft.com/v1.0/drives/drive-a/sharedWithMe()?$skiptoken=shared2";
        const string userBDriveRootUrl = "https://graph.microsoft.com/v1.0/drives/drive-b/root";

        FakeAuthService auth = new("user-a");
        int meDriveCalls = 0;

        StubHttpMessageHandler handler = new(request =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url == meDriveUrl)
            {
                meDriveCalls++;
                string driveId = auth.CurrentUserId == "user-a" ? "drive-a" : "drive-b";
                return JsonResponse($$"""{ "id": "{{driveId}}" }""");
            }

            if (url == userADriveRootUrl)
            {
                return JsonResponse("""{ "id": "root-a", "folder": { "childCount": 4 } }""");
            }

            if (url == userASharedPage1Url)
            {
                return JsonResponse($$"""
                    {
                      "value": [
                        { "id": "shared-1", "name": "Anime", "folder": { "childCount": 12 }, "remoteItem": { "parentReference": { "driveId": "remote-1" } } }
                      ],
                      "@odata.nextLink": "{{userASharedPage2Url}}"
                    }
                    """);
            }

            if (url == userASharedPage2Url)
            {
                return JsonResponse("""
                    {
                      "value": [
                        { "id": "shared-2", "name": "Movies", "folder": { "childCount": 5 }, "remoteItem": { "parentReference": { "driveId": "remote-2" } } }
                      ]
                    }
                    """);
            }

            if (url == userBDriveRootUrl)
            {
                return JsonResponse("""{ "id": "root-b", "folder": { "childCount": 1 } }""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(auth, httpClient);

        // First call resolves /me/drive and populates missing ParentReference.DriveId on root.
        DriveItem? rootA = await helper.GetUserRootDriveAsync();
        Assert.NotNull(rootA);
        Assert.Equal("root-a", rootA.Id);
        Assert.Equal("drive-a", rootA.ParentReference?.DriveId);
        Assert.Equal(1, meDriveCalls);

        // SharedWithMe for the same user reuses the cached drive ID and follows all pages.
        IReadOnlyList<DriveItem> shared = await helper.GetSharedDrivesAsync();
        Assert.Equal(1, meDriveCalls);
        Assert.Equal(["shared-1", "shared-2"], shared.Select(d => d.Id ?? string.Empty).ToArray());

        // Switching to a different signed-in user invalidates the cached drive ID.
        auth.CurrentUserId = "user-b";
        DriveItem? rootB = await helper.GetUserRootDriveAsync();
        Assert.NotNull(rootB);
        Assert.Equal("root-b", rootB.Id);
        Assert.Equal("drive-b", rootB.ParentReference?.DriveId);
        Assert.Equal(2, meDriveCalls);
    }

    [Fact]
    public async Task GetOneDriveOwnerPhotoAsync_ReturnsStreamOn200_AndNullOn404()
    {
        bool returnPhoto = true;
        byte[] expectedBytes = [0x89, 0x50, 0x4E, 0x47];

        StubHttpMessageHandler handler = new(_ =>
        {
            if (returnPhoto)
            {
                HttpResponseMessage response = new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(expectedBytes)
                };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return response;
            }

            return JsonResponse(
                """{"error":{"code":"ImageNotFound","message":"Photo not found"}}""",
                HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper helper = new(new FakeAuthService("user-1"), httpClient);

        await using (Stream? photo = await helper.GetOneDriveOwnerPhotoAsync())
        {
            Assert.NotNull(photo);
            using MemoryStream ms = new();
            await photo.CopyToAsync(ms);
            Assert.Equal(expectedBytes, ms.ToArray());
        }

        returnPhoto = false;
        Stream? missingPhoto = await helper.GetOneDriveOwnerPhotoAsync();
        Assert.Null(missingPhoto);
    }

    [Fact]
    public async Task GetItemInformationAsync_DeserializesDownloadUrl_ForVideoPlayback()
    {
        const string expectedDownloadUrl = "https://public.dm.files.1drv.com/y4m-example/episode.mkv";
        StubHttpMessageHandler handler = new(request =>
        {
            if (request.RequestUri?.AbsoluteUri == "https://graph.microsoft.com/v1.0/drives/drive-1/items/ep1")
            {
                return JsonResponse($$"""
                    {
                      "id": "ep1",
                      "name": "episode.mkv",
                      "@microsoft.graph.downloadUrl": "{{expectedDownloadUrl}}"
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient httpClient = new(handler);
        using GraphHelper graphHelper = new(new FakeAuthService("user-1"), httpClient);

        MediaSessionState sessionState = new();
        CachedDriveItem ep1 = new() { ItemId = "ep1", Name = "episode.mkv", IsFolder = false };
        sessionState.SetCurrentFolderItems([ep1]);

        RecordingPlaybackService playback = new();
        using VideoPlayerPageViewModel vm = new(
            playback,
            graphHelper,
            new StubSettingsService(),
            sessionState,
            new StubNavigationService(),
            new ImmediateDispatcher());

        vm.Activate(new MediaWrapper(ep1, "drive-1"));
        await vm.InitializePlaybackAsync(null);

        Assert.Equal(expectedDownloadUrl, playback.LastPlayedUri?.ToString());
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
        => new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class FakeAuthService(string? userId, string accessToken = "fake-token") : IGraphAuthService
    {
        private readonly object _lock = new();
        private long _sessionId = 1;
        private string? _userId = userId;
        private string _accessToken = accessToken;

        public long CurrentSessionId
        {
            get
            {
                lock (_lock)
                {
                    return _sessionId;
                }
            }
        }

        public string? CurrentUserId
        {
            get
            {
                lock (_lock)
                {
                    return _userId;
                }
            }
            set
            {
                lock (_lock)
                {
                    _userId = value;
                    _sessionId++;
                }
            }
        }

        public void SignIn(string newUserId, string newAccessToken)
        {
            lock (_lock)
            {
                _userId = newUserId;
                _accessToken = newAccessToken;
                _sessionId++;
            }
        }

        public Task InitializeAsync() => Task.CompletedTask;
        public Task<bool> IsLoggedInAsync() => Task.FromResult(true);

        public Task<string?> GetAccessTokenAsync()
        {
            lock (_lock)
            {
                return Task.FromResult<string?>(_accessToken);
            }
        }

        public Task<AuthTokenResult?> GetAccessTokenWithSessionAsync()
        {
            lock (_lock)
            {
                return Task.FromResult<AuthTokenResult?>(new AuthTokenResult(_accessToken, _userId, _sessionId));
            }
        }

        public Task<string?> AcquireTokenInteractiveAsync() => GetAccessTokenAsync();

        public Task<string?> GetCurrentUserIdAsync()
        {
            lock (_lock)
            {
                return Task.FromResult(_userId);
            }
        }

        public Task SignOutAsync()
        {
            lock (_lock)
            {
                _userId = null;
                _accessToken = string.Empty;
                _sessionId++;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action action) => action();
        public Task EnqueueAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction) => asyncAction();
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public int MediaVolume { get; set; } = 100;
        public bool ShowDefaultSubtitles { get; set; } = true;
        public void Flush() { }
    }

    private sealed class StubNavigationService : INavigationService
    {
        public bool CanGoBack => false;
        public bool GoBack() => false;
        public bool Navigate(AppPage page, object? parameter = null) => true;
    }

    private sealed class RecordingPlaybackService : IMediaPlaybackService
    {
        public bool IsInitialized { get; private set; }
        public bool IsPlaying { get; private set; }
        public long Length => 0;
        public long Time { get; set; }
        public int Volume { get; set; }
        public Uri? LastPlayedUri { get; private set; }

        public event EventHandler? Playing { add { } remove { } }
        public event EventHandler? Paused { add { } remove { } }
        public event EventHandler? TimeChanged { add { } remove { } }
        public event EventHandler? MediaChanged { add { } remove { } }
        public event EventHandler? VolumeChanged { add { } remove { } }

        public void Initialize(string[]? platformOptions = null) => IsInitialized = true;
        public void Play(Uri mediaUri, long startTimeMs = 0)
        {
            LastPlayedUri = mediaUri;
            IsPlaying = true;
        }
        public void SetPause(bool pause) => IsPlaying = !pause;
        public void Stop() => IsPlaying = false;
        public IReadOnlyList<MediaTrack> GetEmbeddedSubtitleTracks() => Array.Empty<MediaTrack>();
        public MediaTrack? GetPreferredSubtitleTrack() => null;
        public void SetSubtitleTrack(int trackId) { }
        public IReadOnlyList<MediaTrack> GetEmbeddedAudioTracks() => Array.Empty<MediaTrack>();
        public MediaTrack? GetPreferredAudioTrack() => null;
        public void SetAudioTrack(int trackId) { }
        public void Dispose() => IsInitialized = false;
    }
}
