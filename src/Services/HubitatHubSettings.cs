using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HubitatVS
{
    public class HubitatHubSettings : BaseOptionModel<HubitatHubSettings>, IRatingConfig
    {
        private static readonly object CacheLock = new object();
        private static List<HubitatHubConfig>? CachedHubs;
        private static DateTimeOffset CachedAt;
        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(2);
        private readonly Func<HubitatHubConfig, string> _readPassword;
        private readonly Action<HubitatHubConfig, string> _savePassword;
        private readonly Action<HubitatHubConfig> _deletePassword;

        public HubitatHubSettings()
            : this(HubitatCredentialStore.ReadPassword, HubitatCredentialStore.SavePassword, HubitatCredentialStore.DeletePassword)
        {
        }

        internal HubitatHubSettings(
            Func<HubitatHubConfig, string> readPassword,
            Action<HubitatHubConfig, string> savePassword,
            Action<HubitatHubConfig> deletePassword)
        {
            _readPassword = readPassword ?? throw new ArgumentNullException(nameof(readPassword));
            _savePassword = savePassword ?? throw new ArgumentNullException(nameof(savePassword));
            _deletePassword = deletePassword ?? throw new ArgumentNullException(nameof(deletePassword));
        }

        [Browsable(false)]
        public string HubsJson { get; set; } = "[]";

        [Browsable(false)]
        public int RatingRequests { get; set; }

        [Browsable(false)]
        public bool PublishOnSaveEnabled { get; set; }

        public List<HubitatHubConfig> GetHubs()
        {
            try
            {
                var hubs = JsonConvert.DeserializeObject<List<HubitatHubConfig>>(HubsJson)
                    ?? new List<HubitatHubConfig>();

                foreach (var hub in hubs)
                    hub.Password = _readPassword(hub);

                return hubs;
            }
            catch (Exception ex)
            {
                ex.Log();
                return new List<HubitatHubConfig>();
            }
        }

        public void SetHubs(List<HubitatHubConfig> hubs)
        {
            var previousHubs = GetStoredHubsFromJson();

            foreach (var hub in hubs)
            {
                if (string.IsNullOrWhiteSpace(hub.Password))
                    _deletePassword(hub);
                else
                    _savePassword(hub, hub.Password);
            }

            foreach (var previousHub in previousHubs)
            {
                if (!hubs.Any(current => IsSameHub(previousHub, current)))
                    _deletePassword(previousHub);
            }

            HubsJson = JsonConvert.SerializeObject(hubs);
            InvalidateCache();
        }

        internal bool MigrateLegacyPasswords()
        {
            var entries = JArray.Parse(HubsJson);
            var legacyProperties = entries.OfType<JObject>()
                .SelectMany(entry => entry.Properties())
                .Where(property => string.Equals(property.Name, "Password", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (legacyProperties.Count == 0)
                return false;

            foreach (var property in legacyProperties)
            {
                var hub = property.Parent!.ToObject<HubitatHubConfig>()
                    ?? throw new JsonSerializationException("Invalid hub configuration.");
                var storedPassword = _readPassword(hub);
                var legacyPassword = property.Value.Type == JTokenType.Null ? null : property.Value.Value<string>();
                if (string.IsNullOrEmpty(storedPassword) && !string.IsNullOrEmpty(legacyPassword))
                    _savePassword(hub, legacyPassword);
            }

            foreach (var property in legacyProperties)
                property.Remove();

            HubsJson = entries.ToString(Formatting.None);
            InvalidateCache();
            return true;
        }

        internal void SaveHub(HubitatHubConfig editedHub, HubitatHubConfig? originalHub)
        {
            var hubs = JsonConvert.DeserializeObject<List<HubitatHubConfig>>(HubsJson)
                ?? new List<HubitatHubConfig>();
            foreach (var hub in hubs)
                hub.Password = _readPassword(hub);

            var existing = originalHub == null ? null : hubs.FirstOrDefault(h => IsSameHub(h, originalHub));
            if (originalHub != null && existing == null)
                throw new InvalidOperationException("The selected hub was changed or removed. Select it again before saving.");
            if (hubs.Any(h => !ReferenceEquals(h, existing) && string.Equals(h.Name, editedHub.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"A hub named '{editedHub.Name}' already exists. Select it to edit its connection.");

            if (existing == null)
                hubs.Add(editedHub);
            else
                hubs[hubs.IndexOf(existing)] = editedHub;

            SetHubs(hubs);
        }

        public static async System.Threading.Tasks.Task<List<HubitatHubConfig>> GetHubsCachedAsync(bool forceRefresh = false)
        {
            var now = DateTimeOffset.UtcNow;
            lock (CacheLock)
            {
                if (!forceRefresh && CachedHubs != null && now - CachedAt <= CacheTtl)
                    return CloneHubs(CachedHubs);
            }

            var settings = await GetLiveInstanceAsync();
            var hubs = settings.GetHubs();

            lock (CacheLock)
            {
                CachedHubs = CloneHubs(hubs);
                CachedAt = DateTimeOffset.UtcNow;
                return CloneHubs(CachedHubs);
            }
        }

        public static void InvalidateCache()
        {
            lock (CacheLock)
            {
                CachedHubs = null;
                CachedAt = default;
            }
        }

        private static List<HubitatHubConfig> CloneHubs(IEnumerable<HubitatHubConfig> hubs)
            => hubs.Select(h => new HubitatHubConfig
            {
                Name = h.Name,
                Host = h.Host,
                Username = h.Username,
                Password = h.Password
            }).ToList();

        private List<HubitatHubConfig> GetStoredHubsFromJson()
        {
            try
            {
                return JsonConvert.DeserializeObject<List<HubitatHubConfig>>(HubsJson)
                    ?? new List<HubitatHubConfig>();
            }
            catch (Exception ex)
            {
                ex.Log();
                return new List<HubitatHubConfig>();
            }
        }

        private static bool IsSameHub(HubitatHubConfig left, HubitatHubConfig right)
            => string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase);
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class HubitatHubSettingsDialogPage : BaseOptionPage<HubitatHubSettings> { }
}
