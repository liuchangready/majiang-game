using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Unity.InferenceEngine;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class SentisModelInspection
    {
        public SentisModelInspection(
            int layerCount,
            IReadOnlyList<string> uniqueOperators,
            IReadOnlyList<string> inputNames,
            IReadOnlyList<string> inputShapes,
            IReadOnlyList<string> outputNames,
            double modelLoadMs,
            double workerCreateMs)
        {
            LayerCount = layerCount;
            UniqueOperators = uniqueOperators;
            InputNames = inputNames;
            InputShapes = inputShapes;
            OutputNames = outputNames;
            ModelLoadMs = modelLoadMs;
            WorkerCreateMs = workerCreateMs;
        }

        public int LayerCount { get; }
        public IReadOnlyList<string> UniqueOperators { get; }
        public IReadOnlyList<string> InputNames { get; }
        public IReadOnlyList<string> InputShapes { get; }
        public IReadOnlyList<string> OutputNames { get; }
        public double ModelLoadMs { get; }
        public double WorkerCreateMs { get; }
    }

    public sealed class SentisModelInferenceSession : IModelInferenceSession, IDisposable
    {
        private static readonly TensorShape ExpectedOrdOutShape = new TensorShape(1, AiFeatureEncoder.OrdinaryMaxActions);
        private static readonly TensorShape ExpectedCheatOutShape = new TensorShape(1, AiFeatureEncoder.CheatTotalSlots);
        private static readonly TensorShape ExpectedValOutShape = new TensorShape(1, 1);

        private readonly object _gate = new object();
        private readonly int _ownerThreadId;
        private readonly SynchronizationContext _ownerSyncContext;
        private readonly Model _model;
        private readonly Worker _worker;
        private readonly Tensor<float> _boardFeaturesTensor;
        private readonly Tensor<float> _legalActionFeaturesTensor;
        private readonly Tensor<float> _legalActionMaskTensor;
        private readonly Tensor<float> _cheatContextTensor;
        private readonly Tensor<float> _characterStyleTensor;
        private readonly Tensor<float> _cheatOptionFeaturesTensor;
        private readonly Tensor<float> _cheatOptionMaskTensor;
        private readonly object _timingGate = new object();
        private double _lastExecuteWithUploadReadbackMs;
        private double _lastDispatchWaitMs;
        private bool _nativeDisposed;
        private bool _disposed;

        public SentisModelInferenceSession(
            ModelAsset modelAsset,
            string modelVersion = "mahjong_preflight_v1",
            AiTensorContractVersion? contractVersion = null)
        {
            if (modelAsset == null) throw new ArgumentNullException(nameof(modelAsset));

            ModelVersion = string.IsNullOrEmpty(modelVersion) ? "mahjong_preflight_v1" : modelVersion;
            ContractVersion = contractVersion ?? AiTensorContractVersion.Current;
            _ownerThreadId = Thread.CurrentThread.ManagedThreadId;
            _ownerSyncContext = SynchronizationContext.Current;

            long t0 = Stopwatch.GetTimestamp();
            _model = ModelLoader.Load(modelAsset);
            long t1 = Stopwatch.GetTimestamp();
            double loadMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;

            var opSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (Layer layer in _model.layers)
            {
                if (!string.IsNullOrEmpty(layer.opName))
                {
                    opSet.Add(layer.opName);
                }
            }
            var uniqueOps = new List<string>(opSet);
            uniqueOps.Sort(StringComparer.Ordinal);

            var inNames = new List<string>(_model.inputs.Count);
            var inShapes = new List<string>(_model.inputs.Count);
            foreach (Model.Input inp in _model.inputs)
            {
                inNames.Add(inp.name);
                inShapes.Add(inp.shape.ToString());
            }

            var outNames = new List<string>(_model.outputs.Count);
            foreach (Model.Output outp in _model.outputs)
            {
                outNames.Add(outp.name);
            }

            ValidateModelContract(_model);
            ModelFingerprintSha256 = ComputeModelFingerprint(modelAsset);

            long t2 = Stopwatch.GetTimestamp();
            double workerMs;
            try
            {
                _worker = new Worker(_model, BackendType.CPU);
                _boardFeaturesTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes), clearOnInit: true);
                _legalActionFeaturesTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim), clearOnInit: true);
                _legalActionMaskTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.OrdinaryMaxActions), clearOnInit: true);
                _cheatContextTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.CheatContextDim), clearOnInit: true);
                _characterStyleTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.StyleDim), clearOnInit: true);
                _cheatOptionFeaturesTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim), clearOnInit: true);
                _cheatOptionMaskTensor = new Tensor<float>(new TensorShape(1, AiFeatureEncoder.CheatTotalSlots), clearOnInit: true);
                long t3 = Stopwatch.GetTimestamp();
                workerMs = (t3 - t2) * 1000.0 / Stopwatch.Frequency;
            }
            catch
            {
                Dispose();
                throw;
            }

            Inspection = new SentisModelInspection(
                _model.layers.Count,
                uniqueOps,
                inNames,
                inShapes,
                outNames,
                loadMs,
                workerMs);
        }

        public string ModelVersion { get; }
        public string ModelFingerprintSha256 { get; }
        public AiTensorContractVersion ContractVersion { get; }
        public SentisModelInspection Inspection { get; }

        public bool IsDisposed
        {
            get
            {
                lock (_gate)
                {
                    return _disposed;
                }
            }
        }

        public bool AreNativeResourcesDisposed
        {
            get
            {
                lock (_gate)
                {
                    return _nativeDisposed;
                }
            }
        }

        public double LastExecuteWithUploadReadbackMs
        {
            get
            {
                lock (_timingGate)
                {
                    return _lastExecuteWithUploadReadbackMs;
                }
            }
        }

        public double LastDispatchWaitMs
        {
            get
            {
                lock (_timingGate)
                {
                    return _lastDispatchWaitMs;
                }
            }
        }

        public IModelInferenceCancelHandle CreateCancelHandle()
        {
            return new ManagedModelInferenceCancelHandle();
        }

        public Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            if (buffers == null) throw new ArgumentNullException(nameof(buffers));
            if (_disposed) return Task.FromResult(ModelInferenceOutcome.Failed("SESSION_DISPOSED"));

            if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(ModelInferenceOutcome.Cancelled("PRE_RUN_CANCELED"));
            }

            if (Thread.CurrentThread.ManagedThreadId == _ownerThreadId || _ownerSyncContext == null)
            {
                lock (_timingGate)
                {
                    _lastDispatchWaitMs = 0.0;
                }
                return Task.FromResult(ExecuteSynchronously(buffers, cancelHandle, cancellationToken));
            }

            long postStart = Stopwatch.GetTimestamp();
            var tcs = new TaskCompletionSource<ModelInferenceOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ownerSyncContext.Post(_ =>
            {
                double dispatchWaitMs = (Stopwatch.GetTimestamp() - postStart) * 1000.0 / Stopwatch.Frequency;
                lock (_timingGate)
                {
                    _lastDispatchWaitMs = dispatchWaitMs;
                }
                try
                {
                    tcs.TrySetResult(ExecuteSynchronously(buffers, cancelHandle, cancellationToken));
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(ModelInferenceOutcome.Failed("SENTIS_DISPATCH_ERROR:" + ex.GetType().Name));
                }
            }, null);
            return tcs.Task;
        }

        private ModelInferenceOutcome ExecuteSynchronously(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
            {
                return ModelInferenceOutcome.Cancelled("BEFORE_SCHEDULE_CANCELED");
            }

            lock (_gate)
            {
                if (_disposed) return ModelInferenceOutcome.Failed("SESSION_DISPOSED");

                try
                {
                    long fwdStart = Stopwatch.GetTimestamp();
                    _boardFeaturesTensor.Upload(buffers.BoardFeatures);
                    _legalActionFeaturesTensor.Upload(buffers.LegalActionFeatures);
                    _legalActionMaskTensor.Upload(buffers.LegalActionMask);
                    _cheatContextTensor.Upload(buffers.CheatContext);
                    _characterStyleTensor.Upload(buffers.CharacterStyle);
                    _cheatOptionFeaturesTensor.Upload(buffers.CheatOptionFeatures);
                    _cheatOptionMaskTensor.Upload(buffers.CheatOptionMask);

                    _worker.SetInput("board_features", _boardFeaturesTensor);
                    _worker.SetInput("legal_action_features", _legalActionFeaturesTensor);
                    _worker.SetInput("legal_action_mask", _legalActionMaskTensor);
                    _worker.SetInput("cheat_context", _cheatContextTensor);
                    _worker.SetInput("character_style", _characterStyleTensor);
                    _worker.SetInput("cheat_option_features", _cheatOptionFeaturesTensor);
                    _worker.SetInput("cheat_option_mask", _cheatOptionMaskTensor);

                    _worker.Schedule();

                    CopyOutput(_worker.PeekOutput("ordinary_logits") as Tensor<float>, buffers.OrdinaryLogits, ExpectedOrdOutShape, "ordinary_logits");
                    CopyOutput(_worker.PeekOutput("cheat_logits") as Tensor<float>, buffers.CheatLogits, ExpectedCheatOutShape, "cheat_logits");
                    CopyOutput(_worker.PeekOutput("value") as Tensor<float>, buffers.Value, ExpectedValOutShape, "value");
                    double execMs = (Stopwatch.GetTimestamp() - fwdStart) * 1000.0 / Stopwatch.Frequency;
                    lock (_timingGate)
                    {
                        _lastExecuteWithUploadReadbackMs = execMs;
                    }

                    if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
                    {
                        return ModelInferenceOutcome.Cancelled("POST_SCHEDULE_CANCELED");
                    }

                    return ModelInferenceOutcome.FromLogits();
                }
                catch (Exception ex)
                {
                    return ModelInferenceOutcome.Failed("SENTIS_RUNTIME_ERROR:" + ex.GetType().Name + ":" + ex.Message);
                }
            }
        }

        private static void ValidateModelContract(Model model)
        {
            var expectedInputs = new Dictionary<string, TensorShape>(StringComparer.Ordinal)
            {
                { "board_features", new TensorShape(1, AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes) },
                { "legal_action_features", new TensorShape(1, AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim) },
                { "legal_action_mask", new TensorShape(1, AiFeatureEncoder.OrdinaryMaxActions) },
                { "cheat_context", new TensorShape(1, AiFeatureEncoder.CheatContextDim) },
                { "character_style", new TensorShape(1, AiFeatureEncoder.StyleDim) },
                { "cheat_option_features", new TensorShape(1, AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim) },
                { "cheat_option_mask", new TensorShape(1, AiFeatureEncoder.CheatTotalSlots) }
            };

            var foundInputs = new Dictionary<string, Model.Input>(StringComparer.Ordinal);
            foreach (Model.Input inp in model.inputs)
            {
                foundInputs[inp.name] = inp;
            }
            foreach (KeyValuePair<string, TensorShape> kv in expectedInputs)
            {
                if (!foundInputs.TryGetValue(kv.Key, out Model.Input actual))
                {
                    throw new InvalidOperationException("Sentis model missing required input: " + kv.Key);
                }
                if (actual.dataType != DataType.Float)
                {
                    throw new InvalidOperationException($"Sentis input '{kv.Key}' dtype mismatch: got={actual.dataType}, expected=Float");
                }
                if (!actual.shape.isRankDynamic && actual.shape.rank != kv.Value.rank)
                {
                    throw new InvalidOperationException($"Sentis input '{kv.Key}' rank mismatch: got={actual.shape}, expected rank={kv.Value.rank}");
                }
            }

            var outSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (Model.Output outp in model.outputs)
            {
                outSet.Add(outp.name);
            }
            string[] reqOutputs = { "ordinary_logits", "cheat_logits", "value" };
            for (int i = 0; i < reqOutputs.Length; i++)
            {
                if (!outSet.Contains(reqOutputs[i]))
                {
                    throw new InvalidOperationException("Sentis model missing required output: " + reqOutputs[i]);
                }
            }
        }

        private static void CopyOutput(Tensor<float> tensor, float[] dest, TensorShape expectedShape, string name)
        {
            if (tensor == null) throw new InvalidOperationException("Missing Sentis output tensor: " + name);
            if (tensor.dataType != DataType.Float)
            {
                throw new InvalidOperationException($"Sentis output '{name}' dtype mismatch: got={tensor.dataType}, expected=Float");
            }
            if (tensor.shape != expectedShape)
            {
                throw new InvalidOperationException($"Sentis output '{name}' shape mismatch: got={tensor.shape}, expected={expectedShape}");
            }
            if (tensor.shape.length != dest.Length)
            {
                throw new InvalidOperationException($"Output tensor '{name}' length mismatch: got {tensor.shape.length}, expected {dest.Length}");
            }

            tensor.CompleteAllPendingOperations();
            if (tensor.dataOnBackend is CPUTensorData)
            {
                tensor.AsReadOnlySpan().CopyTo(dest.AsSpan(0, dest.Length));
            }
            else
            {
                using Tensor<float> cpuCopy = tensor.ReadbackAndClone();
                cpuCopy.AsReadOnlySpan().CopyTo(dest.AsSpan(0, dest.Length));
            }
        }

        private sealed class Sha256WriteStream : Stream
        {
            private readonly IncrementalHash _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (count > 0)
                {
                    _hasher.AppendData(buffer, offset, count);
                }
            }

            public string FinishHex()
            {
                byte[] hash = _hasher.GetHashAndReset();
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _hasher.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        public static string ComputeModelFingerprint(ModelAsset modelAsset)
        {
            if (modelAsset == null) throw new ArgumentNullException(nameof(modelAsset));

            using var hashStream = new Sha256WriteStream();
            ModelWriter.Save(hashStream, modelAsset);
            return hashStream.FinishHex();
        }

        public static string ComputeModelFingerprint(Model model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));

            using var hashStream = new Sha256WriteStream();
            ModelWriter.Save(hashStream, model);
            return hashStream.FinishHex();
        }

        public static void CompareDenseFusedActivationFingerprintsForTest(
            out string layerToStringNone,
            out string layerToStringRelu,
            out string fingerprintNone,
            out string fingerprintRelu)
        {
            float[] weights = { 0.5f, -0.25f, 1.0f, 0.125f, -0.75f, 0.25f };
            float[] bias = { 0.1f, -0.2f };

            Model CompileDenseVariant(bool withRelu)
            {
                var graph = new FunctionalGraph();
                FunctionalTensor x = graph.AddInput<float>(new TensorShape(1, 3), "x");
                FunctionalTensor w = Functional.Constant(new TensorShape(3, 2), weights);
                FunctionalTensor b = Functional.Constant(new TensorShape(2), bias);
                FunctionalTensor dense = Functional.AddBMM(x, w, b);
                FunctionalTensor y = withRelu ? Functional.Relu(dense) : dense;
                return graph.Compile(y);
            }

            Model modelNone = CompileDenseVariant(withRelu: false);
            Model modelRelu = CompileDenseVariant(withRelu: true);
            if (modelNone.layers.Count != 1 || modelRelu.layers.Count != 1)
                throw new InvalidOperationException("Expected single fused Dense layer.");

            layerToStringNone = modelNone.layers[0].ToString();
            layerToStringRelu = modelRelu.layers[0].ToString();
            fingerprintNone = ComputeModelFingerprint(modelNone);
            fingerprintRelu = ComputeModelFingerprint(modelRelu);
        }

        public static bool TryInspectMultiOutputAndModelAssetFingerprintForTest(
            string resourcePath,
            out string singleOutFp,
            out string multiOutFp,
            out string writerSavedAssetSha,
            out string computedAssetFp)
        {
            var graph = new FunctionalGraph();
            FunctionalTensor x = graph.AddInput<float>(new TensorShape(1, 2), "x");
            FunctionalTensor w = Functional.Constant(new TensorShape(2, 2), new[] { 1f, 0f, 0f, 1f });
            FunctionalTensor b = Functional.Constant(new TensorShape(2), new[] { 0.5f, -0.5f });
            FunctionalTensor y = Functional.AddBMM(x, w, b);
            Model singleOut = graph.Compile(y);

            singleOutFp = ComputeModelFingerprint(singleOut);
            singleOut.AddOutput("extra_out", singleOut.layers[0].outputs[0]);
            multiOutFp = ComputeModelFingerprint(singleOut);

            ModelAsset? asset = UnityEngine.Resources.Load<ModelAsset>(resourcePath);
            if (asset == null)
            {
                writerSavedAssetSha = string.Empty;
                computedAssetFp = string.Empty;
                return false;
            }

            using var ms = new MemoryStream();
            ModelWriter.Save(ms, asset);
            byte[] saved = ms.ToArray();
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(saved);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            writerSavedAssetSha = sb.ToString();
            computedAssetFp = ComputeModelFingerprint(asset);
            return true;
        }

        public void Dispose()
        {
            bool runInline;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                runInline = Thread.CurrentThread.ManagedThreadId == _ownerThreadId || _ownerSyncContext == null;
                if (runInline)
                {
                    DisposeNativeLocked();
                }
            }

            if (!runInline && _ownerSyncContext != null)
            {
                _ownerSyncContext.Post(_ =>
                {
                    lock (_gate)
                    {
                        DisposeNativeLocked();
                    }
                }, null);
            }
        }

        private void DisposeNativeLocked()
        {
            if (_nativeDisposed) return;
            _nativeDisposed = true;
            _boardFeaturesTensor?.Dispose();
            _legalActionFeaturesTensor?.Dispose();
            _legalActionMaskTensor?.Dispose();
            _cheatContextTensor?.Dispose();
            _characterStyleTensor?.Dispose();
            _cheatOptionFeaturesTensor?.Dispose();
            _cheatOptionMaskTensor?.Dispose();
            _worker?.Dispose();
        }
    }
}
