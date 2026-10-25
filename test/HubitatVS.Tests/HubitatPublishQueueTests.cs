using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HubitatVS.Tests
{
    [TestClass]
    public class HubitatPublishQueueTests
    {
        [TestMethod]
        [Timeout(10000)]
        public async Task PublishAsync_CoalescesSavesAndReadsLatestSourceAsync()
        {
            var firstRelease = CreateCompletion();
            var secondStarted = CreateCompletion();
            var secondRelease = CreateCompletion();
            var published = new List<string>();
            var source = "original";
            var queue = new HubitatPublishQueue(async _ =>
            {
                published.Add(source);
                if (published.Count == 1)
                    await firstRelease.Task;
                else
                {
                    secondStarted.SetResult(true);
                    await secondRelease.Task;
                }
            });

            var first = queue.PublishAsync(@"C:\code\driver.groovy");
            source = "intermediate";
            var second = queue.PublishAsync(@"C:\code\DRIVER.groovy");
            source = "latest";
            var third = queue.PublishAsync(@"C:\code\driver.groovy");
            Assert.AreSame(first, second);
            Assert.AreSame(first, third);
            Assert.IsFalse(first.IsCompleted);

            firstRelease.SetResult(true);
            await secondStarted.Task;
            CollectionAssert.AreEqual(new[] { "original", "latest" }, published);
            Assert.IsFalse(first.IsCompleted);
            secondRelease.SetResult(true);
            await Task.WhenAll(first, second, third);
            Assert.AreEqual(2, published.Count);
        }

        [TestMethod]
        [Timeout(10000)]
        public async Task PublishAsync_SaveDuringFollowUp_IsPublishedAgainAsync()
        {
            var started = new[] { CreateCompletion(), CreateCompletion(), CreateCompletion() };
            var releases = new[] { CreateCompletion(), CreateCompletion(), CreateCompletion() };
            var count = 0;
            var queue = new HubitatPublishQueue(async _ =>
            {
                var index = count++;
                started[index].SetResult(true);
                await releases[index].Task;
            });

            var first = queue.PublishAsync(@"C:\code\driver.groovy");
            var second = queue.PublishAsync(@"C:\code\driver.groovy");
            releases[0].SetResult(true);
            await started[1].Task;
            var third = queue.PublishAsync(@"C:\code\driver.groovy");
            releases[1].SetResult(true);
            await started[2].Task;
            releases[2].SetResult(true);
            await Task.WhenAll(first, second, third);
            Assert.AreEqual(3, count);
        }

        [TestMethod]
        [Timeout(10000)]
        public async Task PublishAsync_DifferentFiles_DoNotBlockEachOtherAsync()
        {
            var release = CreateCompletion();
            var queue = new HubitatPublishQueue(path => path.EndsWith("first.groovy", StringComparison.Ordinal)
                ? release.Task : Task.CompletedTask);
            var first = queue.PublishAsync(@"C:\code\first.groovy");
            await queue.PublishAsync(@"C:\code\second.groovy");
            Assert.IsFalse(first.IsCompleted);
            release.SetResult(true);
            await first;
        }

        [TestMethod]
        public async Task PublishAsync_FailureIsObservedAndAllowsRetryAsync()
        {
            var calls = 0;
            var queue = new HubitatPublishQueue(_ => ++calls == 1
                ? Task.FromException(new InvalidOperationException("publish failed")) : Task.CompletedTask);
            var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => queue.PublishAsync(@"C:\code\driver.groovy"));
            Assert.AreEqual("publish failed", error.Message);
            await queue.PublishAsync(@"C:\code\driver.groovy");
            Assert.AreEqual(2, calls);
        }

        private static TaskCompletionSource<bool> CreateCompletion()
            => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
