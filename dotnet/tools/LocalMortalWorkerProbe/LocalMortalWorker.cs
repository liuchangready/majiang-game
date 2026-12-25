using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mahjong.LocalHost
{
    internal sealed class LocalMortalWorkerException : Exception, ILocalPolicyError
    {
        internal LocalMortalWorkerException(string? reason) : base("Local inference worker rejected a request.")
        {
            Reason = reason switch
            {
                "model_identity" => "MODEL_IDENTITY",
                "encoder_identity" => "ENCODER_IDENTITY",
                "model_contract" => "MODEL_CONTRACT",
                "runtime_unavailable" => "RUNTIME_UNAVAILABLE",
                "adapter_unavailable" => "ADAPTER_UNAVAILABLE",
                "model_unavailable" => "MODEL_UNAVAILABLE",
                "request_shape" => "REQUEST_SHAPE",
                "request_size" => "REQUEST_SIZE",
                "event_shape" => "EVENT_SHAPE",
                "event_visibility" => "EVENT_VISIBILITY",
                "hand_mismatch" => "HAND_MISMATCH",
                "candidate_mapping" => "CANDIDATE_MAPPING",
                "no_common_action" => "NO_COMMON_ACTION",
                "encoder_shape" => "ENCODER_SHAPE",
                "model_output" => "MODEL_OUTPUT",
                "invalid_or_unsupported_input" => "UNSUPPORTED_INPUT",
                _ => "WORKER_PROTOCOL_ERROR"
            };
        }

        public string Reason { get; }
    }

    internal readonly struct LocalMortalWorkerResult
    {
        internal LocalMortalWorkerResult(int index, int inferenceCalls) { Index = index; InferenceCalls = inferenceCalls; }
        internal int Index { get; }
        internal int InferenceCalls { get; }
        internal bool Inferred => InferenceCalls > 0;
    }

    /// <summary>
    /// Owns one local inference subprocess. Input must already be a seat-filtered
    /// request; this class deliberately has no access to authoritative state.
    /// </summary>
    internal sealed class LocalMortalWorker : IDisposable
    {
        internal const string ModelSha256 = "9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0";
        internal const string EncoderSha256 = "3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076";
        private readonly string _python;
        private readonly string _script;
        private readonly string _model;
        private readonly string? _testManagedBootstrap;
        private readonly string _encoderSha256;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private Process? _process;
        private bool _disposed;

        internal int? OwnedProcessIdForTest => _process?.Id;
        internal Func<Process, CancellationToken, Task>? AfterSendForTest { get; set; }

        internal LocalMortalWorker(string python, string script, string model, string? testManagedBootstrap = null, string? encoderShaOverrideForTest = null)
        {
            _python = RequirePath(python);
            _script = RequirePath(script);
            _model = RequirePath(model);
            _testManagedBootstrap = testManagedBootstrap == null ? null : RequirePath(testManagedBootstrap);
            _encoderSha256 = encoderShaOverrideForTest ?? EncoderSha256;
            if (_encoderSha256.Length != 64) throw new ArgumentException("Invalid encoder identity.");
        }

        internal async Task<LocalMortalWorkerResult> ChooseAsync(string seatFilteredJson, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(seatFilteredJson) || seatFilteredJson.Length > 1024 * 1024 ||
                seatFilteredJson.IndexOf('\n') >= 0 || seatFilteredJson.IndexOf('\r') >= 0)
                throw new InvalidDataException("Invalid worker request framing.");
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            CancellationToken operationToken = operation.Token;
            await _gate.WaitAsync(operationToken).ConfigureAwait(false);
            try
            {
                if (_disposed) throw new ObjectDisposedException(nameof(LocalMortalWorker));
                operationToken.ThrowIfCancellationRequested();
                Process process = EnsureStarted();
                using (operationToken.Register(() => StopOwnedProcess(process)))
                {
                    try
                    {
                        if (!process.HasExited && !process.StandardInput.AutoFlush)
                            process.StandardInput.AutoFlush = true;
                        if (!_ready)
                        {
                            Reply ready = await ReadReplyAsync(process).ConfigureAwait(false);
                            if (ready.Status == "startup_error") throw new LocalMortalWorkerException(ready.Reason);
                            if (ready.Status != "ready" || ready.ModelSha256 != ModelSha256 || ready.EncoderSha256 != _encoderSha256 || ready.PythonBits != 64)
                                throw new InvalidDataException("Worker startup failed identity verification.");
                            _ready = true;
                        }
                        operationToken.ThrowIfCancellationRequested();
                        await process.StandardInput.WriteLineAsync(seatFilteredJson).ConfigureAwait(false);
                        if (AfterSendForTest != null)
                            await AfterSendForTest(process, operationToken).ConfigureAwait(false);
                        Reply reply = await ReadReplyAsync(process).ConfigureAwait(false);
                        operationToken.ThrowIfCancellationRequested();
                        if (reply.Status == "error") throw new LocalMortalWorkerException(reply.Reason);
                        if (reply.Status != "ok" || !reply.Index.HasValue || !reply.Inferred.HasValue ||
                            !reply.InferenceCalls.HasValue || reply.InferenceCalls.Value < 0 || reply.InferenceCalls.Value > 3 ||
                            reply.Inferred.Value != (reply.InferenceCalls.Value > 0))
                            throw new InvalidDataException("Worker rejected the inference request.");
                        return new LocalMortalWorkerResult(reply.Index.Value, reply.InferenceCalls.Value);
                    }
                    catch (LocalMortalWorkerException error) when (_ready && error.Reason != "WORKER_PROTOCOL_ERROR" &&
                        !operationToken.IsCancellationRequested && !process.HasExited)
                    {
                        // A validated request rejection does not invalidate the loaded session.
                        throw;
                    }
                    catch
                    {
                        Reset(process);
                        operationToken.ThrowIfCancellationRequested();
                        throw;
                    }
                }
            }
            finally { _gate.Release(); }
        }

        private bool _ready;

        private Process EnsureStarted()
        {
            if (_process != null && !_process.HasExited) return _process;
            if (_process != null) Reset(_process);
            if (!File.Exists(_python)) throw new LocalMortalWorkerException("runtime_unavailable");
            if (_testManagedBootstrap == null && !File.Exists(_script)) throw new LocalMortalWorkerException("adapter_unavailable");
            if (_testManagedBootstrap == null && !File.Exists(_model)) throw new LocalMortalWorkerException("model_unavailable");
            var start = new ProcessStartInfo
            {
                FileName = _python,
                Arguments = (_testManagedBootstrap == null ? string.Empty : Quote(_testManagedBootstrap) + " ") +
                    "-B " + Quote(_script) + " " + Quote(_model),
                WorkingDirectory = Path.GetDirectoryName(_script)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            start.Environment["LOCAL_AI1300_EXPECT_ENCODER_SHA256"] = _encoderSha256;
            Process process = Process.Start(start) ?? throw new IOException("Worker failed to start.");
            _process = process;
            _ready = false;
            _ = DrainAsync(process.StandardError);
            return process;
        }

        private static async Task DrainAsync(StreamReader reader)
        {
            try
            {
                var buffer = new char[1024];
                while (await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false) != 0) { }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private static async Task<Reply> ReadReplyAsync(Process process)
        {
            string? line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (line == null) throw new EndOfStreamException("Worker closed its output.");
            if (line.Length > 4096) throw new InvalidDataException("Worker response too large.");
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(line));
                var serializer = new DataContractJsonSerializer(typeof(Reply));
                return (Reply)(serializer.ReadObject(stream) ?? throw new InvalidDataException("Empty worker response."));
            }
            catch (SerializationException)
            {
                throw new InvalidDataException("Invalid worker response.");
            }
        }

        private static string RequirePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf('"') >= 0 || path.IndexOf('\0') >= 0)
                throw new ArgumentException("Invalid worker path.");
            return Path.GetFullPath(path);
        }

        private static string Quote(string path) => "\"" + path + "\"";

        private static void StopOwnedProcess(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private void Reset(Process process)
        {
            StopOwnedProcess(process);
            try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
            if (ReferenceEquals(_process, process)) { _process = null; _ready = false; }
            process.Dispose();
        }

        public void Dispose()
        {
            _shutdown.Cancel();
            _gate.Wait();
            try
            {
                if (_disposed) return;
                _disposed = true;
                if (_process != null)
                {
                    Process process = _process;
                    try { process.StandardInput.Close(); } catch (InvalidOperationException) { }
                    if (!process.WaitForExit(2000)) StopOwnedProcess(process);
                    Reset(process);
                }
            }
            finally { _gate.Release(); }
        }

        [DataContract]
        private sealed class Reply
        {
            [DataMember(Name = "status")] public string? Status { get; set; }
            [DataMember(Name = "model_sha256")] public string? ModelSha256 { get; set; }
            [DataMember(Name = "encoder_sha256")] public string? EncoderSha256 { get; set; }
            [DataMember(Name = "python_bits")] public int? PythonBits { get; set; }
            [DataMember(Name = "index")] public int? Index { get; set; }
            [DataMember(Name = "inferred")] public bool? Inferred { get; set; }
            [DataMember(Name = "inference_calls")] public int? InferenceCalls { get; set; }
            [DataMember(Name = "reason")] public string? Reason { get; set; }
        }
    }
}
