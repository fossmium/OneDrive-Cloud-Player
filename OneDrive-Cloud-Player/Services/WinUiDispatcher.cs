using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Services
{
    public sealed class WinUiDispatcher : IUiDispatcher
    {
        private readonly DispatcherQueue _dispatcherQueue;

        public WinUiDispatcher(DispatcherQueue dispatcherQueue)
        {
            _dispatcherQueue = dispatcherQueue;
        }

        public void Enqueue(Action action)
        {
            if (_dispatcherQueue.HasThreadAccess)
            {
                action();
                return;
            }

            _dispatcherQueue.TryEnqueue(() => action());
        }

        public Task EnqueueAsync(Action action)
        {
            if (_dispatcherQueue.HasThreadAccess)
            {
                action();
                return Task.CompletedTask;
            }

            TaskCompletionSource tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool queued = _dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            if (!queued)
            {
                tcs.TrySetCanceled();
            }

            return tcs.Task;
        }
    }
}
