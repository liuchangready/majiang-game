#nullable enable
using System;

namespace Mahjong.Unity.App
{
    [Serializable]
    public sealed class AppConfig
    {
        public bool localLiteMode;
        public string? localLiteDataRoot;
        public int targetFrameRate = 60;
        public int pumpBarrierTimeoutMs = 2000;
        public int closeTimeoutMs = 3000;
        public int cancelObservationMs = 100;
        public int maxDispatchPerFrame = 128;
        public float maxDispatchMsPerFrame = 4.0f;

        // Explicit opt-in Local Lite L1 configuration (default disabled: Basic AI, no cheats).
        public bool enableLocalLiteL1;
        public string? localLiteL1ModelDir;
        public string? localLiteL1ExpectedModelVersion;
        public string? localLiteL1Backend;
        public double localLiteL1MaxSoftBudgetMs = 30.0;
        public double localLiteL1SubmitReserveMs = 22.0;
        public long localLiteL1MinRemainingMs = 15L;
        public bool localLiteRequireTrustedBinding;

        // Verification-only controls: honored ONLY when launched through explicit verification entrypoint
        // (or dedicated test harness with localLiteValidationMode = true).
        public bool localLiteValidationMode;
        public bool hasLocalLiteSeed;
        public ulong localLiteSeed;
        public bool localLiteCaptureTelemetry;
        public int localLiteL1InjectTimeoutCount;
        public int localLiteL1InjectTimeoutDelayMs;
    }
}
