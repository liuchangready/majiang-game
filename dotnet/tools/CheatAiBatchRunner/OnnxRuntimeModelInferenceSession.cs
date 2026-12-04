using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CheatAiBatchRunner;

internal sealed class OnnxRuntimeCancelHandle : IModelInferenceCancelHandle
{
    private readonly RunOptions _runOptions;
    private int _requested;
    private int _disposed;

    public OnnxRuntimeCancelHandle()
    {
        _runOptions = new RunOptions();
    }

    public bool IsTerminationRequested => Volatile.Read(ref _requested) != 0;

    internal RunOptions RunOptions => _runOptions;

    public void RequestTerminate()
    {
        if (Interlocked.Exchange(ref _requested, 1) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                _runOptions.Terminate = true;
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _runOptions.Dispose();
        }
    }
}

internal sealed class OnnxRuntimeModelInferenceSession : IModelInferenceSession, IDisposable
{
    private static readonly string[] InputNames =
    {
        "board_features",
        "legal_action_features",
        "legal_action_mask",
        "cheat_context",
        "character_style",
        "cheat_option_features",
        "cheat_option_mask",
    };

    private static readonly string[] OutputNames =
    {
        "ordinary_logits",
        "cheat_logits",
        "value",
    };

    private static readonly long[] ShapeBoard = { 1, AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes };
    private static readonly long[] ShapeOrdFeat = { 1, AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim };
    private static readonly long[] ShapeOrdMask = { 1, AiFeatureEncoder.OrdinaryMaxActions };
    private static readonly long[] ShapeCheatCtx = { 1, AiFeatureEncoder.CheatContextDim };
    private static readonly long[] ShapeStyle = { 1, AiFeatureEncoder.StyleDim };
    private static readonly long[] ShapeCheatFeat = { 1, AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim };
    private static readonly long[] ShapeCheatMask = { 1, AiFeatureEncoder.CheatTotalSlots };

    private static readonly long[] ShapeOutOrd = { 1, AiFeatureEncoder.OrdinaryMaxActions };
    private static readonly long[] ShapeOutCheat = { 1, AiFeatureEncoder.CheatTotalSlots };
    private static readonly long[] ShapeOutVal = { 1, 1 };

    private readonly InferenceSession _session;
    private readonly object _disposalGate = new object();
    private bool _disposed;

    public OnnxRuntimeModelInferenceSession(
        string onnxModelPath,
        string modelVersion = "mahjong-preflight-small-fp32-v1",
        int intraOpNumThreads = 1,
        int interOpNumThreads = 1,
        AiTensorContractVersion? contractVersion = null)
    {
        if (string.IsNullOrWhiteSpace(onnxModelPath) || !File.Exists(onnxModelPath))
        {
            throw new FileNotFoundException("ONNX model file not found.", onnxModelPath);
        }

        if (intraOpNumThreads < 1) throw new ArgumentOutOfRangeException(nameof(intraOpNumThreads));
        if (interOpNumThreads < 1) throw new ArgumentOutOfRangeException(nameof(interOpNumThreads));

        ModelPath = Path.GetFullPath(onnxModelPath);
        ModelVersion = string.IsNullOrWhiteSpace(modelVersion) ? "mahjong-preflight-small-fp32-v1" : modelVersion;
        IntraOpNumThreads = intraOpNumThreads;
        InterOpNumThreads = interOpNumThreads;
        ContractVersion = contractVersion ?? AiTensorContractVersion.Current;

        var sw = Stopwatch.StartNew();
        using var sessionOptions = CreateSessionOptions(intraOpNumThreads, interOpNumThreads);
        _session = new InferenceSession(ModelPath, sessionOptions);
        sw.Stop();
        ColdLoadMs = sw.Elapsed.TotalMilliseconds;

        ValidateSessionMetadata();
    }

    public OnnxRuntimeModelInferenceSession(
        byte[] onnxModelBytes,
        string modelPathLabel,
        string modelVersion = "mahjong-preflight-small-fp32-v1",
        int intraOpNumThreads = 1,
        int interOpNumThreads = 1,
        AiTensorContractVersion? contractVersion = null)
    {
        if (onnxModelBytes == null || onnxModelBytes.Length == 0)
        {
            throw new ArgumentException("ONNX model bytes must be non-empty.", nameof(onnxModelBytes));
        }

        if (intraOpNumThreads < 1) throw new ArgumentOutOfRangeException(nameof(intraOpNumThreads));
        if (interOpNumThreads < 1) throw new ArgumentOutOfRangeException(nameof(interOpNumThreads));

        ModelPath = string.IsNullOrWhiteSpace(modelPathLabel) ? "<memory>" : Path.GetFullPath(modelPathLabel);
        ModelVersion = string.IsNullOrWhiteSpace(modelVersion) ? "mahjong-preflight-small-fp32-v1" : modelVersion;
        IntraOpNumThreads = intraOpNumThreads;
        InterOpNumThreads = interOpNumThreads;
        ContractVersion = contractVersion ?? AiTensorContractVersion.Current;

        var sw = Stopwatch.StartNew();
        using var sessionOptions = CreateSessionOptions(intraOpNumThreads, interOpNumThreads);
        _session = new InferenceSession(onnxModelBytes, sessionOptions);
        sw.Stop();
        ColdLoadMs = sw.Elapsed.TotalMilliseconds;

        ValidateSessionMetadata();
    }

    private static SessionOptions CreateSessionOptions(int intraOpNumThreads, int interOpNumThreads) =>
        new()
        {
            IntraOpNumThreads = intraOpNumThreads,
            InterOpNumThreads = interOpNumThreads,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };

    public string ModelPath { get; }

    public string ModelVersion { get; }

    public int IntraOpNumThreads { get; }

    public int InterOpNumThreads { get; }

    public double ColdLoadMs { get; }

    public AiTensorContractVersion ContractVersion { get; }

    public IModelInferenceCancelHandle CreateCancelHandle() => new OnnxRuntimeCancelHandle();

    public Task<ModelInferenceOutcome> RunAsync(
        AiEncodedBuffers buffers,
        IModelInferenceCancelHandle cancelHandle,
        CancellationToken cancellationToken)
    {
        if (buffers == null) throw new ArgumentNullException(nameof(buffers));
        if (cancelHandle == null) throw new ArgumentNullException(nameof(cancelHandle));

        if (cancellationToken.IsCancellationRequested || cancelHandle.IsTerminationRequested)
        {
            return Task.FromResult(ModelInferenceOutcome.Cancelled("INFERENCE_CANCELLED_BEFORE_START"));
        }

        lock (_disposalGate)
        {
            if (_disposed)
            {
                return Task.FromResult(ModelInferenceOutcome.Failed("SESSION_DISPOSED"));
            }
        }

        RunOptions? ownedRunOptions = null;
        RunOptions runOptions;
        if (cancelHandle is OnnxRuntimeCancelHandle ortCancel)
        {
            runOptions = ortCancel.RunOptions;
        }
        else
        {
            ownedRunOptions = new RunOptions();
            runOptions = ownedRunOptions;
        }

        using CancellationTokenRegistration ctr = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(static state => ((IModelInferenceCancelHandle)state!).RequestTerminate(), cancelHandle)
            : default;

        try
        {
            using var vBoard = OrtValue.CreateTensorValueFromMemory(buffers.BoardFeatures, ShapeBoard);
            using var vActFeat = OrtValue.CreateTensorValueFromMemory(buffers.LegalActionFeatures, ShapeOrdFeat);
            using var vActMask = OrtValue.CreateTensorValueFromMemory(buffers.LegalActionMask, ShapeOrdMask);
            using var vCheatCtx = OrtValue.CreateTensorValueFromMemory(buffers.CheatContext, ShapeCheatCtx);
            using var vStyle = OrtValue.CreateTensorValueFromMemory(buffers.CharacterStyle, ShapeStyle);
            using var vOptFeat = OrtValue.CreateTensorValueFromMemory(buffers.CheatOptionFeatures, ShapeCheatFeat);
            using var vOptMask = OrtValue.CreateTensorValueFromMemory(buffers.CheatOptionMask, ShapeCheatMask);

            using var vOutOrd = OrtValue.CreateTensorValueFromMemory(buffers.OrdinaryLogits, ShapeOutOrd);
            using var vOutCheat = OrtValue.CreateTensorValueFromMemory(buffers.CheatLogits, ShapeOutCheat);
            using var vOutVal = OrtValue.CreateTensorValueFromMemory(buffers.Value, ShapeOutVal);

            var inputs = new OrtValue[] { vBoard, vActFeat, vActMask, vCheatCtx, vStyle, vOptFeat, vOptMask };
            var outputs = new OrtValue[] { vOutOrd, vOutCheat, vOutVal };

            _session.Run(runOptions, InputNames, inputs, OutputNames, outputs);

            AssertRuntimeOutputShape(vOutOrd, ShapeOutOrd, "ordinary_logits");
            AssertRuntimeOutputShape(vOutCheat, ShapeOutCheat, "cheat_logits");
            AssertRuntimeOutputShape(vOutVal, ShapeOutVal, "value");

            if (cancelHandle.IsTerminationRequested || cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(ModelInferenceOutcome.Cancelled("ONNX_TERMINATED"));
            }

            return Task.FromResult(ModelInferenceOutcome.FromLogits());
        }
        catch (OnnxRuntimeException ex) when (cancelHandle.IsTerminationRequested || cancellationToken.IsCancellationRequested)
        {
            _ = ex;
            return Task.FromResult(ModelInferenceOutcome.Cancelled("ONNX_TERMINATED"));
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or ObjectDisposedException)
        {
            return Task.FromResult(ModelInferenceOutcome.Failed("ONNX_RUNTIME_ERROR:" + ex.GetType().Name));
        }
        finally
        {
            ownedRunOptions?.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_disposalGate)
        {
            if (_disposed) return;
            _disposed = true;
            _session.Dispose();
        }
    }

    private void ValidateSessionMetadata()
    {
        IReadOnlyDictionary<string, NodeMetadata> inputs = _session.InputMetadata;
        IReadOnlyDictionary<string, NodeMetadata> outputs = _session.OutputMetadata;

        ValidateNodeMetadata(inputs, "input", "board_features", ShapeBoard);
        ValidateNodeMetadata(inputs, "input", "legal_action_features", ShapeOrdFeat);
        ValidateNodeMetadata(inputs, "input", "legal_action_mask", ShapeOrdMask);
        ValidateNodeMetadata(inputs, "input", "cheat_context", ShapeCheatCtx);
        ValidateNodeMetadata(inputs, "input", "character_style", ShapeStyle);
        ValidateNodeMetadata(inputs, "input", "cheat_option_features", ShapeCheatFeat);
        ValidateNodeMetadata(inputs, "input", "cheat_option_mask", ShapeCheatMask);

        ValidateNodeMetadata(outputs, "output", "ordinary_logits", ShapeOutOrd);
        ValidateNodeMetadata(outputs, "output", "cheat_logits", ShapeOutCheat);
        ValidateNodeMetadata(outputs, "output", "value", ShapeOutVal);
    }

    private static void ValidateNodeMetadata(
        IReadOnlyDictionary<string, NodeMetadata> map,
        string kind,
        string name,
        long[] expectedShape)
    {
        if (!map.TryGetValue(name, out NodeMetadata? meta))
        {
            throw new InvalidOperationException($"ONNX model is missing required {kind} tensor: {name}");
        }
        if (!meta.IsTensor || meta.ElementDataType != TensorElementType.Float)
        {
            throw new InvalidOperationException($"ONNX {kind} '{name}' must be float32 tensor, got {meta.ElementDataType} (IsTensor={meta.IsTensor}).");
        }
        int[] dims = meta.Dimensions;
        if (dims.Length != expectedShape.Length)
        {
            throw new InvalidOperationException($"ONNX {kind} '{name}' rank mismatch: got {dims.Length}, expected {expectedShape.Length}.");
        }
        if (dims[0] != -1 && dims[0] != expectedShape[0])
        {
            throw new InvalidOperationException($"ONNX {kind} '{name}' batch dimension mismatch: got {dims[0]}, expected -1 or {expectedShape[0]}.");
        }
        for (int i = 1; i < expectedShape.Length; i++)
        {
            if (dims[i] != expectedShape[i])
            {
                throw new InvalidOperationException($"ONNX {kind} '{name}' dim[{i}] mismatch: got {dims[i]}, expected {expectedShape[i]}.");
            }
        }
    }

    private static void AssertRuntimeOutputShape(OrtValue value, long[] expectedShape, string name)
    {
        OrtTensorTypeAndShapeInfo info = value.GetTensorTypeAndShape();
        if (info.ElementDataType != TensorElementType.Float)
        {
            throw new InvalidOperationException($"ONNX runtime output '{name}' element type mismatch: {info.ElementDataType}");
        }
        long[] shape = info.Shape;
        if (shape.Length != expectedShape.Length)
        {
            throw new InvalidOperationException($"ONNX runtime output '{name}' rank mismatch: got {shape.Length}, expected {expectedShape.Length}.");
        }
        for (int i = 0; i < expectedShape.Length; i++)
        {
            if (shape[i] != expectedShape[i])
            {
                throw new InvalidOperationException($"ONNX runtime output '{name}' shape[{i}] mismatch: got {shape[i]}, expected {expectedShape[i]}.");
            }
        }
    }
}
