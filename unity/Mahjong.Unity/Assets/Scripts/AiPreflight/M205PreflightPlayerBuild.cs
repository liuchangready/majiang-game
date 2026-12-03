#if UNITY_EDITOR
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
            var model = Resources.Load<ModelAsset>(M205SentisPreflightRunner.ModelResourcePath);
            var manifest = Resources.Load<TextAsset>(M205SentisPreflightRunner.ManifestResourcePath);
            if (manifest == null) throw new BuildFailedException("Missing M2-05 model manifest.");

            string source = M205SentisPreflightRunner.GetEditorOnnxSourcePath(model);
            string expectedSha = M205SentisJson.Parse(manifest.text)
                .GetProperty("onnx_artifact").GetProperty("sha256").GetString();
            M205SentisPreflightRunner.VerifyOnnxSha(File.ReadAllBytes(source), expectedSha);
            buildPlayerContext.AddAdditionalPathToStreamingAssets(source, M205SentisPreflightRunner.OnnxStreamingAssetPath);
        }
    }
}
#endif
