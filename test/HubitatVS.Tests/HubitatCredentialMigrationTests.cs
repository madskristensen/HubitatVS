using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HubitatVS.Tests
{
    [TestClass]
    public class HubitatCredentialMigrationTests
    {
        [TestMethod]
        public void MigrateLegacyPasswords_MovesLegacyPasswordToVault()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            settings.HubsJson = "[{\"Name\":\"Main\",\"Host\":\"hub.local\",\"Password\":\"legacy\"}]";
            Assert.IsTrue(settings.MigrateLegacyPasswords());
            Assert.AreEqual("legacy", vault.Passwords["Main|hub.local"]);
            Assert.IsFalse(settings.HubsJson.Contains("Password"), "Legacy passwords must not remain in settings JSON.");
            Assert.AreEqual("legacy", settings.GetHubs()[0].Password);
            Assert.IsFalse(settings.MigrateLegacyPasswords());
            Assert.AreEqual(0, vault.Deletes);
        }

        [TestMethod]
        public void MigrateLegacyPasswords_PreservesExistingVaultPasswordsForAllHubs()
        {
            var vault = new MemoryCredentials();
            vault.Passwords["Main|hub.local"] = "current";
            vault.Passwords["Backup|backup.local"] = "backup";
            var settings = vault.CreateSettings();
            settings.HubsJson = "[{\"Name\":\"Main\",\"Host\":\"hub.local\",\"password\":\"obsolete\"},{\"Name\":\"Backup\",\"Host\":\"backup.local\"}]";
            Assert.IsTrue(settings.MigrateLegacyPasswords());
            Assert.AreEqual("current", vault.Passwords["Main|hub.local"]);
            Assert.AreEqual("backup", vault.Passwords["Backup|backup.local"]);
            Assert.AreEqual(0, vault.Deletes);
            Assert.AreEqual(0, vault.Writes);
            Assert.IsFalse(settings.HubsJson.Contains("password"), "Legacy password fields must be removed regardless of casing.");
        }

        [TestMethod]
        public void MigrateLegacyPasswords_WriteFailureKeepsLegacyJsonRecoverable()
        {
            const string json = "[{\"Name\":\"Main\",\"Host\":\"hub.local\",\"Password\":\"legacy\"}]";
            var settings = new HubitatHubSettings(_ => string.Empty,
                (_, __) => throw new InvalidOperationException("vault unavailable"),
                _ => Assert.Fail("Migration must not delete credentials.")) { HubsJson = json };
            Assert.ThrowsException<InvalidOperationException>(() => settings.MigrateLegacyPasswords());
            Assert.AreEqual(json, settings.HubsJson);
        }

        [TestMethod]
        public void SaveHub_RenameUpdatesOriginalAndMigratesCredentials()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            var original = new HubitatHubConfig { Name = "Main", Host = "hub.local", Password = "secret" };
            settings.SetHubs(new List<HubitatHubConfig> { original });
            settings.SaveHub(new HubitatHubConfig { Name = "Renamed", Host = "new.local", Password = "secret" }, original);
            var hubs = settings.GetHubs();
            Assert.AreEqual(1, hubs.Count);
            Assert.AreEqual("Renamed", hubs[0].Name);
            Assert.AreEqual("new.local", hubs[0].Host);
            Assert.AreEqual("secret", vault.Passwords["Renamed|new.local"]);
            Assert.IsFalse(vault.Passwords.ContainsKey("Main|hub.local"));
        }

        [TestMethod]
        public void SaveHub_DuplicateNameDoesNotOverwriteAnotherHub()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            var original = new HubitatHubConfig { Name = "Main", Host = "hub.local", Password = "main" };
            settings.SetHubs(new List<HubitatHubConfig>
            {
                original,
                new HubitatHubConfig { Name = "Backup", Host = "backup.local", Password = "backup" }
            });
            var json = settings.HubsJson;
            Assert.ThrowsException<InvalidOperationException>(() => settings.SaveHub(
                new HubitatHubConfig { Name = "BACKUP", Host = "hub.local" }, original));
            Assert.AreEqual(json, settings.HubsJson);
            Assert.AreEqual("backup", vault.Passwords["Backup|backup.local"]);
        }

        [TestMethod]
        public void SaveHub_FailedRenamePreservesOriginalCredentialsAndSettings()
        {
            var settings = new HubitatHubSettings(_ => "secret",
                (_, __) => throw new InvalidOperationException("write failed"),
                _ => Assert.Fail("Old credentials must survive a failed write."));
            var original = new HubitatHubConfig { Name = "Main", Host = "hub.local" };
            settings.HubsJson = JsonConvert.SerializeObject(new[] { original });
            var json = settings.HubsJson;
            Assert.ThrowsException<InvalidOperationException>(() => settings.SaveHub(
                new HubitatHubConfig { Name = "New", Host = "hub.local", Password = "secret" }, original));
            Assert.AreEqual(json, settings.HubsJson);
        }

        [TestMethod]
        public void MigrateLegacyPasswords_EmptyLegacyPasswordDoesNotDeleteVaultEntries()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            settings.HubsJson = "[{\"Name\":\"Main\",\"Host\":\"hub.local\",\"Password\":null}]";
            Assert.IsTrue(settings.MigrateLegacyPasswords());
            Assert.AreEqual(0, vault.Writes);
            Assert.AreEqual(0, vault.Deletes);
            Assert.AreEqual(1, settings.GetHubs().Count);
        }

        [TestMethod]
        public void SaveHub_RemovedOriginalIsNotRecreated()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            Assert.ThrowsException<InvalidOperationException>(() => settings.SaveHub(
                new HubitatHubConfig { Name = "Renamed", Host = "hub.local" },
                new HubitatHubConfig { Name = "Removed", Host = "hub.local" }));
            Assert.AreEqual("[]", settings.HubsJson);
            Assert.AreEqual(0, vault.Writes);
            Assert.AreEqual(0, vault.Deletes);
        }

        [TestMethod]
        public void SaveHub_InvalidStoredSettingsAreNotOverwritten()
        {
            var vault = new MemoryCredentials();
            var settings = vault.CreateSettings();
            settings.HubsJson = "{invalid";
            Assert.ThrowsException<JsonReaderException>(() => settings.SaveHub(
                new HubitatHubConfig { Name = "Main", Host = "hub.local" }, null));
            Assert.AreEqual("{invalid", settings.HubsJson);
            Assert.AreEqual(0, vault.Writes);
            Assert.AreEqual(0, vault.Deletes);
        }

        private sealed class MemoryCredentials
        {
            public Dictionary<string, string> Passwords { get; } = new(StringComparer.OrdinalIgnoreCase);
            public int Writes { get; private set; }
            public int Deletes { get; private set; }

            public HubitatHubSettings CreateSettings() => new(
                hub => Passwords.TryGetValue(Key(hub), out var password) ? password : string.Empty,
                (hub, password) => { Passwords[Key(hub)] = password; Writes++; },
                hub => { Passwords.Remove(Key(hub)); Deletes++; });

            private static string Key(HubitatHubConfig hub) => hub.Name + "|" + hub.Host;
        }
    }
}
