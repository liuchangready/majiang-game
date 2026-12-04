using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Microsoft.ML.OnnxRuntime;

namespace CheatAiBatchRunner;

internal sealed class OnnxModelValidationException : Exception
{
    public OnnxModelValidationException(int exitCode, string message, Exception? inner = null)
        : base(message, inner)
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}

internal sealed class OnnxCandidateLoadRequest
{
    public string? ModelDir { get; init; }
    public string? ModelManifestPath { get; init; }
    public string? OnnxModelPath { get; init; }
    public string? ContractManifestPath { get; init; }
    public int IntraOpNumThreads { get; init; } = 1;
    public int InterOpNumThreads { get; init; } = 1;
}

internal sealed class ValidatedOnnxModelInfo
{
    public required string ModelId { get; init; }
    public required string ManifestSchemaVersion { get; init; }
    public required string ManifestPath { get; init; }
    public required string ManifestSha256 { get; init; }
    public required string OnnxPath { get; init; }
    public required long OnnxSizeBytes { get; init; }
    public required string OnnxSha256 { get; init; }
    public required string ContractManifestPath { get; init; }
    public required string ContractSchemaVersion { get; init; }
    public required int ContractLayoutVersion { get; init; }
    public required int ContractFeatureVersion { get; init; }
    public required int ContractCapabilityVersion { get; init; }
    public required string ContractManifestSha256 { get; init; }
    public required int IntraOpNumThreads { get; init; }
    public required int InterOpNumThreads { get; init; }
    public required double ColdLoadMs { get; init; }
    public required int WarmupRuns { get; init; }
    public required double WarmupMaxMs { get; init; }
}

internal sealed class ValidatedOnnxSessionHandle : IDisposable
{
    private int _disposed;

    public ValidatedOnnxSessionHandle(OnnxRuntimeModelInferenceSession session, ValidatedOnnxModelInfo info)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        Info = info ?? throw new ArgumentNullException(nameof(info));
    }

    public OnnxRuntimeModelInferenceSession Session { get; }
    public ValidatedOnnxModelInfo Info { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Session.Dispose();
        }
    }
}

internal static class OnnxCandidateModelLoader
{
    private const string ExpectedManifestSchemaVersion = "ai-model-manifest-v1";
    private const string EmbeddedContractResourceName = "ai-tensor-contract-v1.manifest.v1.json";
    private const string TrustedFrozenV1ContractSha256 = "3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1";

    private static readonly (string Name, int[] SingleShape)[] ExpectedInputs =
    {
        ("board_features", new[] { AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes }),
        ("legal_action_features", new[] { AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim }),
        ("legal_action_mask", new[] { AiFeatureEncoder.OrdinaryMaxActions }),
        ("cheat_context", new[] { AiFeatureEncoder.CheatContextDim }),
        ("character_style", new[] { AiFeatureEncoder.StyleDim }),
        ("cheat_option_features", new[] { AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim }),
        ("cheat_option_mask", new[] { AiFeatureEncoder.CheatTotalSlots }),
    };

    private static readonly (string Name, int[] SingleShape)[] ExpectedOutputs =
    {
        ("ordinary_logits", new[] { AiFeatureEncoder.OrdinaryMaxActions }),
        ("cheat_logits", new[] { AiFeatureEncoder.CheatTotalSlots }),
        ("value", new[] { 1 }),
    };

    public static async Task<ValidatedOnnxSessionHandle> ValidateAndLoadAsync(
        OnnxCandidateLoadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.IntraOpNumThreads < 1)
        {
            throw new OnnxModelValidationException(2, "ERROR: --onnx-intra-op-threads must be >= 1.");
        }

        if (request.InterOpNumThreads < 1)
        {
            throw new OnnxModelValidationException(2, "ERROR: --onnx-inter-op-threads must be >= 1.");
        }

        bool hasDir = !string.IsNullOrWhiteSpace(request.ModelDir);
        bool hasManifest = !string.IsNullOrWhiteSpace(request.ModelManifestPath);
        if (hasDir && hasManifest)
        {
            throw new OnnxModelValidationException(2, "ERROR: Specify either --model-dir or --model-manifest, not both.");
        }

        if (!hasDir && !hasManifest)
        {
            throw new OnnxModelValidationException(
                2,
                string.IsNullOrWhiteSpace(request.OnnxModelPath)
                    ? "ERROR: ONNX model profile requires --model-dir or --model-manifest."
                    : "ERROR: --onnx-model requires --model-dir or --model-manifest so manifest version, tensor contract, and SHA-256 can be verified.");
        }

        string manifestPath = hasDir
            ? Path.Combine(Path.GetFullPath(request.ModelDir!), "model_manifest.v1.json")
            : Path.GetFullPath(request.ModelManifestPath!);

        if (!File.Exists(manifestPath))
        {
            throw new OnnxModelValidationException(2, "ERROR: ONNX model manifest file not found: " + manifestPath);
        }

        string manifestDir = Path.GetDirectoryName(manifestPath) ?? Directory.GetCurrentDirectory();
        byte[] manifestBytes;
        string manifestSha;
        JsonDocument manifestDoc;
        try
        {
            manifestBytes = File.ReadAllBytes(manifestPath);
            manifestSha = ComputeBytesSha256(manifestBytes);
            manifestDoc = JsonDocument.Parse(manifestBytes);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new OnnxModelValidationException(1, "ERROR: Failed to parse ONNX model manifest '" + manifestPath + "': " + ex.Message, ex);
        }

        string modelId;
        string manifestSchema;
        string onnxPath;
        string expectedOnnxSha;
        long? expectedSizeBytes;
        string contractSchema;
        int layoutVersion;
        int featureVersion;
        int capabilityVersion;
        string expectedContractManifestSha;

        using (manifestDoc)
        {
            JsonElement root = manifestDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, "ERROR: ONNX model manifest root must be a JSON object.");
            }

            manifestSchema = ReadRequiredString(root, "schema_version", "manifest");
            if (!string.Equals(manifestSchema, ExpectedManifestSchemaVersion, StringComparison.Ordinal))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: Unsupported ONNX model manifest schema_version '{manifestSchema}'; expected '{ExpectedManifestSchemaVersion}'.");
            }

            modelId = ReadRequiredString(root, "model_id", "manifest");

            if (root.TryGetProperty("reproducibility", out JsonElement reproEl))
            {
                if (reproEl.ValueKind != JsonValueKind.Object)
                {
                    throw new OnnxModelValidationException(1, "ERROR: Manifest 'reproducibility' must be a JSON object.");
                }

                if (reproEl.TryGetProperty("dtype", out JsonElement dtypeEl))
                {
                    string? dtype = dtypeEl.ValueKind == JsonValueKind.String ? dtypeEl.GetString() : null;
                    if (!string.Equals(dtype, "float32", StringComparison.Ordinal))
                    {
                        throw new OnnxModelValidationException(
                            1,
                            $"ERROR: Unsupported model dtype '{dtype}'; frozen contract requires 'float32'.");
                    }
                }
            }

            if (!root.TryGetProperty("contract", out JsonElement contractEl) || contractEl.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, "ERROR: Manifest missing required 'contract' object.");
            }

            contractSchema = ReadRequiredString(contractEl, "schema_version", "manifest.contract");
            layoutVersion = ReadRequiredInt32(contractEl, "layout_version", "manifest.contract");
            featureVersion = ReadRequiredInt32(contractEl, "feature_version", "manifest.contract");
            capabilityVersion = ReadRequiredInt32(contractEl, "capability_contract_version", "manifest.contract");
            expectedContractManifestSha = ReadRequiredSha256(contractEl, "contract_manifest_sha256", "manifest.contract");

            ValidateTensorContractVersions(
                contractSchema,
                layoutVersion,
                featureVersion,
                capabilityVersion,
                "model manifest");

            ValidateTensorSpecs(root, "inputs", ExpectedInputs, "model manifest");
            ValidateTensorSpecs(root, "outputs", ExpectedOutputs, "model manifest");

            if (!root.TryGetProperty("onnx_artifact", out JsonElement artifactEl) || artifactEl.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, "ERROR: Manifest missing required 'onnx_artifact' object.");
            }

            string artifactFile = ReadRequiredString(artifactEl, "file", "manifest.onnx_artifact");
            expectedOnnxSha = ReadRequiredSha256(artifactEl, "sha256", "manifest.onnx_artifact");
            expectedSizeBytes = null;
            if (artifactEl.TryGetProperty("size_bytes", out JsonElement sizeEl))
            {
                if (sizeEl.ValueKind != JsonValueKind.Number || !sizeEl.TryGetInt64(out long sz) || sz <= 0)
                {
                    throw new OnnxModelValidationException(1, "ERROR: Manifest onnx_artifact.size_bytes must be a positive integer.");
                }

                expectedSizeBytes = sz;
            }

            if (!string.IsNullOrWhiteSpace(request.OnnxModelPath))
            {
                onnxPath = Path.GetFullPath(request.OnnxModelPath!);
            }
            else
            {
                onnxPath = ResolveSafeChildPath(manifestDir, artifactFile);
            }
        }

        if (!File.Exists(onnxPath))
        {
            throw new OnnxModelValidationException(2, "ERROR: ONNX model file not found: " + onnxPath);
        }

        string resolvedContractManifestPath = ResolveContractManifestPath(request.ContractManifestPath);
        ValidateContractManifestFile(
            resolvedContractManifestPath,
            expectedContractManifestSha,
            explicitlyRequested: !string.IsNullOrWhiteSpace(request.ContractManifestPath));

        byte[] onnxBytes;
        try
        {
            onnxBytes = File.ReadAllBytes(onnxPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OnnxModelValidationException(1, "ERROR: Failed to read ONNX model file '" + onnxPath + "': " + ex.Message, ex);
        }

        long actualOnnxSize = onnxBytes.LongLength;
        if (expectedSizeBytes.HasValue && actualOnnxSize != expectedSizeBytes.Value)
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: ONNX model file size mismatch: expected={expectedSizeBytes.Value} bytes, actual={actualOnnxSize} bytes ({onnxPath}).");
        }

        string actualOnnxSha = ComputeBytesSha256(onnxBytes);
        if (!string.Equals(actualOnnxSha, expectedOnnxSha, StringComparison.OrdinalIgnoreCase))
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: ONNX model SHA-256 mismatch: expected={expectedOnnxSha} actual={actualOnnxSha} ({onnxPath}).");
        }

        bool mahjongAiClean = !typeof(AiFeatureEncoder).Assembly.GetReferencedAssemblies()
            .Any(a => a.Name != null && a.Name.Contains("OnnxRuntime", StringComparison.OrdinalIgnoreCase));
        if (!mahjongAiClean)
        {
            throw new OnnxModelValidationException(
                1,
                "ERROR: Mahjong.Ai assembly must remain pure managed without OnnxRuntime dependency.");
        }

        OnnxRuntimeModelInferenceSession session;
        try
        {
            session = new OnnxRuntimeModelInferenceSession(
                onnxBytes,
                onnxPath,
                modelVersion: modelId,
                intraOpNumThreads: request.IntraOpNumThreads,
                interOpNumThreads: request.InterOpNumThreads,
                contractVersion: AiTensorContractVersion.Current);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or InvalidOperationException or IOException or FileNotFoundException)
        {
            throw new OnnxModelValidationException(
                1,
                "ERROR: ONNX Runtime failed to load or validate tensor metadata for '" + onnxPath + "': " + ex.Message,
                ex);
        }

        try
        {
            const int warmupRuns = 3;
            double warmupMaxMs = 0.0;
            var warmupBuffers = new AiEncodedBuffers();
            warmupBuffers.LegalActionMask[0] = 1.0f;
            warmupBuffers.CheatOptionMask[0] = 1.0f;

            for (int w = 0; w < warmupRuns; w++)
            {
                warmupBuffers.ClearOutputs();
                using IModelInferenceCancelHandle handle = session.CreateCancelHandle();
                long t0 = Stopwatch.GetTimestamp();
                ModelInferenceOutcome outcome = await session.RunAsync(warmupBuffers, handle, cancellationToken).ConfigureAwait(false);
                double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs > warmupMaxMs)
                {
                    warmupMaxMs = elapsedMs;
                }

                if (outcome.Status != ModelInferenceStatus.Succeeded)
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: ONNX warmup inference failed (run {w + 1}/{warmupRuns}): {outcome.Status} {outcome.ReasonCode}.");
                }

                if (!AiLogitDecoder.TrySelectOrdinaryIndex(
                        warmupBuffers.OrdinaryLogits,
                        warmupBuffers.LegalActionMask,
                        outcome.SelectedSlot,
                        out _,
                        out string ordReason))
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: ONNX warmup ordinary output failed contract validation: {ordReason}.");
                }

                if (!AiLogitDecoder.TrySelectCheatSlot(
                        warmupBuffers.CheatLogits,
                        warmupBuffers.CheatOptionMask,
                        outcome.SelectedSlot,
                        out _,
                        out string cheatReason))
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: ONNX warmup cheat output failed contract validation: {cheatReason}.");
                }

                if (float.IsNaN(warmupBuffers.Value[0]) || float.IsInfinity(warmupBuffers.Value[0]))
                {
                    throw new OnnxModelValidationException(
                        1,
                        "ERROR: ONNX warmup value output is non-finite.");
                }
            }

            var info = new ValidatedOnnxModelInfo
            {
                ModelId = modelId,
                ManifestSchemaVersion = manifestSchema,
                ManifestPath = manifestPath,
                ManifestSha256 = manifestSha,
                OnnxPath = onnxPath,
                OnnxSizeBytes = actualOnnxSize,
                OnnxSha256 = actualOnnxSha,
                ContractManifestPath = resolvedContractManifestPath,
                ContractSchemaVersion = contractSchema,
                ContractLayoutVersion = layoutVersion,
                ContractFeatureVersion = featureVersion,
                ContractCapabilityVersion = capabilityVersion,
                ContractManifestSha256 = expectedContractManifestSha,
                IntraOpNumThreads = request.IntraOpNumThreads,
                InterOpNumThreads = request.InterOpNumThreads,
                ColdLoadMs = session.ColdLoadMs,
                WarmupRuns = warmupRuns,
                WarmupMaxMs = warmupMaxMs,
            };

            return new ValidatedOnnxSessionHandle(session, info);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static string ResolveSafeChildPath(string parentDir, string relativeFile)
    {
        if (Path.IsPathRooted(relativeFile))
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: Manifest onnx_artifact.file must be a relative filename, got rooted path '{relativeFile}'.");
        }

        string fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentDir)) + Path.DirectorySeparatorChar;
        string fullTarget = Path.GetFullPath(Path.Combine(fullParent, relativeFile));
        if (!fullTarget.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase))
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: Manifest onnx_artifact.file '{relativeFile}' escapes manifest directory.");
        }

        return fullTarget;
    }

    private static string ResolveContractManifestPath(string? explicitContractManifestPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitContractManifestPath))
        {
            return Path.GetFullPath(explicitContractManifestPath);
        }

        string dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "tests", "ai-tensor-contract-v1", "manifest.v1.json");
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            dir = Path.GetDirectoryName(dir) ?? string.Empty;
        }

        return string.Empty;
    }

    private static void ValidateContractManifestFile(
        string contractManifestPath,
        string expectedContractManifestSha,
        bool explicitlyRequested)
    {
        if (string.IsNullOrEmpty(contractManifestPath) || !File.Exists(contractManifestPath))
        {
            if (explicitlyRequested)
            {
                throw new OnnxModelValidationException(2, "ERROR: Contract manifest file not found: " + contractManifestPath);
            }

            throw new OnnxModelValidationException(
                2,
                $"ERROR: Frozen tensor contract manifest 'tests/ai-tensor-contract-v1/manifest.v1.json' was not found from working directory '{Directory.GetCurrentDirectory()}'. " +
                "Pass --contract-manifest <FILE> pointing to the verified ai-tensor-contract-v1 manifest.v1.json.");
        }

        byte[] contractBytes;
        string actualSha;
        string trustedContractSha = ResolveTrustedFrozenV1ContractSha256();
        JsonDocument contractDoc;
        try
        {
            contractBytes = File.ReadAllBytes(contractManifestPath);
            actualSha = ComputeBytesSha256(contractBytes);
            if (!string.Equals(actualSha, trustedContractSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: Frozen tensor contract manifest SHA-256 mismatch against trusted v1 build contract: trusted={trustedContractSha} actual={actualSha} ({contractManifestPath}).");
            }

            if (!string.Equals(expectedContractManifestSha, trustedContractSha, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actualSha, expectedContractManifestSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: Frozen tensor contract manifest SHA-256 mismatch: expected={expectedContractManifestSha} actual={actualSha} trusted={trustedContractSha} ({contractManifestPath}).");
            }

            contractDoc = JsonDocument.Parse(contractBytes);
        }
        catch (OnnxModelValidationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new OnnxModelValidationException(1, "ERROR: Failed to parse contract manifest '" + contractManifestPath + "': " + ex.Message, ex);
        }

        using (contractDoc)
        {
            JsonElement root = contractDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, "ERROR: Frozen tensor contract manifest root must be a JSON object.");
            }

            string contractId = ReadRequiredString(root, "contract_id", "contract_manifest");
            string schema = ReadRequiredString(root, "schema_version", "contract_manifest");
            if (!string.Equals(contractId, AiTensorContractVersion.Current.SchemaVersion, StringComparison.Ordinal))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: Frozen tensor contract_id mismatch in contract manifest: got '{contractId}', expected '{AiTensorContractVersion.Current.SchemaVersion}'.");
            }

            int layout = ReadRequiredInt32(root, "layout_version", "contract_manifest");
            int feature = ReadRequiredInt32(root, "feature_version", "contract_manifest");
            int capability = ReadRequiredInt32(root, "capability_contract_version", "contract_manifest");
            ValidateTensorContractVersions(schema, layout, feature, capability, "contract manifest");

            if (!root.TryGetProperty("tensors", out JsonElement tensorsEl) || tensorsEl.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, "ERROR: Frozen tensor contract manifest missing required 'tensors' object.");
            }

            ValidateTensorSpecs(tensorsEl, "inputs", ExpectedInputs, "contract manifest.tensors");
            ValidateTensorSpecs(tensorsEl, "outputs", ExpectedOutputs, "contract manifest.tensors");
        }
    }

    private static void ValidateTensorContractVersions(
        string schema,
        int layout,
        int feature,
        int capability,
        string sourceLabel)
    {
        AiTensorContractVersion expected = AiTensorContractVersion.Current;
        if (!string.Equals(schema, expected.SchemaVersion, StringComparison.Ordinal) ||
            layout != expected.LayoutVersion ||
            feature != expected.FeatureVersion ||
            capability != expected.CapabilityContractVersion)
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: Frozen tensor contract version mismatch in {sourceLabel}: " +
                $"got ({schema}, layout={layout}, feature={feature}, capability={capability}), " +
                $"expected ({expected.SchemaVersion}, layout={expected.LayoutVersion}, feature={expected.FeatureVersion}, capability={expected.CapabilityContractVersion}).");
        }
    }

    private static void ValidateTensorSpecs(
        JsonElement container,
        string propertyName,
        (string Name, int[] SingleShape)[] expectedSpecs,
        string sourceLabel)
    {
        if (!container.TryGetProperty(propertyName, out JsonElement listEl) || listEl.ValueKind != JsonValueKind.Array)
        {
            throw new OnnxModelValidationException(1, $"ERROR: {sourceLabel} missing required '{propertyName}' array.");
        }

        JsonElement[] actual = listEl.EnumerateArray().ToArray();
        if (actual.Length != expectedSpecs.Length)
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: {sourceLabel} '{propertyName}' tensor count mismatch: got {actual.Length}, expected {expectedSpecs.Length}.");
        }

        for (int i = 0; i < expectedSpecs.Length; i++)
        {
            (string expectedName, int[] expectedShape) = expectedSpecs[i];
            JsonElement item = actual[i];
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new OnnxModelValidationException(1, $"ERROR: {sourceLabel} {propertyName}[{i}] must be a JSON object.");
            }

            string name = ReadRequiredString(item, "name", $"{sourceLabel}.{propertyName}[{i}]");
            if (!string.Equals(name, expectedName, StringComparison.Ordinal))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: {sourceLabel} {propertyName}[{i}] name mismatch: got '{name}', expected '{expectedName}'.");
            }

            string dtype = ReadRequiredString(item, "dtype", $"{sourceLabel}.{propertyName}[{i}]");
            if (!string.Equals(dtype, "float32", StringComparison.Ordinal))
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') dtype mismatch: got '{dtype}', expected 'float32'.");
            }

            if (!item.TryGetProperty("single_shape", out JsonElement singleShapeEl) || singleShapeEl.ValueKind != JsonValueKind.Array)
            {
                throw new OnnxModelValidationException(1, $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') missing required 'single_shape'.");
            }

            JsonElement[] singleDims = singleShapeEl.EnumerateArray().ToArray();
            if (singleDims.Length != expectedShape.Length)
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') single_shape rank mismatch: got {singleDims.Length}, expected {expectedShape.Length}.");
            }

            int expectedElements = 1;
            for (int d = 0; d < expectedShape.Length; d++)
            {
                if (singleDims[d].ValueKind != JsonValueKind.Number || !singleDims[d].TryGetInt32(out int dimVal) || dimVal != expectedShape[d])
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') single_shape[{d}] mismatch: expected {expectedShape[d]}.");
                }

                expectedElements *= expectedShape[d];
            }

            if (item.TryGetProperty("single_element_count", out JsonElement elemCountEl))
            {
                if (elemCountEl.ValueKind != JsonValueKind.Number || !elemCountEl.TryGetInt32(out int elemCount) || elemCount != expectedElements)
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') single_element_count mismatch: expected {expectedElements}.");
                }
            }

            if (!item.TryGetProperty("batched_shape", out JsonElement batchedShapeEl) || batchedShapeEl.ValueKind != JsonValueKind.Array)
            {
                throw new OnnxModelValidationException(1, $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') missing required 'batched_shape'.");
            }

            JsonElement[] batchedDims = batchedShapeEl.EnumerateArray().ToArray();
            if (batchedDims.Length != expectedShape.Length + 1)
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') batched_shape rank mismatch: got {batchedDims.Length}, expected {expectedShape.Length + 1}.");
            }

            bool validBatch = (batchedDims[0].ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(batchedDims[0].GetString())) ||
                              (batchedDims[0].ValueKind == JsonValueKind.Number && batchedDims[0].TryGetInt32(out int bVal) && (bVal == 1 || bVal == -1));
            if (!validBatch)
            {
                throw new OnnxModelValidationException(
                    1,
                    $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') batched_shape[0] invalid.");
            }

            for (int d = 0; d < expectedShape.Length; d++)
            {
                if (batchedDims[d + 1].ValueKind != JsonValueKind.Number ||
                    !batchedDims[d + 1].TryGetInt32(out int bDimVal) ||
                    bDimVal != expectedShape[d])
                {
                    throw new OnnxModelValidationException(
                        1,
                        $"ERROR: {sourceLabel} {propertyName}[{i}] ('{name}') batched_shape[{d + 1}] mismatch: expected {expectedShape[d]}.");
                }
            }
        }
    }

    private static string ReadRequiredString(JsonElement obj, string propName, string context)
    {
        if (!obj.TryGetProperty(propName, out JsonElement el) ||
            el.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(el.GetString()))
        {
            throw new OnnxModelValidationException(1, $"ERROR: Missing or empty required string '{propName}' in {context}.");
        }

        return el.GetString()!;
    }

    private static int ReadRequiredInt32(JsonElement obj, string propName, string context)
    {
        if (!obj.TryGetProperty(propName, out JsonElement el) ||
            el.ValueKind != JsonValueKind.Number ||
            !el.TryGetInt32(out int val))
        {
            throw new OnnxModelValidationException(1, $"ERROR: Missing or non-integer '{propName}' in {context}.");
        }

        return val;
    }

    private static string ReadRequiredSha256(JsonElement obj, string propName, string context)
    {
        string value = ReadRequiredString(obj, propName, context);
        if (!IsValidSha256Hex(value))
        {
            throw new OnnxModelValidationException(1, $"ERROR: Invalid SHA-256 hex '{propName}' in {context}: '{value}'.");
        }

        return value.ToLowerInvariant();
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            bool hex = (c >= '0' && c <= '9') ||
                       (c >= 'a' && c <= 'f') ||
                       (c >= 'A' && c <= 'F');
            if (!hex)
            {
                return false;
            }
        }

        return true;
    }

    internal static string ComputeFileSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    internal static string ComputeBytesSha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string ResolveTrustedFrozenV1ContractSha256()
    {
        using Stream? stream = typeof(OnnxCandidateModelLoader).Assembly.GetManifestResourceStream(EmbeddedContractResourceName);
        if (stream == null)
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: Assembly build is missing embedded trusted contract resource '{EmbeddedContractResourceName}'.");
        }

        string embeddedSha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!string.Equals(embeddedSha, TrustedFrozenV1ContractSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new OnnxModelValidationException(
                1,
                $"ERROR: Embedded trusted contract SHA-256 mismatch: expected={TrustedFrozenV1ContractSha256} actual={embeddedSha}.");
        }

        return embeddedSha;
    }
}
