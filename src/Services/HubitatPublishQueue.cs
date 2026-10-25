using System.Collections.Generic;

namespace HubitatVS
{
    internal sealed class HubitatPublishQueue
    {
        private readonly Func<string, Task> _publishAsync;
        private readonly object _sync = new();
        private readonly Dictionary<string, PendingPublish> _pending = new(StringComparer.OrdinalIgnoreCase);

        public HubitatPublishQueue(Func<string, Task> publishAsync)
        {
            _publishAsync = publishAsync ?? throw new ArgumentNullException(nameof(publishAsync));
        }

        public Task PublishAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("A file path is required.", nameof(filePath));

            filePath = System.IO.Path.GetFullPath(filePath.Trim());
            PendingPublish publish;
            lock (_sync)
            {
                if (_pending.TryGetValue(filePath, out publish))
                {
                    publish.Queued = true;
                    return publish.Completion.Task;
                }

                publish = new PendingPublish();
                _pending.Add(filePath, publish);
            }

            _ = RunAsync(filePath, publish);
            return publish.Completion.Task;
        }

        private async Task RunAsync(string filePath, PendingPublish publish)
        {
            try
            {
                while (true)
                {
                    await _publishAsync(filePath);
                    lock (_sync)
                    {
                        if (!publish.Queued)
                        {
                            _pending.Remove(filePath);
                            publish.Completion.SetResult(true);
                            return;
                        }

                        publish.Queued = false;
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    _pending.Remove(filePath);
                    publish.Completion.SetException(ex);
                }
            }
        }

        private sealed class PendingPublish
        {
            public bool Queued;
            public System.Threading.Tasks.TaskCompletionSource<bool> Completion { get; } =
                new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
