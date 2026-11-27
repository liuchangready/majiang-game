namespace CheatAiBatchRunner;

/// <summary>Deterministic paired design; evidence is populated only from actual host records.</summary>
internal static class PairedRunPlan
{
    private const ulong GoldenRatio = 0x9E3779B97F4A7C15UL;

    internal sealed record RoundEvidence(string RoundId, int RotationIndex, ulong Seed, int TargetSeat,
        string Status, bool? Terminal, bool? Passed, long[]? FinalScores, int? RemainingRiichiSticks,
        int? WallAssignedCount, bool? WallConserved, string[]? ConservationErrors, string Error);
    internal sealed record Leg(string ProfileId, int TargetSeat, ulong Seed, string Status,
        string NotRunReason, string FirstFailure, RoundEvidence[] Rounds);
    internal sealed record Rotation(int RotationIndex, ulong Seed, Leg Candidate, Leg Control);
    internal sealed record Pair(string PairId, int PairIndex, ulong PairSeed, Rotation[] Rotations);
    internal sealed record Plan(string Status, ulong MasterSeed, int RequestedPairs,
        string CandidateProfileId, string ControlProfileId, Pair[] Pairs, string Boundary);

    internal static Plan Create(int pairCount, ulong masterSeed, string candidateProfile, string controlProfile)
    {
        if (pairCount < 1) throw new ArgumentOutOfRangeException(nameof(pairCount));
        if (string.IsNullOrWhiteSpace(candidateProfile)) throw new ArgumentException("Candidate profile is required.", nameof(candidateProfile));
        if (string.IsNullOrWhiteSpace(controlProfile)) throw new ArgumentException("Control profile is required.", nameof(controlProfile));

        Pair[] pairs = Enumerable.Range(1, pairCount).Select(index =>
        {
            ulong pairSeed = DerivePairSeed(masterSeed, index);
            Rotation[] rotations = Enumerable.Range(0, 4).Select(rotation =>
            {
                ulong seed = DeriveRotationSeed(pairSeed, rotation);
                string reason = "NOT_RUN: LocalTableHost exposes one global AI profile; per-seat profile and authority-receipt correlation are unavailable.";
                return new Rotation(rotation, seed,
                    new Leg(candidateProfile, rotation, seed, "not-run", reason, string.Empty,
                        Array.Empty<RoundEvidence>()),
                    new Leg(controlProfile, rotation, seed, "not-run", reason, string.Empty,
                        Array.Empty<RoundEvidence>()));
            }).ToArray();
            return new Pair("pair-" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
                index, pairSeed, rotations);
        }).ToArray();

        return new Plan("plan", masterSeed, pairCount, candidateProfile, controlProfile, pairs,
            "Plan only. Same derived seed per candidate/control rotation; target seats rotate 0,1,2,3. No outcomes or scores are fabricated.");
    }

    internal static ulong DerivePairSeed(ulong masterSeed, int pairIndex)
    {
        if (pairIndex < 1) throw new ArgumentOutOfRangeException(nameof(pairIndex));
        return Mix(unchecked(masterSeed + (ulong)pairIndex * GoldenRatio));
    }

    internal static ulong DeriveRotationSeed(ulong pairSeed, int rotationIndex)
    {
        if (rotationIndex < 0 || rotationIndex > 3) throw new ArgumentOutOfRangeException(nameof(rotationIndex));
        return Mix(unchecked(pairSeed + (ulong)rotationIndex * GoldenRatio));
    }

    private static ulong Mix(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }
}
