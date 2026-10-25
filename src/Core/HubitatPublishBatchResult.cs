namespace HubitatVS
{
    internal sealed class HubitatPublishBatchResult
    {
        public HubitatPublishBatchResult(string hubName, int succeeded, int failed, int cancelled)
        {
            Succeeded = succeeded;
            Failed = failed;
            Cancelled = cancelled;
            var total = succeeded + failed + cancelled;
            StatusMessage = total == 1
                ? cancelled == 1 ? $"Publish to {hubName} cancelled"
                    : succeeded == 1 ? $"Published to {hubName}" : $"Publish to {hubName} failed"
                : $"Published to {hubName}: {succeeded} succeeded, {failed} failed, {cancelled} cancelled";
        }

        public int Succeeded { get; }
        public int Failed { get; }
        public int Cancelled { get; }
        public string StatusMessage { get; }
        public bool ShouldRequestRating => Succeeded > 0 && Failed == 0 && Cancelled == 0;
    }
}
