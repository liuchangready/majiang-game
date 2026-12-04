#if UNITY_EDITOR
using System;
using System.IO;
using Unity.InferenceEngine;
using UnityEditor.Build;
using UnityEngine;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class M205PreflightPlayerBuild : BuildPlayerProcessor
    {
        public override int callbackOrder => 0;

        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            string resourceDir = ResolveBuildResourceDirectory();
            string manifestResourcePath = resourceDir + "/model_manifest.v1";
            var manifest = Resources.Load<TextAsset>(manifestResourcePath);
            if (manifest == null) throw new BuildFailedException($"Missing preflight model manifest at Resources/{manifestResourcePath}.");

            JsonNode manifestRoot = M205SentisJson.Parse(manifest.text);
            string onnxFileName = M205SentisPreflightRunner.ResolveOnnxArtifactFileName(manifestRoot);
            string onnxStem = Path.GetFileNameWithoutExtension(onnxFileName);
            string modelResourcePath = resourceDir + "/" + onnxStem;
            var model = Resources.Load<ModelAsset>(modelResourcePath);

            string source = M205SentisPreflightRunner.GetEditorOnnxSourcePath(model);
            byte[] onnxBytes = File.ReadAllBytes(source);
            M205SentisPreflightRunner.VerifyOnnxBytesAgainstManifest(onnxBytes, manifestRoot);
            buildPlayerContext.AddAdditionalPathToStreamingAssets(source, resourceDir + "/" + onnxFileName);
        }

        private static string ResolveBuildResourceDirectory()
        {
            string raw = null;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-m205-sentis-resource-dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        throw new BuildFailedException("Missing value for -m205-sentis-resource-dir.");
                    }
                    raw = args[++i];
                }
            }
            if (raw == null)
            {
                string envDir = Environment.GetEnvironmentVariable("MAHJONG_M205_RESOURCE_DIR");
                if (!string.IsNullOrWhiteSpace(envDir))
                {
                    raw = envDir;
                }
            }
            if (raw == null)
            {
                return M205SentisPreflightRunner.DefaultResourceDirectory;
            }
            string validated = M205PreflightArgParser.ValidateRelativeResourceDirectory(raw, out string err);
            if (err != null)
            {
                throw new BuildFailedException("Invalid preflight resource directory: " + err);
            }
            return validated;
        }
    }
}
#endif
