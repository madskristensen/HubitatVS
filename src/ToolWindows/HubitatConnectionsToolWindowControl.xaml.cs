using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace HubitatVS
{
    public partial class HubitatConnectionsToolWindowControl : UserControl
    {
        private readonly JoinableTaskFactory _joinableTaskFactory;
        private static bool _testedThisSession;
        private bool _trackerSubscribed;
        private string _pendingHubPassword = string.Empty;

        public HubitatConnectionsToolWindowControl(JoinableTaskFactory joinableTaskFactory)
        {
            _joinableTaskFactory = joinableTaskFactory ?? throw new ArgumentNullException(nameof(joinableTaskFactory));
            InitializeComponent();
            DataContext = new HubitatConnectionsViewModel();
            Loaded += OnLoaded;
            Unloaded += (s, e) =>
            {
                if (_trackerSubscribed)
                {
                    HubitatConnectionTracker.HubStateChanged -= OnTrackerChanged;
                    _trackerSubscribed = false;
                }
            };
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
            => _joinableTaskFactory.RunAsync(OnLoadedAsync).FileAndForget("HubitatVS/Connections/Load");

        private async Task OnLoadedAsync()
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!_trackerSubscribed)
                {
                    HubitatConnectionTracker.HubStateChanged += OnTrackerChanged;
                    _trackerSubscribed = true;
                }

                await ScrubLegacyPasswordStorageAsync();
                await ViewModel.ReloadHubsAsync();
                if (!_testedThisSession)
                {
                    _testedThisSession = true;
                    await ViewModel.TestAllConnectionsAsync();
                }
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
            }
        }

        private HubitatConnectionsViewModel ViewModel => (HubitatConnectionsViewModel)DataContext;

        private void OnTrackerChanged(object sender, HubitatHubStateChangedEventArgs e)
        {
            _joinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (e?.HubName is string hubName && !e.IsGlobal)
                    {
                        await ViewModel.ApplyTrackerStatusForHubAsync(hubName);
                    }
                    else
                    {
                        await ViewModel.ApplyTrackerStatusesAsync();
                    }
                }
                catch (Exception ex)
                {
                    ex.Log();
                }
            }).FileAndForget("HubitatVS/Connections/TrackerChanged");
        }

        private void TestConnection_Click(object sender, RoutedEventArgs e)
            => _joinableTaskFactory.RunAsync(TestConnectionAsync).FileAndForget("HubitatVS/Connections/TestConnection");

        private async Task TestConnectionAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var hubVm = HubsGrid.SelectedItem as HubitatHubViewModel;
            if (hubVm == null)
            {
                await VS.StatusBar.ShowMessageAsync("Select a hub first.");
                return;
            }

            await VS.StatusBar.ShowMessageAsync($"Testing connection to {hubVm.Hub.Name}\u2026");
            try
            {
                bool ok = await ViewModel.TestConnectionAsync(hubVm);

                var msg = ok
                    ? $"\u2713 Connected to {hubVm.Hub.Name} ({hubVm.Hub.Host})"
                    : $"\u2717 Could not connect to {hubVm.Hub.Host}";
                await VS.StatusBar.ShowMessageAsync(msg);
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                hubVm.Status = ConnectionStatus.Disconnected;
                hubVm.StatusMessage = "Error";
                await VS.StatusBar.ShowMessageAsync($"\u2717 [{ex.GetType().Name}] {ex.Message}");
            }
        }

        private void NewHub_Click(object sender, RoutedEventArgs e)
        {
            HubsGrid.SelectedItem = null;
            ClearFormFields();
            HubNameBox.Focus();
        }

        private void DeleteHub_Click(object sender, RoutedEventArgs e)
            => _joinableTaskFactory.RunAsync(DeleteHubAsync).FileAndForget("HubitatVS/Connections/DeleteHub");

        private async Task DeleteHubAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                var hubVm = HubsGrid.SelectedItem as HubitatHubViewModel;
                if (hubVm == null)
                {
                    await VS.StatusBar.ShowMessageAsync("Select a hub first.");
                    return;
                }

                var hub = hubVm.Hub;
                var settings = await HubitatHubSettings.GetLiveInstanceAsync();
                var hubs = settings.GetHubs();
                hubs.RemoveAll(h =>
                    string.Equals(h.Name, hub.Name, StringComparison.Ordinal) &&
                    string.Equals(h.Host, hub.Host, StringComparison.Ordinal));
                settings.SetHubs(hubs);
                await settings.SaveAsync();
                HubitatHubSettings.InvalidateCache();
                HubitatHubClient.InvalidateSession(hub);
                HubitatHubClient.PruneTo(hubs);
                await ViewModel.ReloadHubsAsync();
                HubitatConnectionTracker.RemoveHub(hub.Name);
                ClearFormFields();
                await VS.StatusBar.ShowMessageAsync($"Hub '{hub.Name}' deleted.");
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.StatusBar.ShowMessageAsync($"\u2717 Delete failed: {ex.Message}");
            }
        }

        private void SaveHub_Click(object sender, RoutedEventArgs e)
            => _joinableTaskFactory.RunAsync(SaveHubAsync).FileAndForget("HubitatVS/Connections/SaveHub");

        private async Task SaveHubAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                var name = HubNameBox.Text.Trim();
                var host = HubHostBox.Text.Trim();

                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(host))
                {
                    await VS.StatusBar.ShowMessageAsync("Name and Host are required.");
                    return;
                }

                var settings = await HubitatHubSettings.GetLiveInstanceAsync();
                var hubs = settings.GetHubs();
                var existing = hubs.FirstOrDefault(h =>
                    string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                {
                    existing.Host = host;
                    existing.Username = HubUsernameBox.Text.Trim();
                    existing.Password = _pendingHubPassword;
                }
                else
                {
                    hubs.Add(new HubitatHubConfig
                    {
                        Name = name,
                        Host = host,
                        Username = HubUsernameBox.Text.Trim(),
                        Password = _pendingHubPassword
                    });
                }

                settings.SetHubs(hubs);
                await settings.SaveAsync();
                HubitatHubSettings.InvalidateCache();
                // Credentials may have changed; drop any cached login cookie so the
                // next request re-authenticates.
                var savedConfig = hubs.FirstOrDefault(h =>
                    string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
                if (savedConfig != null) HubitatHubClient.InvalidateSession(savedConfig);
                HubitatHubClient.PruneTo(hubs);
                await ViewModel.ReloadHubsAsync();

                var savedHubVm = ViewModel.Hubs.FirstOrDefault(h =>
                    string.Equals(h.Hub.Name, name, StringComparison.OrdinalIgnoreCase));
                if (savedHubVm != null)
                {
                    await VS.StatusBar.ShowMessageAsync($"Testing connection to {savedHubVm.Hub.Name}...");
                    bool ok = await ViewModel.TestConnectionAsync(savedHubVm);
                    await VS.StatusBar.ShowMessageAsync(ok
                        ? $"Connected to {savedHubVm.Hub.Name} ({savedHubVm.Hub.Host})"
                        : $"Could not connect to {savedHubVm.Hub.Host}");
                }
                else
                {
                    await VS.StatusBar.ShowMessageAsync($"Hub '{name}' saved.");
                }
            }
            catch (Exception ex)
            {
                await ex.LogAsync();
                await VS.StatusBar.ShowMessageAsync($"\u2717 Save failed: {ex.Message}");
            }
        }

        private async Task ScrubLegacyPasswordStorageAsync()
        {
            var settings = await HubitatHubSettings.GetLiveInstanceAsync();
            if (settings.HubsJson.IndexOf("\"Password\"", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            var hubs = settings.GetHubs();
            foreach (var hub in hubs)
                hub.Password = string.Empty;

            settings.SetHubs(hubs);
            await settings.SaveAsync();
            HubitatHubSettings.InvalidateCache();
        }

        private void ClearForm_Click(object sender, RoutedEventArgs e)
        {
            HubsGrid.SelectedItem = null;
            ClearFormFields();
        }

        private void HubPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
            => _pendingHubPassword = HubPasswordBox.Password;

        private void HubsGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            var hubVm = HubsGrid.SelectedItem as HubitatHubViewModel;
            if (hubVm == null) return;

            var hub = hubVm.Hub;
            HubNameBox.Text = hub.Name;
            HubHostBox.Text = hub.Host;
            HubUsernameBox.Text = hub.Username;
            HubPasswordBox.Password = hub.Password;
            _pendingHubPassword = hub.Password;
        }

        private void ClearFormFields()
        {
            HubNameBox.Text = string.Empty;
            HubHostBox.Text = string.Empty;
            HubUsernameBox.Text = string.Empty;
            HubPasswordBox.Password = string.Empty;
            _pendingHubPassword = string.Empty;
        }
    }
}
