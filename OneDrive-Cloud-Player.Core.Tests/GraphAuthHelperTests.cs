using Microsoft.Identity.Client;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.Tests;

public class GraphAuthHelperTests
{
    [Fact]
    public async Task GetAccessTokenAsync_DispatchesInteractiveFallbackToUiDispatcher()
    {
        RecordingUiDispatcher dispatcher = new();
        bool interactiveRanViaDispatcher = false;

        GraphAuthHelper helper = new(
            uiDispatcher: dispatcher,
            initializeCore: () => Task.CompletedTask,
            acquireTokenSilentCore: () => Task.FromException<AuthenticationResult>(new MsalUiRequiredException("interaction_required", "UI required")),
            acquireTokenInteractiveCore: () =>
            {
                interactiveRanViaDispatcher = dispatcher.IsInsideDispatch;
                return Task.FromResult(CreateAuthResult("interactive-token-1"));
            });

        string? token = await Task.Run(() => helper.GetAccessTokenAsync());

        Assert.Equal("interactive-token-1", token);
        Assert.Equal(1, dispatcher.AsyncDispatchCount);
        Assert.True(interactiveRanViaDispatcher);
    }

    [Fact]
    public async Task AcquireTokenInteractiveAsync_AfterColdAsyncInit_DispatchesToUiDispatcher()
    {
        RecordingUiDispatcher dispatcher = new();
        bool interactiveRanViaDispatcher = false;

        GraphAuthHelper helper = new(
            uiDispatcher: dispatcher,
            initializeCore: async () => await Task.Delay(10).ConfigureAwait(false),
            acquireTokenSilentCore: () => throw new NotImplementedException(),
            acquireTokenInteractiveCore: () =>
            {
                interactiveRanViaDispatcher = dispatcher.IsInsideDispatch;
                return Task.FromResult(CreateAuthResult("interactive-token-2"));
            });

        string? token = await helper.AcquireTokenInteractiveAsync();

        Assert.Equal("interactive-token-2", token);
        Assert.Equal(1, dispatcher.AsyncDispatchCount);
        Assert.True(interactiveRanViaDispatcher);
    }

    [Fact]
    public async Task InteractiveAuth_ReturnsNullWhenDispatcherIsCanceled()
    {
        RecordingUiDispatcher dispatcher = new() { CancelAll = true };

        GraphAuthHelper helper = new(
            uiDispatcher: dispatcher,
            initializeCore: () => Task.CompletedTask,
            acquireTokenSilentCore: () => Task.FromException<AuthenticationResult>(new MsalUiRequiredException("interaction_required", "UI required")),
            acquireTokenInteractiveCore: () => Task.FromResult(CreateAuthResult("unused")));

        Assert.Null(await helper.GetAccessTokenAsync());
        Assert.Null(await helper.AcquireTokenInteractiveAsync());
    }

    private static AuthenticationResult CreateAuthResult(string accessToken)
        => new(
            accessToken: accessToken,
            isExtendedLifeTimeToken: false,
            uniqueId: null,
            expiresOn: DateTimeOffset.UtcNow.AddHours(1),
            extendedExpiresOn: DateTimeOffset.UtcNow.AddHours(2),
            tenantId: null,
            account: null,
            idToken: null,
            scopes: ["user.read"],
            correlationId: Guid.NewGuid());

    private sealed class RecordingUiDispatcher : IUiDispatcher
    {
        private readonly AsyncLocal<bool> _inDispatch = new();

        public bool CancelAll { get; set; }
        public int AsyncDispatchCount { get; private set; }
        public bool IsInsideDispatch => _inDispatch.Value;

        public void Enqueue(Action action) => action();
        public Task EnqueueAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public async Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction)
        {
            AsyncDispatchCount++;
            if (CancelAll)
            {
                throw new TaskCanceledException();
            }

            _inDispatch.Value = true;
            try
            {
                return await asyncAction();
            }
            finally
            {
                _inDispatch.Value = false;
            }
        }
    }
}
