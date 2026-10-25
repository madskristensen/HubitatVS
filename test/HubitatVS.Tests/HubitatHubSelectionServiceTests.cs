using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HubitatVS.Tests
{
    [TestClass]
    public class HubitatHubSelectionServiceTests
    {
        [TestInitialize]
        public void Initialize()
        {
            SetSessionHub(null);
        }

        [TestCleanup]
        public void Cleanup()
        {
            SetSessionHub(null);
        }

        [TestMethod]
        public async Task SelectHubAsync_NoHubs_ReturnsNullAsync()
        {
            var selected = await HubitatHubSelectionService.SelectHubAsync(new List<HubitatHubConfig>());
            Assert.IsNull(selected);
        }

        [TestMethod]
        public async Task SelectHubAsync_SingleHub_ReturnsThatHubAsync()
        {
            var hub = new HubitatHubConfig { Name = "Main", Host = "hub.local" };
            var selected = await HubitatHubSelectionService.SelectHubAsync(new List<HubitatHubConfig> { hub });

            Assert.AreSame(hub, selected);
        }

        [TestMethod]
        public async Task SelectHubAsync_WithSessionHubNameMatch_ReturnsListInstanceAsync()
        {
            var sessionHub = new HubitatHubConfig { Name = "Main", Host = "stale.local" };
            SetSessionHub(sessionHub);

            var listHub = new HubitatHubConfig { Name = "Main", Host = "live.local" };
            var selected = await HubitatHubSelectionService.SelectHubAsync(new List<HubitatHubConfig>
            {
                listHub,
                new HubitatHubConfig { Name = "Backup", Host = "backup.local" }
            });

            Assert.AreSame(listHub, selected);
        }

        [TestMethod]
        public async Task SelectHubAsync_RemovedRememberedHubPromptsForCurrentHubAsync()
        {
            SetSessionHub(new HubitatHubConfig { Name = "Deleted", Host = "deleted.local" });
            var hubs = new List<HubitatHubConfig>
            {
                new() { Name = "Main", Host = "main.local" },
                new() { Name = "Backup", Host = "backup.local" }
            };
            var prompts = 0;
            var selected = await HubitatHubSelectionService.SelectHubAsync(hubs, candidates =>
            {
                prompts++;
                Assert.AreSame(hubs, candidates);
                return Task.FromResult<HubitatHubConfig?>(hubs[1]);
            });
            Assert.AreSame(hubs[1], selected);
            Assert.AreEqual(1, prompts);
            Assert.IsNull(HubitatHubPickerDialog.SessionHub);
        }

        [TestMethod]
        public async Task SelectHubAsync_RemovedRememberedHubCanBeCancelledAsync()
        {
            SetSessionHub(new HubitatHubConfig { Name = "Deleted", Host = "deleted.local" });
            var selected = await HubitatHubSelectionService.SelectHubAsync(new List<HubitatHubConfig>
            {
                new() { Name = "Main" }, new() { Name = "Backup" }
            }, _ => Task.FromResult<HubitatHubConfig?>(null));
            Assert.IsNull(selected);
            Assert.IsNull(HubitatHubPickerDialog.SessionHub);
        }

        [TestMethod]
        public async Task SelectHubAsync_NoHubsClearsRemovedSessionHubAsync()
        {
            SetSessionHub(new HubitatHubConfig { Name = "Deleted" });
            Assert.IsNull(await HubitatHubSelectionService.SelectHubAsync(new List<HubitatHubConfig>()));
            Assert.IsNull(HubitatHubPickerDialog.SessionHub);
        }

        private static void SetSessionHub(HubitatHubConfig? hub)
        {
            var field = typeof(HubitatHubPickerDialog).GetField("<SessionHub>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)!;
            field.SetValue(null, hub);
        }
    }
}
