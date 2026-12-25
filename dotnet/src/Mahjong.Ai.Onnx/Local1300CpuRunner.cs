using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.ML.OnnxRuntime;

namespace Mahjong.Ai.Onnx
{
    /// <summary>A single pinned Local1300V4 CPU session. The caller owns its lifetime.</summary>
    public sealed class Local1300CpuRunner : IModelRunner, IDisposable
    {
        private static readonly string[] Inputs = { "obs", "mask" };
        private static readonly string[] Outputs = { "q" };
        private static readonly long[] ObservationShape = { 1, 1012, 34 };
        private static readonly long[] ActionShape = { 1, 46 };
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly InferenceSession session;
        private bool disposed;

        public string ModelSha256 => Local1300V4Encoder.ModelSha256;

        public Local1300CpuRunner(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) throw new ArgumentException("Missing model path.", nameof(modelPath));
            // Hash and load identical bytes, even if the path is replaced during startup.
            var model = File.ReadAllBytes(modelPath);
            using var sha = SHA256.Create();
            string actual = BitConverter.ToString(sha.ComputeHash(model)).Replace("-", "");
            if (!string.Equals(actual, ModelSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unregistered Local1300V4 model.");
            using var settings = new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
            };
            session = new InferenceSession(model, settings);
            try
            {
                var inputs = session.InputMetadata;
                var outputs = session.OutputMetadata;
                if (inputs.Count != 2 || outputs.Count != 1 ||
                    !inputs.TryGetValue("obs", out var obs) || !Matches(obs, typeof(float), ObservationShape) ||
                    !inputs.TryGetValue("mask", out var mask) || !Matches(mask, typeof(bool), ActionShape) ||
                    !outputs.TryGetValue("q", out var q) || !Matches(q, typeof(float), ActionShape))
                    throw new InvalidDataException("Local1300V4 tensor contract mismatch.");
                VerifyProbe();
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private static bool Matches(NodeMetadata metadata, Type type, long[] shape)
        {
            if (!metadata.IsTensor || metadata.ElementType != type || metadata.Dimensions.Length != shape.Length) return false;
            for (int i = 0; i < shape.Length; i++)
                if (metadata.Dimensions[i] != shape[i] && !(i == 0 && metadata.Dimensions[i] == -1)) return false;
            return true;
        }

        private void VerifyProbe()
        {
            var mask = new bool[46];
            mask[0] = mask[9] = mask[37] = mask[45] = true;
            var q = new float[46];
            Run(new float[Local1300V4Encoder.ObservationSize], mask, q, CancellationToken.None);
            if (Math.Abs(q[0] - 0.28324625f) > 0.00001f || Math.Abs(q[9] - 0.3177521f) > 0.00001f ||
                Math.Abs(q[37] + 1.0469778f) > 0.00002f || Math.Abs(q[45] - 0.5071672f) > 0.00001f)
                throw new InvalidDataException("Local1300V4 CPU startup probe failed.");
        }

        public void Run(ReadOnlySpan<float> observation, ReadOnlySpan<bool> mask, Span<float> scores, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (observation.Length != Local1300V4Encoder.ObservationSize || mask.Length != 46 || scores.Length != 46)
                throw new ArgumentException("Invalid Local1300V4 tensor dimensions.");
            if (mask[44] || mask.IndexOf(true) < 0) throw new ArgumentException("Invalid action mask.", nameof(mask));
            foreach (float value in observation)
                if (!float.IsFinite(value)) throw new ArgumentException("Non-finite observation.", nameof(observation));

            gate.Wait(token);
            try
            {
                if (disposed) throw new ObjectDisposedException(nameof(Local1300CpuRunner));
                var obs = observation.ToArray();
                var actionMask = mask.ToArray();
                var q = new float[46];
                try
                {
                    q.AsSpan().Fill(float.NaN);
                    using var input = OrtValue.CreateTensorValueFromMemory<float>(obs, ObservationShape);
                    using var allowed = OrtValue.CreateTensorValueFromMemory<bool>(actionMask, ActionShape);
                    using var output = OrtValue.CreateTensorValueFromMemory<float>(q, ActionShape);
                    using var options = new RunOptions();
                    using var registration = token.Register(() => options.Terminate = true);
                    token.ThrowIfCancellationRequested();
                    session.Run(options, Inputs, new[] { input, allowed }, Outputs, new[] { output });
                    token.ThrowIfCancellationRequested();
                    for (int slot = 0; slot < 46; slot++)
                        if (actionMask[slot] ? !float.IsFinite(q[slot]) : !float.IsNegativeInfinity(q[slot]))
                            throw new InvalidDataException("Unexpected Local1300V4 score.");
                    q.AsSpan().CopyTo(scores);
                }
                catch (OnnxRuntimeException) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
                finally
                {
                    Array.Clear(obs, 0, obs.Length);
                    Array.Clear(actionMask, 0, actionMask.Length);
                    Array.Clear(q, 0, q.Length);
                }
            }
            finally { gate.Release(); }
        }

        public void Dispose()
        {
            // A concurrent waiter can observe disposal only after the active run exits.
            gate.Wait();
            try
            {
                if (disposed) return;
                disposed = true;
                session.Dispose();
            }
            finally { gate.Release(); }
        }
    }
}
