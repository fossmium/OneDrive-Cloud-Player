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

    [Fact]
    public async Task GetAccessTokenWithSessionAsync_BindsAccountAndSession_AndDiscardsSilentTokenAcrossSignOut()
    {
        TaskCompletionSource<AuthenticationResult> silentGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool interactiveCalled = false;

        GraphAuthHelper helper = new(
            uiDispatcher: null,
            initializeCore: () => Task.CompletedTask,
            acquireTokenSilentCore: () => silentGate.Task,
            acquireTokenInteractiveCore: () =>
            {
                interactiveCalled = true;
                return Task.FromResult(CreateAuthResult("interactive-user-b", "user-b"));
            });

        // Start a silent acquisition for user A, then sign out while it is in flight.
        Task<AuthTokenResult?> staleSilentTask = helper.GetAccessTokenWithSessionAsync();
        long sessionBeforeSignOut = helper.CurrentSessionId;

        await helper.SignOutAsync();
        Assert.NotEqual(sessionBeforeSignOut, helper.CurrentSessionId);

        silentGate.SetResult(CreateAuthResult("stale-token-a", "user-a"));
        Assert.Null(await staleSilentTask);
        Assert.False(interactiveCalled);

        // A silent MsalUiRequiredException after a concurrent sign-out must also not trigger interactive login.
        TaskCompletionSource<AuthenticationResult> uiRequiredGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GraphAuthHelper uiRequiredHelper = new(
            uiDispatcher: null,
            initializeCore: () => Task.CompletedTask,
            acquireTokenSilentCore: () => uiRequiredGate.Task,
            acquireTokenInteractiveCore: () =>
            {
                interactiveCalled = true;
                return Task.FromResult(CreateAuthResult("unexpected", "user-b"));
            });

        Task<AuthTokenResult?> staleUiRequiredTask = uiRequiredHelper.GetAccessTokenWithSessionAsync();
        await uiRequiredHelper.SignOutAsync();
        uiRequiredGate.SetException(new MsalUiRequiredException("interaction_required", "UI required"));
        Assert.Null(await staleUiRequiredTask);
        Assert.False(interactiveCalled);

        // Interactive sign-in starts a new session and binds token + account user ID atomically.
        string? interactiveToken = await helper.AcquireTokenInteractiveAsync();
        Assert.Equal("interactive-user-b", interactiveToken);
        long userBSession = helper.CurrentSessionId;

        GraphAuthHelper silentHelper = new(
            uiDispatcher: null,
            initializeCore: () => Task.CompletedTask,
            acquireTokenSilentCore: () => Task.FromResult(CreateAuthResult("silent-token-b", "user-b")),
            acquireTokenInteractiveCore: () => throw new NotImplementedException());

        AuthTokenResult? bound = await silentHelper.GetAccessTokenWithSessionAsync();
        Assert.NotNull(bound);
        Assert.Equal("silent-token-b", bound.AccessToken);
        Assert.Equal("user-b", bound.UserId);
        Assert.True(userBSession > sessionBeforeSignOut);
    }

    private static AuthenticationResult CreateAuthResult(string accessToken, string? userId = null)
        => new(
            accessToken: accessToken,
            isExtendedLifeTimeToken: false,
            uniqueId: null,
            expiresOn: DateTimeOffset.UtcNow.AddHours(1),
            extendedExpiresOn: DateTimeOffset.UtcNow.AddHours(2),
            tenantId: null,
            account: userId is null ? null : new FakeAccount(userId),
            idToken: null,
            scopes: ["user.read"],
            correlationId: Guid.NewGuid());

    private sealed class FakeAccount(string userId) : IAccount
    {
        public string Username => $"{userId}@example.invalid";
        public string Environment => "login.microsoftonline.com";
        public AccountId HomeAccountId { get; } = new($"{userId}.tenant", userId, "tenant");
    }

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
