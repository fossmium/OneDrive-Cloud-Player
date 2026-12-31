namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IUiDispatcher
{
    void Enqueue(Action action);
    Task EnqueueAsync(Action action);
    Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction);
}
