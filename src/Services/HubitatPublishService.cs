using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.Shell.Interop;

namespace HubitatVS
{
    internal static class HubitatPublishService
    {
        private static RatingPrompt _ratingPrompt = new("MadsKristensen.HubitatVS", Vsix.Name, HubitatHubSettings.Instance, 2);
        private static readonly HubitatPublishQueue PublishQueue = new(PublishFileCoreAsync);

        /// <summary>Selects a hub (prompting if multiple) then publishes a single file.</summary>
        public static Task PublishFileAsync(string filePath) => PublishQueue.PublishAsync(filePath);

        private static async Task PublishFileCoreAsync(string filePath)
        {
            var pane = await HubitatOutput.GetPaneAsync();
            await ActivatePaneAsync(pane);

            await VS.StatusBar.ShowMessageAsync("Publishing to Hubitat…");

            var hubs = await HubitatHubSettings.GetHubsCachedAsync();

            if (hubs.Count == 0)
            {
                await VS.MessageBox.ShowErrorAsync(
                    "Hubitat",
                    "No Hubitat connections configured. Open Hubitat Connections from the Tools menu to add one.");
                await HubitatConnectionsToolWindow.ShowAsync();
                return;
            }

            var hub = await HubitatHubSelectionService.SelectHubAsync(hubs);
            if (hub == null)
                return;

            await PublishFilesAsync(new[] { filePath }, hub);
        }

        public static Task PublishFileIfNotInProgressAsync(string filePath) => PublishFileAsync(filePath);

        public static async Task PublishFilesAsync(IList<string> filePaths, HubitatHubConfig hub)
        {
            var pane = await HubitatOutput.GetPaneAsync();
            await ActivatePaneAsync(pane);

            await VS.StatusBar.ShowMessageAsync($"Publishing to Hubitat ({hub.Name})…");

            var timestamp = DateTime.Now.ToString("HH:mm:ss");
            await WriteToPaneAsync(
                pane,
                $"[{timestamp}] Publishing {filePaths.Count} file(s) to {hub.Name} ({hub.Host})\r\n");

            var ct = CancellationToken.None;
            int successCount = 0;
            int failCount = 0;
            int cancelledCount = 0;

            using IHubitatHubClient client = new HubitatHubClient(hub);

            for (int i = 0; i < filePaths.Count; i++)
            {
                var filePath = filePaths[i];
                var fileName = Path.GetFileName(filePath);

                await VS.StatusBar.ShowProgressAsync($"Publishing {fileName}…", i + 1, filePaths.Count);

                string source;
                try
                {
                    source = await Task.Run(() => File.ReadAllText(filePath), ct);
                }
                catch (Exception ex)
                {
                    await ex.LogAsync();
                    await WriteToPaneAsync(pane, $"  ✗ {fileName}: Could not read file — {ex.Message}\r\n");
                    failCount++;
                    continue;
                }

                var candidate = HubitatGroovyAnalyzer.AnalyzeSource(source, filePath);

                HubitatPublishResult result;
                try
                {
                    var workflowResult = await HubitatPublishWorkflow.PublishAsync(
                        candidate,
                        source,
                        client,
                        SelectPublishTargetAsync,
                        ct);

                    if (workflowResult.Cancelled)
                    {
                        cancelledCount++;
                        await WriteToPaneAsync(pane, $"  ⊘ {fileName}: Cancelled by user\r\n");
                        continue;
                    }

                    result = workflowResult.Result!;
                }
                catch (Exception ex)
                {
                    await ex.LogAsync();
                    result = new HubitatPublishResult
                    {
                        Success = false,
                        Message = $"[{ex.GetType().Name}] {ex.Message}",
                        Details = BuildExceptionDetails(ex)
                    };
                }

                var icon = result.Success ? "✓" : "✗";
                var versionSuffix = result.Success && result.PublishedVersion.HasValue
                    ? $" (version {result.PublishedVersion.Value})"
                    : string.Empty;
                await WriteToPaneAsync(pane, $"  {icon} {fileName}: {result.Message}{versionSuffix}\r\n");
                if (!result.Success && !string.IsNullOrWhiteSpace(result.Details))
                {
                    await WriteToPaneAsync(pane, $"    {result.Details.Replace("\r\n", "\r\n    ")}\r\n");
                }

                if (result.Success) successCount++; else failCount++;
            }

            var batch = new HubitatPublishBatchResult(hub.Name, successCount, failCount, cancelledCount);
            await WriteToPaneAsync(pane, $"Done: {batch.Succeeded} succeeded, {batch.Failed} failed, {batch.Cancelled} cancelled.\r\n\r\n");
            await VS.StatusBar.ShowMessageAsync(batch.StatusMessage);

            if (successCount > 0)
            {
                HubitatConnectionTracker.NotifyHubDataChanged();
            }

            if (batch.ShouldRequestRating)
            {
                _ratingPrompt.RegisterSuccessfulUsage();
            }
        }

        private static async System.Threading.Tasks.Task<HubitatPublishTargetSelection> SelectPublishTargetAsync(
            string displayName,
            string namespaceName,
            IReadOnlyList<HubitatCodeEntry> namespaceMatches)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var dialog = new HubitatCodePickerDialog(displayName, namespaceName, namespaceMatches);
            if (dialog.ShowModal() != true)
            {
                return new HubitatPublishTargetSelection(cancelled: true, targetId: null);
            }

            var targetId = dialog.IsCreateNew ? (int?)null : dialog.SelectedEntry.Id;
            return new HubitatPublishTargetSelection(cancelled: false, targetId: targetId);
        }

        private static async Task ActivatePaneAsync(IVsOutputWindowPane? pane)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            pane?.Activate();
        }

        private static async Task WriteToPaneAsync(IVsOutputWindowPane? pane, string message)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            pane?.OutputStringThreadSafe(message);
        }

        private static string BuildExceptionDetails(Exception ex)
        {
            var parts = new List<string>();
            var current = ex.InnerException;
            while (current != null)
            {
                parts.Add($"Inner: [{current.GetType().Name}] {current.Message}");
                current = current.InnerException;
            }

            return parts.Count == 0 ? string.Empty : string.Join("\r\n", parts);
        }

    }
}
