using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalMortalWorkerTests
    {
        [Fact]
        public async Task EofIsReportedAndNextRequestStartsANewOwnedProcess()
        {
            using var worker = CreateWorker("eof-after-one");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            LocalMortalWorkerResult first = await worker.ChooseAsync("{}", bound.Token);
            Assert.Equal(0, first.Index);
            Assert.True(first.Inferred);
            int firstPid = worker.OwnedProcessIdForTest!.Value;
            await Assert.ThrowsAsync<EndOfStreamException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Null(worker.OwnedProcessIdForTest);
            Assert.Equal(0, (await worker.ChooseAsync("{}", bound.Token)).Index);
            Assert.NotEqual(firstPid, worker.OwnedProcessIdForTest!.Value);
        }

        [Fact]
        public async Task WrongEncoderIdentityIsRejectedAndTheChildIsReaped()
        {
            using var worker = CreateWorker("bad-encoder");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Null(worker.OwnedProcessIdForTest);
        }

        [Fact]
        public async Task WrongArchitectureIsRejectedAndTheChildIsReaped()
        {
            using var worker = CreateWorker("bad-architecture");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Null(worker.OwnedProcessIdForTest);
        }

        [Fact]
        public async Task CancellationReapsTheOwnedProcessAndAllowsRestart()
        {
            using var worker = CreateWorker("hang");
            using var cancelled = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            Task<LocalMortalWorkerResult> pending = worker.ChooseAsync("{}", cancelled.Token);
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!worker.OwnedProcessIdForTest.HasValue)
                await Task.Delay(10, bound.Token);
            int pid = worker.OwnedProcessIdForTest.Value;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Null(worker.OwnedProcessIdForTest);
            Assert.False(IsRunning(pid));
        }

        [Fact]
        public async Task WrongModelIdentityIsRejectedAndTheChildIsReaped()
        {
            using var worker = CreateWorker("bad-identity");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Null(worker.OwnedProcessIdForTest);
        }

        [Theory]
        [InlineData("request-error", "HAND_MISMATCH")]
        [InlineData("request-secret", "WORKER_PROTOCOL_ERROR")]
        public async Task WorkerErrorsUseOnlyWhitelistedReasons(string mode, string expectedReason)
        {
            using var worker = CreateWorker(mode);
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            LocalMortalWorkerException error = await Assert.ThrowsAsync<LocalMortalWorkerException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Equal(expectedReason, error.Reason);
            Assert.DoesNotContain("private-test-payload", error.Message);
            if (mode == "request-error")
            {
                int pid = worker.OwnedProcessIdForTest!.Value;
                LocalMortalWorkerException again = await Assert.ThrowsAsync<LocalMortalWorkerException>(() => worker.ChooseAsync("{}", bound.Token));
                Assert.Equal("HAND_MISMATCH", again.Reason);
                Assert.Equal(pid, worker.OwnedProcessIdForTest);
            }
            else Assert.Null(worker.OwnedProcessIdForTest);
        }

        [Fact]
        public async Task InconsistentInferenceCountIsRejected()
        {
            using var worker = CreateWorker("bad-inference");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.ChooseAsync("{}", bound.Token));
            Assert.Null(worker.OwnedProcessIdForTest);
        }

        [Fact]
        public async Task DisposalCancelsARequestAndReapsItsChild()
        {
            var worker = CreateWorker("hang");
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<LocalMortalWorkerResult> pending = worker.ChooseAsync("{}", bound.Token);
            while (!worker.OwnedProcessIdForTest.HasValue)
                await Task.Delay(10, bound.Token);
            int pid = worker.OwnedProcessIdForTest.Value;
            Task disposing = Task.Run(() => worker.Dispose(), bound.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await disposing.WaitAsync(bound.Token);
            Assert.False(IsRunning(pid));
        }

        private static bool IsRunning(int pid)
        {
            try { using Process process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }

        private static LocalMortalWorker CreateWorker(string mode)
        {
            string root = P41Harness.FindRepositoryRoot();
            string configuration = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)))!;
            string dll = Path.Combine(root, "dotnet", "tests", "Mahjong.LocalHost.CrashWorker", "bin", configuration, "net8.0",
                "Mahjong.LocalHost.CrashWorker.dll");
            string script = Path.Combine(root, "tools", "local-ai1300", mode + ".py");
            return new LocalMortalWorker(P41Harness.ResolveDotnetHost(), script, Path.Combine(root, "tools", "local-ai1300", "fake-model"), dll);
        }
    }
}
