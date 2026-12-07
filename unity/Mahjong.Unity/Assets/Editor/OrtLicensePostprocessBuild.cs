#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

/// <summary>
/// Defense-in-depth build hook guaranteeing that ANY Windows x64 Player containing onnxruntime.dll
/// always ships the exact matching upstream LICENSE and ThirdPartyNotices.txt from Assets/Plugins/OnnxRuntime,
/// regardless of which BuildPipeline entry point produced the build.
/// </summary>
public sealed class OrtLicensePostprocessBuild : IPostprocessBuildWithReport
{
    private const string OrtDllRepoPath = "Assets/Plugins/OnnxRuntime/x86_64/onnxruntime.dll";
    private const string OrtLicenseRepoPath = "Assets/Plugins/OnnxRuntime/LICENSE";
    private const string OrtNoticesRepoPath = "Assets/Plugins/OnnxRuntime/ThirdPartyNotices.txt";

    public int callbackOrder => 1000;

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.StandaloneWindows64 &&
            report.summary.platform != BuildTarget.StandaloneWindows)
        {
            return;
        }

        string outputPath = report.summary.outputPath;
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        string outputDir = Path.GetDirectoryName(outputPath)!;
        string dataDir = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(outputPath) + "_Data");
        string pluginsX64Dir = Path.Combine(dataDir, "Plugins", "x86_64");
        string bundledDll = Path.Combine(pluginsX64Dir, "onnxruntime.dll");
        if (!File.Exists(bundledDll))
        {
            return;
        }

        string projectRoot = Directory.GetParent(UnityEngine.Application.dataPath)!.FullName;
        string srcDll = Path.Combine(projectRoot, OrtDllRepoPath.Replace('/', Path.DirectorySeparatorChar));
        string srcLicense = Path.Combine(projectRoot, OrtLicenseRepoPath.Replace('/', Path.DirectorySeparatorChar));
        string srcNotices = Path.Combine(projectRoot, OrtNoticesRepoPath.Replace('/', Path.DirectorySeparatorChar));

        if (!File.Exists(srcDll))
        {
            throw new FileNotFoundException("Repository onnxruntime.dll not found.", srcDll);
        }
        if (!File.Exists(srcLicense))
        {
            throw new FileNotFoundException("Repository ONNX Runtime LICENSE not found.", srcLicense);
        }
        if (!File.Exists(srcNotices))
        {
            throw new FileNotFoundException("Repository ONNX Runtime ThirdPartyNotices.txt not found.", srcNotices);
        }

        if (!string.Equals(Sha256File(bundledDll), Sha256File(srcDll), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Bundled onnxruntime.dll hash does not match verified repository ORT binary.");
        }

        File.Copy(srcLicense, Path.Combine(pluginsX64Dir, "LICENSE"), overwrite: true);
        File.Copy(srcNotices, Path.Combine(pluginsX64Dir, "ThirdPartyNotices.txt"), overwrite: true);
    }

    private static string Sha256File(string path)
    {
        using var sha = SHA256.Create();
        using FileStream fs = File.OpenRead(path);
        byte[] hash = sha.ComputeHash(fs);
        return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
    }
}
#endif
