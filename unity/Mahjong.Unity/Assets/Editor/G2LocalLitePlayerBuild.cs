#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>Builds the lite product profile without changing the project's normal Player settings.</summary>
public static class G2LocalLitePlayerBuild
{
    public static void Build()
    {
        string output = Arg("-g2-local-lite-output");
        string marker = Arg("-g2-local-lite-marker");
        string source = Arg("-g2-local-lite-source");
        string diff = Arg("-g2-local-lite-diff-sha256");
        if (String.IsNullOrWhiteSpace(output) || String.IsNullOrWhiteSpace(marker) ||
            String.IsNullOrWhiteSpace(source) || source.Length != 40 || diff.Length != 64)
            throw new ArgumentException("Lite build requires output, marker, source HEAD and worktree diff SHA-256.");

        output = Path.GetFullPath(output);
        marker = Path.GetFullPath(marker);
        string injectFailStage = Arg("-g2-local-lite-inject-fail-stage");
        string project = Directory.GetParent(Application.dataPath)!.FullName;
        string streaming = Path.Combine(project, "Assets", "StreamingAssets");
        string identityPath = Path.Combine(streaming, "G2LocalLiteBuild.json");
        if (File.Exists(output) || Directory.Exists(output) || File.Exists(marker) || File.Exists(identityPath))
            throw new IOException("Lite build output, marker and temporary identity must be new paths.");

        string[] scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        if (!scenes.Any(scene => scene.EndsWith("Boot.unity", StringComparison.OrdinalIgnoreCase)) || scenes.Length != 6)
            throw new InvalidOperationException("The six production scenes, including Boot, must be enabled.");

        string l1SourceDir = Arg("-g2-local-lite-l1-source");
        string l1CompiledOverrideOnnx = Arg("-g2-local-lite-l1-compiled-override-onnx");
        string l1ResourceRel = Arg("-g2-local-lite-l1-resource-dir");
        if (String.IsNullOrWhiteSpace(l1ResourceRel)) l1ResourceRel = "LocalLiteL1";
        l1ResourceRel = l1ResourceRel.Trim('/', '\\');
        if (l1ResourceRel.Contains("..") || l1ResourceRel.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
            throw new ArgumentException("L1 resource directory must be a single relative folder name.");

        bool includeL1 = !String.IsNullOrWhiteSpace(l1SourceDir);
        string resourcesRoot = Path.Combine(project, "Assets", "Resources");
        string resourcesSub = Path.Combine(resourcesRoot, l1ResourceRel);
        string streamingSub = Path.Combine(streaming, l1ResourceRel);
        string bindingPath = Path.Combine(resourcesRoot, "LocalLiteL1BuildBinding.json");

        string? srcOnnxPath = null;
        string? srcManifestPath = null;
        string srcOnnxSha = String.Empty;
        string srcManifestSha = String.Empty;
        string contractManifestSha = String.Empty;
        string onnxFile = String.Empty;
        string modelId = String.Empty;
        long srcBytes = 0;

        if (includeL1)
        {
            l1SourceDir = Path.GetFullPath(l1SourceDir);
            srcManifestPath = Path.Combine(l1SourceDir, "model_manifest.v1.json");
            if (!File.Exists(srcManifestPath))
                throw new FileNotFoundException("L1 manifest not found.", srcManifestPath);
            L1BuildManifest? manifest = JsonUtility.FromJson<L1BuildManifest>(File.ReadAllText(srcManifestPath, Encoding.UTF8));
            onnxFile = manifest?.onnx_artifact?.file ?? String.Empty;
            string onnxSha = manifest?.onnx_artifact?.sha256 ?? String.Empty;
            long onnxExpectedBytes = manifest?.onnx_artifact?.size_bytes ?? 0L;
            modelId = manifest?.model_id ?? String.Empty;
            contractManifestSha = manifest?.contract?.contract_manifest_sha256 ?? String.Empty;
            if (manifest == null || String.IsNullOrWhiteSpace(modelId) || String.IsNullOrWhiteSpace(onnxFile) || String.IsNullOrWhiteSpace(onnxSha))
                throw new InvalidDataException("L1 manifest missing model_id, onnx_artifact.file or onnx_artifact.sha256.");
            if (onnxFile.Contains("..") || onnxFile.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
                throw new InvalidDataException("L1 manifest onnx_artifact.file must be a plain file name.");
            srcOnnxPath = Path.Combine(l1SourceDir, onnxFile);
            if (!File.Exists(srcOnnxPath))
                throw new FileNotFoundException("L1 ONNX file not found.", srcOnnxPath);
            srcBytes = new FileInfo(srcOnnxPath).Length;
            srcOnnxSha = Sha256(srcOnnxPath);
            srcManifestSha = Sha256(srcManifestPath);
            if (!String.Equals(srcOnnxSha, onnxSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("L1 ONNX SHA-256 mismatch against manifest: actual=" + srcOnnxSha + " expected=" + onnxSha);
            if (onnxExpectedBytes > 0 && srcBytes != onnxExpectedBytes)
                throw new InvalidDataException("L1 ONNX byte count mismatch against manifest.");
            if (Directory.Exists(resourcesSub) || Directory.Exists(streamingSub) || File.Exists(bindingPath))
                throw new IOException("Staged L1 directory or binding asset already exists; refusing to overwrite existing assets.");
        }

        bool createdStreamingRoot = false;
        bool createdResourcesRoot = false;
        bool createdStreamingSub = false;
        bool createdResourcesSub = false;
        var ownedFiles = new System.Collections.Generic.List<string>();
        bool needAssetRefresh = false;
        const string OrtPluginAssetPath = "Assets/Plugins/OnnxRuntime/x86_64/onnxruntime.dll";
        const string OrtLicenseAssetPath = "Assets/Plugins/OnnxRuntime/LICENSE";
        const string OrtNoticesAssetPath = "Assets/Plugins/OnnxRuntime/ThirdPartyNotices.txt";
        PluginImporter? ortPluginImporter = AssetImporter.GetAtPath(OrtPluginAssetPath) as PluginImporter;
        bool ortPluginToggled = false;
        bool ortOriginalWin64Compat = false;
        bool desiredWin64Compat = includeL1 || !String.IsNullOrWhiteSpace(Arg("-m205-sentis-resource-dir"));
        string pendingMarkerRecord = String.Empty;
        Exception? primaryError = null;
        Exception? cleanupError = null;

        try
        {
            if (ortPluginImporter != null)
            {
                ortOriginalWin64Compat = ortPluginImporter.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64);
                if (ortOriginalWin64Compat != desiredWin64Compat)
                {
                    ortPluginToggled = true;
                    ortPluginImporter.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, desiredWin64Compat);
                    if (String.Equals(injectFailStage, "before-ort-toggle-reimport", StringComparison.Ordinal))
                        throw new IOException("INJECTED_BUILD_FAIL_BEFORE_ORT_TOGGLE_REIMPORT");
                    ortPluginImporter.SaveAndReimport();
                    if (String.Equals(injectFailStage, "after-ort-toggle-reimport", StringComparison.Ordinal) ||
                        String.Equals(injectFailStage, "after-ort-toggle-and-restore-fail", StringComparison.Ordinal))
                    {
                        throw new IOException("INJECTED_BUILD_FAIL_AFTER_ORT_TOGGLE_REIMPORT");
                    }
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            if (!Directory.Exists(streaming))
            {
                Directory.CreateDirectory(streaming);
                createdStreamingRoot = true;
            }

            string l1JsonFields = String.Empty;
            if (includeL1)
            {
                if (!Directory.Exists(resourcesRoot))
                {
                    Directory.CreateDirectory(resourcesRoot);
                    createdResourcesRoot = true;
                }
                Directory.CreateDirectory(resourcesSub);
                createdResourcesSub = true;
                Directory.CreateDirectory(streamingSub);
                createdStreamingSub = true;

                string targetResourceOnnx = Path.Combine(resourcesSub, onnxFile);
                CopyOwnedNewFile(srcOnnxPath!, targetResourceOnnx, ownedFiles);
                needAssetRefresh = true;
                if (String.Equals(injectFailStage, "after-copy-resource", StringComparison.Ordinal))
                    throw new IOException("INJECTED_BUILD_FAIL_AFTER_COPY_RESOURCE");

                string targetStreamingOnnx = Path.Combine(streamingSub, onnxFile);
                CopyOwnedNewFile(
                    srcOnnxPath!,
                    targetStreamingOnnx,
                    ownedFiles,
                    String.Equals(injectFailStage, "during-copy-streaming", StringComparison.Ordinal)
                        ? (Action)(() => throw new IOException("INJECTED_BUILD_FAIL_DURING_COPY_STREAMING"))
                        : null);
                if (String.Equals(injectFailStage, "after-copy-streaming", StringComparison.Ordinal))
                    throw new IOException("INJECTED_BUILD_FAIL_AFTER_COPY_STREAMING");

                string targetStreamingManifest = Path.Combine(streamingSub, "model_manifest.v1.json");
                CopyOwnedNewFile(srcManifestPath!, targetStreamingManifest, ownedFiles);

                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                string assetPath = "Assets/Resources/" + l1ResourceRel + "/" + onnxFile;
                ModelAsset? importedModelAsset = AssetDatabase.LoadAssetAtPath<ModelAsset>(assetPath);
                if (importedModelAsset == null)
                    throw new InvalidOperationException("Failed to import Sentis ModelAsset at " + assetPath);
                Type sessionType = Type.GetType("Mahjong.Unity.AiPreflight.SentisModelInferenceSession, Mahjong.Unity.AiPreflight")
                    ?? throw new InvalidOperationException("Mahjong.Unity.AiPreflight.SentisModelInferenceSession could not be resolved in Editor.");
                MethodInfo computeFingerprintMethod = sessionType.GetMethod(
                    "ComputeModelFingerprint",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(ModelAsset) },
                    null)
                    ?? throw new MissingMethodException(sessionType.FullName, "ComputeModelFingerprint(ModelAsset)");
                string compiledFingerprint = (string)(computeFingerprintMethod.Invoke(null, new object[] { importedModelAsset })
                    ?? throw new InvalidOperationException("ComputeModelFingerprint returned null."));

                string bindingJson = "{\n" +
                    "  \"schema_version\": \"local-lite-l1-build-binding-v1\",\n" +
                    "  \"l1_included\": true,\n" +
                    "  \"resource_dir\": \"" + EscapeJson(l1ResourceRel) + "\",\n" +
                    "  \"model_id\": \"" + EscapeJson(modelId) + "\",\n" +
                    "  \"contract_manifest_sha256\": \"" + EscapeJson(contractManifestSha) + "\",\n" +
                    "  \"onnx_file\": \"" + EscapeJson(onnxFile) + "\",\n" +
                    "  \"onnx_size_bytes\": " + srcBytes + ",\n" +
                    "  \"onnx_sha256\": \"" + srcOnnxSha + "\",\n" +
                    "  \"manifest_sha256\": \"" + srcManifestSha + "\",\n" +
                    "  \"compiled_model_fingerprint_sha256\": \"" + compiledFingerprint + "\"\n" +
                    "}\n";
                WriteOwnedNewUtf8File(
                    bindingPath,
                    bindingJson,
                    ownedFiles,
                    String.Equals(injectFailStage, "during-write-binding", StringComparison.Ordinal)
                        ? (Action)(() => throw new IOException("INJECTED_BUILD_FAIL_DURING_WRITE_BINDING"))
                        : null);
                if (String.Equals(injectFailStage, "after-write-binding", StringComparison.Ordinal))
                    throw new IOException("INJECTED_BUILD_FAIL_AFTER_WRITE_BINDING");

                if (!String.IsNullOrWhiteSpace(l1CompiledOverrideOnnx))
                {
                    string overridePath = Path.GetFullPath(l1CompiledOverrideOnnx);
                    if (!File.Exists(overridePath))
                        throw new FileNotFoundException("Compiled override ONNX not found.", overridePath);
                    File.Copy(overridePath, targetResourceOnnx, overwrite: true);
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                }

                l1JsonFields = ",\"l1Included\":true,\"l1ResourceDir\":\"" + EscapeJson(l1ResourceRel) +
                    "\",\"l1ModelId\":\"" + EscapeJson(modelId) +
                    "\",\"l1OnnxSha256\":\"" + srcOnnxSha +
                    "\",\"l1ManifestSha256\":\"" + srcManifestSha +
                    "\",\"l1ContractManifestSha256\":\"" + EscapeJson(contractManifestSha) +
                    "\",\"l1CompiledModelFingerprintSha256\":\"" + compiledFingerprint +
                    "\",\"l1OnnxBytes\":" + srcBytes;
            }

            string identity = "{\"product\":\"G2-Local-Lite\",\"sourceHead\":\"" + source +
                "\",\"worktreeDiffSha256\":\"" + diff + "\",\"unityVersion\":\"" + Application.unityVersion + "\"" + l1JsonFields + "}";
            WriteOwnedNewUtf8File(
                identityPath,
                identity + "\n",
                ownedFiles,
                String.Equals(injectFailStage, "during-write-identity", StringComparison.Ordinal)
                    ? (Action)(() => throw new IOException("INJECTED_BUILD_FAIL_DURING_WRITE_IDENTITY"))
                    : null);
            needAssetRefresh = true;

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
                extraScriptingDefines = new[] { "G2_LOCAL_LITE" }
            });
            string[] buildErrors = report.steps
                .SelectMany(step => step.messages)
                .Where(message => message.type == LogType.Error || message.type == LogType.Exception)
                .Select(message => message.type + ": " + message.content)
                .ToArray();
            Debug.Log("LITE_BUILD_REPORT result=" + report.summary.result + " errors=" + report.summary.totalErrors +
                " warnings=" + report.summary.totalWarnings + " errorMessages=" + String.Join(" || ", buildErrors));
            if (report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0 || !File.Exists(output))
                throw new InvalidOperationException("Lite Player build failed: result=" + report.summary.result +
                    " errors=" + report.summary.totalErrors + " details=" + report.SummarizeErrors());

            string playerDataDir = Path.Combine(
                Path.GetDirectoryName(output)!,
                Path.GetFileNameWithoutExtension(output) + "_Data");
            string playerX64PluginsDir = Path.Combine(playerDataDir, "Plugins", "x86_64");
            if (desiredWin64Compat)
            {
                string srcLicense = Path.Combine(project, OrtLicenseAssetPath.Replace('/', Path.DirectorySeparatorChar));
                string srcNotices = Path.Combine(project, OrtNoticesAssetPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(srcLicense))
                    throw new FileNotFoundException("ONNX Runtime LICENSE missing from repository.", srcLicense);
                if (!File.Exists(srcNotices))
                    throw new FileNotFoundException("ONNX Runtime ThirdPartyNotices.txt missing from repository.", srcNotices);
                if (!File.Exists(Path.Combine(playerX64PluginsDir, "onnxruntime.dll")))
                    throw new FileNotFoundException("onnxruntime.dll was not bundled into L1 Player plugins.", playerX64PluginsDir);
                File.Copy(srcLicense, Path.Combine(playerX64PluginsDir, "LICENSE"), overwrite: true);
                File.Copy(srcNotices, Path.Combine(playerX64PluginsDir, "ThirdPartyNotices.txt"), overwrite: true);
            }

            if (String.Equals(injectFailStage, "before-marker", StringComparison.Ordinal))
                throw new IOException("INJECTED_BUILD_FAIL_BEFORE_MARKER");

            string exeSha = Sha256(output);
            string buildIdentity = Sha256(Encoding.UTF8.GetBytes(identity + "\n" + exeSha + "\n" + String.Join("\n", scenes)));
            pendingMarkerRecord = "{\"result\":\"" + report.summary.result + "\",\"target\":\"StandaloneWindows64\",\"errors\":" +
                report.summary.totalErrors + ",\"bytes\":" + new FileInfo(output).Length + ",\"outputSha256\":\"" + exeSha +
                "\",\"buildIdentity\":\"" + buildIdentity + "\",\"sourceHead\":\"" + source + "\",\"worktreeDiffSha256\":\"" +
                diff + "\"" + l1JsonFields + ",\"scenes\":[\"" + String.Join("\",\"", scenes) + "\"]}";
        }
        catch (Exception ex)
        {
            primaryError = ex;
        }
        finally
        {
            if (ortPluginToggled && ortPluginImporter != null)
            {
                try
                {
                    if (String.Equals(injectFailStage, "during-ort-restore-reimport", StringComparison.Ordinal) ||
                        String.Equals(injectFailStage, "after-ort-toggle-and-restore-fail", StringComparison.Ordinal))
                    {
                        throw new IOException("INJECTED_BUILD_FAIL_DURING_ORT_RESTORE_REIMPORT");
                    }
                    ortPluginImporter.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, ortOriginalWin64Compat);
                    ortPluginImporter.SaveAndReimport();
                }
                catch (Exception ex)
                {
                    Debug.LogError("ORT_IMPORTER_RESTORE_FAILED_RESIDUAL: " + OrtPluginAssetPath +
                        " could not be reverted to compat=" + ortOriginalWin64Compat + ": " + ex.Message);
                    cleanupError = ex;
                }
            }
            try
            {
                for (int i = ownedFiles.Count - 1; i >= 0; i--)
                    DeleteFileAndMeta(ownedFiles[i]);
                if (createdStreamingSub) DeleteEmptyDirAndMeta(streamingSub);
                if (createdResourcesSub) DeleteEmptyDirAndMeta(resourcesSub);
                if (needAssetRefresh) AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                if (createdStreamingRoot) DeleteEmptyDirAndMeta(streaming);
                if (createdResourcesRoot) DeleteEmptyDirAndMeta(resourcesRoot);
                if (createdStreamingRoot || createdResourcesRoot || createdStreamingSub || createdResourcesSub)
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
            catch (Exception ex)
            {
                cleanupError = cleanupError == null ? ex : new AggregateException(cleanupError, ex);
            }
        }

        if (primaryError != null && cleanupError != null)
        {
            throw new AggregateException("Lite build failed and cleanup/restore also failed.", primaryError, cleanupError);
        }
        if (primaryError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primaryError).Throw();
        }
        if (cleanupError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupError).Throw();
        }

        using (var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(pendingMarkerRecord + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
    }

    private static void CopyOwnedNewFile(
        string sourcePath,
        string targetPath,
        System.Collections.Generic.List<string> ownedFiles,
        Action? beforeComplete = null)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dst = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        ownedFiles.Add(targetPath);
        byte[] buffer = new byte[81920];
        int firstChunk = src.Read(buffer, 0, Math.Min(buffer.Length, 1024));
        if (firstChunk > 0) dst.Write(buffer, 0, firstChunk);
        dst.Flush();
        beforeComplete?.Invoke();
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            dst.Write(buffer, 0, read);
        dst.Flush(true);
    }

    private static void WriteOwnedNewUtf8File(
        string targetPath,
        string content,
        System.Collections.Generic.List<string> ownedFiles,
        Action? beforeComplete = null)
    {
        byte[] bytes = new UTF8Encoding(false).GetBytes(content);
        using var dst = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        ownedFiles.Add(targetPath);
        if (bytes.Length > 0)
        {
            dst.Write(bytes, 0, 1);
            dst.Flush();
        }
        beforeComplete?.Invoke();
        if (bytes.Length > 1)
            dst.Write(bytes, 1, bytes.Length - 1);
        dst.Flush(true);
    }

    private static void DeleteFileAndMeta(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".meta")) File.Delete(path + ".meta");
    }

    private static void DeleteEmptyDirAndMeta(string dir)
    {
        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            Directory.Delete(dir);
        if (File.Exists(dir + ".meta"))
            File.Delete(dir + ".meta");
    }

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string Arg(string key)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, key);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : String.Empty;
    }

    private static string Sha256(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream input = File.OpenRead(path)) return Hex(sha.ComputeHash(input));
    }

    private static string Sha256(byte[] bytes)
    {
        using (SHA256 sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
    }

    private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", String.Empty).ToLowerInvariant();

    [Serializable]
    private sealed class L1ContractInfo
    {
        public string contract_manifest_sha256 = String.Empty;
    }

    [Serializable]
    private sealed class L1OnnxArtifact
    {
        public string file = String.Empty;
        public long size_bytes;
        public string sha256 = String.Empty;
    }

    [Serializable]
    private sealed class L1BuildManifest
    {
        public string model_id = String.Empty;
        public L1ContractInfo? contract;
        public L1OnnxArtifact? onnx_artifact;
    }
}
#endif
