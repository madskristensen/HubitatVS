using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HubitatVS.Tests
{
    [TestClass]
    public class HubitatPublishBatchResultTests
    {
        [TestMethod]
        public void CancelledPublish_IsNotFailureOrSuccessfulUsage()
        {
            var result = new HubitatPublishBatchResult("Main", 0, 0, 1);
            Assert.AreEqual("Publish to Main cancelled", result.StatusMessage);
            Assert.AreEqual(0, result.Succeeded);
            Assert.AreEqual(0, result.Failed);
            Assert.AreEqual(1, result.Cancelled);
            Assert.IsFalse(result.ShouldRequestRating);
        }

        [TestMethod]
        public void MixedBatch_ReportsCancelledCountAndDoesNotRequestRating()
        {
            var result = new HubitatPublishBatchResult("Main", 1, 1, 2);
            Assert.AreEqual("Published to Main: 1 succeeded, 1 failed, 2 cancelled", result.StatusMessage);
            Assert.IsFalse(result.ShouldRequestRating);
            Assert.IsFalse(new HubitatPublishBatchResult("Main", 1, 0, 1).ShouldRequestRating);
        }

        [TestMethod]
        public void OnlyActualSuccessfulBatches_RequestRating()
        {
            Assert.IsTrue(new HubitatPublishBatchResult("Main", 1, 0, 0).ShouldRequestRating);
            Assert.IsFalse(new HubitatPublishBatchResult("Main", 0, 0, 0).ShouldRequestRating);
            Assert.IsFalse(new HubitatPublishBatchResult("Main", 0, 1, 0).ShouldRequestRating);
            Assert.AreEqual("Publish to Main failed", new HubitatPublishBatchResult("Main", 0, 1, 0).StatusMessage);
        }

        [TestMethod]
        public void Cancellation_ProducesTerminalTrackerEvent()
        {
            var path = @"C:\code\driver.groovy";
            HubitatPublishStateEventArgs? last = null;
            void OnStateChanged(object? sender, HubitatPublishStateEventArgs e) => last = e;
            HubitatPublishTracker.PublishStateChanged += OnStateChanged;
            try
            {
                HubitatPublishTracker.NotifyPublishStarted(path);
                Assert.AreEqual(HubitatPublishState.Publishing, last!.State);
                HubitatPublishTracker.NotifyPublishCancelled(path);
                Assert.AreEqual(HubitatPublishState.Cancelled, last.State);
                Assert.AreEqual(path, last.FilePath);
            }
            finally
            {
                HubitatPublishTracker.PublishStateChanged -= OnStateChanged;
            }
        }
    }
}
