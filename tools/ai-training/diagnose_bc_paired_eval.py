#!/usr/bin/env python3
"""Standalone, read-only diagnostic & recomputation tool for M3-07 L1 BC vs Basic paired evaluation.

Recomputes frozen identity, SHA-256 manifest, preregistration binding, 125-pair / 1,000-round
statistics (-720.8 pts/pair), verifies 4D alignment and 1-to-1 authoritative receipts/versions/
high-watermarks across paired-plan, paired-rounds, decisions.jsonl and LocalSave (.save) checkpoints,
reconstructs exact per-window states (physical-ID deduplicated visibility, closed-kan fixed melds,
decision-time dora indicators, active pon state), and reports pair-clustered uncertainty.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import random
import re
import struct
import sys
import tempfile
import time
from collections import Counter, defaultdict
from pathlib import Path, PurePosixPath
from typing import Any

MASK64 = (1 << 64) - 1
GOLDEN_RATIO = 0x9E3779B97F4A7C15
SHUFFLE_DOMAIN_TAG = 0x53485546464C4501
SEAT_STRATEGY_DOMAIN_TAG = 0x534541545F534545
HISTORICAL_R1_PREREG_SHA256 = "ba67090cd8271cab2d91cb60aadf17a9a263fd43cc89392dc7c91755028c2477"
APPROVED_FORMAL_ERRATUM_SHA256 = "3de6eeaed39484edaabb1af608d5d990711da2cae91c33e0eb6cac9e4ece2919"
APPROVED_FORMAL_MANIFEST_SHA256 = "ddf40b2ee63dc9e6702277d0ff3f47f26536506763c7c2db90da9e7e6c11ab0f"
APPROVED_FORMAL_CORE_SHA256 = {
    "paired-plan.json": "6651d07e126081f13ff253c886bb757a07e1739223c9157563d3e4935e3ebebd",
    "paired-rounds.jsonl": "30ae43c310e5ad095f84d042ba70ee6d14761ea9b3acf0d88222bcc1280006a2",
    "decisions.jsonl": "d28d88d1a9b3eb44927cb17ed8674163de32f2b5b9bd53f587f7ef586d3db55b",
}
CORE_RUN_FILES = ("paired-plan.json", "paired-rounds.jsonl", "decisions.jsonl")
TERMINAL_HONOR_INDICES = (0, 8, 9, 17, 18, 26, 27, 28, 29, 30, 31, 32, 33)
CLUSTER_BOOT_REPLICATES = 2000
CLUSTER_BOOT_SEED = 20261207

EVENT_NAMES = {
    0: "RoundStarted",
    1: "TilesDealt",
    2: "DoraRevealed",
    3: "TileDrawn",
    4: "RinshanDrawn",
    5: "TileDiscarded",
    6: "ResponseWindowOpened",
    7: "ChankanWindowOpened",
    8: "ResponseClaimed",
    9: "KanDeclared",
    10: "TsumoWin",
    11: "RonWin",
    12: "ExhaustiveDraw",
    13: "AbortiveDraw",
    14: "WallExhausted",
    15: "RoundEnded",
    16: "RiichiDeclared",
    17: "ChiDeclared",
    18: "PonDeclared",
    19: "CheatApplied",
}


# ---------------------------------------------------------------------------
# Statistical helpers (formal pair-level t-CI & pair-clustered bootstrap CI)
# ---------------------------------------------------------------------------

def _betacf(a: float, b: float, x: float) -> float:
    max_iter = 200
    eps = 3.0e-14
    fpmin = 1.0e-300
    qab, qap, qam = a + b, a + 1.0, a - 1.0
    c = 1.0
    d = 1.0 - qab * x / qap
    if abs(d) < fpmin:
        d = fpmin
    d = 1.0 / d
    h = d
    for m in range(1, max_iter + 1):
        m2 = 2 * m
        aa = m * (b - m) * x / ((qam + m2) * (a + m2))
        d = 1.0 / (fpmin if abs(1.0 + aa * d) < fpmin else (1.0 + aa * d))
        c = fpmin if abs(1.0 + aa / c) < fpmin else (1.0 + aa / c)
        h *= d * c
        aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2))
        d = 1.0 / (fpmin if abs(1.0 + aa * d) < fpmin else (1.0 + aa * d))
        c = fpmin if abs(1.0 + aa / c) < fpmin else (1.0 + aa / c)
        delta = d * c
        h *= delta
        if abs(delta - 1.0) < eps:
            break
    return h


def _betai(a: float, b: float, x: float) -> float:
    if x <= 0.0:
        return 0.0
    if x >= 1.0:
        return 1.0
    bt = math.exp(math.lgamma(a + b) - math.lgamma(a) - math.lgamma(b) + a * math.log(x) + b * math.log(1.0 - x))
    if x < (a + 1.0) / (a + b + 2.0):
        return bt * _betacf(a, b, x) / a
    return 1.0 - bt * _betacf(b, a, 1.0 - x) / b


def student_t_two_sided_cdf(t_abs: float, df: int) -> float:
    x = df / (df + t_abs * t_abs)
    return 1.0 - _betai(df / 2.0, 0.5, x)


def student_t_two_sided_pvalue(t_abs: float, df: int) -> float:
    x = df / (df + t_abs * t_abs)
    return _betai(df / 2.0, 0.5, x)


def exact_t95_critical(df: int) -> float:
    lo, hi = 1.0, 20.0
    for _ in range(100):
        mid = 0.5 * (lo + hi)
        if student_t_two_sided_cdf(mid, df) < 0.95:
            lo = mid
        else:
            hi = mid
    return 0.5 * (lo + hi)


def pair_student_t_summary(values: list[float]) -> dict[str, Any]:
    """Formal paired-group Student-t summary where each element is an independent pairId."""
    n = len(values)
    if n == 0:
        return {"n": 0, "sum": 0.0, "mean": None, "sd": None, "se": None, "ci95_lower": None, "ci95_upper": None, "t_stat": None, "p_two_sided": None}
    total = float(sum(values))
    mean = total / n
    if n < 2:
        return {"n": n, "sum": total, "mean": mean, "sd": None, "se": None, "ci95_lower": None, "ci95_upper": None, "t_stat": None, "p_two_sided": None}
    var = sum((x - mean) ** 2 for x in values) / (n - 1)
    sd = math.sqrt(var)
    se = sd / math.sqrt(n)
    df = n - 1
    t_crit = exact_t95_critical(df)
    hw = t_crit * se
    t_stat = mean / se if se > 0 else (0.0 if mean == 0 else float("inf"))
    p_val = student_t_two_sided_pvalue(abs(t_stat), df) if se > 0 else (1.0 if mean == 0 else 0.0)
    return {
        "n": n,
        "sum": total,
        "mean": mean,
        "sd": sd,
        "se": se,
        "ci95_lower": mean - hw,
        "ci95_upper": mean + hw,
        "t_stat": t_stat,
        "p_two_sided": p_val,
    }


def _percentile(sorted_vals: list[float], q: float) -> float:
    if not sorted_vals:
        raise ValueError("Cannot compute percentile of empty list")
    if len(sorted_vals) == 1:
        return sorted_vals[0]
    pos = q * (len(sorted_vals) - 1)
    lo = int(math.floor(pos))
    hi = int(math.ceil(pos))
    if lo == hi:
        return sorted_vals[lo]
    return sorted_vals[lo] + (pos - lo) * (sorted_vals[hi] - sorted_vals[lo])


def pair_clustered_rate_ci(
    pair_kn: dict[int, tuple[int, int]],
    total_pairs: int,
    replicates: int = CLUSTER_BOOT_REPLICATES,
    seed: int = CLUSTER_BOOT_SEED,
) -> dict[str, Any]:
    """Pair-clustered ratio summary: resamples all pairIds (1..total_pairs) with replacement."""
    all_pairs = [pair_kn.get(p, (0, 0)) for p in range(1, total_pairs + 1)]
    tot_k = sum(k for k, _n in all_pairs)
    tot_n = sum(n for _k, n in all_pairs)
    contrib = sum(1 for _k, n in all_pairs if n > 0)
    if tot_n == 0:
        return {
            "k": 0,
            "n": 0,
            "rate": None,
            "contributing_pairs": 0,
            "total_pairs": total_pairs,
            "cluster_se": None,
            "cluster_boot_ci95_lower": None,
            "cluster_boot_ci95_upper": None,
            "boot_valid_replicates": 0,
            "ci_status": "empty_denominator",
            "ci_degenerate": True,
            "ci_note": "No observations (n=0); interval not estimable.",
        }
    rate = tot_k / tot_n
    if tot_k == 0 or tot_k == tot_n:
        return {
            "k": tot_k,
            "n": tot_n,
            "rate": rate,
            "contributing_pairs": contrib,
            "total_pairs": total_pairs,
            "cluster_se": None,
            "cluster_boot_ci95_lower": None,
            "cluster_boot_ci95_upper": None,
            "boot_valid_replicates": 0,
            "ci_status": "degenerate_boundary_all_zero" if tot_k == 0 else "degenerate_boundary_all_one",
            "ci_degenerate": True,
            "ci_note": (
                "Empirical cluster bootstrap degenerates at boundary (k==0 or k==n); "
                "lower/upper bounds are non-estimable for unseen-seed population rates."
            ),
        }
    # Analytical cluster-robust ratio SE across contributing pairs
    if contrib >= 2:
        sq_res = sum((k - rate * n) ** 2 for k, n in all_pairs if n > 0)
        cluster_se = math.sqrt((contrib / (contrib - 1)) * sq_res / (tot_n * tot_n))
    else:
        cluster_se = None

    rng = random.Random(seed)
    boot_vals: list[float] = []
    for _ in range(replicates):
        bk, bn = 0, 0
        for _j in range(total_pairs):
            k_i, n_i = all_pairs[rng.randrange(total_pairs)]
            bk += k_i
            bn += n_i
        if bn > 0:
            boot_vals.append(bk / bn)
    boot_vals.sort()
    ci_lo = _percentile(boot_vals, 0.025) if len(boot_vals) >= 20 else None
    ci_hi = _percentile(boot_vals, 0.975) if len(boot_vals) >= 20 else None
    if ci_lo is None or ci_hi is None or boot_vals[0] == boot_vals[-1]:
        return {
            "k": tot_k,
            "n": tot_n,
            "rate": rate,
            "contributing_pairs": contrib,
            "total_pairs": total_pairs,
            "cluster_se": cluster_se,
            "cluster_boot_ci95_lower": None,
            "cluster_boot_ci95_upper": None,
            "boot_valid_replicates": len(boot_vals),
            "ci_status": "degenerate_zero_variance",
            "ci_degenerate": True,
            "ci_note": "Empirical cluster bootstrap has zero variance across contributing pairs.",
        }
    return {
        "k": tot_k,
        "n": tot_n,
        "rate": rate,
        "contributing_pairs": contrib,
        "total_pairs": total_pairs,
        "cluster_se": cluster_se,
        "cluster_boot_ci95_lower": ci_lo,
        "cluster_boot_ci95_upper": ci_hi,
        "boot_valid_replicates": len(boot_vals),
        "ci_status": "valid",
        "ci_degenerate": False,
    }


def pair_clustered_rate_diff_ci(
    cand_pair_kn: dict[int, tuple[int, int]],
    ctrl_pair_kn: dict[int, tuple[int, int]],
    total_pairs: int,
    replicates: int = CLUSTER_BOOT_REPLICATES,
    seed: int = CLUSTER_BOOT_SEED,
) -> dict[str, Any]:
    """Pair-clustered bootstrap CI for rate_candidate - rate_control on matched pairs."""
    c_pairs = [cand_pair_kn.get(p, (0, 0)) for p in range(1, total_pairs + 1)]
    k_pairs = [ctrl_pair_kn.get(p, (0, 0)) for p in range(1, total_pairs + 1)]
    ck_tot, cn_tot = sum(x[0] for x in c_pairs), sum(x[1] for x in c_pairs)
    kk_tot, kn_tot = sum(x[0] for x in k_pairs), sum(x[1] for x in k_pairs)
    if cn_tot == 0 or kn_tot == 0:
        return {"diff": None, "cluster_boot_ci95_lower": None, "cluster_boot_ci95_upper": None}
    raw_diff = (ck_tot / cn_tot) - (kk_tot / kn_tot)
    rng = random.Random(seed)
    boot_diffs: list[float] = []
    for _ in range(replicates):
        bck, bcn, bkk, bkn = 0, 0, 0, 0
        for _j in range(total_pairs):
            idx = rng.randrange(total_pairs)
            bck += c_pairs[idx][0]
            bcn += c_pairs[idx][1]
            bkk += k_pairs[idx][0]
            bkn += k_pairs[idx][1]
        if bcn > 0 and bkn > 0:
            boot_diffs.append((bck / bcn) - (bkk / bkn))
    boot_diffs.sort()
    return {
        "diff": raw_diff,
        "cluster_boot_ci95_lower": _percentile(boot_diffs, 0.025) if len(boot_diffs) >= 20 else None,
        "cluster_boot_ci95_upper": _percentile(boot_diffs, 0.975) if len(boot_diffs) >= 20 else None,
    }


def pair_clustered_mean_ci(
    pair_sn: dict[int, tuple[float, int]],
    total_pairs: int,
    replicates: int = CLUSTER_BOOT_REPLICATES,
    seed: int = CLUSTER_BOOT_SEED,
) -> dict[str, Any]:
    """Pair-clustered summary for descriptive mean score/diff across subgroups."""
    all_pairs = [pair_sn.get(p, (0.0, 0)) for p in range(1, total_pairs + 1)]
    tot_s = float(sum(s for s, _n in all_pairs))
    tot_n = sum(n for _s, n in all_pairs)
    contrib = sum(1 for _s, n in all_pairs if n > 0)
    if tot_n == 0:
        return {
            "n": 0,
            "sum": 0.0,
            "mean": None,
            "contributing_pairs": 0,
            "total_pairs": total_pairs,
            "cluster_se": None,
            "cluster_boot_ci95_lower": None,
            "cluster_boot_ci95_upper": None,
        }
    mean = tot_s / tot_n
    if contrib >= 2:
        sq_res = sum((s - mean * n) ** 2 for s, n in all_pairs if n > 0)
        cluster_se = math.sqrt((contrib / (contrib - 1)) * sq_res / (tot_n * tot_n))
    else:
        cluster_se = None

    rng = random.Random(seed)
    boot_vals: list[float] = []
    for _ in range(replicates):
        bs, bn = 0.0, 0
        for _j in range(total_pairs):
            s_i, n_i = all_pairs[rng.randrange(total_pairs)]
            bs += s_i
            bn += n_i
        if bn > 0:
            boot_vals.append(bs / bn)
    boot_vals.sort()
    return {
        "n": tot_n,
        "sum": tot_s,
        "mean": mean,
        "contributing_pairs": contrib,
        "total_pairs": total_pairs,
        "cluster_se": cluster_se,
        "cluster_boot_ci95_lower": _percentile(boot_vals, 0.025) if len(boot_vals) >= 20 else None,
        "cluster_boot_ci95_upper": _percentile(boot_vals, 0.975) if len(boot_vals) >= 20 else None,
    }


# ---------------------------------------------------------------------------
# Provenance, output-guard & integrity helpers
# ---------------------------------------------------------------------------

def mix64(value: int) -> int:
    value &= MASK64
    value = ((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9) & MASK64
    value = ((value ^ (value >> 27)) * 0x94D049BB133111EB) & MASK64
    return (value ^ (value >> 31)) & MASK64


def derive_pair_seed(master_seed: int, pair_index: int) -> int:
    return mix64(master_seed + pair_index * GOLDEN_RATIO)


def derive_rotation_seed(pair_seed: int, rotation_index: int) -> int:
    return mix64(pair_seed + rotation_index * GOLDEN_RATIO)


def derive_shuffle_seed(master_seed: int, pair_index: int, rotation_index: int) -> int:
    rot_seed = derive_rotation_seed(derive_pair_seed(master_seed, pair_index), rotation_index)
    return mix64(rot_seed ^ SHUFFLE_DOMAIN_TAG)


def derive_seat_strategy_seed(master_seed: int, pair_index: int, rotation_index: int, seat: int) -> int:
    rot_seed = derive_rotation_seed(derive_pair_seed(master_seed, pair_index), rotation_index)
    return mix64((rot_seed + (seat + 1) * GOLDEN_RATIO) ^ SEAT_STRATEGY_DOMAIN_TAG)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1024 * 1024)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest().lower()


def validate_output_paths(
    run_dir: Path,
    out_path: Path,
    cases_path: Path | None,
    protected_files: list[Path],
) -> list[str]:
    """Fail-closed check ensuring outputs never collide with inputs or with each other."""
    errors: list[str] = []
    resolved_run = run_dir.resolve()
    resolved_out = out_path.resolve()
    targets: list[tuple[str, Path]] = [("--output-json", resolved_out)]
    if cases_path is not None:
        resolved_cases = cases_path.resolve()
        if resolved_cases == resolved_out:
            errors.append(f"--output-json and --cases-json resolve to the same path: {resolved_out}")
        targets.append(("--cases-json", resolved_cases))

    resolved_protected = [p.resolve() for p in protected_files]
    existing_inodes: dict[tuple[int, int], Path] | None = None

    for flag, target in targets:
        if target == resolved_run or resolved_run in target.parents:
            errors.append(f"{flag} ({target}) points inside read-only --run-dir ({resolved_run})")
        for p in resolved_protected:
            if target == p:
                errors.append(f"{flag} ({target}) points to read-only input file ({p})")
            elif target.exists() and p.exists():
                try:
                    if os.path.samefile(target, p):
                        errors.append(f"{flag} ({target}) hardlinks to read-only input file ({p})")
                except OSError:
                    pass
        if target.exists() and target.is_file():
            if existing_inodes is None:
                existing_inodes = {}
                if resolved_run.is_dir():
                    for rf in resolved_run.rglob("*"):
                        if rf.is_file():
                            try:
                                st = rf.stat()
                                if st.st_ino:
                                    existing_inodes[(st.st_dev, st.st_ino)] = rf
                            except OSError:
                                pass
            try:
                tst = target.stat()
                if tst.st_ino and (tst.st_dev, tst.st_ino) in existing_inodes:
                    matched_inp = existing_inodes[(tst.st_dev, tst.st_ino)]
                    errors.append(f"{flag} ({target}) hardlinks to read-only input inside --run-dir ({matched_inp})")
            except OSError:
                pass
    return errors


def atomic_write_json(target: Path, payload: Any) -> None:
    """Write JSON atomically using an exclusively created (O_EXCL) unique temp file."""
    target.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    tmp_path: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(
            mode="w",
            encoding="utf-8",
            dir=target.parent,
            prefix=f".m309_tmp_{os.getpid()}_",
            suffix=".tmp",
            delete=False,
        ) as tf:
            tmp_path = Path(tf.name)
            tf.write(text)
            tf.flush()
            os.fsync(tf.fileno())
        os.replace(tmp_path, target)
        tmp_path = None
    finally:
        if tmp_path is not None and tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def normalize_manifest_relpath(run_dir: Path, raw_rel: str) -> str | None:
    cleaned = raw_rel.strip()
    if cleaned.startswith("*"):
        cleaned = cleaned[1:]
    cleaned = cleaned.replace("\\", "/")
    if not cleaned:
        return None
    posix = PurePosixPath(cleaned)
    if posix.is_absolute() or ".." in posix.parts:
        return None
    if len(cleaned) >= 2 and cleaned[1] == ":":
        return None
    try:
        resolved = (run_dir / posix).resolve()
        return resolved.relative_to(run_dir.resolve()).as_posix()
    except (ValueError, OSError):
        return None


def verify_sha256_manifest(run_dir: Path, heartbeat_fn=None) -> tuple[int, str | None, list[str]]:
    manifest_path = run_dir / "sha256.txt"
    errors: list[str] = []
    if not manifest_path.is_file():
        return 0, None, [f"Missing sha256.txt in {run_dir}"]
    manifest_sha = sha256_file(manifest_path)
    lines = [ln.strip() for ln in manifest_path.read_text(encoding="utf-8-sig").splitlines() if ln.strip()]
    if not lines:
        return 0, manifest_sha, ["sha256.txt is empty (0 entries)"]

    seen_paths: set[str] = set()
    checked = 0
    for ln in lines:
        parts = ln.split(None, 1)
        if len(parts) != 2:
            errors.append(f"Malformed sha256.txt line: {ln}")
            continue
        expected_hash = parts[0].lower()
        if not re.fullmatch(r"[0-9a-f]{64}", expected_hash):
            errors.append(f"Invalid SHA-256 hex: {parts[0]!r}")
            continue
        norm_rel = normalize_manifest_relpath(run_dir, parts[1])
        if norm_rel is None or norm_rel == "sha256.txt":
            errors.append(f"Invalid or unsafe relative path: {parts[1]!r}")
            continue
        norm_key = norm_rel.lower()
        if norm_key in seen_paths:
            errors.append(f"Duplicate sha256.txt entry for path: {norm_rel}")
            continue
        seen_paths.add(norm_key)
        target = run_dir / norm_rel
        if not target.is_file():
            errors.append(f"Missing hashed file: {norm_rel}")
            continue
        actual_hash = sha256_file(target)
        checked += 1
        if actual_hash != expected_hash:
            errors.append(f"SHA-256 mismatch for {norm_rel}: expected={expected_hash}, actual={actual_hash}")
        if heartbeat_fn is not None and checked % 500 == 0:
            heartbeat_fn(f"sha256_verify checked={checked}")

    for core in CORE_RUN_FILES:
        if core.lower() not in seen_paths:
            errors.append(f"Core run artifact missing from sha256.txt: {core}")

    resolved_root = run_dir.resolve()
    actual_rel_files = {
        p.resolve().relative_to(resolved_root).as_posix().lower(): p.resolve().relative_to(resolved_root).as_posix()
        for p in resolved_root.rglob("*")
        if p.is_file()
    }
    actual_rel_files.pop("sha256.txt", None)
    unindexed = sorted(v for k, v in actual_rel_files.items() if k not in seen_paths)
    if unindexed:
        errors.append(f"Unindexed files present on disk ({len(unindexed)} total, e.g. {', '.join(unindexed[:5])})")
    if checked == 0:
        errors.append("sha256.txt verified 0 files")
    return checked, manifest_sha, errors


def validate_preregistration(
    prereg_path: Path,
    erratum_path: Path | None,
    exec_cfg: dict[str, Any],
    master_seed: int,
    requested_pairs: int,
    complete_pairs: int,
    run_dir: Path,
    manifest_sha: str | None,
) -> tuple[dict[str, Any], list[str]]:
    errors: list[str] = []
    if not prereg_path.is_file():
        return {}, [f"Missing --preregistration-json: {prereg_path}"]
    prereg_sha = sha256_file(prereg_path)
    prereg = json.loads(prereg_path.read_text(encoding="utf-8-sig"))
    design = prereg["design"]
    frozen = prereg["frozen_inputs"]

    exec_prereg_sha = (exec_cfg.get("preregistrationSha256") or "").strip().lower()
    if not exec_prereg_sha:
        errors.append("executionConfig.preregistrationSha256 is missing")
    elif exec_prereg_sha != prereg_sha:
        errors.append(f"executionConfig.preregistrationSha256 mismatch: run={exec_prereg_sha} vs prereg={prereg_sha}")
    if not (exec_cfg.get("preregistrationPath") or "").strip():
        errors.append("executionConfig.preregistrationPath is missing")

    seed_prereg = int(design["master_seed"])
    seed_hex_raw = str(design["master_seed_hex"])
    try:
        seed_hex_val = int(seed_hex_raw, 16)
    except ValueError:
        seed_hex_val = -1
        errors.append(f"Invalid design.master_seed_hex: {seed_hex_raw}")

    erratum_info = None
    if seed_hex_val != seed_prereg:
        if prereg_sha != HISTORICAL_R1_PREREG_SHA256 or erratum_path is None or not erratum_path.is_file():
            errors.append(f"master_seed_hex ({seed_hex_raw}) != master_seed ({seed_prereg}) without valid erratum")
        else:
            erratum_sha = sha256_file(erratum_path)
            erratum = json.loads(erratum_path.read_text(encoding="utf-8-sig"))
            if erratum.get("original_preregistration_sha256", "").lower() != prereg_sha:
                errors.append("Erratum original_preregistration_sha256 mismatch")
            elif prereg_sha == HISTORICAL_R1_PREREG_SHA256 and erratum_sha != APPROVED_FORMAL_ERRATUM_SHA256:
                errors.append(f"Erratum SHA-256 mismatch with approved formal erratum: {erratum_sha}")
            else:
                erratum_info = {"erratum_sha256": erratum_sha, "original_hex": seed_hex_raw}

    if master_seed != seed_prereg:
        errors.append(f"masterSeedDecimal {master_seed} != preregistered {seed_prereg}")
    try:
        if int(str(exec_cfg.get("masterSeed", "")), 16) != master_seed:
            errors.append(f"executionConfig.masterSeed != masterSeedDecimal ({master_seed})")
    except ValueError:
        errors.append(f"Invalid executionConfig.masterSeed: {exec_cfg.get('masterSeed')!r}")

    req_pairs_prereg = int(design["sample_size_pairs"])
    if requested_pairs != req_pairs_prereg or complete_pairs != req_pairs_prereg:
        errors.append(f"pair count mismatch: requested={requested_pairs}, complete={complete_pairs}, prereg={req_pairs_prereg}")

    for cfg_k, prereg_val in (
        ("candidateProfileId", design["candidate_profile"]),
        ("controlProfileId", design["control_profile"]),
        ("opponentProfileId", design["opponent_profile"]),
        ("characterIds", design["character_ids"]),
        ("rulesetVersion", design["ruleset_version"]),
        ("aiCheatsEnabled", not bool(design["disable_ai_cheats"])),
    ):
        if exec_cfg.get(cfg_k) != prereg_val:
            errors.append(f"executionConfig.{cfg_k}={exec_cfg.get(cfg_k)!r} != preregistered {prereg_val!r}")

    onnx_cfg = exec_cfg.get("onnxModel") or {}
    for cfg_k, prereg_val in (
        ("modelId", frozen["model_id"]),
        ("onnxSha256", frozen["onnx_sha256"]),
        ("manifestSha256", frozen["model_manifest_sha256"]),
        ("contractManifestSha256", frozen["contract_manifest_sha256"]),
        ("intraOpNumThreads", design["onnx_intra_op_threads"]),
        ("interOpNumThreads", design["onnx_inter_op_threads"]),
    ):
        if onnx_cfg.get(cfg_k) != prereg_val:
            errors.append(f"executionConfig.onnxModel.{cfg_k}={onnx_cfg.get(cfg_k)!r} != preregistered {prereg_val!r}")

    # Bind to approved historical formal manifest & core file hashes when validating the historical formal preregistration
    if prereg_sha == HISTORICAL_R1_PREREG_SHA256:
        if manifest_sha is None:
            errors.append("Historical formal run requires --verify-sha256 (manifest_sha missing)")
        elif manifest_sha != APPROVED_FORMAL_MANIFEST_SHA256:
            errors.append(
                f"sha256.txt manifest SHA mismatch with approved historical formal identity: "
                f"actual={manifest_sha} != approved={APPROVED_FORMAL_MANIFEST_SHA256}"
            )
        for rel_name, exp_sha in APPROVED_FORMAL_CORE_SHA256.items():
            actual_core = sha256_file(run_dir / rel_name)
            if actual_core != exp_sha:
                errors.append(f"Core file {rel_name} SHA mismatch with approved formal identity: {actual_core} != {exp_sha}")

    return {
        "preregistration_sha256": prereg_sha,
        "approved_manifest_sha256": APPROVED_FORMAL_MANIFEST_SHA256 if prereg_sha == HISTORICAL_R1_PREREG_SHA256 else manifest_sha,
        "erratum": erratum_info,
        "min_meaningful_paired_net_diff": float(prereg["decision_rule"]["min_meaningful_paired_net_diff_points_per_pair"]),
    }, errors


# ---------------------------------------------------------------------------
# Pure-Python LocalSave (.save) & RoundRecoveryState decoder
# ---------------------------------------------------------------------------

class BinReader:
    def __init__(self, data: bytes):
        self.data = data
        self.pos = 0

    def read_bytes_raw(self, n: int) -> bytes:
        if n < 0 or self.pos + n > len(self.data):
            raise ValueError(f"EOF at {self.pos}, need {n}, len {len(self.data)}")
        b = self.data[self.pos : self.pos + n]
        self.pos += n
        return b

    def u8(self) -> int:
        return self.read_bytes_raw(1)[0]

    def i8(self) -> int:
        return struct.unpack("<b", self.read_bytes_raw(1))[0]

    def i16(self) -> int:
        return struct.unpack("<h", self.read_bytes_raw(2))[0]

    def bool(self) -> bool:
        return self.u8() != 0

    def i32(self) -> int:
        return struct.unpack("<i", self.read_bytes_raw(4))[0]

    def u32(self) -> int:
        return struct.unpack("<I", self.read_bytes_raw(4))[0]

    def i64(self) -> int:
        return struct.unpack("<q", self.read_bytes_raw(8))[0]

    def u64(self) -> int:
        return struct.unpack("<Q", self.read_bytes_raw(8))[0]

    def str(self) -> str:
        n = self.i32()
        return self.read_bytes_raw(n).decode("utf-8")

    def cstr(self) -> str:
        n = 0
        shift = 0
        while True:
            b = self.u8()
            n |= (b & 0x7F) << shift
            if not (b & 0x80):
                break
            shift += 7
        return self.read_bytes_raw(n).decode("utf-8")

    def bytes_blob(self) -> bytes:
        n = self.i32()
        return self.read_bytes_raw(n)

    def hash_blob(self) -> bytes:
        n = self.i32()
        if n != 32:
            raise ValueError(f"Invalid hash len {n}")
        return self.read_bytes_raw(32)


def read_round_event(r: BinReader) -> tuple[int, int, int, int | None, str | None]:
    etype = r.u8()
    ordinal = r.i32()
    seat = r.i32()
    tile = r.i32() if r.bool() else None
    detail = r.cstr() if r.bool() else None
    return (etype, ordinal, seat, tile, detail)


def decode_round_recovery(payload: bytes) -> dict[str, Any]:
    r = BinReader(payload)
    magic = r.i32()
    if magic != 0x4D4A5231:
        raise ValueError(f"Bad MJR1 magic {magic:#x}")
    ver = r.i32()
    if ver == 4:
        _confirm_seat0 = r.bool()
    round_id = r.cstr()
    dealer = r.i32()
    rwind = r.i32()
    rnum = r.i32()
    honba = r.i32()
    _spec_riichi = r.i32()
    sc_cnt = r.i32()
    init_scores = [r.i64() for _ in range(sc_cnt)]
    round_version = r.i64()
    _phase = r.u8()
    _cur_seat = r.i32()
    scores = [r.i64() for _ in range(r.i32())]
    riichi_sticks = r.i32()
    riichi_declared = [r.bool() for _ in range(4)]
    meld_cnt = r.i32()
    melds = []
    for _ in range(meld_cnt):
        mkind = r.u8()
        mseat = r.i32()
        mfrom = r.i32()
        mcalled = r.i32()
        mtcnt = r.i32()
        mtiles = [r.i32() for _ in range(mtcnt)]
        melds.append((mkind, mseat, mfrom, mcalled, mtiles))
    _pending_kan_dora = r.i32()
    tcnt = r.i32()
    if tcnt != 136:
        raise ValueError(f"Expected 136 tile placements, got {tcnt}")
    placements = [(r.i32(), r.u8(), r.i8(), r.i16()) for _ in range(tcnt)]
    wall_ptr = r.i32()
    wall_end = r.i32()
    _rinshan_ptr = r.i32()
    _rev = r.i32()
    _kan_cnt = r.i32()
    dora_cnt = r.i32()
    dora = [r.i32() for _ in range(dora_cnt)]
    if r.bool():
        _ = (r.i32(), r.u8(), r.i8(), r.i16())
    if r.bool():
        _ = (r.i32(), r.i32(), r.i32())
    if r.bool():
        _ = (r.i32(), r.i32(), r.u8())
    _tile_hash = r.u64()
    if r.bool():
        raise ValueError("Unexpected open response window at terminal state")
    result = None
    if r.bool():
        _res_id = r.cstr()
        _res_rid = r.cstr()
        okind = r.u8()
        wseat = r.i32()
        lseat = r.i32()
        tpcnt = r.i32()
        tenpai_seats = [r.i32() for _ in range(tpcnt)]
        reason = r.cstr()
        r_start = [r.i64() for _ in range(r.i32())]
        r_final = [r.i64() for _ in range(r.i32())]
        r_deltas = [r.i64() for _ in range(r.i32())]
        _r_sriichi = r.i32()
        _r_rriichi = r.i32()
        end_reason = r.u8()
        _utc_ticks = r.i64()
        _mono = r.i64()
        revcnt = r.i32()
        for _ in range(revcnt):
            read_round_event(r)
        result = {
            "okind": okind,
            "wseat": wseat,
            "lseat": lseat,
            "tenpai_seats": tenpai_seats,
            "reason": reason,
            "start": r_start,
            "final": r_final,
            "deltas": r_deltas,
            "end_reason": end_reason,
        }
    evcnt = r.i32()
    events = [read_round_event(r) for _ in range(evcnt)]
    if ver == 4 and r.bool():
        _ = (r.i32(), r.i32(), r.u8())
    _fp = r.u64()
    if r.pos != len(payload):
        raise ValueError(f"MJR1 trailing bytes: {r.pos} != {len(payload)}")
    return {
        "round_id": round_id,
        "round_version": round_version,
        "dealer": dealer,
        "rwind": rwind,
        "rnum": rnum,
        "honba": honba,
        "init_scores": init_scores,
        "scores": scores,
        "riichi_sticks": riichi_sticks,
        "riichi_declared": riichi_declared,
        "melds": melds,
        "dora": dora,
        "wall_ptr": wall_ptr,
        "wall_end": wall_end,
        "placements": placements,
        "result": result,
        "events": events,
    }


def decode_save_file(path: Path) -> dict[str, Any]:
    raw = path.read_bytes()
    if len(raw) < 48:
        raise ValueError(f"Truncated LocalSave file: {path}")
    magic, env_ver, plen = struct.unpack_from("<iii", raw, 0)
    if magic != 0x4C483450 or env_ver != 1:
        raise ValueError(f"Invalid LocalSave envelope in {path}")
    expected_sha = raw[12:44]
    payload = raw[44:]
    if len(payload) != plen or hashlib.sha256(payload).digest() != expected_sha:
        raise ValueError(f"LocalSave SHA-256 mismatch in {path}")
    r = BinReader(payload)
    _fmt_ver = r.i32()
    room_id = r.str()
    _origin = r.u8()
    _ruleset = r.i32()
    state_version = r.u64()
    last_event_seq = r.u64()
    _sfp = r.u64()
    _shash = r.hash_blob()
    _cver = r.i64()
    _cepoch = r.u64()
    _tver = r.i64()
    _chver = r.i64()
    _chfp = r.u64()
    _chbound = r.bool()
    base_cp = r.bytes_blob()
    cp_sha = r.hash_blob()
    if hashlib.sha256(base_cp).digest() != cp_sha:
        raise ValueError(f"BaseCheckpoint SHA-256 mismatch in {path}")
    cp_r = BinReader(base_cp)
    _cp_room = cp_r.str()
    _cp_sv = cp_r.u64()
    _cp_lseq = cp_r.u64()
    _cp_fp = cp_r.u64()
    _cp_rs = cp_r.i32()
    _cp_cver = cp_r.i64()
    _cp_schema = cp_r.i32()
    _cp_tver = cp_r.i64()
    _cp_mono = cp_r.i64()
    _cp_utc = cp_r.u64()
    _cp_boot = cp_r.str()
    state_payload = cp_r.bytes_blob()
    state_hash = cp_r.hash_blob()
    if hashlib.sha256(state_payload).digest() != state_hash:
        raise ValueError(f"StatePayload SHA-256 mismatch in {path}")
    rr = decode_round_recovery(state_payload)
    rr["save_room_id"] = room_id
    rr["save_state_version"] = int(state_version)
    rr["save_last_event_seq"] = int(last_event_seq)
    return rr


# ---------------------------------------------------------------------------
# Mahjong tile / shanten / BasicAiStrategy helpers
# ---------------------------------------------------------------------------

def tile_name(tid: int) -> str:
    t = tid >> 2
    c = tid & 3
    red = "r" if (t < 27 and (t % 9) == 4 and c == 3) else ""
    if t < 9:
        return f"{t + 1}m{red}"
    if t < 18:
        return f"{t - 8}s{red}"
    if t < 27:
        return f"{t - 17}p{red}"
    winds = ("E", "S", "W", "N")
    dragons = ("Wh", "Gr", "Rd")
    return winds[t - 27] if t < 31 else dragons[t - 31]


def seat_wind(seat: int, dealer: int) -> int:
    return ((seat - dealer + 4) % 4) + 1


def is_yakuhai(tid: int, sw: int, rw: int) -> bool:
    t = tid >> 2
    if t >= 31:
        return True
    if t >= 27:
        rank = (t - 27) + 1
        return rank == sw or rank == rw
    return False


def tile_cat(tid: int, sw: int, rw: int) -> str:
    t = tid >> 2
    if t >= 31:
        return "dragon"
    if t >= 27:
        rank = (t - 27) + 1
        return "yakuhai_wind" if (rank == sw or rank == rw) else "guest_wind"
    rank = (t % 9) + 1
    if rank in (1, 9):
        return "terminal_19"
    if rank in (2, 8):
        return "near_term_28"
    if (tid & 3) == 3 and rank == 5:
        return "red5"
    return "middle_37"


def dora_types_from_ind(inds: list[int]) -> set[int]:
    out = set()
    for ind in inds:
        t = ind >> 2
        if t < 27:
            base = (t // 9) * 9
            out.add(base + ((t % 9) + 1) % 9)
        elif t < 31:
            out.add(27 + ((t - 27 + 1) % 4))
        else:
            out.add(31 + ((t - 31 + 1) % 3))
    return out


def is_dora_tile(tid: int, dora_types: set[int]) -> bool:
    t = tid >> 2
    return (t in dora_types) or (t < 27 and (t % 9) == 4 and (tid & 3) == 3)


def _standard_shanten_rec(counts: list[int], idx: int, melds: int, pairs: int, taatsu: int, target_melds: int, best: list[int]) -> None:
    cur_t = min(taatsu, target_melds - melds)
    cur_sh = 2 * target_melds - 2 * melds - cur_t - pairs
    if cur_sh < best[0]:
        best[0] = cur_sh
    while idx < 34 and counts[idx] == 0:
        idx += 1
    if idx >= 34:
        return
    if counts[idx] >= 3:
        counts[idx] -= 3
        _standard_shanten_rec(counts, idx, melds + 1, pairs, taatsu, target_melds, best)
        counts[idx] += 3
    suit_pos = idx % 9
    if idx < 27 and suit_pos <= 6 and counts[idx + 1] > 0 and counts[idx + 2] > 0:
        counts[idx] -= 1
        counts[idx + 1] -= 1
        counts[idx + 2] -= 1
        _standard_shanten_rec(counts, idx, melds + 1, pairs, taatsu, target_melds, best)
        counts[idx] += 1
        counts[idx + 1] += 1
        counts[idx + 2] += 1
    if counts[idx] >= 2:
        if pairs == 0:
            counts[idx] -= 2
            _standard_shanten_rec(counts, idx, melds, 1, taatsu, target_melds, best)
            counts[idx] += 2
        if melds + taatsu < target_melds:
            counts[idx] -= 2
            _standard_shanten_rec(counts, idx, melds, pairs, taatsu + 1, target_melds, best)
            counts[idx] += 2
    if idx < 27 and suit_pos <= 7 and counts[idx + 1] > 0 and melds + taatsu < target_melds:
        counts[idx] -= 1
        counts[idx + 1] -= 1
        _standard_shanten_rec(counts, idx, melds, pairs, taatsu + 1, target_melds, best)
        counts[idx] += 1
        counts[idx + 1] += 1
    if idx < 27 and suit_pos <= 6 and counts[idx + 2] > 0 and melds + taatsu < target_melds:
        counts[idx] -= 1
        counts[idx + 2] -= 1
        _standard_shanten_rec(counts, idx, melds, pairs, taatsu + 1, target_melds, best)
        counts[idx] += 1
        counts[idx + 2] += 1
    _standard_shanten_rec(counts, idx + 1, melds, pairs, taatsu, target_melds, best)


def standard_shanten(counts34: list[int], fixed_melds: int = 0) -> int:
    target_melds = 4 - fixed_melds
    best = [2 * target_melds]
    _standard_shanten_rec(list(counts34), 0, 0, 0, 0, target_melds, best)
    return best[0]


def chiitoi_shanten(counts34: list[int]) -> int:
    pairs = sum(1 for c in counts34 if c >= 2)
    kinds = sum(1 for c in counts34 if c >= 1)
    return 6 - pairs + max(0, 7 - kinds)


def kokushi_shanten(counts34: list[int]) -> int:
    kinds = sum(1 for i in TERMINAL_HONOR_INDICES if counts34[i] >= 1)
    has_pair = any(counts34[i] >= 2 for i in TERMINAL_HONOR_INDICES)
    return 13 - kinds - (1 if has_pair else 0)


def calc_shanten(counts34: list[int], fixed_melds: int = 0) -> int:
    sh = standard_shanten(counts34, fixed_melds)
    if fixed_melds == 0:
        sh = min(sh, chiitoi_shanten(counts34), kokushi_shanten(counts34))
    return sh


def calc_shanten_and_ukeire(counts34_after: list[int], visible34: list[int], fixed_melds: int = 0) -> tuple[int, int, int]:
    sh = calc_shanten(counts34_after, fixed_melds)
    uk_tiles = 0
    uk_types = 0
    for t in range(34):
        rem = 4 - visible34[t]
        if rem <= 0 or counts34_after[t] >= 4:
            continue
        counts34_after[t] += 1
        if calc_shanten(counts34_after, fixed_melds) < sh:
            uk_tiles += rem
            uk_types += 1
        counts34_after[t] -= 1
    return sh, uk_tiles, uk_types


def calc_waits_v5(hand_after_discard: list[int], visible34: list[int], fixed_melds: int = 0) -> tuple[int, int]:
    c34 = [0] * 34
    for t in hand_after_discard:
        c34[t >> 2] += 1
    wt, wtl = 0, 0
    for t in range(34):
        if c34[t] >= 4:
            continue
        c34[t] += 1
        reg_ok = standard_shanten(c34, fixed_melds) == -1
        chiitoi_ok = (fixed_melds == 0) and (sum(c // 2 for c in c34) == 7)
        kokushi_ok = (fixed_melds == 0) and (kokushi_shanten(c34) == -1)
        c34[t] -= 1
        if reg_ok or chiitoi_ok or kokushi_ok:
            wt += 1
            wtl += max(0, 4 - visible34[t])
    return wt, wtl


def tile_disposability(tile_id: int, hand_tile_ids: list[int], seat_wind_v: int, round_wind_v: int) -> int:
    t_idx = tile_id >> 2
    suit = 0 if t_idx < 9 else (2 if t_idx < 18 else (1 if t_idx < 27 else (3 if t_idx < 31 else 4)))
    rank = (t_idx % 9) + 1 if t_idx < 27 else ((t_idx - 27) + 1 if t_idx < 31 else (t_idx - 31) + 1)
    is_honor = t_idx >= 27
    is_terminal = (t_idx < 27) and (rank == 1 or rank == 9)
    same_type = sum(1 for x in hand_tile_ids if (x >> 2) == t_idx)
    score = 0
    if is_honor and same_type == 1:
        yakuhai = (suit == 4) or (suit == 3 and (rank == seat_wind_v or rank == round_wind_v))
        score += 5 if yakuhai else 15
    if is_terminal and same_type == 1:
        score += 10
    if same_type >= 2:
        score -= 20
    if same_type >= 3:
        score -= 40
    if t_idx < 27:
        for x in hand_tile_ids:
            if x == tile_id:
                continue
            xt = x >> 2
            if xt < 27:
                xsuit = 0 if xt < 9 else (2 if xt < 18 else 1)
                xrank = (xt % 9) + 1
                if xsuit == suit and abs(xrank - rank) <= 2:
                    score -= 10
                    break
    if t_idx < 27 and rank in (1, 2, 8, 9):
        score += 3
    return score


def mechanical_min_id_max_disp_discard(hand: list[int], sw: int, rw: int) -> tuple[int, int, list[int]]:
    """Returns (min_TileId_among_max_disp, max_disp, all_tiles_achieving_max_disp)."""
    if not hand:
        raise ValueError("Cannot evaluate discard on empty hand")
    scored = [(t, tile_disposability(t, hand, sw, rw)) for t in sorted(hand)]
    max_d = max(d for _t, d in scored)
    max_tiles = [t for t, d in scored if d == max_d]
    return max_tiles[0], max_d, max_tiles


# ---------------------------------------------------------------------------
# Round reconstruction & bounded event/decision alignment
# ---------------------------------------------------------------------------

def _apply_meld_event(
    et: int,
    es: int,
    etile: int | None,
    edetail: str | None,
    melds: list[tuple[int, int, int, int, list[int]]],
    hands: dict[int, set[int]],
    fixed_melds: list[int],
    open_melds: list[int],
    own_meld_tiles: dict[int, set[int]],
    opp_open_meld_tiles: dict[int, set[int]],
    active_pons: dict[int, dict[int, list[int]]],
    round_id: str,
    errors: list[str],
) -> None:
    if et == 9:  # KanDeclared
        if etile is None:
            errors.append(f"{round_id}: KanDeclared missing tile")
            return
        if edetail == "ADDED_KAN":
            matched = None
            for mkind, mseat, _mfrom, mcalled, mtiles in melds:
                if mseat == es and mkind == 5 and (etile in mtiles) and etile != mcalled:
                    matched = mtiles
                    break
            if matched is None:
                errors.append(f"{round_id}: AddedKan tile={etile} seat={es} missing matching RoundMeld")
                return
            hands[es].discard(etile)
            own_meld_tiles[es].add(etile)
            opp_open_meld_tiles[es].add(etile)
            active_pons[es].pop(etile >> 2, None)
            return
        matched_m = None
        for mkind, mseat, _mfrom, mcalled, mtiles in melds:
            if mseat == es and etile in mtiles and mkind in (3, 4):
                matched_m = (mkind, mcalled, mtiles)
                break
        if matched_m is None:
            errors.append(f"{round_id}: KanDeclared detail={edetail} tile={etile} seat={es} missing matching RoundMeld")
            return
        mkind, mcalled, mtiles = matched_m
        fixed_melds[es] += 1
        if mkind == 4:  # ClosedKan
            for t in mtiles:
                hands[es].discard(t)
                own_meld_tiles[es].add(t)
        else:  # OpenKan (3)
            open_melds[es] += 1
            for t in mtiles:
                if t != mcalled:
                    hands[es].discard(t)
                own_meld_tiles[es].add(t)
                opp_open_meld_tiles[es].add(t)
    elif et in (17, 18):  # ChiDeclared, PonDeclared
        matched_m = None
        for mkind, mseat, _mfrom, mcalled, mtiles in melds:
            if mseat == es and mcalled == etile:
                if et == 17 and mkind == 1:
                    matched_m = (mkind, mcalled, mtiles)
                    break
                if et == 18 and mkind in (2, 5):  # Pon or later upgraded to AddedKan
                    matched_m = (mkind, mcalled, mtiles)
                    break
        if matched_m is None:
            errors.append(f"{round_id}: Meld event {et} tile={etile} seat={es} missing matching RoundMeld")
            return
        mkind, mcalled, mtiles = matched_m
        fixed_melds[es] += 1
        open_melds[es] += 1
        if et == 18:
            # If upgraded to AddedKan in terminal melds, only the 3 initial Pon tiles belong to PonDeclared!
            pon_tiles = sorted(mtiles)[:3] if mkind == 5 else list(mtiles)
            # Ensure mcalled is included in pon_tiles
            if mcalled not in pon_tiles:
                pon_tiles = [mcalled] + [t for t in mtiles if t != mcalled][:2]
            for t in pon_tiles:
                if t != mcalled:
                    hands[es].discard(t)
                own_meld_tiles[es].add(t)
                opp_open_meld_tiles[es].add(t)
            active_pons[es][mcalled >> 2] = pon_tiles
        else:
            for t in mtiles:
                if t != mcalled:
                    hands[es].discard(t)
                own_meld_tiles[es].add(t)
                opp_open_meld_tiles[es].add(t)


def _match_action_event(opt: str, seat: int, event: tuple[int, int, int, int | None, str | None]) -> bool:
    et, _ord, es, etile, edetail = event
    if es != seat:
        return False
    if opt == "Discard":
        return et == 5
    if opt.startswith("riichi-"):
        try:
            rtile = int(opt.split("-")[1])
        except (IndexError, ValueError):
            return False
        return et == 16 and etile == rtile
    if opt == "Pass":
        return et == 8 and edetail == "PASS"
    if opt.startswith("pon-"):
        return et == 8 and edetail == "PON"
    if opt.startswith("chi-"):
        return et == 8 and edetail == "CHI"
    if opt.startswith("open-kan-"):
        return et == 8 and edetail == "OPEN_KAN"
    if opt.startswith("closed-kan-"):
        try:
            ktype = int(opt.split("-")[2])
        except (IndexError, ValueError):
            return False
        return et == 9 and etile is not None and (etile >> 2) == ktype and edetail == "CLOSED_KAN"
    if opt.startswith("added-kan-"):
        try:
            ktype = int(opt.split("-")[2])
        except (IndexError, ValueError):
            return False
        return et == 9 and etile is not None and (etile >> 2) == ktype and edetail == "ADDED_KAN"
    if opt == "Tsumo":
        return et == 10
    if opt == "Ron":
        return et == 8 and edetail == "RON"
    return False


def reconstruct_round(rr: dict[str, Any], decs_accepted: list[dict[str, Any]]) -> tuple[list[dict[str, Any]], list[str]]:
    errors: list[str] = []
    round_id = rr["round_id"]
    events = rr["events"]
    placements = rr["placements"]

    drawn_by = {s: set() for s in range(4)}
    disc_by = {s: set() for s in range(4)}
    for et, _ord, seat, tile, _detail in events:
        if et in (3, 4) and tile is not None:
            drawn_by[seat].add(tile)
        elif et == 5 and tile is not None:
            disc_by[seat].add(tile)

    final_hand = {s: {tid for tid, z, seat, _idx in placements if z == 4 and seat == s} for s in range(4)}
    meld_from_hand = {s: set() for s in range(4)}
    for mkind, mseat, _mfrom, mcalled, mtiles in rr["melds"]:
        for t in mtiles:
            if not (t == mcalled and mkind != 4):
                meld_from_hand[mseat].add(t)

    hands = {s: ((final_hand[s] | disc_by[s] | meld_from_hand[s]) - drawn_by[s]) for s in range(4)}
    for s in range(4):
        exp_len = 14 if s == rr["dealer"] else 13
        if len(hands[s]) != exp_len:
            errors.append(f"{round_id} seat {s}: initial hand len {len(hands[s])} != {exp_len}")

    rivers: dict[int, list[int]] = {s: [] for s in range(4)}
    seen_river_tiles: set[int] = set()
    river_types: dict[int, set[int]] = {s: set() for s in range(4)}
    fixed_melds = [0, 0, 0, 0]
    open_melds = [0, 0, 0, 0]
    own_meld_tiles: dict[int, set[int]] = {s: set() for s in range(4)}
    opp_open_meld_tiles: dict[int, set[int]] = {s: set() for s in range(4)}
    active_pons: dict[int, dict[int, list[int]]] = {s: {} for s in range(4)}
    riichi = [False, False, False, False]
    dora_inds = [rr["dora"][0]] if rr["dora"] else []
    deferred_dora: list[int] = []
    last_draw: dict[int, int | None] = {s: None for s in range(4)}
    last_discard: tuple[int, int] | None = None

    ep = 0
    prev_sv_after = 0
    snapshots: list[dict[str, Any]] = []
    for d in decs_accepted:
        opt = d["optionId"]
        seat = int(d["seat"])
        sv_before = int(d["stateVersion"])
        sv_after = int(d["authoritativeStateVersionAfter"])
        if sv_before < prev_sv_after:
            errors.append(f"{round_id}: non-monotonic decision stateVersion {sv_before} < {prev_sv_after}")
        prev_sv_after = sv_after

        # Bounded forward scan: a decision advances at most one transition (typically 0..5 automatic events before action)
        matched_ep = None
        scan_steps = 0
        while ep < len(events):
            ev = events[ep]
            if _match_action_event(opt, seat, ev):
                matched_ep = ep
                break
            scan_steps += 1
            if scan_steps > 16:
                errors.append(f"{round_id}: bounded event scan exceeded 16 steps at sv={sv_before} opt={opt}")
                return snapshots, errors
            et, ord_, es, etile, edetail = ev
            if et in (3, 4):
                hands[es].add(etile)
                last_draw[es] = etile
            elif et == 5:
                if etile not in hands[es]:
                    errors.append(f"{round_id} ord={ord_}: discard {etile} not in seat {es} hand")
                hands[es].discard(etile)
                rivers[es].append(etile)
                seen_river_tiles.add(etile)
                river_types[es].add(etile >> 2)
                last_discard = (es, etile)
            elif et == 2 and etile is not None:
                # Defer Kan-coupled DoraRevealed if immediately preceding KanDeclared
                if ep + 1 < len(events) and events[ep + 1][0] == 9:
                    deferred_dora.append(etile)
                elif etile not in dora_inds:
                    dora_inds.append(etile)
            elif et == 16:
                riichi[es] = True
            elif et in (9, 17, 18):
                _apply_meld_event(
                    et, es, etile, edetail, rr["melds"], hands, fixed_melds, open_melds,
                    own_meld_tiles, opp_open_meld_tiles, active_pons, round_id, errors,
                )
                if et == 9 and deferred_dora:
                    for dd in deferred_dora:
                        if dd not in dora_inds:
                            dora_inds.append(dd)
                    deferred_dora.clear()
            ep += 1

        if matched_ep is None:
            errors.append(f"{round_id}: failed to align sv={sv_before} opt={opt} seat={seat}")
            return snapshots, errors

        et, ord_, es, etile, edetail = events[matched_ep]
        if seat == int(d["targetSeat"]):
            # Invariant check on hand size before acting
            exp_hand_len = (14 if d["phase"] in ("CheatWindow", "Discard") else 13) - 3 * fixed_melds[seat]
            if len(hands[seat]) != exp_hand_len:
                errors.append(
                    f"{round_id} sv={sv_before} {d['decisionId']}: hand_len={len(hands[seat])} != expected {exp_hand_len} "
                    f"(phase={d['phase']}, fixed_melds={fixed_melds[seat]})"
                )

            # Deduplicate physical TileId across viewer hand, own melds (incl. closed kan), opponents' open melds, rivers, and revealed dora
            seen_ids: set[int] = set(hands[seat]) | own_meld_tiles[seat] | seen_river_tiles | set(dora_inds)
            for other_s in range(4):
                if other_s != seat:
                    seen_ids |= opp_open_meld_tiles[other_s]
            vis = [0] * 34
            for tid in seen_ids:
                vis[tid >> 2] += 1
            if any(v > 4 for v in vis):
                errors.append(f"{round_id} sv={sv_before}: visible count > 4 after physical deduplication")

            snapshots.append({
                "decision": d,
                "event_ord": ord_,
                "chosen_tile": etile,
                "hand": sorted(hands[seat]),
                "fixed_melds": fixed_melds[seat],
                "open_melds": open_melds[seat],
                "active_pon_types": set(active_pons[seat].keys()),
                "own_riichi": riichi[seat],
                "opp_riichi_seats": [s for s in range(4) if s != seat and riichi[s]],
                "river_types": {s: set(river_types[s]) for s in range(4)},
                "dora_inds": list(dora_inds),
                "vis": vis,
                "turn_seat": len(rivers[seat]) + 1,
                "last_draw": last_draw[seat],
                "last_discard": last_discard,
            })

        # Apply the matched event itself
        if et == 5:
            if etile not in hands[es]:
                errors.append(f"{round_id} ord={ord_}: discard {etile} not in seat {es} hand")
            hands[es].discard(etile)
            rivers[es].append(etile)
            seen_river_tiles.add(etile)
            river_types[es].add(etile >> 2)
            last_discard = (es, etile)
        elif et == 16:
            riichi[es] = True
        elif et in (9, 17, 18):
            _apply_meld_event(
                et, es, etile, edetail, rr["melds"], hands, fixed_melds, open_melds,
                own_meld_tiles, opp_open_meld_tiles, active_pons, round_id, errors,
            )
            if et == 9 and deferred_dora:
                for dd in deferred_dora:
                    if dd not in dora_inds:
                        dora_inds.append(dd)
                deferred_dora.clear()
        ep = matched_ep + 1

    while ep < len(events):
        et, ord_, es, etile, edetail = events[ep]
        if et in (3, 4):
            hands[es].add(etile)
        elif et == 5:
            hands[es].discard(etile)
            seen_river_tiles.add(etile)
        elif et == 2 and etile is not None and etile not in dora_inds:
            dora_inds.append(etile)
        elif et in (9, 17, 18):
            _apply_meld_event(
                et, es, etile, edetail, rr["melds"], hands, fixed_melds, open_melds,
                own_meld_tiles, opp_open_meld_tiles, active_pons, round_id, errors,
            )
        ep += 1

    for s in range(4):
        if hands[s] != final_hand[s]:
            errors.append(f"{round_id} seat {s}: terminal hand mismatch after replay")

    return snapshots, errors


# ---------------------------------------------------------------------------
# Directed unit self-tests (for [D-1-02] / [D-1-03] / [D-1-04])
# ---------------------------------------------------------------------------

def run_self_tests() -> int:
    # 1. Physical deduplication across river + pon + added-kan + dora + closed-kan exclusion
    # Hand: 4x 1m (0,1,2,3) -> ClosedKan by seat 1 (opp of seat 0), seat 0 has 14 tiles
    # Seat 2 discards Wh (124), Seat 3 Pons Wh (124,125,126), later Seat 3 AddedKans Wh (127)
    # Seat 0 holds 0 tiles of Wh -> visible Wh for seat 0 MUST be 4 (not 7 or 10!).
    melds = [
        (4, 1, 1, 0, [0, 1, 2, 3]),        # seat 1 ClosedKan 1m
        (5, 3, 2, 124, [124, 125, 126, 127]),  # seat 3 Pon upgraded to AddedKan Wh
    ]
    # Construct minimal placements & events for 4 seats
    seat0_init = [8, 9, 10, 12, 13, 14, 16, 17, 18, 20, 21, 22, 24, 25]  # 14 tiles (3m,4m,5m,6m,7m...)
    seat1_init = [0, 1, 2, 3, 36, 37, 38, 40, 41, 42, 44, 45, 46]        # 13 tiles (includes 4x 1m)
    seat2_init = [124, 48, 49, 50, 52, 53, 54, 56, 57, 58, 60, 61, 62]   # 13 tiles (includes Wh=124)
    seat3_init = [125, 126, 72, 73, 74, 76, 77, 78, 80, 81, 82, 84, 85]  # 13 tiles (includes Wh=125,126)
    events = [
        (5, 0, 0, 25, None),                 # s0 discards 25
        (3, 1, 1, 28, None),                 # s1 draws 28
        (2, 2, -1, 68, None),                # Kan dora 9s(68) coupled with ClosedKan!
        (9, 3, 1, 0, "CLOSED_KAN"),          # s1 ClosedKan 1m -> fixed_melds=1, open_melds=0
        (4, 4, 1, 29, None),                 # s1 rinshan 29
        (5, 5, 1, 28, None),                 # s1 discards 28
        (3, 6, 2, 127, None),                # s2 draws 127? wait let s3 draw 127
    ]
    # Simpler: test s0 closed kan + s3 pon->addedkan
    seat0_init2 = [0, 1, 2, 3, 12, 13, 14, 16, 17, 18, 20, 21, 22, 24]   # 14 tiles (has 4x 1m)
    seat1_init2 = [36, 37, 38, 40, 41, 42, 44, 45, 46, 48, 49, 50, 52]
    seat2_init2 = [124, 53, 54, 56, 57, 58, 60, 61, 62, 64, 65, 66, 67]
    seat3_init2 = [125, 126, 72, 73, 74, 76, 77, 78, 80, 81, 82, 84, 85]
    melds2 = [
        (4, 0, 0, 0, [0, 1, 2, 3]),            # seat 0 ClosedKan 1m
        (5, 3, 2, 124, [124, 125, 126, 127]),  # seat 3 Pon(124,125,126) -> AddedKan(+127)
    ]
    events2 = [
        (2, 0, -1, 68, None),               # Kan dora 68 coupled with ClosedKan ord=1!
        (9, 1, 0, 0, "CLOSED_KAN"),         # s0 ClosedKan 1m -> fixed_melds=1, open_melds=0
        (4, 2, 0, 25, None),                # s0 rinshan 25 -> hand len = 11!
        (5, 3, 0, 25, None),                # s0 discards 25
        (3, 4, 1, 28, None),
        (5, 5, 1, 28, None),
        (3, 6, 2, 29, None),
        (5, 7, 2, 124, None),               # s2 discards Wh(124)
        (6, 8, 2, 124, None),               # ResponseWindowOpened
        (8, 9, 3, 124, "PON"),              # s3 claims Pon
        (18, 10, 3, 124, "PON/2"),          # PonDeclared
        (5, 11, 3, 72, None),               # s3 discards 72
        (3, 12, 0, 30, None),               # s0 draws 30 (now 11 tiles, 1 fixed meld, 0 open melds, seen dora=[88,68])
        (5, 13, 0, 30, None),               # s0 discards 30
        (3, 14, 1, 31, None),
        (5, 15, 1, 31, None),
        (3, 16, 2, 32, None),
        (5, 17, 2, 32, None),
        (3, 18, 3, 127, None),              # s3 draws 4th Wh(127)
        (9, 19, 3, 127, "ADDED_KAN"),       # s3 AddedKan Wh(127)
        (4, 20, 3, 90, None),
        (5, 21, 3, 90, None),
        (3, 22, 0, 33, None),               # s0 draws 33 -> now Wh vis MUST be 4 (not 7/10!)
        (5, 23, 0, 33, None),               # s0 discards 33
    ]
    # Final hands
    s0_fin = (set(seat0_init2) - {0, 1, 2, 3})
    s1_fin = set(seat1_init2)
    s2_fin = (set(seat2_init2) - {124}) | {29}
    s3_fin = (set(seat3_init2) - {125, 126, 72})
    placements2 = []
    for s, h in ((0, s0_fin), (1, s1_fin), (2, s2_fin), (3, s3_fin)):
        for i, t in enumerate(sorted(h)):
            placements2.append((t, 4, s, i))
    for t in range(136):
        if t not in set().union(s0_fin, s1_fin, s2_fin, s3_fin):
            placements2.append((t, 1, -1, 0))
    rr2 = {
        "round_id": "test-r1", "dealer": 0, "rwind": 1, "rnum": 0, "honba": 0,
        "melds": melds2, "dora": [88, 68], "placements": placements2, "events": events2,
    }
    decs2 = [
        {"roundId": "test-r1", "seat": 0, "targetSeat": 0, "phase": "CheatWindow", "optionId": "closed-kan-0", "stateVersion": 0, "authoritativeStateVersionAfter": 1, "decisionId": "d0", "legalCapabilities": "Discard:14,Kan:1"},
        {"roundId": "test-r1", "seat": 0, "targetSeat": 0, "phase": "CheatWindow", "optionId": "Discard", "stateVersion": 1, "authoritativeStateVersionAfter": 2, "decisionId": "d1", "legalCapabilities": "Discard:11"},
        {"roundId": "test-r1", "seat": 0, "targetSeat": 0, "phase": "CheatWindow", "optionId": "Discard", "stateVersion": 5, "authoritativeStateVersionAfter": 6, "decisionId": "d2", "legalCapabilities": "Discard:11"},
        {"roundId": "test-r1", "seat": 0, "targetSeat": 0, "phase": "CheatWindow", "optionId": "Discard", "stateVersion": 9, "authoritativeStateVersionAfter": 10, "decisionId": "d3", "legalCapabilities": "Discard:11"},
    ]
    snaps, errs = reconstruct_round(rr2, decs2)
    assert not errs, f"Self-test reconstruct_round errors: {errs}"
    assert len(snaps) == 4
    # Pre-ClosedKan decision: only initial dora [88], NOT kan-coupled [68], fixed_melds=0!
    assert snaps[0]["dora_inds"] == [88], f"Expected [88] before ClosedKan, got {snaps[0]['dora_inds']}"
    assert snaps[0]["fixed_melds"] == 0 and len(snaps[0]["hand"]) == 14
    # Post-ClosedKan: fixed_melds=1, open_melds=0, hand_len=11, dora_inds=[88, 68]
    assert snaps[1]["fixed_melds"] == 1 and snaps[1]["open_melds"] == 0 and len(snaps[1]["hand"]) == 11
    assert snaps[1]["dora_inds"] == [88, 68]
    # After s3 Pon + AddedKan Wh: Wh (type 31) visible count MUST be exactly 4 (not 7 or 10)!
    assert snaps[3]["vis"][31] == 4, f"Expected Wh vis=4, got {snaps[3]['vis'][31]}"
    assert all(0 <= v <= 4 for v in snaps[3]["vis"])

    # 2. Shanten with fixed_melds=1 (closed kan): 11-tile hand (10 tiles = 3 melds + 1 pair, e.g., 4m5m6m 5m6m7m 6m7m8m 7m7m -> sh=-1; replace 7m with 9m -> sh=0)
    c34_test = [0] * 34
    for t in [12, 13, 14, 16, 17, 18, 20, 21, 22, 24]:  # 4m x3, 5m x3, 6m x3, 7m -> wait 12..24 are TileIds: 12..15=4m,16..19=5m,20..23=6m,24=7m
        c34_test[t >> 2] += 1
    # 10 tiles: 3x4m, 3x5m, 3x6m, 1x7m -> 3 melds + 1 single -> shanten = 0 (tanki 7m) with fixed_melds=1!
    assert calc_shanten(c34_test, fixed_melds=1) == 0, calc_shanten(c34_test, fixed_melds=1)
    assert calc_waits_v5([12, 13, 14, 16, 17, 18, 20, 21, 22, 24], [0]*34, fixed_melds=1)[0] >= 1

    # 3. Mechanical min(TileId) vs max_disp tie-break check
    min_t, max_d, max_set = mechanical_min_id_max_disp_discard([108, 112, 116], sw=1, rw=1)  # E(108,+5), S(112,+15), W(116,+15)
    assert max_d == 15 and min_t == 112 and max_set == [112, 116]

    # 4. Pair-clustered bootstrap determinism, empty-pair handling & degenerate boundaries
    pkn = {1: (0, 2), 2: (0, 0), 3: (2, 4), 4: (2, 2)}
    r1 = pair_clustered_rate_ci(pkn, total_pairs=4, replicates=200, seed=42)
    r2 = pair_clustered_rate_ci(pkn, total_pairs=4, replicates=200, seed=42)
    assert r1 == r2 and r1["contributing_pairs"] == 3 and abs(r1["rate"] - 0.5) < 1e-12 and not r1["ci_degenerate"]
    assert r1["cluster_boot_ci95_lower"] is not None and r1["cluster_boot_ci95_lower"] < r1["cluster_boot_ci95_upper"]
    r_zero = pair_clustered_rate_ci({1: (0, 3), 2: (0, 2)}, total_pairs=2, replicates=50, seed=42)
    r_one = pair_clustered_rate_ci({1: (3, 3), 2: (2, 2)}, total_pairs=2, replicates=50, seed=42)
    assert r_zero["ci_degenerate"] and r_zero["ci_status"] == "degenerate_boundary_all_zero"
    assert r_zero["cluster_boot_ci95_lower"] is None and r_zero["cluster_boot_ci95_upper"] is None and r_zero["k"] == 0 and r_zero["n"] == 5
    assert r_one["ci_degenerate"] and r_one["ci_status"] == "degenerate_boundary_all_one"
    assert r_one["cluster_boot_ci95_lower"] is None and r_one["cluster_boot_ci95_upper"] is None and r_one["k"] == 5 and r_one["n"] == 5

    # 5. Atomic write O_EXCL temp protection against hardlinked .<name>.tmp & filename collision
    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        run_d = td_path / "run"
        run_d.mkdir()
        inp_f = run_d / "decisions.jsonl"
        inp_f.write_text('{"unchanged": true}\n', encoding="utf-8")
        pre_hash = sha256_file(inp_f)
        pre_link = td_path / ".out.json.tmp"
        os.link(inp_f, pre_link)
        atomic_write_json(td_path / "out.json", {"ok": 1})
        assert sha256_file(inp_f) == pre_hash and sha256_file(pre_link) == pre_hash
        assert json.loads((td_path / "out.json").read_text(encoding="utf-8")) == {"ok": 1}

        hl_target = td_path / "direct-hardlink.json"
        os.link(inp_f, hl_target)
        assert validate_output_paths(run_d, hl_target, None, [inp_f])

        col_out = td_path / ".tmp-col.json.tmp"
        col_cases = td_path / "tmp-col.json"
        atomic_write_json(col_out, {"report": True})
        atomic_write_json(col_cases, {"cases": True})
        assert json.loads(col_out.read_text(encoding="utf-8")) == {"report": True}
        assert json.loads(col_cases.read_text(encoding="utf-8")) == {"cases": True}

    print(
        "SELF_TESTS_PASS: physical_dedup_vis<=4, closed_kan_fixed_melds=1, pre_kan_dora_timing, "
        "tile_disposability_tie_set, pair_cluster_bootstrap_boundaries, atomic_write_excl"
    )
    return 0


# ---------------------------------------------------------------------------
# Main diagnostic pipeline
# ---------------------------------------------------------------------------

def validate_capability_phase_consistency(phase: str, caps: set[str]) -> str | None:
    if phase == "CheatWindow":
        bad = caps & {"Chi", "Pon", "Ron", "Pass"}
        if bad:
            return f"CheatWindow cannot carry ResponseWindow capabilities {sorted(bad)}"
    elif phase == "Discard":
        bad = caps & {"Chi", "Pon", "Ron", "Riichi", "Tsumo", "Pass"}
        if bad:
            return f"Discard phase cannot carry {sorted(bad)}"
    elif phase == "ResponseWindow":
        bad = caps & {"Discard", "Riichi", "Tsumo"}
        if bad:
            return f"ResponseWindow cannot carry active-turn capabilities {sorted(bad)}"
    return None


def classify_action_kind(opt: str) -> str:
    if opt == "Discard":
        return "ordinary_discard"
    if opt.startswith("riichi-"):
        return "riichi_discard"
    if opt == "Pass":
        return "pass"
    if opt.startswith("pon-"):
        return "pon"
    if opt.startswith("chi-"):
        return "chi"
    if opt.startswith("closed-kan-"):
        return "closed_kan"
    if opt.startswith("open-kan-"):
        return "open_kan"
    if opt.startswith("added-kan-"):
        return "added_kan"
    if opt in ("Tsumo", "Ron"):
        return opt.lower()
    return f"other:{opt}"


def run_diagnostics(args: argparse.Namespace) -> int:
    t0 = time.monotonic()
    last_hb = t0

    def heartbeat(stage: str) -> None:
        nonlocal last_hb
        now = time.monotonic()
        if now - last_hb >= args.heartbeat_seconds:
            print(f"[heartbeat] elapsed={now - t0:.1f}s stage={stage}", file=sys.stderr, flush=True)
            last_hb = now

    run_dir = Path(args.run_dir).resolve()
    out_path = Path(args.output_json).resolve()
    cases_path = Path(args.cases_json).resolve() if args.cases_json else None
    prereg_path = Path(args.preregistration_json).resolve() if args.preregistration_json else None
    erratum_path = Path(args.preregistration_erratum_json).resolve() if args.preregistration_erratum_json else None

    protected_inputs = [p for p in (prereg_path, erratum_path) if p is not None]
    out_errors = validate_output_paths(run_dir, out_path, cases_path, protected_inputs)
    if out_errors:
        for e in out_errors:
            print(f"ERROR[output_path_conflict]: {e}", file=sys.stderr)
        return 1

    plan_path = run_dir / "paired-plan.json"
    rounds_path = run_dir / "paired-rounds.jsonl"
    decisions_path = run_dir / "decisions.jsonl"

    if not plan_path.is_file() or not rounds_path.is_file() or not decisions_path.is_file():
        print("ERROR[missing_core]: Missing paired-plan.json, paired-rounds.jsonl, or decisions.jsonl", file=sys.stderr)
        return 1

    checked_files = 0
    manifest_sha = None
    if args.verify_sha256 or not args.smoke_mode:
        checked_files, manifest_sha, sha_errors = verify_sha256_manifest(run_dir, heartbeat_fn=heartbeat)
        if sha_errors:
            for e in sha_errors[:10]:
                print(f"ERROR[sha_error]: {e}", file=sys.stderr)
            return 1

    plan_data = json.loads(plan_path.read_text(encoding="utf-8-sig"))
    exec_cfg = plan_data["executionConfig"]
    plan_obj = plan_data["plan"]
    runner_stats = plan_data["statistics"]
    runner_behavior = plan_data["behaviorAggregate"]
    runner_recon = plan_data["reconciliationSummary"]

    master_seed = int(exec_cfg["masterSeedDecimal"])
    requested_pairs = int(exec_cfg["requestedPairs"])
    disable_cheats = not bool(exec_cfg["aiCheatsEnabled"])
    has_prereg_decl = bool((exec_cfg.get("preregistrationSha256") or "").strip() or (exec_cfg.get("preregistrationPath") or "").strip())

    # Reject smoke_mode on formal or preregistered runs
    if args.smoke_mode and (has_prereg_decl or requested_pairs != 2 or master_seed == 2026120601):
        print(
            "ERROR[smoke_mode_forbidden]: --smoke-mode is prohibited on preregistered or non-smoke runs",
            file=sys.stderr,
        )
        return 1

    round_records: list[dict[str, Any]] = []
    with rounds_path.open("r", encoding="utf-8-sig") as f:
        for ln in f:
            ln = ln.strip()
            if ln:
                round_records.append(json.loads(ln))

    rounds_by_slot: dict[tuple[int, int, str], dict[str, Any]] = {}
    rounds_by_id: dict[str, dict[str, Any]] = {}
    inv_errors: list[str] = []
    for rec in round_records:
        slot = (int(rec["pairIndex"]), int(rec["rotationIndex"]), rec["leg"])
        rid = rec["roundId"]
        if slot in rounds_by_slot or rid in rounds_by_id:
            inv_errors.append(f"Duplicate slot/roundId: {slot} / {rid}")
            continue
        rounds_by_slot[slot] = rec
        rounds_by_id[rid] = rec

        p_idx, r_idx, leg = slot
        if rec.get("pairId") != f"pair-{p_idx:04d}":
            inv_errors.append(f"{rid}: pairId={rec.get('pairId')} != pair-{p_idx:04d}")
        if int(rec["targetSeat"]) != r_idx:
            inv_errors.append(f"{rid}: targetSeat={rec['targetSeat']} != rotationIndex={r_idx}")
        exp_rot_seed = derive_rotation_seed(derive_pair_seed(master_seed, p_idx), r_idx)
        if rec["rotationSeedHex"] != f"0x{exp_rot_seed:016X}":
            inv_errors.append(f"{rid}: rotationSeedHex mismatch")
        if rec["shuffleSeedHex"] != f"0x{derive_shuffle_seed(master_seed, p_idx, r_idx):016X}":
            inv_errors.append(f"{rid}: shuffleSeedHex mismatch")
        for s in range(4):
            if rec["seatSeedHexes"][s] != f"0x{derive_seat_strategy_seed(master_seed, p_idx, r_idx, s):016X}":
                inv_errors.append(f"{rid} seat {s}: seatSeedHex mismatch")
        if rec["status"] != "complete" or not rec["terminal"] or not rec["passed"]:
            inv_errors.append(f"{rid}: incomplete or failed")
        if rec["wallAssignedCount"] != 136 or not rec["wallConserved"] or rec["conservationErrors"]:
            inv_errors.append(f"{rid}: 136-tile conservation failed")
        if sum(rec["finalScores"]) + int(rec["remainingRiichiSticks"]) * 1000 != 100_000:
            inv_errors.append(f"{rid}: 100,000-point conservation failed")
        if disable_cheats and (rec["cheatBalances"] != [120, 120, 120, 120] or rec["seatCheatUsage"]):
            inv_errors.append(f"{rid}: non-zero cheat spend under no-cheat mode")
        if not rec["reconciliation"]["passed"]:
            inv_errors.append(f"{rid}: round reconciliation failed")
        bindings = rec["seatBindings"]
        if len(bindings) != 4:
            inv_errors.append(f"{rid}: seatBindings != 4")
        else:
            for b in bindings:
                if disable_cheats and b["cheatsEnabled"]:
                    inv_errors.append(f"{rid} seat {b['seat']}: cheatsEnabled=True")
                if leg == "candidate":
                    if b["seat"] == r_idx and (not b["usesModelInference"] or b["isDegradedFallback"] or b["effectiveStrategyId"] != "model-inference"):
                        inv_errors.append(f"{rid}: target seat not cleanly bound to model-inference")
                    if b["seat"] != r_idx and (b["usesModelInference"] or b["isDegradedFallback"]):
                        inv_errors.append(f"{rid} seat {b['seat']}: opponent bound to model")
                else:
                    if b["usesModelInference"] or rec.get("inferenceMetrics") is not None:
                        inv_errors.append(f"{rid}: control leg bound to model/inferenceMetrics")

    # Cross-check paired-plan.json plan.pairs against paired-rounds.jsonl
    plan_pairs = plan_obj.get("pairs", [])
    if len(plan_pairs) != requested_pairs:
        inv_errors.append(f"plan.pairs length {len(plan_pairs)} != requestedPairs {requested_pairs}")
    for pp in plan_pairs:
        p_idx = int(pp["pairIndex"])
        if pp["pairId"] != f"pair-{p_idx:04d}":
            inv_errors.append(f"plan pairId mismatch: {pp['pairId']} vs pair-{p_idx:04d}")
        for rot in pp.get("rotations", []):
            r_idx = int(rot["rotationIndex"])
            for leg in ("candidate", "control"):
                leg_obj = rot.get(leg, {})
                for pr_round in leg_obj.get("rounds", []):
                    rid = pr_round["roundId"]
                    rec = rounds_by_slot.get((p_idx, r_idx, leg))
                    if rec is None or rec["roundId"] != rid:
                        inv_errors.append(f"plan round {rid} mismatches paired-rounds slot ({p_idx},{r_idx},{leg})")
                    elif (
                        pr_round["finalScores"] != rec["finalScores"]
                        or int(pr_round["remainingRiichiSticks"]) != int(rec["remainingRiichiSticks"])
                        or int(pr_round["targetSeat"]) != int(rec["targetSeat"])
                    ):
                        inv_errors.append(f"plan round {rid} score/seat mismatch with paired-rounds.jsonl")

    # Pair statistics recomputation
    pair_diffs: list[float] = []
    complete_pairs = 0
    for p_idx in range(1, requested_pairs + 1):
        csum, ksum, ok = 0, 0, True
        for r_idx in range(4):
            cand = rounds_by_slot.get((p_idx, r_idx, "candidate"))
            ctrl = rounds_by_slot.get((p_idx, r_idx, "control"))
            if cand is None or ctrl is None:
                ok = False
                break
            csum += int(cand["finalScores"][r_idx])
            ksum += int(ctrl["finalScores"][r_idx])
        if ok:
            complete_pairs += 1
            pair_diffs.append(float(csum - ksum))

    prereg_info = None
    prereg_errors: list[str] = []
    if prereg_path is not None:
        prereg_info, prereg_errors = validate_preregistration(
            prereg_path, erratum_path, exec_cfg, master_seed, requested_pairs, complete_pairs, run_dir, manifest_sha,
        )
    elif has_prereg_decl or not args.smoke_mode:
        prereg_errors.append("Formal mode / declared preregistration requires --preregistration-json")

    if inv_errors or prereg_errors or complete_pairs != requested_pairs:
        for e in (inv_errors + prereg_errors)[:10]:
            print(f"ERROR[validation]: {e}", file=sys.stderr)
        return 1

    # Decode all .save files BEFORE or alongside decision alignment so we have authoritative save stateVersion / lastEventSeq
    save_by_id: dict[str, dict[str, Any]] = {}
    save_decode_errors: list[str] = []
    for rid, rec in rounds_by_id.items():
        p_idx, r_idx, leg = int(rec["pairIndex"]), int(rec["rotationIndex"]), rec["leg"]
        save_p = run_dir / f"rounds/pair-{p_idx:04d}/r{r_idx}-{leg}/pair-{p_idx:04d}-r{r_idx}-{leg}.save"
        if not save_p.is_file():
            save_decode_errors.append(f"{rid}: missing save file {save_p}")
            continue
        try:
            rr = decode_save_file(save_p)
        except Exception as ex:
            save_decode_errors.append(f"{rid}: save decode failed: {ex}")
            continue
        if rr["round_id"] != rid or rr["save_room_id"] != rec["roomId"]:
            save_decode_errors.append(f"{rid}: save roundId/roomId mismatch ({rr['round_id']}, {rr['save_room_id']})")
        if rr["save_state_version"] != int(rec["stateVersion"]) or rr["round_version"] != int(rec["stateVersion"]):
            save_decode_errors.append(
                f"{rid}: save stateVersion ({rr['save_state_version']}/{rr['round_version']}) != rec stateVersion ({rec['stateVersion']})"
            )
        if rr["result"] is None or list(rr["scores"]) != list(rec["finalScores"]) or rr["riichi_sticks"] != int(rec["remainingRiichiSticks"]):
            save_decode_errors.append(f"{rid}: save terminal result/scores/sticks mismatch")
        save_by_id[rid] = rr

    if save_decode_errors:
        for e in save_decode_errors[:10]:
            print(f"ERROR[save_error]: {e}", file=sys.stderr)
        return 1

    # Decisions loading & strict 4D/receipt/version/high-watermark reconciliation
    decision_errors: list[str] = []
    total_dec_rows = 0
    selected_rows: dict[tuple[str, int, str, int], dict[str, Any]] = {}
    accepted_rows: dict[tuple[str, int, str, int], dict[str, Any]] = {}
    rejected_rows: dict[tuple[str, int, str, int], dict[str, Any]] = {}
    seen_req: set[tuple[str, str]] = set()
    prev_event_seq: dict[str, int] = {}
    round_dec_totals: Counter[str] = Counter()
    round_ord_sel_totals: Counter[str] = Counter()
    acc_by_round: dict[str, list[dict[str, Any]]] = defaultdict(list)

    opp_counts: dict[str, Counter[str]] = {"candidate": Counter(), "control": Counter()}
    act_counts: dict[str, Counter[str]] = {"candidate": Counter(), "control": Counter()}

    with decisions_path.open("r", encoding="utf-8-sig") as f:
        for line_no, ln in enumerate(f, start=1):
            ln = ln.strip()
            if not ln:
                continue
            total_dec_rows += 1
            d = json.loads(ln)
            rid = d["roundId"]
            rec = rounds_by_id.get(rid)
            if rec is None:
                decision_errors.append(f"Line {line_no}: unknown roundId {rid}")
                continue
            round_dec_totals[rid] += 1

            # Full 4D slot identity check against paired-rounds.jsonl
            if (
                d.get("pairId") != rec["pairId"]
                or int(d["pairIndex"]) != int(rec["pairIndex"])
                or int(d["rotationIndex"]) != int(rec["rotationIndex"])
                or d["leg"] != rec["leg"]
                or int(d["targetSeat"]) != int(rec["targetSeat"])
            ):
                decision_errors.append(
                    f"Line {line_no}: 4D slot mismatch on {rid}: "
                    f"({d.get('pairId')},{d['pairIndex']},{d['rotationIndex']},{d['leg']},{d['targetSeat']}) != "
                    f"({rec['pairId']},{rec['pairIndex']},{rec['rotationIndex']},{rec['leg']},{rec['targetSeat']})"
                )
                continue

            seat = int(d["seat"])
            target_seat = int(d["targetSeat"])
            leg = d["leg"]
            kind = d["decisionKind"]
            status = d["status"]
            source = d["decisionSource"]
            sv = int(d["stateVersion"])
            sel_key = (rid, seat, str(d.get("decisionId", "")), sv)

            if source == "model" and (leg != "candidate" or seat != target_seat):
                decision_errors.append(f"Line {line_no}: model decisionSource on non-candidate/non-target seat ({rid})")
            if kind == "cheat" and status == "accepted":
                decision_errors.append(f"Line {line_no}: accepted cheat under no-cheat mode ({rid})")

            caps_str = str(d.get("legalCapabilities", ""))
            caps = {p.split(":")[0] for p in caps_str.split(",") if p}
            cap_phase_err = validate_capability_phase_consistency(str(d.get("phase", "")), caps)
            if cap_phase_err:
                decision_errors.append(f"Line {line_no} ({rid}): {cap_phase_err}")

            if kind == "ordinary" and status == "selected":
                round_ord_sel_totals[rid] += 1
                if not d.get("decisionId") or int(d.get("legalOptionCount", 0)) <= 0 or not caps_str:
                    decision_errors.append(f"Line {line_no}: ordinary selected missing decisionId/legalOptionCount/legalCapabilities ({rid})")
                if sel_key in selected_rows:
                    decision_errors.append(f"Line {line_no}: duplicate ordinary selected key {sel_key}")
                else:
                    selected_rows[sel_key] = d

                if seat == target_seat:
                    opp_counts[leg]["ordinary_windows"] += 1
                    if "Discard" in caps:
                        opp_counts[leg]["discard_opp"] += 1
                    if "Riichi" in caps:
                        opp_counts[leg]["riichi_opp"] += 1
                    if "Chi" in caps:
                        opp_counts[leg]["chi_opp"] += 1
                    if "Pon" in caps:
                        opp_counts[leg]["pon_opp"] += 1
                    if "Kan" in caps:
                        opp_counts[leg]["kan_opp"] += 1
                    if caps & {"Chi", "Pon", "Kan"}:
                        opp_counts[leg]["meld_any_opp"] += 1
                    if "Pass" in caps:
                        opp_counts[leg]["pass_opp"] += 1
                    if "Tsumo" in caps:
                        opp_counts[leg]["tsumo_opp"] += 1
                    if "Ron" in caps:
                        opp_counts[leg]["ron_opp"] += 1
                    if "Other" in caps:
                        opp_counts[leg]["other_opp"] += 1

            elif kind == "ordinary" and status == "accepted":
                if sel_key in accepted_rows:
                    decision_errors.append(f"Line {line_no}: duplicate ordinary accepted key {sel_key}")
                sel_d = selected_rows.get(sel_key)
                if sel_d is None:
                    decision_errors.append(f"Line {line_no}: accepted submission lacks matching selection {sel_key}")
                else:
                    for fld in ("optionId", "decisionSource", "phase", "legalOptionCount", "legalCapabilities", "profileId", "strategyId"):
                        if d.get(fld) != sel_d.get(fld):
                            decision_errors.append(
                                f"Line {line_no}: accepted.{fld}={d.get(fld)!r} != selected.{fld}={sel_d.get(fld)!r} ({rid})"
                            )
                accepted_rows[sel_key] = d

                req_id = d.get("requestId")
                if not req_id:
                    decision_errors.append(f"Line {line_no}: accepted missing requestId ({rid})")
                elif (rid, str(req_id)) in seen_req:
                    decision_errors.append(f"Line {line_no}: duplicate requestId '{req_id}' in {rid}")
                else:
                    seen_req.add((rid, str(req_id)))

                if d.get("receiptStatus") != "Applied" or bool(d.get("replayed")):
                    decision_errors.append(f"Line {line_no}: invalid receiptStatus={d.get('receiptStatus')!r} or replayed={d.get('replayed')} ({rid})")

                sv_after = d.get("authoritativeStateVersionAfter")
                term_sv = int(rec["stateVersion"])
                if sv_after is None or sv < 0 or not (sv < int(sv_after) <= term_sv):
                    decision_errors.append(
                        f"Line {line_no}: invalid version progression sv={sv}, after={sv_after}, terminal={term_sv} ({rid})"
                    )

                ev_seq = d.get("eventSeq")
                save_last_seq = save_by_id[rid]["save_last_event_seq"]
                if ev_seq is None:
                    decision_errors.append(f"Line {line_no}: accepted row missing eventSeq ({rid})")
                else:
                    ev_seq_i = int(ev_seq)
                    prev_ev = prev_event_seq.get(rid, 0)
                    if ev_seq_i <= prev_ev or ev_seq_i > save_last_seq:
                        decision_errors.append(
                            f"Line {line_no}: invalid eventSeq={ev_seq_i} (prev={prev_ev}, save_last_seq={save_last_seq}) ({rid})"
                        )
                    prev_event_seq[rid] = ev_seq_i

                acc_by_round[rid].append(d)
                if seat == target_seat:
                    opt = d.get("optionId", "")
                    if opt == "Discard":
                        act_counts[leg][f"discard_{d['phase']}"] += 1
                    elif opt.startswith("riichi-"):
                        act_counts[leg]["riichi_acc"] += 1
                    elif opt.startswith("chi-"):
                        act_counts[leg]["chi_acc"] += 1
                    elif opt.startswith("pon-"):
                        act_counts[leg]["pon_acc"] += 1
                    elif opt.startswith("closed-kan-"):
                        act_counts[leg]["closed_kan_acc"] += 1
                    elif opt.startswith("open-kan-"):
                        act_counts[leg]["open_kan_acc"] += 1
                    elif opt.startswith("added-kan-"):
                        act_counts[leg]["added_kan_acc"] += 1
                    elif opt == "Pass":
                        act_counts[leg]["pass_acc"] += 1
                    elif opt == "Tsumo":
                        act_counts[leg]["tsumo_acc"] += 1
                    elif opt == "Ron":
                        act_counts[leg]["ron_acc"] += 1
            else:
                decision_errors.append(f"Line {line_no}: unexpected decisionKind/status {kind}/{status} ({rid})")

            if total_dec_rows % 50000 == 0:
                heartbeat(f"decisions_parsed={total_dec_rows}")

    unmatched_selected = sorted(set(selected_rows.keys()) - set(accepted_rows.keys()) - set(rejected_rows.keys()))
    missing_receipts = len(unmatched_selected)
    if missing_receipts > 0:
        decision_errors.append(f"Unmatched selected windows missing authoritative receipt: {missing_receipts} (e.g. {unmatched_selected[0]})")

    for rid, rec in rounds_by_id.items():
        if round_dec_totals[rid] != int(rec["reconciliation"]["totalDecisions"]):
            decision_errors.append(f"{rid}: decisions count {round_dec_totals[rid]} != reconciliation.totalDecisions {rec['reconciliation']['totalDecisions']}")
        if round_ord_sel_totals[rid] != int(rec["reconciliation"]["ordinarySelectedCount"]):
            decision_errors.append(f"{rid}: ordinary selected {round_ord_sel_totals[rid]} != reconciliation.ordinarySelectedCount {rec['reconciliation']['ordinarySelectedCount']}")

    # Cross-check runner statistics & behaviorAggregate
    stat_mismatches: list[str] = []
    pair_stats_formal = pair_student_t_summary(pair_diffs)
    if abs(float(runner_stats["meanDifference"]) - float(pair_stats_formal["mean"])) > 1e-6:
        stat_mismatches.append(f"meanDifference mismatch: {pair_stats_formal['mean']} vs {runner_stats['meanDifference']}")
    if abs(float(runner_stats["lower95"]) - float(pair_stats_formal["ci95_lower"])) > 1e-4:
        stat_mismatches.append(f"lower95 mismatch: {pair_stats_formal['ci95_lower']} vs {runner_stats['lower95']}")
    if not runner_recon.get("allPassed"):
        stat_mismatches.append("reconciliationSummary.allPassed is False")
    for leg in ("candidate", "control"):
        rb = runner_behavior[leg]
        if opp_counts[leg]["ordinary_windows"] != rb["ordinaryWindows"]:
            stat_mismatches.append(f"{leg}.ordinaryWindows mismatch: {opp_counts[leg]['ordinary_windows']} vs {rb['ordinaryWindows']}")
        if opp_counts[leg]["riichi_opp"] != rb["riichiOpportunities"] or act_counts[leg]["riichi_acc"] != rb["riichiAccepted"]:
            stat_mismatches.append(f"{leg}.riichi mismatch")

    if decision_errors or stat_mismatches:
        for e in (decision_errors + stat_mismatches)[:10]:
            print(f"ERROR[decision_error]: {e}", file=sys.stderr)
        return 1

    # Reconstruct all rounds from .save and run stratified & counterfactual diagnostics
    recon_errors: list[str] = []
    identical_rotations = 0
    divergent_rotations = 0
    first_div_action_pairs: Counter[str] = Counter()
    first_div_prefix_verified = 0
    first_div_pair_sn: dict[str, dict[int, tuple[float, int]]] = defaultdict(dict)
    first_div_cat_tie_singletons: dict[tuple[str, str], dict[int, tuple[float, int]]] = defaultdict(dict)
    first_div_cat_all_ties: dict[tuple[str, str], dict[int, tuple[float, int]]] = defaultdict(dict)
    first_div_dora = Counter()

    # Pair-clustered (pairId -> (k, n)) tracking for candidate & control
    pair_kn_ctrl_max_disp: dict[int, tuple[int, int]] = {}
    pair_kn_ctrl_match_min_id: dict[int, tuple[int, int]] = {}

    # Candidate non-riichi ordinary discards (max_disp achievement + min_tile_id tie baseline + optimal shanten)
    cand_pair_kn: dict[str, dict[int, tuple[int, int]]] = defaultdict(dict)
    ctrl_pair_kn: dict[str, dict[int, tuple[int, int]]] = defaultdict(dict)
    stage_pair_kn: dict[str, dict[str, dict[int, tuple[int, int]]]] = defaultdict(lambda: defaultdict(dict))
    sh_pair_kn: dict[str, dict[str, dict[int, tuple[int, int]]]] = defaultdict(lambda: defaultdict(dict))
    meld_pair_kn: dict[str, dict[str, dict[int, tuple[int, int]]]] = defaultdict(lambda: defaultdict(dict))
    opp_r_pair_kn: dict[str, dict[str, dict[int, tuple[int, int]]]] = defaultdict(lambda: defaultdict(dict))
    phase_pair_kn: dict[str, dict[str, dict[int, tuple[int, int]]]] = defaultdict(lambda: defaultdict(dict))
    strict_patterns = Counter()

    # Shared teacher ceilings & opportunity denominators (pair-clustered)
    pon_by_yakuhai = Counter()
    kan_by_subtype = Counter()
    kan_not_chosen_actions: dict[tuple[str, str], Counter[str]] = defaultdict(Counter)
    vs_riichi_def = Counter()
    dora_disc_counts = Counter()
    riichi_wait_stats: dict[str, list[tuple[int, int, int]]] = {"candidate": [], "control": []}
    outcome_pair_sn: dict[tuple[str, str], dict[int, tuple[float, int]]] = defaultdict(dict)
    rot_err_pair_sn: dict[str, dict[int, tuple[float, int]]] = defaultdict(dict)
    cases_pool: dict[str, list[dict[str, Any]]] = defaultdict(list)

    def add_kn(d: dict[int, tuple[int, int]], p_idx: int, dk: int, dn: int) -> None:
        ok, on = d.get(p_idx, (0, 0))
        d[p_idx] = (ok + dk, on + dn)

    def add_sn(d: dict[int, tuple[float, int]], p_idx: int, ds: float, dn: int) -> None:
        os, on = d.get(p_idx, (0.0, 0))
        d[p_idx] = (os + ds, on + dn)

    for p_idx in range(1, requested_pairs + 1):
        for r_idx in range(4):
            cand_r = rounds_by_slot[(p_idx, r_idx, "candidate")]
            ctrl_r = rounds_by_slot[(p_idx, r_idx, "control")]
            c_rr = save_by_id[cand_r["roundId"]]
            k_rr = save_by_id[ctrl_r["roundId"]]

            c_snaps, c_errs = reconstruct_round(c_rr, acc_by_round[cand_r["roundId"]])
            k_snaps, k_errs = reconstruct_round(k_rr, acc_by_round[ctrl_r["roundId"]])
            recon_errors.extend(c_errs)
            recon_errors.extend(k_errs)
            if c_errs or k_errs:
                continue

            rot_diff = float(cand_r["finalScores"][r_idx] - ctrl_r["finalScores"][r_idx])

            # Outcome decomposition (per-pair clustered)
            for leg, rr, rec in (("candidate", c_rr, cand_r), ("control", k_rr, ctrl_r)):
                delta = float(rec["finalScores"][r_idx] - 25000)
                add_sn(outcome_pair_sn[(leg, "all")], p_idx, delta, 1)
                add_sn(outcome_pair_sn[(leg, "dealer" if r_idx == rr["dealer"] else "non_dealer")], p_idx, delta, 1)
                if rr["riichi_declared"][r_idx]:
                    add_sn(outcome_pair_sn[(leg, "declared_riichi")], p_idx, delta, 1)
                    if rec["winnerSeat"] == r_idx:
                        add_sn(outcome_pair_sn[(leg, "riichi_win")], p_idx, delta, 1)
                    elif rec["outcomeCode"] == "Ron" and rec["loserSeat"] == r_idx:
                        add_sn(outcome_pair_sn[(leg, "riichi_dealin")], p_idx, delta, 1)
                    elif rec["outcomeCode"] == "ExhaustiveDraw":
                        add_sn(outcome_pair_sn[(leg, "riichi_draw")], p_idx, delta, 1)
                    else:
                        add_sn(outcome_pair_sn[(leg, "riichi_other_win")], p_idx, delta, 1)
                if any(m[1] == r_idx and m[0] != 4 for m in rr["melds"]):
                    add_sn(outcome_pair_sn[(leg, "had_open_meld")], p_idx, delta, 1)
                if rec["winnerSeat"] == r_idx:
                    add_sn(outcome_pair_sn[(leg, f"win_{rec['outcomeCode']}")], p_idx, delta, 1)
                elif rec["outcomeCode"] == "Ron" and rec["loserSeat"] == r_idx:
                    opp_rw = rr["riichi_declared"][rec["winnerSeat"]]
                    add_sn(outcome_pair_sn[(leg, "dealin_to_riichi" if opp_rw else "dealin_to_nonriichi")], p_idx, delta, 1)
                elif rec["outcomeCode"] == "Tsumo":
                    add_sn(outcome_pair_sn[(leg, "tsumo_victim")], p_idx, delta, 1)
                elif rec["outcomeCode"] == "ExhaustiveDraw":
                    tenpai = r_idx in rr["result"]["tenpai_seats"]
                    add_sn(outcome_pair_sn[(leg, "draw_tenpai" if tenpai else "draw_noten")], p_idx, delta, 1)

            # Per-window audits on both legs
            for leg, rr, rec, snaps in (("candidate", c_rr, cand_r, c_snaps), ("control", k_rr, ctrl_r, k_snaps)):
                sw = seat_wind(r_idx, rr["dealer"])
                rw = rr["rwind"]
                leg_pair_kn = cand_pair_kn if leg == "candidate" else ctrl_pair_kn
                chi_opps_in_round = 0

                for sn in snaps:
                    d = sn["decision"]
                    caps = {p.split(":")[0] for p in d["legalCapabilities"].split(",") if p}
                    if "Chi" in caps:
                        chi_opps_in_round += 1
                    if "Pon" in caps and sn["last_discard"]:
                        yak = is_yakuhai(sn["last_discard"][1], sw, rw)
                        took_pon = d["optionId"].startswith("pon-")
                        if "Ron" in caps and d["optionId"] == "Ron":
                            pon_by_yakuhai[(leg, "yakuhai_ron_priority", False)] += 1
                        else:
                            pon_by_yakuhai[(leg, "yakuhai" if yak else "non_yakuhai", took_pon)] += 1
                            if not yak:
                                add_kn(leg_pair_kn["pon_non_yakuhai"], p_idx, int(took_pon), 1)
                            else:
                                add_kn(leg_pair_kn["pon_yakuhai_excl_ron"], p_idx, int(took_pon), 1)
                    if "Chi" in caps:
                        add_kn(leg_pair_kn["chi"], p_idx, int(d["optionId"].startswith("chi-")), 1)
                    if "Kan" in caps:
                        if d["phase"] == "ResponseWindow":
                            took_ok = d["optionId"].startswith("open-kan-")
                            kan_by_subtype[(leg, "open_kan", took_ok)] += 1
                            add_kn(leg_pair_kn["open_kan"], p_idx, int(took_ok), 1)
                        else:
                            # Use decision-time active_pon_types and hand 4-of-a-kind + V5 Riichi constraint
                            c34_k = [0] * 34
                            for t in sn["hand"]:
                                c34_k[t >> 2] += 1
                            has_4 = any(x == 4 for x in c34_k)
                            has_active_pon_match = (not sn["own_riichi"]) and any((t >> 2) in sn["active_pon_types"] for t in sn["hand"])
                            took_ck = d["optionId"].startswith("closed-kan-")
                            took_ak = d["optionId"].startswith("added-kan-")
                            if has_4 and not has_active_pon_match:
                                kkind = "closed_kan_only"
                            elif has_active_pon_match and not has_4:
                                kkind = "added_kan_only"
                            else:
                                kkind = "closed_or_added_ambiguous"
                            took_kan = took_ck or took_ak
                            kan_by_subtype[(leg, kkind, took_kan)] += 1
                            if not took_kan:
                                opt_k = d["optionId"]
                                if opt_k.startswith("riichi-"):
                                    act_lbl = "Riichi"
                                elif opt_k in ("Discard", "Tsumo", "Pass"):
                                    act_lbl = opt_k
                                else:
                                    act_lbl = opt_k
                                kan_not_chosen_actions[(leg, kkind)][act_lbl] += 1

                    if d["optionId"].startswith("riichi-"):
                        rtile = int(d["optionId"].split("-")[1])
                        rem = [t for t in sn["hand"] if t != rtile]
                        wt, wtl = calc_waits_v5(rem, sn["vis"], sn["fixed_melds"])
                        riichi_wait_stats[leg].append((wt, wtl, len(sn["opp_riichi_seats"])))
                        add_kn(leg_pair_kn["riichi_single_wait"], p_idx, int(wt == 1), 1)
                        add_kn(leg_pair_kn["riichi_vs_opp_riichi"], p_idx, int(len(sn["opp_riichi_seats"]) > 0), 1)

                    if d["optionId"] == "Discard" and not sn["own_riichi"]:
                        act_t = sn["chosen_tile"]
                        # Decision-time revealed dora only!
                        dt = dora_types_from_ind(sn["dora_inds"])
                        discarded_dora = is_dora_tile(act_t, dt)
                        hand_has_dora = any(is_dora_tile(t, dt) for t in sn["hand"])
                        hand_has_nondora = any(not is_dora_tile(t, dt) for t in sn["hand"])

                        dora_disc_counts[(leg, "all", discarded_dora)] += 1
                        add_kn(leg_pair_kn["dora_all_discards"], p_idx, int(discarded_dora), 1)
                        if hand_has_dora:
                            dora_disc_counts[(leg, "has_dora_opp", discarded_dora)] += 1
                            add_kn(leg_pair_kn["dora_when_held"], p_idx, int(discarded_dora), 1)
                        if hand_has_dora and hand_has_nondora:
                            dora_disc_counts[(leg, "has_dora_and_nondora", discarded_dora)] += 1
                            add_kn(leg_pair_kn["dora_when_held_with_alt"], p_idx, int(discarded_dora), 1)

                        # Control heuristic verification (max_disp achievement vs min_TileId tie baseline)
                        if leg == "control":
                            min_id_t, max_d, max_set = mechanical_min_id_max_disp_discard(sn["hand"], sw, rw)
                            act_d = tile_disposability(act_t, sn["hand"], sw, rw)
                            add_kn(pair_kn_ctrl_max_disp, p_idx, int(act_d == max_d), 1)
                            add_kn(pair_kn_ctrl_match_min_id, p_idx, int(act_t == min_id_t), 1)
                            # Check optimal shanten loss in control too
                            c34_ctrl = [0] * 34
                            for t in sn["hand"]:
                                c34_ctrl[t >> 2] += 1
                            fm_ctrl = sn["fixed_melds"]
                            sh_opt_ctrl = min(
                                calc_shanten([c34_ctrl[i] - (1 if i == (t >> 2) else 0) for i in range(34)], fm_ctrl)
                                for t in sn["hand"]
                            )
                            c34_ctrl[act_t >> 2] -= 1
                            sh_act_ctrl = calc_shanten(c34_ctrl, fm_ctrl)
                            add_kn(ctrl_pair_kn["sh_worse_than_opt"], p_idx, int(sh_act_ctrl > sh_opt_ctrl), 1)

                        if sn["opp_riichi_seats"]:
                            opp_r = sn["opp_riichi_seats"]
                            has_gb = any(all((t >> 2) in sn["river_types"][os] for os in opp_r) for t in sn["hand"])
                            chose_gb = all((act_t >> 2) in sn["river_types"][os] for os in opp_r)
                            vs_riichi_def[(leg, has_gb, chose_gb)] += 1
                            if has_gb:
                                add_kn(leg_pair_kn["vs_riichi_chose_genbutsu"], p_idx, int(chose_gb), 1)
                                add_kn(leg_pair_kn["vs_riichi_pushed_non_genbutsu"], p_idx, int(not chose_gb), 1)

                            # Capture CASE-05 ONLY when this exact discard event was immediately claimed by Ron!
                            if (
                                leg == "candidate"
                                and has_gb
                                and not chose_gb
                                and rec["outcomeCode"] == "Ron"
                                and rec["loserSeat"] == r_idx
                            ):
                                ev_tail = rr["events"][sn["event_ord"] :]
                                if (
                                    len(ev_tail) >= 4
                                    and ev_tail[0][0] == 5 and ev_tail[0][1] == sn["event_ord"]
                                    and any(e[0] == 8 and e[4] == "RON" and e[2] == rec["winnerSeat"] and e[3] == act_t for e in ev_tail)
                                    and any(e[0] == 11 and e[2] == rec["winnerSeat"] and e[3] == act_t for e in ev_tail)
                                    and len(cases_pool["vs_riichi_non_genbutsu_dealin"]) < 5
                                ):
                                    ron_claim_ord = next(e[1] for e in ev_tail if e[0] == 8 and e[4] == "RON")
                                    ron_win_ord = next(e[1] for e in ev_tail if e[0] == 11)
                                    cases_pool["vs_riichi_non_genbutsu_dealin"].append({
                                        "pairId": rec["pairId"],
                                        "rotationIndex": r_idx,
                                        "leg": leg,
                                        "targetSeat": r_idx,
                                        "roundId": rec["roundId"],
                                        "decisionId": d["decisionId"],
                                        "requestId": d["requestId"],
                                        "stateVersion": d["stateVersion"],
                                        "authoritativeStateVersionAfter": d["authoritativeStateVersionAfter"],
                                        "eventSeq": d["eventSeq"],
                                        "eventOrdinal": sn["event_ord"],
                                        "ronClaimOrdinal": ron_claim_ord,
                                        "ronWinOrdinal": ron_win_ord,
                                        "winnerSeat": rec["winnerSeat"],
                                        "loserSeat": rec["loserSeat"],
                                        "receiptStatus": d["receiptStatus"],
                                        "turn": sn["turn_seat"],
                                        "hand_tiles": [tile_name(t) for t in sn["hand"]],
                                        "chosen_discard": tile_name(act_t),
                                        "available_genbutsu": sorted({tile_name(t) for t in sn["hand"] if all((t >> 2) in sn["river_types"][os] for os in opp_r)}),
                                        "opp_riichi_seats": opp_r,
                                        "outcome": rec["outcomeCode"],
                                        "target_delta": rec["finalScores"][r_idx] - 25000,
                                        "paired_rot_diff": int(rot_diff),
                                    })

                if leg == "candidate" and chi_opps_in_round >= 3 and len(cases_pool["zero_chi_ceiling"]) < 3:
                    for sn in snaps:
                        if "Chi" in sn["decision"]["legalCapabilities"]:
                            d = sn["decision"]
                            cases_pool["zero_chi_ceiling"].append({
                                "pairId": rec["pairId"],
                                "rotationIndex": r_idx,
                                "leg": leg,
                                "targetSeat": r_idx,
                                "roundId": rec["roundId"],
                                "decisionId": d["decisionId"],
                                "requestId": d["requestId"],
                                "stateVersion": d["stateVersion"],
                                "authoritativeStateVersionAfter": d["authoritativeStateVersionAfter"],
                                "eventSeq": d["eventSeq"],
                                "eventOrdinal": sn["event_ord"],
                                "receiptStatus": d["receiptStatus"],
                                "turn": sn["turn_seat"],
                                "chi_opps_in_round": chi_opps_in_round,
                                "legalCapabilities": d["legalCapabilities"],
                                "chosen_option": d["optionId"],
                                "last_discard": tile_name(sn["last_discard"][1]) if sn["last_discard"] else None,
                                "hand_tiles": [tile_name(t) for t in sn["hand"]],
                            })
                            break

            # Candidate per-window analysis (using fixed_melds & tie-free max_disp_set)
            c_sw = seat_wind(r_idx, c_rr["dealer"])
            c_rw = c_rr["rwind"]
            c_strict_errs = 0
            c_sh_drop_vs_max_disp = 0
            c_sh_drop_vs_opt = 0
            c_pair_break_sh_drop = 0

            for sn in c_snaps:
                d = sn["decision"]
                if d["optionId"] != "Discard" or sn["own_riichi"]:
                    continue
                min_id_t, max_d, max_disp_tiles = mechanical_min_id_max_disp_discard(sn["hand"], c_sw, c_rw)
                act_t = sn["chosen_tile"]
                act_d = tile_disposability(act_t, sn["hand"], c_sw, c_rw)

                c34 = [0] * 34
                for t in sn["hand"]:
                    c34[t >> 2] += 1
                fm = sn["fixed_melds"]
                om = sn["open_melds"]
                sh_b = calc_shanten(c34, fm)

                # Optimal shanten achievable after any legal discard in this hand
                sh_by_type: dict[int, int] = {}
                for t in sn["hand"]:
                    tt = t >> 2
                    if tt not in sh_by_type:
                        c34[tt] -= 1
                        sh_by_type[tt] = calc_shanten(c34, fm)
                        c34[tt] += 1
                sh_opt = min(sh_by_type.values())
                sh_act = sh_by_type[act_t >> 2]
                sh_max_disp_min = min(sh_by_type[t >> 2] for t in max_disp_tiles)
                sh_max_disp_max = max(sh_by_type[t >> 2] for t in max_disp_tiles)

                achieved_max_disp = (act_d == max_d)
                strict_worse = (act_d < max_d)
                matched_min_id = (act_t == min_id_t)
                sh_worse_than_opt = (sh_act > sh_opt)
                sh_worse_than_all_max_disp = (sh_act > sh_max_disp_max)

                if strict_worse:
                    c_strict_errs += 1
                if sh_worse_than_all_max_disp:
                    c_sh_drop_vs_max_disp += 1
                if sh_worse_than_opt:
                    c_sh_drop_vs_opt += 1

                # Pair-break & shanten-drop check (against max-disp set)
                act_cnt = c34[act_t >> 2]
                broke_pair = act_cnt >= 2 and any(c34[t >> 2] == 1 for t in max_disp_tiles)
                broke_triplet = act_cnt >= 3 and any(c34[t >> 2] < 3 for t in max_disp_tiles)
                pair_break_and_sh_drop = strict_worse and broke_pair and sh_worse_than_opt
                if pair_break_and_sh_drop:
                    c_pair_break_sh_drop += 1

                stage = "early_1_6" if sn["turn_seat"] <= 6 else ("mid_7_12" if sn["turn_seat"] <= 12 else "late_13p")
                sh_bin = f"sh_{min(sh_b, 3)}"
                meld_bin = "open" if om > 0 else ("closed_kan_only" if fm > 0 else "menzen")
                opp_r_bin = "vs_riichi" if sn["opp_riichi_seats"] else "no_riichi"
                phase = d["phase"]

                add_kn(cand_pair_kn["achieved_max_disp"], p_idx, int(achieved_max_disp), 1)
                add_kn(cand_pair_kn["strict_disp_worse"], p_idx, int(strict_worse), 1)
                add_kn(cand_pair_kn["matched_min_tile_id"], p_idx, int(matched_min_id), 1)
                add_kn(cand_pair_kn["tie_diff_vs_min_tile_id"], p_idx, int(achieved_max_disp and not matched_min_id), 1)
                add_kn(cand_pair_kn["sh_worse_than_opt"], p_idx, int(sh_worse_than_opt), 1)
                add_kn(cand_pair_kn["sh_worse_than_all_max_disp"], p_idx, int(sh_worse_than_all_max_disp), 1)
                add_kn(cand_pair_kn["strict_and_sh_worse_than_opt"], p_idx, int(strict_worse and sh_worse_than_opt), 1)
                add_kn(cand_pair_kn["pair_break_and_sh_worse"], p_idx, int(pair_break_and_sh_drop), 1)

                for stratum_map, skey in (
                    (stage_pair_kn, stage),
                    (sh_pair_kn, sh_bin),
                    (meld_pair_kn, meld_bin),
                    (opp_r_pair_kn, opp_r_bin),
                    (phase_pair_kn, phase),
                ):
                    add_kn(stratum_map[skey]["achieved_max_disp"], p_idx, int(achieved_max_disp), 1)
                    add_kn(stratum_map[skey]["strict_disp_worse"], p_idx, int(strict_worse), 1)
                    add_kn(stratum_map[skey]["sh_worse_than_opt"], p_idx, int(sh_worse_than_opt), 1)
                    add_kn(stratum_map[skey]["strict_and_sh_worse"], p_idx, int(strict_worse and sh_worse_than_opt), 1)
                    add_kn(stratum_map[skey]["pair_break_and_sh_worse"], p_idx, int(pair_break_and_sh_drop), 1)

                if strict_worse:
                    kept_iso_ht = any(
                        c34[t >> 2] == 1 and tile_cat(t, c_sw, c_rw) in ("guest_wind", "yakuhai_wind", "dragon", "terminal_19")
                        for t in max_disp_tiles
                    )
                    strict_patterns[(broke_triplet, broke_pair, kept_iso_ht, sh_worse_than_all_max_disp)] += 1

                    c34[act_t >> 2] -= 1
                    _, uk_a, _ = calc_shanten_and_ukeire(c34, sn["vis"], fm)
                    c34[act_t >> 2] += 1
                    rep_max_t = max_disp_tiles[0]
                    c34[rep_max_t >> 2] -= 1
                    sh_rep, uk_rep, _ = calc_shanten_and_ukeire(c34, sn["vis"], fm)
                    c34[rep_max_t >> 2] += 1

                    case_rec = {
                        "pairId": cand_r["pairId"],
                        "rotationIndex": r_idx,
                        "leg": "candidate",
                        "targetSeat": r_idx,
                        "roundId": cand_r["roundId"],
                        "decisionId": d["decisionId"],
                        "requestId": d["requestId"],
                        "stateVersion": d["stateVersion"],
                        "authoritativeStateVersionAfter": d["authoritativeStateVersionAfter"],
                        "eventSeq": d["eventSeq"],
                        "eventOrdinal": sn["event_ord"],
                        "receiptStatus": d["receiptStatus"],
                        "turn": sn["turn_seat"],
                        "phase": phase,
                        "fixed_melds": fm,
                        "open_melds": om,
                        "shanten_before": sh_b,
                        "optimal_shanten_after": sh_opt,
                        "hand_tiles": [tile_name(t) for t in sn["hand"]],
                        "bc_discard": tile_name(act_t),
                        "bc_disp": act_d,
                        "bc_shanten_after": sh_act,
                        "bc_ukeire_after": uk_a,
                        "max_disp_tiles": [tile_name(t) for t in max_disp_tiles],
                        "max_disp": max_d,
                        "max_disp_shanten_range": [sh_max_disp_min, sh_max_disp_max],
                        "rep_min_id_max_disp_discard": tile_name(rep_max_t),
                        "rep_min_id_shanten_after": sh_rep,
                        "rep_min_id_ukeire_after": uk_rep,
                        "paired_rot_diff": int(rot_diff),
                    }
                    if phase == "Discard" and len(cases_pool["post_meld_strict_error"]) < 4:
                        cases_pool["post_meld_strict_error"].append(case_rec)
                    elif pair_break_and_sh_drop and len(cases_pool["pair_break_shanten_drop"]) < 5:
                        cases_pool["pair_break_shanten_drop"].append(case_rec)

            add_sn(rot_err_pair_sn["strict_errs_eq_0" if c_strict_errs == 0 else "strict_errs_ge_1"], p_idx, rot_diff, 1)
            if c_strict_errs >= 2:
                add_sn(rot_err_pair_sn["strict_errs_ge_2"], p_idx, rot_diff, 1)
            add_sn(rot_err_pair_sn["sh_drops_ge_1" if c_sh_drop_vs_max_disp >= 1 else "sh_drops_eq_0"], p_idx, rot_diff, 1)

            # Counterfactual first divergence: verify explicit pre-action event prefix!
            if c_rr["events"] == k_rr["events"]:
                identical_rotations += 1
                add_sn(first_div_pair_sn["identical_rotation"], p_idx, rot_diff, 1)
            else:
                divergent_rotations += 1
                add_sn(first_div_pair_sn["all_divergent"], p_idx, rot_diff, 1)
                first_ev_diff = next(
                    (idx for idx, (ea, eb) in enumerate(zip(c_rr["events"], k_rr["events"])) if ea != eb),
                    min(len(c_rr["events"]), len(k_rr["events"])),
                )
                div_snap = next(
                    (
                        (cs, ks)
                        for cs, ks in zip(c_snaps, k_snaps)
                        if cs["decision"]["phase"] != ks["decision"]["phase"]
                        or cs["decision"]["optionId"] != ks["decision"]["optionId"]
                        or cs["chosen_tile"] != ks["chosen_tile"]
                    ),
                    None,
                )
                if div_snap is None:
                    recon_errors.append(f"pair-{p_idx:04d} r{r_idx}: events diverged at {first_ev_diff} without snapshot divergence")
                    continue
                cs, ks = div_snap
                if (
                    cs["event_ord"] != ks["event_ord"]
                    or cs["event_ord"] != first_ev_diff
                    or c_rr["events"][: cs["event_ord"]] != k_rr["events"][: ks["event_ord"]]
                    or cs["hand"] != ks["hand"]
                ):
                    recon_errors.append(
                        f"pair-{p_idx:04d} r{r_idx}: pre-action event prefix/hand mismatch at first divergence "
                        f"(c_ord={cs['event_ord']}, k_ord={ks['event_ord']}, first_ev_diff={first_ev_diff})"
                    )
                    continue
                first_div_prefix_verified += 1

                c_act_kind = classify_action_kind(cs["decision"]["optionId"])
                k_act_kind = classify_action_kind(ks["decision"]["optionId"])
                first_div_action_pairs[f"{c_act_kind}__vs__{k_act_kind}"] += 1

                hand = cs["hand"]
                fm = cs["fixed_melds"]
                c_tile, k_tile = cs["chosen_tile"], ks["chosen_tile"]
                c_disp = tile_disposability(c_tile, hand, c_sw, c_rw)
                k_disp = tile_disposability(k_tile, hand, c_sw, c_rw)
                c34 = [0] * 34
                for t in hand:
                    c34[t >> 2] += 1
                c34[c_tile >> 2] -= 1
                sh_c, uk_c, _ = calc_shanten_and_ukeire(c34, cs["vis"], fm)
                c34[c_tile >> 2] += 1
                c34[k_tile >> 2] -= 1
                sh_k, uk_k, _ = calc_shanten_and_ukeire(c34, ks["vis"], fm)
                c34[k_tile >> 2] += 1

                dt = dora_types_from_ind(cs["dora_inds"])
                first_div_dora[(is_dora_tile(k_tile, dt), is_dora_tile(c_tile, dt))] += 1

                if c_act_kind == "riichi_discard" and k_act_kind == "riichi_discard":
                    add_sn(first_div_pair_sn["riichi_choice"], p_idx, rot_diff, 1)
                    if len(cases_pool["riichi_choice_div"]) < 5:
                        cases_pool["riichi_choice_div"].append({
                            "pairId": cand_r["pairId"],
                            "rotationIndex": r_idx,
                            "targetSeat": r_idx,
                            "turn": cs["turn_seat"],
                            "hand_tiles": [tile_name(t) for t in hand],
                            "candidate": {
                                "roundId": cand_r["roundId"],
                                "decisionId": cs["decision"]["decisionId"],
                                "requestId": cs["decision"]["requestId"],
                                "stateVersion": cs["decision"]["stateVersion"],
                                "authoritativeStateVersionAfter": cs["decision"]["authoritativeStateVersionAfter"],
                                "eventSeq": cs["decision"]["eventSeq"],
                                "eventOrdinal": cs["event_ord"],
                                "receiptStatus": cs["decision"]["receiptStatus"],
                                "optionId": cs["decision"]["optionId"],
                                "discard": tile_name(c_tile),
                                "score_delta": cand_r["finalScores"][r_idx] - 25000,
                            },
                            "control": {
                                "roundId": ctrl_r["roundId"],
                                "decisionId": ks["decision"]["decisionId"],
                                "requestId": ks["decision"]["requestId"],
                                "stateVersion": ks["decision"]["stateVersion"],
                                "authoritativeStateVersionAfter": ks["decision"]["authoritativeStateVersionAfter"],
                                "eventSeq": ks["decision"]["eventSeq"],
                                "eventOrdinal": ks["event_ord"],
                                "receiptStatus": ks["decision"]["receiptStatus"],
                                "optionId": ks["decision"]["optionId"],
                                "discard": tile_name(k_tile),
                                "score_delta": ctrl_r["finalScores"][r_idx] - 25000,
                            },
                            "paired_rot_diff": int(rot_diff),
                        })
                elif c_act_kind == "ordinary_discard" and k_act_kind == "ordinary_discard":
                    add_sn(first_div_pair_sn["disp_tie" if c_disp == k_disp else "disp_strict_worse"], p_idx, rot_diff, 1)
                    c_cat = tile_cat(c_tile, c_sw, c_rw)
                    k_cat = tile_cat(k_tile, c_sw, c_rw)
                    if c_disp == k_disp:
                        add_sn(first_div_cat_all_ties[(k_cat, c_cat)], p_idx, rot_diff, 1)
                        # Strict filter: both singletons AND tied disposability
                        if c34[c_tile >> 2] == 1 and c34[k_tile >> 2] == 1:
                            add_sn(first_div_cat_tie_singletons[(k_cat, c_cat)], p_idx, rot_diff, 1)
                            if k_cat == "yakuhai_wind" and c_cat == "dragon" and len(cases_pool["tie_yakuhai_wind_vs_dragon"]) < 3:
                                cases_pool["tie_yakuhai_wind_vs_dragon"].append({
                                    "pairId": cand_r["pairId"],
                                    "rotationIndex": r_idx,
                                    "targetSeat": r_idx,
                                    "turn": cs["turn_seat"],
                                    "hand_tiles": [tile_name(t) for t in hand],
                                    "disposability_shared": c_disp,
                                    "both_singletons": True,
                                    "candidate": {
                                        "roundId": cand_r["roundId"],
                                        "decisionId": cs["decision"]["decisionId"],
                                        "requestId": cs["decision"]["requestId"],
                                        "stateVersion": cs["decision"]["stateVersion"],
                                        "authoritativeStateVersionAfter": cs["decision"]["authoritativeStateVersionAfter"],
                                        "eventSeq": cs["decision"]["eventSeq"],
                                        "eventOrdinal": cs["event_ord"],
                                        "receiptStatus": cs["decision"]["receiptStatus"],
                                        "discard": tile_name(c_tile),
                                        "tile_category": c_cat,
                                        "score_delta": cand_r["finalScores"][r_idx] - 25000,
                                    },
                                    "control": {
                                        "roundId": ctrl_r["roundId"],
                                        "decisionId": ks["decision"]["decisionId"],
                                        "requestId": ks["decision"]["requestId"],
                                        "stateVersion": ks["decision"]["stateVersion"],
                                        "authoritativeStateVersionAfter": ks["decision"]["authoritativeStateVersionAfter"],
                                        "eventSeq": ks["decision"]["eventSeq"],
                                        "eventOrdinal": ks["event_ord"],
                                        "receiptStatus": ks["decision"]["receiptStatus"],
                                        "discard": tile_name(k_tile),
                                        "tile_category": k_cat,
                                        "score_delta": ctrl_r["finalScores"][r_idx] - 25000,
                                    },
                                    "paired_rot_diff": int(rot_diff),
                                })

                if sh_c > sh_k:
                    add_sn(first_div_pair_sn["sh_worse"], p_idx, rot_diff, 1)
                elif sh_c < sh_k:
                    add_sn(first_div_pair_sn["sh_better"], p_idx, rot_diff, 1)
                else:
                    add_sn(first_div_pair_sn["sh_same"], p_idx, rot_diff, 1)
                    if uk_c < uk_k:
                        add_sn(first_div_pair_sn["sh_same_uk_worse"], p_idx, rot_diff, 1)
                    elif uk_c > uk_k:
                        add_sn(first_div_pair_sn["sh_same_uk_better"], p_idx, rot_diff, 1)
                    else:
                        add_sn(first_div_pair_sn["sh_same_uk_same"], p_idx, rot_diff, 1)

                if cs["turn_seat"] <= 6:
                    add_sn(first_div_pair_sn["turn_early_1_6"], p_idx, rot_diff, 1)
                elif cs["turn_seat"] <= 12:
                    add_sn(first_div_pair_sn["turn_mid_7_12"], p_idx, rot_diff, 1)
                else:
                    add_sn(first_div_pair_sn["turn_late_13p"], p_idx, rot_diff, 1)

        if p_idx % 25 == 0:
            heartbeat(f"pairs_reconstructed={p_idx}/{requested_pairs}")

    if recon_errors:
        for e in recon_errors[:10]:
            print(f"ERROR[reconstruction_error]: {e}", file=sys.stderr)
        return 1

    def summarize_kn_map(m: dict[str, dict[int, tuple[int, int]]]) -> dict[str, Any]:
        return {k: pair_clustered_rate_ci(v, requested_pairs) for k, v in sorted(m.items())}

    def summarize_stratum_map(tbl: dict[str, dict[str, dict[int, tuple[int, int]]]]) -> dict[str, Any]:
        return {k: summarize_kn_map(v) for k, v in sorted(tbl.items())}

    # Opportunity & action audit
    opp_act_audit: dict[str, Any] = {}
    for leg in ("candidate", "control"):
        o, a = opp_counts[leg], act_counts[leg]
        leg_pkn = cand_pair_kn if leg == "candidate" else ctrl_pair_kn
        opp_act_audit[leg] = {
            "ordinary_windows": o["ordinary_windows"],
            "discard_windows": o["discard_opp"],
            "discard_cheat_window_acc": a["discard_CheatWindow"],
            "discard_post_meld_acc": a["discard_Discard"],
            "riichi": {"k": a["riichi_acc"], "n": o["riichi_opp"], "rate": a["riichi_acc"] / o["riichi_opp"] if o["riichi_opp"] else None},
            "chi": pair_clustered_rate_ci(leg_pkn["chi"], requested_pairs),
            "pon_all": {"k": a["pon_acc"], "n": o["pon_opp"], "rate": a["pon_acc"] / o["pon_opp"] if o["pon_opp"] else None},
            "pon_yakuhai_excl_ron": pair_clustered_rate_ci(leg_pkn["pon_yakuhai_excl_ron"], requested_pairs),
            "pon_yakuhai_ron_priority": pon_by_yakuhai[(leg, "yakuhai_ron_priority", False)],
            "pon_non_yakuhai": pair_clustered_rate_ci(leg_pkn["pon_non_yakuhai"], requested_pairs),
            "open_kan": pair_clustered_rate_ci(leg_pkn["open_kan"], requested_pairs),
            "self_kan_breakdown": {
                kkind: {
                    "opportunity_windows": (
                        kan_by_subtype[(leg, kkind, True)] + kan_by_subtype[(leg, kkind, False)]
                    ),
                    "accepted": kan_by_subtype[(leg, kkind, True)],
                    "not_chosen": kan_by_subtype[(leg, kkind, False)],
                    "not_chosen_by_action": dict(sorted(kan_not_chosen_actions[(leg, kkind)].items())),
                }
                for kkind in ("closed_kan_only", "added_kan_only", "closed_or_added_ambiguous")
            },
            "pass_in_response": {"k": a["pass_acc"], "n": o["pass_opp"], "rate": a["pass_acc"] / o["pass_opp"] if o["pass_opp"] else None},
            "tsumo": {"k": a["tsumo_acc"], "n": o["tsumo_opp"], "rate": a["tsumo_acc"] / o["tsumo_opp"] if o["tsumo_opp"] else None},
            "ron": {"k": a["ron_acc"], "n": o["ron_opp"], "rate": a["ron_acc"] / o["ron_opp"] if o["ron_opp"] else None},
            "other_abortive_opp": o["other_opp"],
        }

    # Curated sanitized typical cases (NO master_seed or shuffleSeedHex!)
    curated_cases: list[dict[str, Any]] = []
    for key, label, category_type in (
        ("pair_break_shanten_drop", "严格劣于启发式：拆对子并掉向听（CheatWindow）", "confirmed_difference"),
        ("post_meld_strict_error", "严格劣于启发式：副露后 Discard 阶段弃牌劣化", "confirmed_difference"),
        ("tie_yakuhai_wind_vs_dragon", "启发式同分单张分歧：役牌风 vs 三元牌同分（不归因于 TileId 排序）", "confirmed_difference"),
        ("riichi_choice_div", "立直宣言牌选择分歧（多面听/七对子）", "confirmed_difference"),
        ("vs_riichi_non_genbutsu_dealin", "共同基线天花板：候选席手握现物却打非现物并被立直者荣和（绑定弃牌与荣和事件）", "shared_teacher_ceiling"),
        ("zero_chi_ceiling", "共同基线天花板：多次合法吃牌机会全 Pass（0% 副露探索）", "shared_teacher_ceiling"),
    ):
        if cases_pool[key]:
            curated_cases.append({
                "case_id": f"CASE-{len(curated_cases) + 1:02d}",
                "category_type": category_type,
                "title": label,
                "sample": cases_pool[key][0],
            })

    if (4, 0, "candidate") in rounds_by_slot and (4, 0, "control") in rounds_by_slot:
        c4 = rounds_by_slot[(4, 0, "candidate")]
        k4 = rounds_by_slot[(4, 0, "control")]
        curated_cases.append({
            "case_id": f"CASE-{len(curated_cases) + 1:02d}",
            "category_type": "descriptive_post_divergence_swing",
            "title": "描述性分差示例：首分歧后牌路改变下的高点自摸波动（非同反事实局面；未记录役种/番型故不推断番名）",
            "sample": {
                "pairId": "pair-0004",
                "rotationIndex": 0,
                "targetSeat": 0,
                "candidate": {
                    "roundId": c4["roundId"],
                    "outcomeCode": c4["outcomeCode"],
                    "winnerSeat": c4["winnerSeat"],
                    "loserSeat": c4["loserSeat"],
                    "target_delta": c4["finalScores"][0] - 25000,
                },
                "control": {
                    "roundId": k4["roundId"],
                    "outcomeCode": k4["outcomeCode"],
                    "winnerSeat": k4["winnerSeat"],
                    "loserSeat": k4["loserSeat"],
                    "target_delta": k4["finalScores"][0] - 25000,
                },
                "paired_rot_diff": int(c4["finalScores"][0] - k4["finalScores"][0]),
            },
        })

    # Shared teacher ceilings with pair-clustered CIs & paired diff CIs
    vs_r_summary = {}
    for leg in ("candidate", "control"):
        leg_pkn = cand_pair_kn if leg == "candidate" else ctrl_pair_kn
        no_gb = vs_riichi_def[(leg, False, False)]
        has_gb_push = vs_riichi_def[(leg, True, False)]
        has_gb_fold = vs_riichi_def[(leg, True, True)]
        vs_r_summary[leg] = {
            "total_vs_riichi_nonriichi_discards": no_gb + has_gb_push + has_gb_fold,
            "no_genbutsu_available": no_gb,
            "genbutsu_available": has_gb_push + has_gb_fold,
            "chose_genbutsu": pair_clustered_rate_ci(leg_pkn["vs_riichi_chose_genbutsu"], requested_pairs),
            "pushed_non_genbutsu": pair_clustered_rate_ci(leg_pkn["vs_riichi_pushed_non_genbutsu"], requested_pairs),
        }
    vs_r_summary["paired_diff_chose_genbutsu_cand_minus_ctrl"] = pair_clustered_rate_diff_ci(
        cand_pair_kn["vs_riichi_chose_genbutsu"], ctrl_pair_kn["vs_riichi_chose_genbutsu"], requested_pairs,
    )

    dora_summary = {
        "candidate": {
            "share_of_all_nonriichi_discards": pair_clustered_rate_ci(cand_pair_kn["dora_all_discards"], requested_pairs),
            "rate_when_holding_dora": pair_clustered_rate_ci(cand_pair_kn["dora_when_held"], requested_pairs),
            "rate_when_holding_dora_and_nondora": pair_clustered_rate_ci(cand_pair_kn["dora_when_held_with_alt"], requested_pairs),
        },
        "control": {
            "share_of_all_nonriichi_discards": pair_clustered_rate_ci(ctrl_pair_kn["dora_all_discards"], requested_pairs),
            "rate_when_holding_dora": pair_clustered_rate_ci(ctrl_pair_kn["dora_when_held"], requested_pairs),
            "rate_when_holding_dora_and_nondora": pair_clustered_rate_ci(ctrl_pair_kn["dora_when_held_with_alt"], requested_pairs),
        },
        "paired_diff_when_holding_dora_with_alt": pair_clustered_rate_diff_ci(
            cand_pair_kn["dora_when_held_with_alt"], ctrl_pair_kn["dora_when_held_with_alt"], requested_pairs,
        ),
    }

    riichi_hand_summary = {}
    for leg in ("candidate", "control"):
        rw = riichi_wait_stats[leg]
        leg_pkn = cand_pair_kn if leg == "candidate" else ctrl_pair_kn
        n = len(rw)
        riichi_hand_summary[leg] = {
            "n": n,
            "avg_wait_types": sum(x[0] for x in rw) / n if n else None,
            "avg_wait_tiles": sum(x[1] for x in rw) / n if n else None,
            "single_type_wait": pair_clustered_rate_ci(leg_pkn["riichi_single_wait"], requested_pairs),
            "declared_against_opp_riichi": pair_clustered_rate_ci(leg_pkn["riichi_vs_opp_riichi"], requested_pairs),
        }

    outcome_summary = {}
    for ok in sorted({k[1] for k in outcome_pair_sn.keys()}):
        outcome_summary[ok] = {
            "candidate": pair_clustered_mean_ci(outcome_pair_sn[("candidate", ok)], requested_pairs),
            "control": pair_clustered_mean_ci(outcome_pair_sn[("control", ok)], requested_pairs),
        }

    report = {
        "diagnostic_version": "m3-09-r3",
        "run_dir": str(run_dir),
        "smoke_mode": bool(args.smoke_mode),
        "sha256_checked_files": checked_files,
        "sha256_manifest_sha256": manifest_sha,
        "preregistration": prereg_info,
        "reconciliation": {
            "requested_pairs": requested_pairs,
            "complete_pairs": complete_pairs,
            "round_records": len(round_records),
            "decision_rows": total_dec_rows,
            "accepted_receipts": sum(len(v) for v in acc_by_round.values()),
            "save_files_decoded": len(save_by_id),
            "missing_rounds": max(0, requested_pairs * 8 - len(round_records)),
            "missing_receipts": missing_receipts,
            "save_decode_errors": len(save_decode_errors),
            "reconstruction_errors": len(recon_errors),
        },
        "paired_statistics": {
            "formal_statistical_unit": "pairId",
            "pair_level": pair_stats_formal,
            "positive_pairs": sum(1 for x in pair_diffs if x > 0),
            "zero_pairs": sum(1 for x in pair_diffs if x == 0),
            "negative_pairs": sum(1 for x in pair_diffs if x < 0),
        },
        "opportunity_action_audit": opp_act_audit,
        "control_baseline_verification": {
            "achieved_max_disposability": pair_clustered_rate_ci(pair_kn_ctrl_max_disp, requested_pairs),
            "matched_mechanical_min_tile_id": pair_clustered_rate_ci(pair_kn_ctrl_match_min_id, requested_pairs),
            "sh_worse_than_opt": pair_clustered_rate_ci(ctrl_pair_kn["sh_worse_than_opt"], requested_pairs),
        },
        "counterfactual_first_divergence": {
            "total_rotations": requested_pairs * 4,
            "identical_rotations": identical_rotations,
            "divergent_rotations": divergent_rotations,
            "explicit_pre_action_prefix_verified": first_div_prefix_verified,
            "first_div_action_pairs": dict(first_div_action_pairs),
            "buckets_pair_clustered": {k: pair_clustered_mean_ci(v, requested_pairs) for k, v in sorted(first_div_pair_sn.items())},
            "tie_singleton_category_transitions": [
                {"basic_cat": k[0], "bc_cat": k[1], **pair_clustered_mean_ci(v, requested_pairs)}
                for k, v in sorted(first_div_cat_tie_singletons.items(), key=lambda x: -sum(n for _, n in x[1].values()))[:15]
            ],
            "tie_all_category_transitions": [
                {"basic_cat": k[0], "bc_cat": k[1], **pair_clustered_mean_ci(v, requested_pairs)}
                for k, v in sorted(first_div_cat_all_ties.items(), key=lambda x: -sum(n for _, n in x[1].values()))[:15]
            ],
            "dora_pairs": {f"{k[0]}_{k[1]}": v for k, v in first_div_dora.items()},
        },
        "all_candidate_nonriichi_discards": {
            "overall_pair_clustered": summarize_kn_map(cand_pair_kn),
            "strict_patterns_broke_triplet_pair_keptIsoHT_shDrop": {str(k): v for k, v in strict_patterns.most_common()},
            "by_stage": summarize_stratum_map(stage_pair_kn),
            "by_shanten_before": summarize_stratum_map(sh_pair_kn),
            "by_melds": summarize_stratum_map(meld_pair_kn),
            "by_opp_riichi": summarize_stratum_map(opp_r_pair_kn),
            "by_phase": summarize_stratum_map(phase_pair_kn),
            "rotation_net_diff_by_error_count": {k: pair_clustered_mean_ci(v, requested_pairs) for k, v in sorted(rot_err_pair_sn.items())},
        },
        "shared_teacher_ceilings": {
            "vs_riichi_genbutsu_defense": vs_r_summary,
            "dora_red5_discard_rate": dora_summary,
            "riichi_hand_waits": riichi_hand_summary,
        },
        "descriptive_outcome_decomposition": outcome_summary,
        "elapsed_seconds": round(time.monotonic() - t0, 3),
    }

    atomic_write_json(out_path, report)

    if cases_path is not None:
        cases_doc = {
            "source_run": run_dir.name,
            "note": "Sanitized reviewable cases with authoritative provenance keys; master/shuffle seeds, hidden opponent hands, and wall order omitted.",
            "cases": curated_cases,
        }
        atomic_write_json(cases_path, cases_doc)

    strict_err_n = report["all_candidate_nonriichi_discards"]["overall_pair_clustered"]["strict_disp_worse"]["k"]
    disc_tot = report["all_candidate_nonriichi_discards"]["overall_pair_clustered"]["strict_disp_worse"]["n"]
    print(
        f"DIAG_DONE pairs={complete_pairs}/{requested_pairs} rounds={len(round_records)} "
        f"mean_pair_diff={pair_stats_formal['mean']} ci95=[{pair_stats_formal['ci95_lower']:.2f}, {pair_stats_formal['ci95_upper']:.2f}] "
        f"p={pair_stats_formal['p_two_sided']:.4f} div_rot={divergent_rotations}/{requested_pairs*4} "
        f"cand_strict_err={strict_err_n}/{disc_tot} elapsed={report['elapsed_seconds']}s"
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="M3-09 L1 BC vs Basic paired evaluation diagnostic & recomputation script.")
    parser.add_argument("--run-dir", default="", help="Path to --run-pairs evidence directory (read-only).")
    parser.add_argument("--output-json", default="", help="Destination path for diagnostic JSON report.")
    parser.add_argument("--cases-json", default="", help="Optional destination path for sanitized typical cases JSON.")
    parser.add_argument("--preregistration-json", default="", help="Path to preregistration JSON.")
    parser.add_argument("--preregistration-erratum-json", default="", help="Path to preregistration erratum JSON.")
    parser.add_argument("--verify-sha256", action="store_true", help="Verify every entry in sha256.txt and disk completeness.")
    parser.add_argument("--smoke-mode", action="store_true", help="Allow running without preregistration on smoke fixture only.")
    parser.add_argument("--heartbeat-seconds", type=float, default=30.0, help="Heartbeat interval in seconds.")
    parser.add_argument("--run-self-tests", action="store_true", help="Run directed unit self-tests for reconstruction and stats.")
    args = parser.parse_args()

    if args.run_self_tests:
        return run_self_tests()
    if not args.run_dir or not args.output_json:
        parser.error("--run-dir and --output-json are required unless --run-self-tests is specified.")
    return run_diagnostics(args)


if __name__ == "__main__":
    sys.exit(main())
