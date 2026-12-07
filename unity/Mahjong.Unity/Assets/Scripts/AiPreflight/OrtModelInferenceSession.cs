#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;

namespace Mahjong.Unity.AiPreflight
{
    /// <summary>
    /// Inference session contract exposing execution and dispatch timing plus resource disposal state
    /// for Local Lite telemetry and lifecycle assertions.
    /// </summary>
    public interface ITimedModelInferenceSession : IModelInferenceSession, IDisposable
    {
        bool IsDisposed { get; }
        bool AreNativeResourcesDisposed { get; }
        double LastExecuteWithUploadReadbackMs { get; }
        double LastDispatchWaitMs { get; }
        string ModelFingerprintSha256 { get; }
    }

    /// <summary>
    /// ONNX Runtime C-API inference session for Windows x64 Standalone/Editor CPU execution.
    /// Executes directly on the calling background thread (no main-thread synchronization context wait)
    /// with pre-pinned managed buffers and per-run <c>OrtRunOptions.RunOptionsSetTerminate</c> cancellation.
    /// </summary>
    public sealed class OrtModelInferenceSession : ITimedModelInferenceSession
    {
        private const uint OrtApiVersion = 24;
        private const int OrtLoggingLevelWarning = 2;
        private const int OrtEnableAll = 99;
        private const int OrtArenaAllocator = 1;
        private const int OrtMemTypeDefault = 0;
        private const int OnnxTensorElementDataTypeFloat = 1;

        private static readonly string[] RequiredInputNames =
        {
            "board_features",
            "legal_action_features",
            "legal_action_mask",
            "cheat_context",
            "character_style",
            "cheat_option_features",
            "cheat_option_mask"
        };

        private static readonly string[] RequiredOutputNames =
        {
            "ordinary_logits",
            "cheat_logits",
            "value"
        };

        private readonly OrtNativeApi _api;
        private readonly object _execGate = new object();
        private readonly object _timingGate = new object();
        private readonly object _stateGate = new object();

        private IntPtr _session;
        private OrtRunCancelHandle? _activeCancelHandle;
        private int _inFlightCount;
        private bool _disposeRequested;

        internal Action? OnWorkerStateExitHandoffForTest { get; set; }

        private readonly float[][] _inputArrays;
        private readonly float[][] _outputArrays;
        private readonly GCHandle[] _inputPins;
        private readonly GCHandle[] _outputPins;
        private readonly IntPtr[] _inputNamePtrs;
        private readonly IntPtr[] _outputNamePtrs;
        private readonly IntPtr[] _inputValues;
        private readonly IntPtr[] _outputValues;
        private readonly TaskCompletionSource<bool> _drainedTcs =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        private double _lastExecuteMs;
        private double _lastDispatchWaitMs;
        private int _disposed;
        private int _releaseClaimed;
        private volatile bool _nativeResourcesDisposed;

        public string ModelVersion { get; }
        public string ModelFingerprintSha256 { get; }
        public string RuntimeVersion => _api.VersionString;
        public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public bool AreNativeResourcesDisposed => _nativeResourcesDisposed;

        public double LastExecuteWithUploadReadbackMs
        {
            get
            {
                lock (_timingGate)
                {
                    return _lastExecuteMs;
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

        public static bool EvaluateNativePlatformSupport(
            bool isWindowsOs,
            bool is64BitProcess,
            bool inUnityEditor,
            bool isWindowsEditor,
            bool isWindowsStandalonePlayer)
        {
            if (!isWindowsOs || !is64BitProcess)
            {
                return false;
            }

            if (inUnityEditor)
            {
                return isWindowsEditor;
            }

            return isWindowsStandalonePlayer;
        }

        public static bool IsNativeSupportedOnCurrentPlatform()
        {
            bool isWindowsOs = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            bool is64Bit = Environment.Is64BitProcess;
#if UNITY_EDITOR
            const bool inEditor = true;
#if UNITY_EDITOR_WIN
            const bool isWindowsEditor = true;
#else
            const bool isWindowsEditor = false;
#endif
#else
            const bool inEditor = false;
            const bool isWindowsEditor = false;
#endif
#if UNITY_STANDALONE_WIN
            const bool isWindowsPlayer = true;
#else
            const bool isWindowsPlayer = false;
#endif
            return EvaluateNativePlatformSupport(isWindowsOs, is64Bit, inEditor, isWindowsEditor, isWindowsPlayer);
        }

        public static bool TryProbeRuntime(out string version, out string error)
        {
            if (OrtNativeApi.TryGet(out OrtNativeApi? api, out error) && api != null)
            {
                version = api.VersionString;
                return true;
            }

            version = string.Empty;
            return false;
        }

        public OrtModelInferenceSession(
            byte[] onnxBytes,
            string modelVersion,
            string? compiledModelFingerprintSha256 = null)
        {
            if (onnxBytes == null || onnxBytes.Length == 0)
            {
                throw new ArgumentException("ONNX byte payload must be non-empty.", nameof(onnxBytes));
            }

            if (string.IsNullOrWhiteSpace(modelVersion))
            {
                throw new ArgumentException("Model version must be non-empty.", nameof(modelVersion));
            }

            if (!IsNativeSupportedOnCurrentPlatform())
            {
                throw new PlatformNotSupportedException("OrtModelInferenceSession supports Windows x64 Standalone/Editor only.");
            }

            if (!OrtNativeApi.TryGet(out OrtNativeApi? api, out string apiErr) || api == null)
            {
                throw new InvalidOperationException("Failed to initialize ONNX Runtime C API: " + apiErr);
            }

            _api = api;
            ModelVersion = modelVersion;
            ModelFingerprintSha256 = !string.IsNullOrWhiteSpace(compiledModelFingerprintSha256)
                ? compiledModelFingerprintSha256!
                : ComputeSha256Hex(onnxBytes);

            _inputArrays = new float[7][];
            _outputArrays = new float[3][];
            _inputPins = new GCHandle[7];
            _outputPins = new GCHandle[3];
            _inputNamePtrs = new IntPtr[7];
            _outputNamePtrs = new IntPtr[3];
            _inputValues = new IntPtr[7];
            _outputValues = new IntPtr[3];

            IntPtr sessionOptions = IntPtr.Zero;
            GCHandle onnxPin = default;
            try
            {
                _api.ThrowIfError(_api.CreateSessionOptions(out sessionOptions), "CreateSessionOptions");
                _api.ThrowIfError(_api.SetSessionGraphOptimizationLevel(sessionOptions, OrtEnableAll), "SetSessionGraphOptimizationLevel");
                _api.ThrowIfError(_api.SetIntraOpNumThreads(sessionOptions, 1), "SetIntraOpNumThreads");
                _api.ThrowIfError(_api.SetInterOpNumThreads(sessionOptions, 1), "SetInterOpNumThreads");

                onnxPin = GCHandle.Alloc(onnxBytes, GCHandleType.Pinned);
                _api.ThrowIfError(
                    _api.CreateSessionFromArray(
                        _api.Env,
                        onnxPin.AddrOfPinnedObject(),
                        (UIntPtr)(ulong)onnxBytes.LongLength,
                        sessionOptions,
                        out _session),
                    "CreateSessionFromArray");
            }
            catch
            {
                ReleaseAllNativeResources();
                throw;
            }
            finally
            {
                if (onnxPin.IsAllocated)
                {
                    onnxPin.Free();
                }

                if (sessionOptions != IntPtr.Zero)
                {
                    _api.ReleaseSessionOptions(sessionOptions);
                }
            }

            try
            {
                ValidateSessionContract(_session);
                AllocatePinnedBuffersAndTensors();
            }
            catch
            {
                ReleaseAllNativeResources();
                throw;
            }
        }

        public IModelInferenceCancelHandle CreateCancelHandle()
        {
            if (IsDisposed)
            {
                var handle = new ManagedModelInferenceCancelHandle();
                handle.RequestTerminate();
                return handle;
            }

            return new OrtRunCancelHandle(_api);
        }

        public Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            if (buffers == null)
            {
                throw new ArgumentNullException(nameof(buffers));
            }

            if (IsDisposed)
            {
                return Task.FromResult(ModelInferenceOutcome.Failed("SESSION_DISPOSED"));
            }

            if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(ModelInferenceOutcome.Cancelled("PRE_RUN_CANCELED"));
            }

            // Directly execute on the calling thread without hopping onto UnitySynchronizationContext.
            lock (_timingGate)
            {
                _lastDispatchWaitMs = 0.0;
            }

            return Task.FromResult(ExecuteSynchronously(buffers, cancelHandle, cancellationToken));
        }

        private ModelInferenceOutcome ExecuteSynchronously(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle? cancelHandle,
            CancellationToken cancellationToken)
        {
            if (IsDisposed)
            {
                return ModelInferenceOutcome.Failed("SESSION_DISPOSED");
            }

            if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
            {
                return ModelInferenceOutcome.Cancelled("PRE_EXEC_CANCELED");
            }

            OrtRunCancelHandle? ownedRunHandle = cancelHandle as OrtRunCancelHandle;
            OrtRunCancelHandle? ephemeralRunHandle = null;
            OrtRunCancelHandle effectiveHandle = ownedRunHandle ?? (ephemeralRunHandle = new OrtRunCancelHandle(_api));

            CancellationTokenRegistration cancelReg = default;
            if (cancellationToken.CanBeCanceled)
            {
                cancelReg = cancellationToken.Register(static state =>
                {
                    ((OrtRunCancelHandle)state!).RequestTerminate();
                }, effectiveHandle);
            }

            lock (_execGate)
            {
                bool registeredInFlight = false;
                try
                {
                    if (IsDisposed)
                    {
                        return ModelInferenceOutcome.Failed("SESSION_DISPOSED");
                    }

                    if (effectiveHandle.IsTerminationRequested || cancellationToken.IsCancellationRequested)
                    {
                        return ModelInferenceOutcome.Cancelled("EXEC_CANCELED");
                    }

                    bool terminateImmediately;
                    lock (_stateGate)
                    {
                        if (_disposeRequested || IsDisposed)
                        {
                            return ModelInferenceOutcome.Failed("SESSION_DISPOSED");
                        }

                        _activeCancelHandle = effectiveHandle;
                        _inFlightCount++;
                        registeredInFlight = true;
                        terminateImmediately =
                            cancellationToken.IsCancellationRequested ||
                            (cancelHandle != null && cancelHandle.IsTerminationRequested);
                    }

                    if (terminateImmediately)
                    {
                        effectiveHandle.RequestTerminate();
                        return ModelInferenceOutcome.Cancelled("EXEC_CANCELED");
                    }

                    long execStart = Stopwatch.GetTimestamp();

                    CopyIntoPinnedInputs(buffers);

                    IntPtr status = _api.Run(
                        _session,
                        effectiveHandle.NativeRunOptions,
                        _inputNamePtrs,
                        _inputValues,
                        (UIntPtr)7,
                        _outputNamePtrs,
                        (UIntPtr)3,
                        _outputValues);

                    if (status != IntPtr.Zero)
                    {
                        int errCode = _api.GetErrorCode(status);
                        string msg = _api.ConsumeStatusMessage(status);
                        if (IsDisposed ||
                            effectiveHandle.IsTerminationRequested ||
                            cancellationToken.IsCancellationRequested ||
                            msg.IndexOf("Terminate", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return ModelInferenceOutcome.Cancelled("ORT_TERMINATED");
                        }

                        return ModelInferenceOutcome.Failed("ORT_RUN_ERROR_" + errCode + ":" + msg);
                    }

                    if (IsDisposed || effectiveHandle.IsTerminationRequested || cancellationToken.IsCancellationRequested)
                    {
                        return ModelInferenceOutcome.Cancelled("POST_EXEC_CANCELED");
                    }

                    Array.Copy(_outputArrays[0], 0, buffers.OrdinaryLogits, 0, AiFeatureEncoder.OrdinaryMaxActions);
                    Array.Copy(_outputArrays[1], 0, buffers.CheatLogits, 0, AiFeatureEncoder.CheatTotalSlots);
                    buffers.Value[0] = _outputArrays[2][0];

                    double execMs = (Stopwatch.GetTimestamp() - execStart) * 1000.0 / Stopwatch.Frequency;
                    lock (_timingGate)
                    {
                        _lastExecuteMs = execMs;
                    }

                    return ModelInferenceOutcome.FromLogits();
                }
                catch (OperationCanceledException)
                {
                    return ModelInferenceOutcome.Cancelled("EXEC_CANCELED");
                }
                catch (Exception ex)
                {
                    return ModelInferenceOutcome.Failed("ORT_EXECUTE_ERROR:" + ex.GetType().Name);
                }
                finally
                {
                    cancelReg.Dispose();
                    ephemeralRunHandle?.Dispose();

                    // Atomic state transition for in-flight decrement + closing ownership handoff.
                    // Because Dispose() makes the symmetric transition under the exact same _stateGate,
                    // no Dispose() call arriving before OR after this lock can lose ownership.
                    bool workerOwnsRelease = false;
                    if (registeredInFlight)
                    {
                        lock (_stateGate)
                        {
                            if (ReferenceEquals(_activeCancelHandle, effectiveHandle))
                            {
                                _activeCancelHandle = null;
                            }

                            if (_inFlightCount > 0)
                            {
                                _inFlightCount--;
                            }

                            if (_disposeRequested && _inFlightCount == 0)
                            {
                                workerOwnsRelease = Interlocked.Exchange(ref _releaseClaimed, 1) == 0;
                            }
                        }
                    }

                    OnWorkerStateExitHandoffForTest?.Invoke();

                    if (workerOwnsRelease)
                    {
                        ReleaseAllNativeResourcesWithSignal();
                    }
                }
            }
        }

        private void CopyIntoPinnedInputs(AiEncodedBuffers buffers)
        {
            CopyFloats(buffers.BoardFeatures, _inputArrays[0], AiFeatureEncoder.BoardLength);
            CopyFloats(buffers.LegalActionFeatures, _inputArrays[1], AiFeatureEncoder.LegalActionFeaturesLength);
            CopyFloats(buffers.LegalActionMask, _inputArrays[2], AiFeatureEncoder.LegalActionMaskLength);
            CopyFloats(buffers.CheatContext, _inputArrays[3], AiFeatureEncoder.CheatContextDim);
            CopyFloats(buffers.CharacterStyle, _inputArrays[4], AiFeatureEncoder.StyleDim);
            CopyFloats(buffers.CheatOptionFeatures, _inputArrays[5], AiFeatureEncoder.CheatOptionFeaturesLength);
            CopyFloats(buffers.CheatOptionMask, _inputArrays[6], AiFeatureEncoder.CheatOptionMaskLength);
        }

        private static void CopyFloats(float[] source, float[] destination, int expectedLength)
        {
            if (source == null || source.Length != expectedLength)
            {
                throw new InvalidOperationException("Unexpected encoded buffer length.");
            }

            Buffer.BlockCopy(source, 0, destination, 0, expectedLength * sizeof(float));
        }

        private void ValidateSessionContract(IntPtr session)
        {
            _api.ThrowIfError(_api.SessionGetInputCount(session, out UIntPtr inputCount), "SessionGetInputCount");
            if ((ulong)inputCount != (ulong)RequiredInputNames.Length)
            {
                throw new InvalidOperationException($"ORT input count mismatch: expected={RequiredInputNames.Length}, actual={(ulong)inputCount}");
            }

            _api.ThrowIfError(_api.SessionGetOutputCount(session, out UIntPtr outputCount), "SessionGetOutputCount");
            if ((ulong)outputCount != (ulong)RequiredOutputNames.Length)
            {
                throw new InvalidOperationException($"ORT output count mismatch: expected={RequiredOutputNames.Length}, actual={(ulong)outputCount}");
            }

            _api.ThrowIfError(_api.GetAllocatorWithDefaultOptions(out IntPtr allocator), "GetAllocatorWithDefaultOptions");

            var actualInputs = new HashSet<string>(StringComparer.Ordinal);
            for (ulong i = 0; i < (ulong)inputCount; i++)
            {
                _api.ThrowIfError(_api.SessionGetInputName(session, (UIntPtr)i, allocator, out IntPtr namePtr), "SessionGetInputName");
                try
                {
                    actualInputs.Add(OrtNativeApi.ReadUtf8AndNullTerminate(namePtr));
                }
                finally
                {
                    if (namePtr != IntPtr.Zero)
                    {
                        IntPtr freeStatus = _api.AllocatorFree(allocator, namePtr);
                        if (freeStatus != IntPtr.Zero)
                        {
                            _api.ReleaseStatus(freeStatus);
                        }
                    }
                }
            }

            foreach (string required in RequiredInputNames)
            {
                if (!actualInputs.Contains(required))
                {
                    throw new InvalidOperationException("Missing ORT model input tensor: " + required);
                }
            }

            var actualOutputs = new HashSet<string>(StringComparer.Ordinal);
            for (ulong i = 0; i < (ulong)outputCount; i++)
            {
                _api.ThrowIfError(_api.SessionGetOutputName(session, (UIntPtr)i, allocator, out IntPtr namePtr), "SessionGetOutputName");
                try
                {
                    actualOutputs.Add(OrtNativeApi.ReadUtf8AndNullTerminate(namePtr));
                }
                finally
                {
                    if (namePtr != IntPtr.Zero)
                    {
                        IntPtr freeStatus = _api.AllocatorFree(allocator, namePtr);
                        if (freeStatus != IntPtr.Zero)
                        {
                            _api.ReleaseStatus(freeStatus);
                        }
                    }
                }
            }

            foreach (string required in RequiredOutputNames)
            {
                if (!actualOutputs.Contains(required))
                {
                    throw new InvalidOperationException("Missing ORT model output tensor: " + required);
                }
            }
        }

        private void AllocatePinnedBuffersAndTensors()
        {
            long[][] inShapes =
            {
                new long[] { 1, AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes },
                new long[] { 1, AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim },
                new long[] { 1, AiFeatureEncoder.OrdinaryMaxActions },
                new long[] { 1, AiFeatureEncoder.CheatContextDim },
                new long[] { 1, AiFeatureEncoder.StyleDim },
                new long[] { 1, AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim },
                new long[] { 1, AiFeatureEncoder.CheatTotalSlots }
            };

            int[] inLengths =
            {
                AiFeatureEncoder.BoardLength,
                AiFeatureEncoder.LegalActionFeaturesLength,
                AiFeatureEncoder.LegalActionMaskLength,
                AiFeatureEncoder.CheatContextDim,
                AiFeatureEncoder.StyleDim,
                AiFeatureEncoder.CheatOptionFeaturesLength,
                AiFeatureEncoder.CheatOptionMaskLength
            };

            for (int i = 0; i < 7; i++)
            {
                _inputNamePtrs[i] = AllocUtf8String(RequiredInputNames[i]);
                _inputArrays[i] = new float[inLengths[i]];
                _inputPins[i] = GCHandle.Alloc(_inputArrays[i], GCHandleType.Pinned);
                _api.ThrowIfError(
                    _api.CreateTensorWithDataAsOrtValue(
                        _api.CpuMemoryInfo,
                        _inputPins[i].AddrOfPinnedObject(),
                        (UIntPtr)(ulong)(inLengths[i] * sizeof(float)),
                        inShapes[i],
                        (UIntPtr)(ulong)inShapes[i].Length,
                        OnnxTensorElementDataTypeFloat,
                        out _inputValues[i]),
                    "CreateInputOrtValue:" + RequiredInputNames[i]);
            }

            long[][] outShapes =
            {
                new long[] { 1, AiFeatureEncoder.OrdinaryMaxActions },
                new long[] { 1, AiFeatureEncoder.CheatTotalSlots },
                new long[] { 1, 1 }
            };

            int[] outLengths =
            {
                AiFeatureEncoder.OrdinaryMaxActions,
                AiFeatureEncoder.CheatTotalSlots,
                1
            };

            for (int i = 0; i < 3; i++)
            {
                _outputNamePtrs[i] = AllocUtf8String(RequiredOutputNames[i]);
                _outputArrays[i] = new float[outLengths[i]];
                _outputPins[i] = GCHandle.Alloc(_outputArrays[i], GCHandleType.Pinned);
                _api.ThrowIfError(
                    _api.CreateTensorWithDataAsOrtValue(
                        _api.CpuMemoryInfo,
                        _outputPins[i].AddrOfPinnedObject(),
                        (UIntPtr)(ulong)(outLengths[i] * sizeof(float)),
                        outShapes[i],
                        (UIntPtr)(ulong)outShapes[i].Length,
                        OnnxTensorElementDataTypeFloat,
                        out _outputValues[i]),
                    "CreateOutputOrtValue:" + RequiredOutputNames[i]);
            }
        }

        private static IntPtr AllocUtf8String(string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            IntPtr ptr = Marshal.AllocHGlobal(utf8.Length + 1);
            Marshal.Copy(utf8, 0, ptr, utf8.Length);
            Marshal.WriteByte(ptr, utf8.Length, 0);
            return ptr;
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(data);
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }

        public void Dispose()
        {
            bool disposeOwnsRelease = false;
            OrtRunCancelHandle? activeHandle;
            lock (_stateGate)
            {
                if (_disposeRequested)
                {
                    return;
                }

                _disposeRequested = true;
                Interlocked.Exchange(ref _disposed, 1);
                activeHandle = _activeCancelHandle;
                if (_inFlightCount == 0)
                {
                    disposeOwnsRelease = Interlocked.Exchange(ref _releaseClaimed, 1) == 0;
                }
            }

            activeHandle?.RequestTerminate();

            if (disposeOwnsRelease)
            {
                ReleaseAllNativeResourcesWithSignal();
            }
        }

        public Task<bool> WaitForNativeDrainAsync(TimeSpan timeout)
        {
            if (AreNativeResourcesDisposed)
            {
                return Task.FromResult(true);
            }

            if (timeout <= TimeSpan.Zero)
            {
                return Task.FromResult(AreNativeResourcesDisposed);
            }

            return WaitForNativeDrainCoreAsync(timeout);
        }

        private async Task<bool> WaitForNativeDrainCoreAsync(TimeSpan timeout)
        {
            Task drained = _drainedTcs.Task;
            Task completed = await Task.WhenAny(drained, Task.Delay(timeout)).ConfigureAwait(false);
            return ReferenceEquals(completed, drained) || AreNativeResourcesDisposed;
        }

        private void ReleaseAllNativeResourcesWithSignal()
        {
            try
            {
                ReleaseAllNativeResources();
            }
            finally
            {
                _drainedTcs.TrySetResult(true);
            }
        }

        private void ReleaseAllNativeResources()
        {
            for (int i = 0; i < _inputValues.Length; i++)
            {
                if (_inputValues[i] != IntPtr.Zero)
                {
                    _api.ReleaseValue(_inputValues[i]);
                    _inputValues[i] = IntPtr.Zero;
                }

                if (_inputPins[i].IsAllocated)
                {
                    _inputPins[i].Free();
                }

                if (_inputNamePtrs[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_inputNamePtrs[i]);
                    _inputNamePtrs[i] = IntPtr.Zero;
                }
            }

            for (int i = 0; i < _outputValues.Length; i++)
            {
                if (_outputValues[i] != IntPtr.Zero)
                {
                    _api.ReleaseValue(_outputValues[i]);
                    _outputValues[i] = IntPtr.Zero;
                }

                if (_outputPins[i].IsAllocated)
                {
                    _outputPins[i].Free();
                }

                if (_outputNamePtrs[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_outputNamePtrs[i]);
                    _outputNamePtrs[i] = IntPtr.Zero;
                }
            }

            if (_session != IntPtr.Zero)
            {
                _api.ReleaseSession(_session);
                _session = IntPtr.Zero;
            }

            _nativeResourcesDisposed = true;
        }

        private sealed class OrtRunCancelHandle : IModelInferenceCancelHandle
        {
            private readonly OrtNativeApi _api;
            private readonly object _gate = new object();
            private IntPtr _runOptions;
            private int _terminated;
            private int _disposed;

            public OrtRunCancelHandle(OrtNativeApi api)
            {
                _api = api;
                _api.ThrowIfError(_api.CreateRunOptions(out _runOptions), "CreateRunOptions");
            }

            public IntPtr NativeRunOptions => Volatile.Read(ref _disposed) == 0 ? _runOptions : IntPtr.Zero;
            public bool IsTerminationRequested => Volatile.Read(ref _terminated) != 0;

            public void RequestTerminate()
            {
                if (Interlocked.Exchange(ref _terminated, 1) != 0)
                {
                    return;
                }

                lock (_gate)
                {
                    if (_disposed == 0 && _runOptions != IntPtr.Zero)
                    {
                        IntPtr status = _api.RunOptionsSetTerminate(_runOptions);
                        if (status != IntPtr.Zero)
                        {
                            _api.ReleaseStatus(status);
                        }
                    }
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                lock (_gate)
                {
                    if (_runOptions != IntPtr.Zero)
                    {
                        _api.ReleaseRunOptions(_runOptions);
                        _runOptions = IntPtr.Zero;
                    }
                }
            }
        }

        private sealed class OrtNativeApi
        {
            [DllImport("onnxruntime", CallingConvention = CallingConvention.Winapi, EntryPoint = "OrtGetApiBase")]
            private static extern IntPtr NativeOrtGetApiBase();

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr GetApiDelegate(uint version);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr GetVersionStringDelegate();

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate int GetErrorCodeDelegate(IntPtr status);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr GetErrorMessageDelegate(IntPtr status);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr CreateEnvDelegate(int logSeverityLevel, IntPtr logIdUtf8, out IntPtr env);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr DisableTelemetryEventsDelegate(IntPtr env);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr CreateSessionFromArrayDelegate(
                IntPtr env,
                IntPtr modelData,
                UIntPtr modelDataLength,
                IntPtr sessionOptions,
                out IntPtr session);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr RunDelegate(
                IntPtr session,
                IntPtr runOptions,
                IntPtr[] inputNames,
                IntPtr[] inputs,
                UIntPtr inputLen,
                IntPtr[] outputNames,
                UIntPtr outputNamesLen,
                IntPtr[] outputs);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr CreateSessionOptionsDelegate(out IntPtr options);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr SetSessionGraphOptimizationLevelDelegate(IntPtr options, int level);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr SetIntraOpNumThreadsDelegate(IntPtr options, int intraOpNumThreads);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr SetInterOpNumThreadsDelegate(IntPtr options, int interOpNumThreads);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr SessionGetCountDelegate(IntPtr session, out UIntPtr outCount);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr SessionGetNameDelegate(IntPtr session, UIntPtr index, IntPtr allocator, out IntPtr value);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr CreateRunOptionsDelegate(out IntPtr outRunOptions);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr RunOptionsSetTerminateDelegate(IntPtr runOptions);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr CreateTensorWithDataAsOrtValueDelegate(
                IntPtr memInfo,
                IntPtr pData,
                UIntPtr pDataLen,
                long[] shape,
                UIntPtr shapeLen,
                int elementType,
                out IntPtr outValue);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate IntPtr CreateCpuMemoryInfoDelegate(int allocatorType, int memType, out IntPtr outMemInfo);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr AllocatorFreeDelegate(IntPtr allocator, IntPtr ptr);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr GetAllocatorWithDefaultOptionsDelegate(out IntPtr allocator);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate void ReleaseObjectDelegate(IntPtr handle);

            private static readonly object InitGate = new object();
            private static OrtNativeApi? _singleton;
            private static string _singletonError = string.Empty;

            public readonly IntPtr Env;
            public readonly IntPtr CpuMemoryInfo;
            public readonly string VersionString;

            public readonly GetErrorCodeDelegate GetErrorCode;
            private readonly GetErrorMessageDelegate _getErrorMessage;
            public readonly CreateSessionFromArrayDelegate CreateSessionFromArray;
            public readonly RunDelegate Run;
            public readonly CreateSessionOptionsDelegate CreateSessionOptions;
            public readonly SetSessionGraphOptimizationLevelDelegate SetSessionGraphOptimizationLevel;
            public readonly SetIntraOpNumThreadsDelegate SetIntraOpNumThreads;
            public readonly SetInterOpNumThreadsDelegate SetInterOpNumThreads;
            public readonly SessionGetCountDelegate SessionGetInputCount;
            public readonly SessionGetCountDelegate SessionGetOutputCount;
            public readonly SessionGetNameDelegate SessionGetInputName;
            public readonly SessionGetNameDelegate SessionGetOutputName;
            public readonly CreateRunOptionsDelegate CreateRunOptions;
            public readonly RunOptionsSetTerminateDelegate RunOptionsSetTerminate;
            public readonly CreateTensorWithDataAsOrtValueDelegate CreateTensorWithDataAsOrtValue;
            public readonly AllocatorFreeDelegate AllocatorFree;
            public readonly GetAllocatorWithDefaultOptionsDelegate GetAllocatorWithDefaultOptions;
            public readonly ReleaseObjectDelegate ReleaseStatus;
            public readonly ReleaseObjectDelegate ReleaseSession;
            public readonly ReleaseObjectDelegate ReleaseValue;
            public readonly ReleaseObjectDelegate ReleaseRunOptions;
            public readonly ReleaseObjectDelegate ReleaseSessionOptions;

            private OrtNativeApi()
            {
                IntPtr apiBase = NativeOrtGetApiBase();
                if (apiBase == IntPtr.Zero)
                {
                    throw new InvalidOperationException("OrtGetApiBase returned null.");
                }

                var getApi = ReadSlot<GetApiDelegate>(apiBase, 0);
                var getVer = ReadSlot<GetVersionStringDelegate>(apiBase, 1);
                IntPtr verPtr = getVer();
                VersionString = verPtr != IntPtr.Zero ? ReadUtf8AndNullTerminate(verPtr) : "unknown";

                IntPtr api = getApi(OrtApiVersion);
                if (api == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"OrtApiBase.GetApi({OrtApiVersion}) returned null for onnxruntime {VersionString}.");
                }

                // Exact slot indices from onnxruntime_c_api.h (v1.24.4)
                GetErrorCode = ReadSlot<GetErrorCodeDelegate>(api, 1);
                _getErrorMessage = ReadSlot<GetErrorMessageDelegate>(api, 2);
                var createEnv = ReadSlot<CreateEnvDelegate>(api, 3);
                var disableTelemetry = ReadSlot<DisableTelemetryEventsDelegate>(api, 6);
                CreateSessionFromArray = ReadSlot<CreateSessionFromArrayDelegate>(api, 8);
                Run = ReadSlot<RunDelegate>(api, 9);
                CreateSessionOptions = ReadSlot<CreateSessionOptionsDelegate>(api, 10);
                SetSessionGraphOptimizationLevel = ReadSlot<SetSessionGraphOptimizationLevelDelegate>(api, 23);
                SetIntraOpNumThreads = ReadSlot<SetIntraOpNumThreadsDelegate>(api, 24);
                SetInterOpNumThreads = ReadSlot<SetInterOpNumThreadsDelegate>(api, 25);
                SessionGetInputCount = ReadSlot<SessionGetCountDelegate>(api, 30);
                SessionGetOutputCount = ReadSlot<SessionGetCountDelegate>(api, 31);
                SessionGetInputName = ReadSlot<SessionGetNameDelegate>(api, 36);
                SessionGetOutputName = ReadSlot<SessionGetNameDelegate>(api, 37);
                CreateRunOptions = ReadSlot<CreateRunOptionsDelegate>(api, 39);
                RunOptionsSetTerminate = ReadSlot<RunOptionsSetTerminateDelegate>(api, 46);
                CreateTensorWithDataAsOrtValue = ReadSlot<CreateTensorWithDataAsOrtValueDelegate>(api, 49);
                var createCpuMemoryInfo = ReadSlot<CreateCpuMemoryInfoDelegate>(api, 69);
                AllocatorFree = ReadSlot<AllocatorFreeDelegate>(api, 76);
                GetAllocatorWithDefaultOptions = ReadSlot<GetAllocatorWithDefaultOptionsDelegate>(api, 78);
                ReleaseStatus = ReadSlot<ReleaseObjectDelegate>(api, 93);
                ReleaseSession = ReadSlot<ReleaseObjectDelegate>(api, 95);
                ReleaseValue = ReadSlot<ReleaseObjectDelegate>(api, 96);
                ReleaseRunOptions = ReadSlot<ReleaseObjectDelegate>(api, 97);
                ReleaseSessionOptions = ReadSlot<ReleaseObjectDelegate>(api, 100);

                IntPtr logId = AllocUtf8String("MahjongLocalLiteOrt");
                try
                {
                    ThrowIfError(createEnv(OrtLoggingLevelWarning, logId, out Env), "CreateEnv");
                }
                finally
                {
                    Marshal.FreeHGlobal(logId);
                }

                IntPtr telStatus = disableTelemetry(Env);
                if (telStatus != IntPtr.Zero)
                {
                    ReleaseStatus(telStatus);
                }

                ThrowIfError(createCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, out CpuMemoryInfo), "CreateCpuMemoryInfo");
            }

            public static bool TryGet(out OrtNativeApi? api, out string error)
            {
                if (_singleton != null)
                {
                    api = _singleton;
                    error = string.Empty;
                    return true;
                }

                lock (InitGate)
                {
                    if (_singleton != null)
                    {
                        api = _singleton;
                        error = string.Empty;
                        return true;
                    }

                    try
                    {
                        _singleton = new OrtNativeApi();
                        _singletonError = string.Empty;
                        api = _singleton;
                        error = string.Empty;
                        return true;
                    }
                    catch (Exception ex)
                    {
                        _singletonError = ex.GetType().Name + ": " + ex.Message;
                        api = null;
                        error = _singletonError;
                        return false;
                    }
                }
            }

            public void ThrowIfError(IntPtr status, string opName)
            {
                if (status == IntPtr.Zero)
                {
                    return;
                }

                int code = GetErrorCode(status);
                string message = ConsumeStatusMessage(status);
                throw new InvalidOperationException($"ORT native failure in {opName} (code={code}): {message}");
            }

            public string ConsumeStatusMessage(IntPtr status)
            {
                try
                {
                    IntPtr msgPtr = _getErrorMessage(status);
                    return msgPtr != IntPtr.Zero ? ReadUtf8AndNullTerminate(msgPtr) : "unknown error";
                }
                finally
                {
                    ReleaseStatus(status);
                }
            }

            public static string ReadUtf8AndNullTerminate(IntPtr ptr)
            {
                if (ptr == IntPtr.Zero)
                {
                    return string.Empty;
                }

                int len = 0;
                while (Marshal.ReadByte(ptr, len) != 0)
                {
                    len++;
                }

                if (len == 0)
                {
                    return string.Empty;
                }

                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }

            private static TDelegate ReadSlot<TDelegate>(IntPtr tablePtr, int slotIndex) where TDelegate : Delegate
            {
                IntPtr fnPtr = Marshal.ReadIntPtr(tablePtr, slotIndex * IntPtr.Size);
                if (fnPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"ORT API vtable slot {slotIndex} is null.");
                }

                return Marshal.GetDelegateForFunctionPointer<TDelegate>(fnPtr);
            }
        }

        public readonly struct OrtSelfTestOutcome
        {
            public OrtSelfTestOutcome(
                string bgStatus,
                double dispatchWaitMs,
                double executeMs,
                bool valueIsFinite,
                string cancelledStatus,
                string postDisposeStatus,
                string postDisposeReasonCode,
                bool disposedFlagsClean)
            {
                BgStatus = bgStatus;
                DispatchWaitMs = dispatchWaitMs;
                ExecuteMs = executeMs;
                ValueIsFinite = valueIsFinite;
                CancelledStatus = cancelledStatus;
                PostDisposeStatus = postDisposeStatus;
                PostDisposeReasonCode = postDisposeReasonCode;
                DisposedFlagsClean = disposedFlagsClean;
            }

            public string BgStatus { get; }
            public double DispatchWaitMs { get; }
            public double ExecuteMs { get; }
            public bool ValueIsFinite { get; }
            public string CancelledStatus { get; }
            public string PostDisposeStatus { get; }
            public string PostDisposeReasonCode { get; }
            public bool DisposedFlagsClean { get; }
        }

        public static OrtSelfTestOutcome RunSelfTestForTest(byte[] onnxBytes, string modelId)
        {
            using var session = new OrtModelInferenceSession(onnxBytes, modelId);
            if (session.IsDisposed || session.AreNativeResourcesDisposed)
            {
                throw new InvalidOperationException("Fresh OrtModelInferenceSession unexpectedly reported disposed.");
            }

            var buffers = new AiEncodedBuffers();
            buffers.LegalActionMask[0] = 1.0f;

            ModelInferenceOutcome bgOutcome = Task.Run(async () =>
            {
                using IModelInferenceCancelHandle cancel = session.CreateCancelHandle();
                return await session.RunAsync(buffers, cancel, CancellationToken.None).ConfigureAwait(false);
            }).GetAwaiter().GetResult();

            double dispatchWaitMs = session.LastDispatchWaitMs;
            double executeMs = session.LastExecuteWithUploadReadbackMs;
            bool valueIsFinite = !float.IsNaN(buffers.Value[0]) && !float.IsInfinity(buffers.Value[0]);

            ModelInferenceOutcome cancelledOutcome;
            using (IModelInferenceCancelHandle terminated = session.CreateCancelHandle())
            {
                terminated.RequestTerminate();
                cancelledOutcome = session.RunAsync(buffers, terminated, CancellationToken.None).GetAwaiter().GetResult();
            }

            session.Dispose();
            bool disposedClean = session.IsDisposed && session.AreNativeResourcesDisposed;

            using IModelInferenceCancelHandle postDisposeHandle = session.CreateCancelHandle();
            ModelInferenceOutcome postDisposeOutcome = session.RunAsync(buffers, postDisposeHandle, CancellationToken.None).GetAwaiter().GetResult();

            return new OrtSelfTestOutcome(
                bgOutcome.Status.ToString(),
                dispatchWaitMs,
                executeMs,
                valueIsFinite,
                cancelledOutcome.Status.ToString(),
                postDisposeOutcome.Status.ToString(),
                postDisposeOutcome.ReasonCode ?? string.Empty,
                disposedClean);
        }

        public readonly struct OrtBlockedDisposeSelfTestOutcome
        {
            public OrtBlockedDisposeSelfTestOutcome(
                string warmupStatus,
                bool disposeReturnedPromptly,
                double disposeElapsedMs,
                bool releasedWhileBlocked,
                bool cancelRequestedWhileBlocked,
                string unblockedOutcomeStatus,
                bool releasedAfterExit,
                bool drainCompletedAfterExit,
                string postDisposeStatus,
                string postDisposeReasonCode,
                int releaseSessionCallCount)
            {
                WarmupStatus = warmupStatus;
                DisposeReturnedPromptly = disposeReturnedPromptly;
                DisposeElapsedMs = disposeElapsedMs;
                ReleasedWhileBlocked = releasedWhileBlocked;
                CancelRequestedWhileBlocked = cancelRequestedWhileBlocked;
                UnblockedOutcomeStatus = unblockedOutcomeStatus;
                ReleasedAfterExit = releasedAfterExit;
                DrainCompletedAfterExit = drainCompletedAfterExit;
                PostDisposeStatus = postDisposeStatus;
                PostDisposeReasonCode = postDisposeReasonCode;
                ReleaseSessionCallCount = releaseSessionCallCount;
            }

            public string WarmupStatus { get; }
            public bool DisposeReturnedPromptly { get; }
            public double DisposeElapsedMs { get; }
            public bool ReleasedWhileBlocked { get; }
            public bool CancelRequestedWhileBlocked { get; }
            public string UnblockedOutcomeStatus { get; }
            public bool ReleasedAfterExit { get; }
            public bool DrainCompletedAfterExit { get; }
            public string PostDisposeStatus { get; }
            public string PostDisposeReasonCode { get; }
            public int ReleaseSessionCallCount { get; }
        }

        public sealed class BlockedDisposeTestHarness : IDisposable
        {
            private readonly OrtModelInferenceSession _session;
            private readonly AiEncodedBuffers _buffers = new AiEncodedBuffers();
            private readonly OrtNativeApi _api;
            private readonly System.Reflection.FieldInfo _runField;
            private readonly System.Reflection.FieldInfo _termField;
            private readonly System.Reflection.FieldInfo _relSessionField;
            private readonly OrtNativeApi.RunDelegate _origRun;
            private readonly OrtNativeApi.RunOptionsSetTerminateDelegate _origTerm;
            private readonly OrtNativeApi.ReleaseObjectDelegate _origRelSession;
            private readonly ManualResetEventSlim _enteredRun = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim _releaseRunGate = new ManualResetEventSlim(false);
            private int _terminateCalled;
            private int _releaseSessionCount;

            private string _blockedRunStatus = string.Empty;

            public string WarmupStatus { get; }
            public Task? BlockedRunTask { get; private set; }
            public string BlockedRunStatus => _blockedRunStatus;
            public bool EnteredRun => _enteredRun.IsSet;
            public bool IsSessionDisposed => _session.IsDisposed;
            public bool AreNativeResourcesDisposed => _session.AreNativeResourcesDisposed;
            public bool CancelRequested => Volatile.Read(ref _terminateCalled) != 0;
            public int ReleaseSessionCount => Volatile.Read(ref _releaseSessionCount);

            public BlockedDisposeTestHarness(byte[] onnxBytes, string modelId)
            {
                _session = new OrtModelInferenceSession(onnxBytes, modelId);
                _buffers.LegalActionMask[0] = 1.0f;
                using (IModelInferenceCancelHandle warmupCancel = _session.CreateCancelHandle())
                {
                    WarmupStatus = _session.RunAsync(_buffers, warmupCancel, CancellationToken.None).GetAwaiter().GetResult().Status.ToString();
                }

                _runField = typeof(OrtNativeApi).GetField(nameof(OrtNativeApi.Run))!;
                _termField = typeof(OrtNativeApi).GetField(nameof(OrtNativeApi.RunOptionsSetTerminate))!;
                _relSessionField = typeof(OrtNativeApi).GetField(nameof(OrtNativeApi.ReleaseSession))!;
                _api = _session._api;
                _origRun = (OrtNativeApi.RunDelegate)_runField.GetValue(_api)!;
                _origTerm = (OrtNativeApi.RunOptionsSetTerminateDelegate)_termField.GetValue(_api)!;
                _origRelSession = (OrtNativeApi.ReleaseObjectDelegate)_relSessionField.GetValue(_api)!;

                OrtNativeApi.RunDelegate hookedRun = (s, ro, inN, inV, inC, outN, outC, outV) =>
                {
                    _enteredRun.Set();
                    _releaseRunGate.Wait(TimeSpan.FromSeconds(10));
                    return _origRun(s, ro, inN, inV, inC, outN, outC, outV);
                };
                OrtNativeApi.RunOptionsSetTerminateDelegate hookedTerm = ro =>
                {
                    Interlocked.Exchange(ref _terminateCalled, 1);
                    return _origTerm(ro);
                };
                OrtNativeApi.ReleaseObjectDelegate hookedRelSession = s =>
                {
                    Interlocked.Increment(ref _releaseSessionCount);
                    _origRelSession(s);
                };

                _runField.SetValue(_api, hookedRun);
                _termField.SetValue(_api, hookedTerm);
                _relSessionField.SetValue(_api, hookedRelSession);
            }

            public void StartBlockedRun()
            {
                BlockedRunTask = Task.Run(async () =>
                {
                    ModelInferenceOutcome outcome = await _session.RunAsync(_buffers, null!, CancellationToken.None).ConfigureAwait(false);
                    _blockedRunStatus = outcome.Status.ToString();
                });
            }

            public double DisposeSessionOnCallerThread()
            {
                long start = Stopwatch.GetTimestamp();
                _session.Dispose();
                return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            }

            public void ReleaseBlockedRun() => _releaseRunGate.Set();
            public Task<bool> WaitForNativeDrainAsync(TimeSpan timeout) => _session.WaitForNativeDrainAsync(timeout);

            public (string Status, string ReasonCode) RunPostDisposeProbe()
            {
                using IModelInferenceCancelHandle h = _session.CreateCancelHandle();
                ModelInferenceOutcome outcome = _session.RunAsync(_buffers, h, CancellationToken.None).GetAwaiter().GetResult();
                return (outcome.Status.ToString(), outcome.ReasonCode ?? string.Empty);
            }

            public void Dispose()
            {
                _releaseRunGate.Set();
                try { BlockedRunTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
                _session.Dispose();
                _runField.SetValue(_api, _origRun);
                _termField.SetValue(_api, _origTerm);
                _relSessionField.SetValue(_api, _origRelSession);
                _enteredRun.Dispose();
                _releaseRunGate.Dispose();
            }
        }

        public static OrtBlockedDisposeSelfTestOutcome RunBlockedDisposeSelfTestForTest(byte[] onnxBytes, string modelId)
        {
            using var harness = new BlockedDisposeTestHarness(onnxBytes, modelId);
            harness.StartBlockedRun();
            DateTime enteredDeadline = DateTime.UtcNow.AddSeconds(5);
            while (!harness.EnteredRun && DateTime.UtcNow < enteredDeadline)
            {
                Thread.Sleep(5);
            }
            if (!harness.EnteredRun)
            {
                throw new TimeoutException("Blocked native Run hook was never entered.");
            }

            double disposeElapsedMs = harness.DisposeSessionOnCallerThread();
            bool disposeReturnedPromptly = disposeElapsedMs < 500.0;
            bool releasedWhileBlocked = harness.AreNativeResourcesDisposed || harness.ReleaseSessionCount > 0;
            bool cancelRequestedWhileBlocked = harness.CancelRequested;

            harness.ReleaseBlockedRun();
            if (!harness.BlockedRunTask!.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("Blocked ORT run did not complete after gate release.");
            }

            bool drainCompletedAfterExit = harness.WaitForNativeDrainAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            bool releasedAfterExit = harness.AreNativeResourcesDisposed;
            (string postStatus, string postReason) = harness.RunPostDisposeProbe();

            return new OrtBlockedDisposeSelfTestOutcome(
                harness.WarmupStatus,
                disposeReturnedPromptly,
                disposeElapsedMs,
                releasedWhileBlocked,
                cancelRequestedWhileBlocked,
                harness.BlockedRunStatus,
                releasedAfterExit,
                drainCompletedAfterExit,
                postStatus,
                postReason,
                harness.ReleaseSessionCount);
        }

        public readonly struct OrtHandoffDisposeSelfTestOutcome
        {
            public OrtHandoffDisposeSelfTestOutcome(
                string runStatus,
                bool disposeSucceededWhileWorkerHeldExecGate,
                bool releasedAfterDisposeInHandoffWindow,
                bool drainedAfterDisposeInHandoffWindow,
                int releaseSessionCallCount,
                bool repeatedDisposeClean,
                bool idleDisposeImmediate)
            {
                RunStatus = runStatus;
                DisposeSucceededWhileWorkerHeldExecGate = disposeSucceededWhileWorkerHeldExecGate;
                ReleasedAfterDisposeInHandoffWindow = releasedAfterDisposeInHandoffWindow;
                DrainedAfterDisposeInHandoffWindow = drainedAfterDisposeInHandoffWindow;
                ReleaseSessionCallCount = releaseSessionCallCount;
                RepeatedDisposeClean = repeatedDisposeClean;
                IdleDisposeImmediate = idleDisposeImmediate;
            }

            public string RunStatus { get; }
            public bool DisposeSucceededWhileWorkerHeldExecGate { get; }
            public bool ReleasedAfterDisposeInHandoffWindow { get; }
            public bool DrainedAfterDisposeInHandoffWindow { get; }
            public int ReleaseSessionCallCount { get; }
            public bool RepeatedDisposeClean { get; }
            public bool IdleDisposeImmediate { get; }
        }

        public static OrtHandoffDisposeSelfTestOutcome RunHandoffDisposeSelfTestForTest(byte[] onnxBytes, string modelId)
        {
            // Verify idle unstarted session Dispose immediately releases without blocking.
            bool idleDisposeImmediate;
            using (var idleSession = new OrtModelInferenceSession(onnxBytes, modelId))
            {
                idleSession.Dispose();
                idleDisposeImmediate = idleSession.IsDisposed && idleSession.AreNativeResourcesDisposed &&
                    idleSession.WaitForNativeDrainAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            }

            using var session = new OrtModelInferenceSession(onnxBytes, modelId);
            var api = session._api;
            var relSessionField = typeof(OrtNativeApi).GetField(nameof(OrtNativeApi.ReleaseSession))!;
            var origRelSession = (OrtNativeApi.ReleaseObjectDelegate)relSessionField.GetValue(api)!;
            int releaseCount = 0;
            OrtNativeApi.ReleaseObjectDelegate hookedRelSession = s =>
            {
                Interlocked.Increment(ref releaseCount);
                origRelSession(s);
            };
            relSessionField.SetValue(api, hookedRelSession);

            using var workerAtHandoff = new ManualResetEventSlim(false);
            using var allowWorkerExitMonitor = new ManualResetEventSlim(false);
            session.OnWorkerStateExitHandoffForTest = () =>
            {
                workerAtHandoff.Set();
                if (!allowWorkerExitMonitor.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("Timed out waiting inside handoff hook.");
                }
            };

            try
            {
                var buffers = new AiEncodedBuffers();
                buffers.LegalActionMask[0] = 1.0f;
                Task<ModelInferenceOutcome> runTask = Task.Run(() =>
                    session.RunAsync(buffers, null!, CancellationToken.None));

                if (!workerAtHandoff.Wait(TimeSpan.FromSeconds(5)))
                {
                    throw new TimeoutException("Worker never reached OnWorkerStateExitHandoffForTest.");
                }

                // Invoke Dispose() during the exact handoff window AFTER worker decremented _inFlightCount
                // and exited _stateGate, BEFORE worker exited _execGate.
                session.Dispose();
                bool disposeOk = session.IsDisposed;
                bool releasedInWindow = session.AreNativeResourcesDisposed;
                bool drainedInWindow = session.WaitForNativeDrainAsync(TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult();

                // Repeated concurrent/idempotent Dispose must stay safe and never double-release.
                session.Dispose();
                session.Dispose();

                allowWorkerExitMonitor.Set();
                ModelInferenceOutcome outcome = runTask.Wait(TimeSpan.FromSeconds(5))
                    ? runTask.Result
                    : throw new TimeoutException("Worker failed to finish after exiting handoff hook.");

                bool drainFinal = session.WaitForNativeDrainAsync(TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult();
                return new OrtHandoffDisposeSelfTestOutcome(
                    outcome.Status.ToString(),
                    disposeOk,
                    releasedInWindow && session.AreNativeResourcesDisposed,
                    drainedInWindow && drainFinal,
                    Volatile.Read(ref releaseCount),
                    Volatile.Read(ref releaseCount) == 1 && session.IsDisposed,
                    idleDisposeImmediate);
            }
            finally
            {
                allowWorkerExitMonitor.Set();
                relSessionField.SetValue(api, origRelSession);
            }
        }
    }
}
