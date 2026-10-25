using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.Threading;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HubitatVS.Tests
{
    [TestClass]
    public class HubitatRefreshCoordinatorTests
    {
        [TestMethod]
        public void Ctor_NullWorker_Throws()
        {
            using var context = new JoinableTaskContext();
            Assert.ThrowsException<ArgumentNullException>(() => new HubitatRefreshCoordinator(null!, taskFactory: context.Factory));
        }

        [TestMethod]
        public void CurrentVersion_DefaultsToZero()
        {
            using var context = new JoinableTaskContext();
            using var coordinator = new HubitatRefreshCoordinator((_, __) => Task.CompletedTask, taskFactory: context.Factory);
            Assert.AreEqual(0, coordinator.CurrentVersion);
        }

        [TestMethod]
        public void Dispose_IsIdempotent()
        {
            using var context = new JoinableTaskContext();
            using var coordinator = new HubitatRefreshCoordinator((_, __) => Task.CompletedTask, taskFactory: context.Factory);
            coordinator.Dispose();
            coordinator.Dispose();
        }

        [TestMethod]
        public void RequestRefresh_ReportsWorkerFailures()
        {
            using var context = new JoinableTaskContext();
            var errors = new List<Exception>();
            using var coordinator = new HubitatRefreshCoordinator(
                (_, __) => throw new InvalidOperationException("boom"), errors.Add, context.Factory);
            context.Factory.Run(async () =>
            {
                coordinator.RequestRefresh();
                await coordinator.WhenIdleAsync();
            });
            Assert.AreEqual(1, errors.Count);
            Assert.AreEqual("boom", errors[0].Message);
        }

        [TestMethod]
        public void RequestRefresh_ReportsUnexpectedCancellation()
        {
            using var context = new JoinableTaskContext();
            var errors = new List<Exception>();
            using var coordinator = new HubitatRefreshCoordinator(
                (_, __) => throw new OperationCanceledException("unexpected"), errors.Add, context.Factory);
            context.Factory.Run(async () =>
            {
                coordinator.RequestRefresh();
                await coordinator.WhenIdleAsync();
            });
            Assert.AreEqual(1, errors.Count);
            Assert.IsInstanceOfType<OperationCanceledException>(errors[0]);
        }

        [TestMethod]
        [Timeout(10000)]
        public void RequestRefresh_CancelledGenerationFinishesBeforeReplacementStarts()
        {
            using var context = new JoinableTaskContext();
            var firstRelease = CreateCompletion();
            var secondStarted = CreateCompletion();
            var secondRelease = CreateCompletion();
            var versions = new List<int>();
            CancellationToken firstToken = default;
            var active = 0;
            var maximumActive = 0;
            var errors = new List<Exception>();
            using var coordinator = new HubitatRefreshCoordinator(async (version, token) =>
            {
                maximumActive = Math.Max(maximumActive, Interlocked.Increment(ref active));
                versions.Add(version);
                if (versions.Count == 1)
                {
                    firstToken = token;
                    await firstRelease.Task;
                }
                else
                {
                    secondStarted.SetResult(true);
                    await secondRelease.Task;
                }
                Interlocked.Decrement(ref active);
                token.ThrowIfCancellationRequested();
            }, errors.Add, context.Factory);

            context.Factory.Run(async () =>
            {
                coordinator.RequestRefresh();
                coordinator.RequestRefresh();
                coordinator.RequestRefresh(cancelRunning: false);
                Assert.IsTrue(firstToken.IsCancellationRequested);
                Assert.AreEqual(1, versions.Count);
                firstRelease.SetResult(true);
                await secondStarted.Task;
                Assert.IsFalse(coordinator.WhenIdleAsync().IsCompleted);
                secondRelease.SetResult(true);
                await coordinator.WhenIdleAsync();
            });
            CollectionAssert.AreEqual(new[] { 1, 2 }, versions);
            Assert.AreEqual(1, maximumActive);
            Assert.AreEqual(0, errors.Count);
        }

        [TestMethod]
        [Timeout(10000)]
        public void RequestRefresh_NonCancellingRequestsCoalesceWithoutCancellingWorker()
        {
            using var context = new JoinableTaskContext();
            var release = CreateCompletion();
            var versions = new List<int>();
            CancellationToken firstToken = default;
            using var coordinator = new HubitatRefreshCoordinator(async (version, token) =>
            {
                versions.Add(version);
                if (versions.Count == 1)
                {
                    firstToken = token;
                    await release.Task;
                }
            }, taskFactory: context.Factory);
            context.Factory.Run(async () =>
            {
                coordinator.RequestRefresh();
                for (var i = 0; i < 20; i++)
                    coordinator.RequestRefresh(cancelRunning: false);
                Assert.IsFalse(firstToken.IsCancellationRequested);
                Assert.AreEqual(1, versions.Count);
                release.SetResult(true);
                await coordinator.WhenIdleAsync();
            });
            CollectionAssert.AreEqual(new[] { 1, 2 }, versions);
            Assert.AreEqual(2, coordinator.CurrentVersion);
        }

        [TestMethod]
        [Timeout(10000)]
        public void Dispose_CancelsActiveWorkerAndDiscardsQueuedRefresh()
        {
            using var context = new JoinableTaskContext();
            var cancelled = CreateCompletion();
            var calls = 0;
            var errors = new List<Exception>();
            using var coordinator = new HubitatRefreshCoordinator(async (_, token) =>
            {
                calls++;
                using var registration = token.Register(() => cancelled.TrySetResult(true));
                await cancelled.Task;
                token.ThrowIfCancellationRequested();
            }, errors.Add, context.Factory);
            coordinator.RequestRefresh();
            coordinator.RequestRefresh(cancelRunning: false);
            coordinator.Dispose();
            var disposedVersion = coordinator.CurrentVersion;
            coordinator.RequestRefresh();
            Assert.AreEqual(disposedVersion, coordinator.CurrentVersion);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(0, errors.Count);
            Assert.IsTrue(cancelled.Task.IsCompleted);
            Assert.IsTrue(coordinator.WhenIdleAsync().IsCompleted);
        }

        [TestMethod]
        [Timeout(10000)]
        public void RequestRefresh_ConcurrentRequestsCoalesceWithoutOverlappingWorkers()
        {
            using var context = new JoinableTaskContext();
            var release = CreateCompletion();
            var calls = 0;
            var active = 0;
            var maximumActive = 0;
            var errors = new List<Exception>();
            using var coordinator = new HubitatRefreshCoordinator(async (_, token) =>
            {
                maximumActive = Math.Max(maximumActive, Interlocked.Increment(ref active));
                var call = Interlocked.Increment(ref calls);
                try
                {
                    if (call == 1)
                        await release.Task;
                    token.ThrowIfCancellationRequested();
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            }, errors.Add, context.Factory);
            context.Factory.Run(async () =>
            {
                coordinator.RequestRefresh();
                var requests = new Task[32];
                for (var i = 0; i < requests.Length; i++)
                    requests[i] = Task.Run(() => coordinator.RequestRefresh());
                await Task.WhenAll(requests);
                Assert.AreEqual(1, calls);
                release.SetResult(true);
                await coordinator.WhenIdleAsync();
            });
            Assert.AreEqual(2, calls);
            Assert.AreEqual(1, maximumActive);
            Assert.AreEqual(0, errors.Count);
        }

        private static TaskCompletionSource<bool> CreateCompletion()
            => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
