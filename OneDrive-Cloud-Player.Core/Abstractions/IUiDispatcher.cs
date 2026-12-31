namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IUiDispatcher
{
    void Enqueue(Action action);
    Task EnqueueAsync(Action action);
}
