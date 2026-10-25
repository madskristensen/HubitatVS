using System.Threading;
using Microsoft.VisualStudio.Threading;

namespace HubitatVS
{
    internal sealed class HubitatRefreshCoordinator : IDisposable
    {
        private readonly Func<int, CancellationToken, Task> _worker;
        private readonly Action<Exception> _onError;
        private readonly Lazy<ToolkitThreadHelper> _threadHelper = new(ToolkitThreadHelper.Create);

        private readonly object _sync = new();
        private readonly JoinableTaskFactory? _taskFactory;
        private CancellationTokenSource? _cts;
        private JoinableTask? _refreshTask;
        private System.Threading.Tasks.TaskCompletionSource<bool> _idle = CreateCompletion();
        private int _version;
        private bool _running;
        private bool _queued;
        private bool _disposed;

        public HubitatRefreshCoordinator(
            Func<int, CancellationToken, Task> worker,
            Action<Exception>? onError = null,
            JoinableTaskFactory? taskFactory = null)
        {
            _worker = worker ?? throw new ArgumentNullException(nameof(worker));
            _onError = onError ?? (ex => ex.Log());
            _taskFactory = taskFactory;
            _idle.SetResult(true);
        }

        private static System.Threading.Tasks.TaskCompletionSource<bool> CreateCompletion()
            => new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task WhenIdleAsync()
        {
            lock (_sync)
                return _idle.Task;
        }

        public int CurrentVersion => Volatile.Read(ref _version);

        public void RequestRefresh(bool cancelRunning = true)
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                if (_running)
                {
                    _queued = true;
                    if (cancelRunning)
                    {
                        Interlocked.Increment(ref _version);
                        _cts?.Cancel();
                    }
                    return;
                }

                var factory = _taskFactory ?? _threadHelper.Value.JoinableTaskFactory;
                _running = true;
                Interlocked.Increment(ref _version);
                _idle = CreateCompletion();
                _refreshTask = factory.RunAsync(RunAsync);
                _refreshTask.Task.Forget();
            }
        }

        public void Dispose()
        {
            JoinableTask? refreshTask;
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _queued = false;
                Interlocked.Increment(ref _version);
                _cts?.Cancel();
                refreshTask = _refreshTask;
            }

            refreshTask?.Join();
            if (_threadHelper.IsValueCreated)
                _threadHelper.Value.Dispose();
        }

        private async Task RunAsync()
        {
            while (true)
            {
                int refreshVersion;
                CancellationTokenSource cts;
                lock (_sync)
                {
                    if (_disposed)
                    {
                        _running = false;
                        _idle.TrySetResult(true);
                        return;
                    }

                    _queued = false;
                    refreshVersion = _version;
                    cts = _cts = new CancellationTokenSource();
                }

                var runAgain = false;
                try
                {
                    await _worker(refreshVersion, cts.Token);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    _onError(ex);
                }
                finally
                {
                    lock (_sync)
                    {
                        _cts = null;
                        cts.Dispose();
                        runAgain = !_disposed && _queued;
                        if (!runAgain)
                        {
                            _running = false;
                            _idle.TrySetResult(true);
                        }
                        else if (_version == refreshVersion)
                        {
                            Interlocked.Increment(ref _version);
                        }
                    }
                }

                if (!runAgain)
                    return;
            }
        }
    }
}
