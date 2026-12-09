"""Resumable CPU PPO (L1, no-cheat) trainer with strict rollout/policy/checkpoint provenance.

Reuses M2-04 dataset contract validation (dataset_reader.py), M3-07 PPO trajectory/RNG/receipt
parity checks (verify_and_probe_ppo.py), and M2-05 network topology (export_preflight_onnx.py).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import random
import re
import shutil
import sys
import tempfile
import time
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional, Sequence, Tuple

import numpy as np
import onnxruntime as ort
import torch
import torch.nn.functional as F

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from dataset_reader import (
    DatasetValidationError,
    EXPECTED_CAPABILITY_VERSION,
    EXPECTED_FEATURE_VERSION,
    EXPECTED_LAYOUT_VERSION,
    EXPECTED_RULESET_VERSION,
    EXPECTED_RULESET_VERSION_NUMBER,
    EXPECTED_SCHEMA_VERSION,
    LoadedDataset,
    PpoTrajectoryReport,
    PpoTransition,
    load_and_verify_dataset,
)
from export_l1_ppo_onnx import (
    CENTERED_ORDINARY_LOGITS,
    L1PpoExportError,
    ORDINARY_LOGIT_MODES,
    PPO_CHECKPOINT_FORMAT_VERSION,
    RAW_ORDINARY_LOGITS,
    validate_ppo_checkpoint_payload,
)
from export_preflight_onnx import (
    INPUT_SPECS,
    MahjongV5Policy,
    batched_policy_forward,
    begin_ppo_updates,
    build_checkpoint_model,
    OUTPUT_SPECS,
    canonicalize_f32,
    decode_sample_tensor,
    sha256_bytes,
    sha256_file,
    verify_suit_isolation,
)
from hanchan_ppo import (
    HANCHAN_EXPORT_MODE,
    HANCHAN_OBJECTIVE,
    ROUND_OBJECTIVE,
    HanchanMatch,
    build_rank_trajectories,
    load_hanchan_matches,
)
from train_l1_bc import (
    CHECKPOINT_FORMAT_VERSION as BC_CHECKPOINT_FORMAT_VERSION,
    L1BcValidationError,
    _compare_probe_outputs_strict,
    _model_config_dict,
    get_peak_rss_mb,
    set_deterministic_cpu,
)
from verify_and_probe_ppo import (
    PpoProbeError,
    _compute_masked_log_probs_torch,
    _default_sidecar_path,
    _default_sidecar_sha_path,
    verify_dataset_model_parity,
)

DEFAULT_PPO_BASE_MODEL_ID = "mahjong-l1-ppo-dev-v1"
DEFAULT_SEED = 2026120731
HEARTBEAT_INTERVAL_SECONDS = 30.0
_HEX64_RE = re.compile(r"^[0-9a-fA-F]{64}$")


class L1PpoTrainingError(ValueError):
    """Raised when L1 PPO training, provenance, or resume validation fails."""

    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


def _heartbeat(
    stage: str,
    hb_state: Dict[str, float],
    interval: float,
    deadline: Optional[float],
    timeout_seconds: float,
) -> None:
    now = time.perf_counter()
    if deadline is not None and now > deadline:
        raise TimeoutError(f"train_l1_ppo exceeded --timeout-seconds={timeout_seconds}s at {stage}.")
    if interval > 0.0 and (now - hb_state["last_hb"] >= interval):
        hb_state["last_hb"] = now
        print(
            f"heartbeat stage={stage} elapsed_s={now - hb_state['t0']:.1f} peak_rss_mb={get_peak_rss_mb()}",
            file=sys.stderr,
            flush=True,
        )


def _check_exclusive_empty_dir(output_dir: Path) -> Path:
    resolved = output_dir.resolve()
    if resolved.exists():
        if not resolved.is_dir():
            raise L1PpoTrainingError("OUTPUT_NOT_DIR", f"Output path exists and is not a directory: {resolved}")
        if any(resolved.iterdir()):
            raise L1PpoTrainingError("OUTPUT_DIR_OCCUPIED", f"Refusing to overwrite non-empty output directory: {resolved}")
    return resolved


def _parse_u64_seed(raw: str) -> int:
    s = raw.strip()
    try:
        val = int(s, 16) if s.lower().startswith("0x") else int(s, 10)
    except ValueError as exc:
        raise L1PpoTrainingError("INVALID_SAMPLING_SEED", f"Invalid u64 seed {raw!r}") from exc
    if val < 0 or val >= (1 << 64):
        raise L1PpoTrainingError("INVALID_SAMPLING_SEED", f"Seed out of u64 range: {raw!r}")
    return val


def _expected_contract_dict() -> Dict[str, Any]:
    return {
        "schema_version": EXPECTED_SCHEMA_VERSION,
        "layout_version": EXPECTED_LAYOUT_VERSION,
        "feature_version": EXPECTED_FEATURE_VERSION,
        "capability_contract_version": EXPECTED_CAPABILITY_VERSION,
        "ruleset_version": EXPECTED_RULESET_VERSION,
        "ruleset_version_number": EXPECTED_RULESET_VERSION_NUMBER,
    }


def _load_and_verify_onnx_dir(onnx_dir: Path) -> Dict[str, Any]:
    resolved = onnx_dir.resolve()
    manifest_path = resolved / "model_manifest.v1.json"
    if not manifest_path.is_file():
        raise L1PpoTrainingError("ONNX_MANIFEST_MISSING", f"Missing model_manifest.v1.json in {resolved}")

    manifest_sha = sha256_file(manifest_path)
    manifest_doc = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest_doc.get("schema_version") != "ai-model-manifest-v1":
        raise L1PpoTrainingError("ONNX_MANIFEST_SCHEMA_MISMATCH", f"Unexpected manifest schema: {manifest_doc.get('schema_version')!r}")
    logit_mode = manifest_doc.get("ordinary_logit_mode", RAW_ORDINARY_LOGITS)
    if logit_mode not in ORDINARY_LOGIT_MODES:
        raise L1PpoTrainingError("INVALID_ORDINARY_LOGIT_MODE", f"Unsupported ONNX ordinary_logit_mode: {logit_mode!r}")

    contract = manifest_doc.get("contract")
    exp_contract = _expected_contract_dict()
    if not isinstance(contract, dict) or any(contract.get(k) != v for k, v in exp_contract.items()):
        raise L1PpoTrainingError("ONNX_CONTRACT_MISMATCH", f"ONNX manifest contract mismatch: {contract!r}")

    art = manifest_doc.get("onnx_artifact")
    if not isinstance(art, dict) or not isinstance(art.get("file"), str) or Path(art["file"]).name != art["file"]:
        raise L1PpoTrainingError("ONNX_MANIFEST_INVALID", "Invalid onnx_artifact entry in model_manifest.v1.json")
    onnx_path = resolved / art["file"]
    if not onnx_path.is_file():
        raise L1PpoTrainingError("ONNX_FILE_MISSING", f"Missing ONNX file: {onnx_path}")
    actual_onnx_sha = sha256_file(onnx_path)
    if str(art.get("sha256") or "").lower() != actual_onnx_sha.lower():
        raise L1PpoTrainingError(
            "ONNX_SHA_MISMATCH",
            f"ONNX manifest sha256={art.get('sha256')!r} != actual={actual_onnx_sha!r}",
        )

    src_ckpt = manifest_doc.get("source_checkpoint")
    if not isinstance(src_ckpt, dict) or not _HEX64_RE.match(str(src_ckpt.get("sha256") or "")):
        raise L1PpoTrainingError("ONNX_SOURCE_CHECKPOINT_MISSING", f"ONNX manifest {manifest_path} lacks source_checkpoint.sha256")

    return {
        "onnx_dir": resolved,
        "manifest_path": manifest_path,
        "manifest_sha256": manifest_sha,
        "manifest_doc": manifest_doc,
        "model_id": str(manifest_doc["model_id"]),
        "ordinary_logit_mode": logit_mode,
        "onnx_path": onnx_path,
        "onnx_sha256": actual_onnx_sha,
        "source_checkpoint_sha256": str(src_ckpt["sha256"]).lower(),
    }


def _build_contract_fixed_probe(samples_path: Path) -> Tuple[Dict[str, np.ndarray], List[str], str]:
    samples_doc = json.loads(samples_path.read_text(encoding="utf-8"))
    probe_lists: Dict[str, List[np.ndarray]] = {name: [] for name, _ in INPUT_SPECS}
    probe_ids: List[str] = []
    for sample in samples_doc["samples"]:
        probe_ids.append(str(sample["sample_id"]))
        for name, _ in INPUT_SPECS:
            probe_lists[name].append(decode_sample_tensor(sample["expected_tensors"][name]))

    probe = {name: np.stack(arrs, axis=0).astype(np.float32, copy=False) for name, arrs in probe_lists.items()}
    hasher = hashlib.sha256()
    for name, _ in INPUT_SPECS:
        hasher.update(name.encode("utf-8"))
        hasher.update(probe[name].tobytes(order="C"))
    return probe, probe_ids, hasher.hexdigest()


def _run_probe_forward(model: MahjongV5Policy, probe: Dict[str, np.ndarray]) -> Dict[str, np.ndarray]:
    was_training = model.training
    model.eval()
    with torch.no_grad():
        inputs = tuple(torch.from_numpy(probe[name]) for name, _ in INPUT_SPECS)
        ord_out, cheat_out, val_out = model(*inputs)
    if was_training:
        model.train()
    return {
        "ordinary_logits": canonicalize_f32(ord_out.numpy()),
        "cheat_logits": canonicalize_f32(cheat_out.numpy()),
        "value": canonicalize_f32(val_out.numpy()),
    }


def _clone_params(model: torch.nn.Module) -> List[torch.Tensor]:
    return [p.detach().clone() for p in model.parameters()]


def _param_l2_delta(params_a: Sequence[torch.Tensor], model_b: torch.nn.Module) -> float:
    sq = 0.0
    for pa, pb in zip(params_a, model_b.parameters()):
        diff = (pb.detach() - pa).double()
        sq += float(torch.sum(diff * diff).item())
    return math.sqrt(sq)


def _build_ppo_gae_batch(
    ds: LoadedDataset,
    report: PpoTrajectoryReport,
    *,
    allowed_splits: Iterable[str],
    gamma: float,
    gae_lambda: float,
    hanchan_matches: Optional[List[HanchanMatch]] = None,
) -> Dict[str, Any]:
    split_set = set(allowed_splits)
    shard_map = {s.shard_id: s for s in ds.shards}
    selected = [t for t in report.transitions if shard_map[t.shard_id].split in split_set]
    if not selected:
        raise L1PpoTrainingError(
            "EMPTY_PPO_TRAIN_SPLIT",
            f"No valid PPO transitions found in splits={sorted(split_set)!r}",
        )

    by_traj: Dict[Tuple[str, int], List[PpoTransition]] = {}
    settlements = {}
    excluded_match_seats = 0
    if hanchan_matches is None:
        for tr in selected:
            by_traj.setdefault((tr.episode_id, tr.seat), []).append(tr)
    else:
        by_traj, settlements, excluded_match_seats = build_rank_trajectories(
            ds, selected, [match for match in hanchan_matches if match.split in split_set],
        )
        if not by_traj:
            raise L1PpoTrainingError(
                "NO_COMPLETE_HANCHAN_TRAJECTORIES",
                f"No uninterrupted match-seat trajectories in splits={sorted(split_set)!r}; "
                f"excluded {excluded_match_seats} match-seats.",
            )

    ordered: List[Tuple[PpoTransition, float, float]] = []
    terminal_rewards: List[float] = []
    terminal_scores: List[float] = []
    for key in sorted(by_traj.keys()):
        traj = sorted(by_traj[key], key=lambda x: x.step_index)
        gae = 0.0
        traj_items: List[Tuple[PpoTransition, float, float]] = []
        for tr in reversed(traj):
            next_non_terminal = 0.0 if tr.done else 1.0
            delta = tr.reward + gamma * tr.bootstrap_value * next_non_terminal - tr.value_estimate
            if tr.done or tr.truncated:
                gae = delta
            else:
                gae = delta + gamma * gae_lambda * gae
            ret = gae + tr.value_estimate
            traj_items.append((tr, gae, ret))
            if tr.done:
                terminal_rewards.append(float(tr.reward))
                if hanchan_matches is None:
                    sh = shard_map[tr.shard_id]
                    terminal_scores.append(float(sh.records[tr.row_index]["seat_final_score"]))
                else:
                    terminal_scores.append(float(settlements[key][1]))
        ordered.extend(reversed(traj_items))

    n = len(ordered)
    tensors: Dict[str, np.ndarray] = {
        name: np.zeros((n,) + shape, dtype=np.float32) for name, shape in INPUT_SPECS
    }
    actions = np.zeros((n,), dtype=np.int64)
    old_lps = np.zeros((n,), dtype=np.float32)
    old_vals = np.zeros((n,), dtype=np.float32)
    advantages = np.zeros((n,), dtype=np.float32)
    returns = np.zeros((n,), dtype=np.float32)

    for idx, (tr, adv, ret) in enumerate(ordered):
        sh = shard_map[tr.shard_id]
        for name, shape in INPUT_SPECS:
            tensors[name][idx] = np.frombuffer(sh.arrays[name].row_slice_bytes(tr.row_index), dtype=np.dtype("<f4")).reshape(shape)
        actions[idx] = tr.selected_index
        old_lps[idx] = tr.behavior_log_prob
        old_vals[idx] = tr.value_estimate
        advantages[idx] = adv
        returns[idx] = ret

    adv_raw_mean = float(np.mean(advantages))
    adv_raw_std = float(np.std(advantages))
    if n > 1 and adv_raw_std > 1e-8:
        adv_norm = (advantages - adv_raw_mean) / (adv_raw_std + 1e-8)
    else:
        adv_norm = advantages.copy()

    var_y = float(np.var(returns))
    explained_var_before = (1.0 - float(np.var(returns - old_vals)) / var_y) if var_y > 1e-8 else 0.0

    return {
        "n": n,
        "splits": sorted(split_set),
        "trajectories": len(by_traj),
        "terminal_trajectories": len(terminal_rewards),
        "matches_trained": len({match_id for match_id, _ in settlements}),
        "excluded_match_seats": excluded_match_seats,
        "mean_final_rank": float(np.mean([rank for rank, _ in settlements.values()])) if settlements else None,
        "mean_terminal_reward": float(np.mean(terminal_rewards)) if terminal_rewards else None,
        "mean_terminal_score": float(np.mean(terminal_scores)) if terminal_scores else None,
        "advantage_raw_mean": adv_raw_mean,
        "advantage_raw_std": adv_raw_std,
        "return_mean": float(np.mean(returns)),
        "return_std": float(np.std(returns)),
        "explained_variance_before": explained_var_before,
        "inputs": {k: torch.from_numpy(v) for k, v in tensors.items()},
        "actions": torch.from_numpy(actions),
        "old_log_probs": torch.from_numpy(old_lps),
        "old_values": torch.from_numpy(old_vals),
        "advantages": torch.from_numpy(adv_norm.astype(np.float32)),
        "returns": torch.from_numpy(returns),
    }


def _publish_staged_artifacts(
    *,
    output_dir: Path,
    ckpt_name: str,
    ckpt_payload: Dict[str, Any],
    summary_name: str,
    summary_builder: Any,
    deadline: Optional[float],
    timeout_seconds: float,
) -> Tuple[Path, str, bytes]:
    target_dir = _check_exclusive_empty_dir(output_dir)
    preexisting_empty = target_dir.exists()
    target_dir.parent.mkdir(parents=True, exist_ok=True)
    if deadline is not None and time.perf_counter() > deadline:
        raise TimeoutError(f"train_l1_ppo exceeded --timeout-seconds={timeout_seconds}s before staging.")

    staging_dir = Path(tempfile.mkdtemp(dir=str(target_dir.parent), prefix=f".{target_dir.name}.staging-"))
    try:
        staged_ckpt = staging_dir / ckpt_name
        tmp_ckpt = staged_ckpt.with_name(f".{ckpt_name}.tmp-{os.getpid()}")
        torch.save(ckpt_payload, tmp_ckpt)
        os.replace(tmp_ckpt, staged_ckpt)
        ckpt_sha = sha256_file(staged_ckpt)
        ckpt_size = staged_ckpt.stat().st_size

        final_ckpt_path = target_dir / ckpt_name
        summary = summary_builder(final_ckpt_path, ckpt_sha, ckpt_size)
        summary_bytes = (json.dumps(summary, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
        (staging_dir / summary_name).write_bytes(summary_bytes)

        sha_lines = [
            f"{ckpt_sha}  {ckpt_name}",
            f"{sha256_bytes(summary_bytes)}  {summary_name}",
        ]
        (staging_dir / "sha256.txt").write_bytes(("\n".join(sha_lines) + "\n").encode("utf-8"))

        if deadline is not None and time.perf_counter() > deadline:
            raise TimeoutError(f"train_l1_ppo exceeded --timeout-seconds={timeout_seconds}s before publish.")

        _check_exclusive_empty_dir(target_dir)
        if preexisting_empty and target_dir.exists():
            target_dir.rmdir()
        os.replace(staging_dir, target_dir)
        return final_ckpt_path, ckpt_sha, summary_bytes
    finally:
        if staging_dir.exists():
            shutil.rmtree(staging_dir, ignore_errors=True)


def run_ppo_round_step(args: argparse.Namespace) -> int:
    t0 = time.perf_counter()
    deadline: Optional[float] = (t0 + float(args.timeout_seconds)) if float(args.timeout_seconds) > 0.0 else None
    hb_state: Dict[str, float] = {"t0": t0, "last_hb": t0}
    hb_sec = float(args.heartbeat_seconds)

    if (args.init_bc_checkpoint is None) == (args.resume_checkpoint is None):
        raise L1PpoTrainingError(
            "INVALID_CLI_ARGS",
            "Specify exactly one of --init-bc-checkpoint (round 1) or --resume-checkpoint (round >= 2).",
        )
    if args.init_bc_checkpoint is not None and args.init_onnx_dir is None:
        raise L1PpoTrainingError("MISSING_INIT_ONNX_DIR", "--init-bc-checkpoint requires --init-onnx-dir.")
    if args.resume_checkpoint is not None and args.init_onnx_dir is not None:
        raise L1PpoTrainingError("INVALID_CLI_ARGS", "--init-onnx-dir cannot be combined with --resume-checkpoint.")

    out_dir = _check_exclusive_empty_dir(args.output_dir)
    samples_path = args.samples_path.resolve()
    probe, probe_ids, probe_input_sha = _build_contract_fixed_probe(samples_path)

    _heartbeat("init:load_checkpoint", hb_state, hb_sec, deadline, args.timeout_seconds)
    sampling_onnx = _load_and_verify_onnx_dir(args.sampling_onnx_dir)
    logit_mode = sampling_onnx["ordinary_logit_mode"]

    exp_contract = _expected_contract_dict()
    resumed_objective = None

    if args.init_bc_checkpoint is not None:
        bc_ckpt_path = args.init_bc_checkpoint.resolve()
        if not bc_ckpt_path.is_file():
            raise L1PpoTrainingError("CHECKPOINT_MISSING", f"BC checkpoint not found: {bc_ckpt_path}")
        bc_ckpt_sha = sha256_file(bc_ckpt_path)
        if args.expected_bc_checkpoint_sha256 and bc_ckpt_sha.lower() != args.expected_bc_checkpoint_sha256.lower():
            raise L1PpoTrainingError(
                "CHECKPOINT_SHA256_MISMATCH",
                f"BC checkpoint sha256={bc_ckpt_sha} != expected={args.expected_bc_checkpoint_sha256}",
            )
        bc_ckpt = torch.load(bc_ckpt_path, map_location="cpu", weights_only=False)
        if not isinstance(bc_ckpt, dict) or bc_ckpt.get("checkpoint_format_version") != BC_CHECKPOINT_FORMAT_VERSION:
            raise L1PpoTrainingError(
                "CHECKPOINT_FORMAT_MISMATCH",
                f"Expected BC checkpoint format {BC_CHECKPOINT_FORMAT_VERSION!r}, got {bc_ckpt.get('checkpoint_format_version') if isinstance(bc_ckpt, dict) else type(bc_ckpt).__name__!r}",
            )
        if bc_ckpt.get("contract") != exp_contract:
            raise L1PpoTrainingError("CHECKPOINT_CONTRACT_MISMATCH", f"BC checkpoint contract mismatch: {bc_ckpt.get('contract')!r}")
        try:
            model = build_checkpoint_model(bc_ckpt.get("model_config"))
        except ValueError as exc:
            raise L1PpoTrainingError("CHECKPOINT_MODEL_CONFIG_MISMATCH", str(exc)) from exc

        init_onnx = _load_and_verify_onnx_dir(args.init_onnx_dir)
        if init_onnx["source_checkpoint_sha256"] != bc_ckpt_sha.lower():
            raise L1PpoTrainingError(
                "BC_ONNX_CHECKPOINT_MISMATCH",
                f"Initial ONNX manifest source_checkpoint.sha256={init_onnx['source_checkpoint_sha256']} != BC checkpoint={bc_ckpt_sha}",
            )
        if init_onnx["model_id"] != str(bc_ckpt.get("model_id")):
            raise L1PpoTrainingError(
                "MODEL_ID_MISMATCH",
                f"Initial ONNX model_id={init_onnx['model_id']!r} != BC checkpoint model_id={bc_ckpt.get('model_id')!r}",
            )
        if (
            sampling_onnx["model_id"] != init_onnx["model_id"]
            or sampling_onnx["onnx_sha256"] != init_onnx["onnx_sha256"]
            or sampling_onnx["manifest_sha256"] != init_onnx["manifest_sha256"]
        ):
            raise L1PpoTrainingError(
                "SAMPLING_POLICY_MISMATCH",
                f"Round 1 sampling ONNX ({sampling_onnx['model_id']}, {sampling_onnx['onnx_sha256']}) "
                f"does not match initial BC ONNX ({init_onnx['model_id']}, {init_onnx['onnx_sha256']}).",
            )

        base_model_id = args.ppo_model_id.strip()
        if not base_model_id or base_model_id == str(bc_ckpt["model_id"]):
            raise L1PpoTrainingError(
                "PPO_MODEL_ID_COLLISION",
                f"--ppo-model-id must be non-empty and distinct from BC model_id {bc_ckpt['model_id']!r}.",
            )

        ppo_round = 1
        prev_global_update_step = 0
        prev_total_episodes = 0
        prev_total_transitions = 0
        prev_total_trunc_traj = 0
        prev_total_trunc_steps = 0
        prior_lineage: List[Dict[str, Any]] = []
        bc_source = {
            "bc_checkpoint_path": str(bc_ckpt_path),
            "bc_checkpoint_sha256": bc_ckpt_sha,
            "bc_model_id": str(bc_ckpt["model_id"]),
            "bc_global_step": int(bc_ckpt["progress"]["global_step"]),
            "bc_dataset_manifest_sha256": str(bc_ckpt["dataset_identity"]["dataset_manifest_sha256"]),
            "bc_onnx_dir": str(init_onnx["onnx_dir"]),
            "bc_onnx_model_id": init_onnx["model_id"],
            "bc_onnx_sha256": init_onnx["onnx_sha256"],
            "bc_onnx_manifest_sha256": init_onnx["manifest_sha256"],
        }
        resumed_from_info: Optional[Dict[str, Any]] = None

        set_deterministic_cpu(args.seed, args.num_threads)
        model.load_state_dict(bc_ckpt["model_state_dict"], strict=True)
        verify_suit_isolation(model)
        bc_params = _clone_params(model)
        round_start_params = _clone_params(model)

        optimizer = torch.optim.AdamW(
            model.parameters(),
            lr=args.lr,
            eps=1e-5,
            weight_decay=args.weight_decay,
        )
        base_seed = int(args.seed)
        round_seed = int(args.seed)
        probe_restore_max_diff = None
    else:
        resume_path = args.resume_checkpoint.resolve()
        if not resume_path.is_file():
            raise L1PpoTrainingError("CHECKPOINT_MISSING", f"Resume PPO checkpoint not found: {resume_path}")
        resume_sha = sha256_file(resume_path)
        ppo_ckpt = torch.load(resume_path, map_location="cpu", weights_only=False)
        validate_ppo_checkpoint_payload(
            ppo_ckpt,
            expected_model_id=None,
            expected_checkpoint_sha256=None,
            actual_checkpoint_sha256=resume_sha,
        )
        resumed_objective = ppo_ckpt.get("training_objective", ROUND_OBJECTIVE)
        # The payload validation already checked architecture metadata and tensor state.
        model = build_checkpoint_model(ppo_ckpt["model_config"])

        base_model_id = str(ppo_ckpt["base_model_id"])
        if args.ppo_model_id != DEFAULT_PPO_BASE_MODEL_ID and args.ppo_model_id != base_model_id:
            raise L1PpoTrainingError(
                "MODEL_ID_MISMATCH",
                f"--ppo-model-id={args.ppo_model_id!r} != resume checkpoint base_model_id={base_model_id!r}",
            )

        # Sampling ONNX for round r MUST be the ONNX exported from round r-1 checkpoint!
        if sampling_onnx["model_id"] != str(ppo_ckpt["model_id"]):
            raise L1PpoTrainingError(
                "SAMPLING_POLICY_MISMATCH",
                f"Sampling ONNX model_id={sampling_onnx['model_id']!r} != resume checkpoint model_id={ppo_ckpt['model_id']!r}.",
            )
        if sampling_onnx["source_checkpoint_sha256"] != resume_sha.lower():
            raise L1PpoTrainingError(
                "SAMPLING_ONNX_CHECKPOINT_MISMATCH",
                f"Sampling ONNX source_checkpoint.sha256={sampling_onnx['source_checkpoint_sha256']} != resume checkpoint sha256={resume_sha}.",
            )
        checkpoint_logit_mode = ppo_ckpt.get("ordinary_logit_mode", RAW_ORDINARY_LOGITS)
        if checkpoint_logit_mode == CENTERED_ORDINARY_LOGITS and logit_mode != checkpoint_logit_mode:
            raise L1PpoTrainingError(
                "SAMPLING_ORDINARY_LOGIT_MODE_MISMATCH",
                f"Centered checkpoint cannot resume from sampling ONNX with ordinary_logit_mode={logit_mode!r}.",
            )

        bc_source = dict(ppo_ckpt["bc_source"])
        onnx_bc_src = sampling_onnx["manifest_doc"].get("bc_source")
        if isinstance(onnx_bc_src, dict) and onnx_bc_src.get("bc_checkpoint_sha256") != bc_source["bc_checkpoint_sha256"]:
            raise L1PpoTrainingError("BC_SOURCE_MISMATCH", "Sampling ONNX bc_source disagrees with PPO checkpoint bc_source.")

        ppo_round = int(ppo_ckpt["ppo_round"]) + 1
        prog = ppo_ckpt["progress"]
        prev_global_update_step = int(prog["global_update_step"])
        prev_total_episodes = int(prog["total_episodes_seen"])
        prev_total_transitions = int(prog["total_ppo_transitions_seen"])
        prev_total_trunc_traj = int(prog["total_truncated_trajectories"])
        prev_total_trunc_steps = int(prog["total_truncated_or_excluded_steps"])
        prior_lineage = list(ppo_ckpt["rollout_lineage"])

        opt_cfg = ppo_ckpt["optimizer_config"]
        torch.set_num_threads(args.num_threads)
        torch.use_deterministic_algorithms(True)
        model.load_state_dict(ppo_ckpt["model_state_dict"], strict=True)
        verify_suit_isolation(model)
        round_start_params = _clone_params(model)
        bc_params = None

        optimizer = torch.optim.AdamW(
            model.parameters(),
            lr=float(opt_cfg["lr"]),
            eps=float(opt_cfg["eps"]),
            weight_decay=float(opt_cfg["weight_decay"]),
        )
        try:
            optimizer.load_state_dict(ppo_ckpt["optimizer_state_dict"])
        except Exception as exc:
            raise L1PpoTrainingError("OPTIMIZER_STATE_INVALID", f"Failed to load AdamW optimizer_state_dict: {exc}") from exc

        expected_active_params = [
            p
            for p_name, p in model.named_parameters()
            if p.requires_grad and not p_name.startswith(("cheat_q_proj.", "cheat_k_proj.", "cheat_pair_bias."))
        ]
        if len(optimizer.state) != len(expected_active_params) or any(p not in optimizer.state for p in expected_active_params):
            raise L1PpoTrainingError(
                "OPTIMIZER_STATE_INCOMPLETE",
                f"Loaded AdamW state covers {len(optimizer.state)}/{len(expected_active_params)} expected L1 parameters.",
            )

        rng_state = ppo_ckpt["rng_state"]
        try:
            torch.set_rng_state(rng_state["torch"])
            np.random.set_state(rng_state["numpy_legacy"])
            random.setstate(rng_state["python"])
        except Exception as exc:
            raise L1PpoTrainingError("CHECKPOINT_RNG_INVALID", f"Failed to restore RNG state: {exc}") from exc
        base_seed = int(rng_state["base_seed"])
        round_seed = int(rng_state["round_seed"]) + 1

        saved_probe = ppo_ckpt["fixed_probe"]
        # Verify the saved probe in the checkpoint's original score representation.
        model.center_ordinary_logits = checkpoint_logit_mode == CENTERED_ORDINARY_LOGITS
        if not isinstance(saved_probe, dict) or saved_probe.get("input_sha256") != probe_input_sha or saved_probe.get("sample_ids") != probe_ids:
            raise L1PpoTrainingError("PROBE_INPUT_MISMATCH", "Fixed probe inputs changed between save and resume.")
        pre_resume_probe = _run_probe_forward(model, probe)
        probe_restore_max_diff = _compare_probe_outputs_strict(pre_resume_probe, saved_probe.get("outputs"))
        if probe_restore_max_diff != 0.0:
            raise L1PpoTrainingError(
                "RESUME_STATE_DRIFT",
                f"Loaded PPO checkpoint outputs drifted on fixed probe before update: max_diff={probe_restore_max_diff}",
            )

        resumed_from_info = {
            "checkpoint_path": str(resume_path),
            "checkpoint_sha256": resume_sha,
            "ppo_round": int(ppo_ckpt["ppo_round"]),
            "model_id": str(ppo_ckpt["model_id"]),
            "global_update_step": prev_global_update_step,
        }

    # Use the behavior graph's score representation for parity checks and training.
    model.center_ordinary_logits = logit_mode == CENTERED_ORDINARY_LOGITS

    # Verify rollout dataset + sidecar + parity against sampling_onnx
    _heartbeat("verify:load_dataset", hb_state, hb_sec, deadline, args.timeout_seconds)
    dataset_dir = args.ppo_dataset.resolve()
    ds = load_and_verify_dataset(dataset_dir)
    ds_manifest_sha = sha256_file(dataset_dir / "dataset_manifest.json")
    resolved_sidecar = args.ppo_sidecar.resolve() if args.ppo_sidecar is not None else _default_sidecar_path(dataset_dir)
    sidecar_bytes = resolved_sidecar.read_bytes() if resolved_sidecar.is_file() else None
    sidecar_sha = sha256_bytes(sidecar_bytes) if sidecar_bytes is not None else ""
    is_hanchan = ds.manifest.get("export_mode") == HANCHAN_EXPORT_MODE
    training_objective = HANCHAN_OBJECTIVE if is_hanchan else ROUND_OBJECTIVE
    if resumed_objective is not None and resumed_objective != training_objective:
        raise L1PpoTrainingError(
            "TRAINING_OBJECTIVE_MISMATCH",
            f"Resume checkpoint objective {resumed_objective!r} differs from dataset objective {training_objective!r}.",
        )
    gamma = args.gamma if args.gamma is not None else (1.0 if is_hanchan else 0.99)
    gae_lambda = args.gae_lambda if args.gae_lambda is not None else (1.0 if is_hanchan else 0.95)
    if not (0.0 <= gamma <= 1.0 and 0.0 <= gae_lambda <= 1.0):
        raise L1PpoTrainingError("INVALID_HYPERPARAM", "Gamma and GAE lambda must be within [0, 1].")

    for prev in prior_lineage:
        if prev["dataset_manifest_sha256"] == ds_manifest_sha or (sidecar_sha and prev["sidecar_sha256"] == sidecar_sha):
            raise L1PpoTrainingError(
                "STALE_OR_DUPLICATE_ROLLOUT",
                f"Rollout dataset {dataset_dir} (manifest={ds_manifest_sha}) was already consumed in round {prev['ppo_round']}.",
            )

    sidecar_doc = json.loads(sidecar_bytes) if sidecar_bytes is not None else {}
    if not is_hanchan and isinstance(sidecar_doc, dict) and "hanchan_matches" in sidecar_doc:
        raise L1PpoTrainingError("ROLLOUT_MODE_MISMATCH", "Half-match settlements require the half-match dataset export mode.")
    mb = sidecar_doc.get("model_binding", {}) if isinstance(sidecar_doc, dict) else {}
    observed_sample_seed_hex = str(mb.get("master_ppo_sample_seed_hex") or "")
    if args.expected_sampling_seed is not None:
        exp_seed = _parse_u64_seed(args.expected_sampling_seed)
        exp_seed_hex = f"0x{exp_seed:016X}"
        if observed_sample_seed_hex.upper() != exp_seed_hex.upper():
            raise L1PpoTrainingError(
                "SAMPLING_SEED_MISMATCH",
                f"Expected sampling seed {exp_seed_hex}, sidecar recorded {observed_sample_seed_hex!r}.",
            )

    sess_opts = ort.SessionOptions()
    sess_opts.intra_op_num_threads = 1
    sess_opts.inter_op_num_threads = 1
    ort_sess = ort.InferenceSession(str(sampling_onnx["onnx_path"]), sess_options=sess_opts, providers=["CPUExecutionProvider"])

    # verify_dataset_model_parity uses sampling_model in eval mode against recorded behavior_log_prob / value_estimate.
    model_config = _model_config_dict(model)
    sampling_model = build_checkpoint_model(model_config, center_ordinary_logits=model.center_ordinary_logits)
    sampling_model.load_state_dict(model.state_dict(), strict=True)
    sampling_model.eval()
    report, parity_summary = verify_dataset_model_parity(
        ds,
        sampling_model,
        ort_sess,
        expected_model_id=sampling_onnx["model_id"],
        expected_onnx_sha256=sampling_onnx["onnx_sha256"],
        expected_onnx_manifest_sha256=sampling_onnx["manifest_sha256"],
        sidecar_path=resolved_sidecar,
        require_terminal=not args.allow_no_terminal,
        min_truncated_trajectories=args.min_truncated_trajectories,
        hb_state=hb_state,
        hb_interval=hb_sec,
        deadline=deadline,
        timeout_seconds=args.timeout_seconds,
    )

    if not observed_sample_seed_hex:
        raise L1PpoTrainingError("MISSING_SAMPLING_SEED", "Verified sidecar lacks master_ppo_sample_seed_hex.")

    if sha256_file(resolved_sidecar) != sidecar_sha:
        raise L1PpoTrainingError("PPO_SIDECAR_CHANGED", "The PPO sidecar changed during verification.")
    hanchan_matches = load_hanchan_matches(ds, sidecar_doc) if is_hanchan else None

    all_group_ids = sorted({str(rec["group_id"]) for sh in ds.shards for rec in sh.records})
    rollout_group_ids_sha = sha256_bytes(("\n".join(all_group_ids) + "\n").encode("utf-8"))

    # Build GAE batch for requested splits (default: train)
    _heartbeat("train:build_gae_batch", hb_state, hb_sec, deadline, args.timeout_seconds)
    allowed_splits = [s.strip() for s in args.splits.split(",") if s.strip()]
    if not allowed_splits or any(s not in ("train", "val", "test") for s in allowed_splits):
        raise L1PpoTrainingError("INVALID_SPLITS", f"Invalid --splits={args.splits!r}")

    batch = _build_ppo_gae_batch(
        ds,
        report,
        allowed_splits=allowed_splits,
        gamma=gamma,
        gae_lambda=gae_lambda,
        hanchan_matches=hanchan_matches,
    )

    inp = batch["inputs"]
    actions = batch["actions"]
    old_lps = batch["old_log_probs"]
    old_vals = batch["old_values"]
    adv = batch["advantages"]
    rets = batch["returns"]
    model_inputs = tuple(inp[name] for name, _ in INPUT_SPECS)
    mask = inp["legal_action_mask"]

    # Step-0 pre-update ratio & value check
    model.eval()
    with torch.no_grad():
        ord0, val0 = batched_policy_forward(model, model_inputs)
        if not (bool(torch.all(torch.isfinite(ord0)).item()) and bool(torch.all(torch.isfinite(val0)).item())):
            raise L1PpoTrainingError("NON_FINITE_MODEL_OUTPUT", "Pre-update forward yielded non-finite outputs.")
        lp_vec0 = _compute_masked_log_probs_torch(ord0, mask)
        new_lp0 = lp_vec0.gather(1, actions.unsqueeze(1)).squeeze(1)
        ratio0 = torch.exp(new_lp0 - old_lps)
        step0_ratio_mean = float(ratio0.mean().item())
        step0_ratio_max_dev = float(torch.max(torch.abs(ratio0 - 1.0)).item())
        step0_val_max_dev = float(torch.max(torch.abs(val0.squeeze(-1) - old_vals)).item())
    if not (math.isfinite(step0_ratio_max_dev) and math.isfinite(step0_val_max_dev)):
        raise L1PpoTrainingError("NON_FINITE_STEP0_METRIC", "Step-0 ratio/value metric is non-finite.")
    if step0_ratio_max_dev > 1e-4:
        raise L1PpoTrainingError("STEP0_RATIO_MISMATCH", f"Pre-update ratio deviated from 1.0 by {step0_ratio_max_dev}")
    if step0_val_max_dev > 1e-4:
        raise L1PpoTrainingError("STEP0_VALUE_MISMATCH", f"Pre-update value deviated from recorded by {step0_val_max_dev}")

    # PPO minibatch updates
    n_samples = int(batch["n"])
    eff_mb = min(args.minibatch_size, n_samples)
    global_update_step = prev_global_update_step
    epoch_logs: List[Dict[str, Any]] = []
    begin_ppo_updates(model)
    train_t0 = time.perf_counter()

    for epoch_idx in range(1, args.ppo_epochs + 1):
        _heartbeat(f"train:epoch_{epoch_idx}", hb_state, hb_sec, deadline, args.timeout_seconds)
        perm = torch.randperm(n_samples)
        ep_pol_losses: List[float] = []
        ep_val_losses: List[float] = []
        ep_entropies: List[float] = []
        ep_tot_losses: List[float] = []
        ep_kls: List[float] = []
        ep_clip_fracs: List[float] = []
        ep_grad_norms: List[float] = []
        ep_ratio_mins: List[float] = []
        ep_ratio_maxs: List[float] = []
        ep_ratio_means: List[float] = []

        for mb_start in range(0, n_samples, eff_mb):
            mb_idx = perm[mb_start : mb_start + eff_mb]
            mb_inputs = tuple(t[mb_idx] for t in model_inputs)
            mb_mask = mask[mb_idx]
            mb_actions = actions[mb_idx]
            mb_old_lps = old_lps[mb_idx]
            mb_adv = adv[mb_idx]
            mb_rets = rets[mb_idx]

            optimizer.zero_grad(set_to_none=True)
            ord_logits, _, values = model(*mb_inputs)
            if not (bool(torch.all(torch.isfinite(ord_logits)).item()) and bool(torch.all(torch.isfinite(values)).item())):
                raise L1PpoTrainingError("NON_FINITE_MODEL_OUTPUT", f"Round {ppo_round} epoch {epoch_idx} emitted non-finite output.")

            lp_vec = _compute_masked_log_probs_torch(ord_logits, mb_mask)
            probs = torch.where(mb_mask == 1.0, torch.exp(lp_vec), torch.zeros_like(lp_vec))
            entropy = -(probs * torch.where(mb_mask == 1.0, lp_vec, torch.zeros_like(lp_vec))).sum(dim=-1).mean()

            new_lp = lp_vec.gather(1, mb_actions.unsqueeze(1)).squeeze(1)
            log_ratio = new_lp - mb_old_lps
            ratio = torch.exp(log_ratio)

            surr1 = ratio * mb_adv
            surr2 = torch.clamp(ratio, 1.0 - args.clip_eps, 1.0 + args.clip_eps) * mb_adv
            policy_loss = -torch.min(surr1, surr2).mean()
            value_loss = 0.5 * F.mse_loss(values.squeeze(-1), mb_rets)
            loss = policy_loss + args.vf_coef * value_loss - args.ent_coef * entropy
            if args.logit_reg_coef > 0.0:
                valid_cnt = mb_mask.sum().clamp(min=1.0)
                excess_logits = F.relu(ord_logits.abs() - args.logit_reg_threshold)
                logit_reg_loss = (excess_logits * mb_mask).sum() / valid_cnt
                loss = loss + args.logit_reg_coef * logit_reg_loss

            if not torch.isfinite(loss):
                raise L1PpoTrainingError("NON_FINITE_PPO_LOSS", f"Round {ppo_round} epoch {epoch_idx} loss={loss.item()}")

            loss.backward()
            for p_name, param in model.named_parameters():
                if param.grad is not None and not torch.all(torch.isfinite(param.grad)):
                    raise L1PpoTrainingError("NON_FINITE_PPO_GRAD", f"Non-finite grad in {p_name}")

            grad_norm = float(torch.nn.utils.clip_grad_norm_(model.parameters(), args.max_grad_norm).item())
            if not math.isfinite(grad_norm):
                raise L1PpoTrainingError("NON_FINITE_GRAD_NORM", f"grad_norm={grad_norm}")

            optimizer.step()
            global_update_step += 1

            with torch.no_grad():
                approx_kl = float(((ratio - 1.0) - log_ratio).mean().item())
                clip_frac = float(((torch.abs(ratio - 1.0) > args.clip_eps).float().mean()).item())
                ep_pol_losses.append(float(policy_loss.item()))
                ep_val_losses.append(float(value_loss.item()))
                ep_entropies.append(float(entropy.item()))
                ep_tot_losses.append(float(loss.item()))
                ep_kls.append(approx_kl)
                ep_clip_fracs.append(clip_frac)
                ep_grad_norms.append(grad_norm)
                ep_ratio_mins.append(float(ratio.min().item()))
                ep_ratio_maxs.append(float(ratio.max().item()))
                ep_ratio_means.append(float(ratio.mean().item()))

        epoch_logs.append(
            {
                "epoch": epoch_idx,
                "minibatches": len(ep_pol_losses),
                "policy_loss": float(np.mean(ep_pol_losses)),
                "value_loss": float(np.mean(ep_val_losses)),
                "entropy": float(np.mean(ep_entropies)),
                "total_loss": float(np.mean(ep_tot_losses)),
                "approx_kl": float(np.mean(ep_kls)),
                "clip_fraction": float(np.mean(ep_clip_fracs)),
                "grad_norm_mean": float(np.mean(ep_grad_norms)),
                "ratio_min": float(np.min(ep_ratio_mins)),
                "ratio_mean": float(np.mean(ep_ratio_means)),
                "ratio_max": float(np.max(ep_ratio_maxs)),
            }
        )

    t_train = time.perf_counter() - train_t0
    param_l2_delta = _param_l2_delta(round_start_params, model)
    if not math.isfinite(param_l2_delta) or param_l2_delta <= 0.0:
        raise L1PpoTrainingError("NO_PARAM_UPDATE", f"Invalid param_l2_delta={param_l2_delta}")
    param_l2_delta_from_bc = _param_l2_delta(bc_params, model) if bc_params is not None else None

    model.eval()
    with torch.no_grad():
        _, val_after = batched_policy_forward(model, model_inputs)
        ret_np = rets.numpy()
        val_after_np = val_after.squeeze(-1).numpy()
        var_y = float(np.var(ret_np))
        explained_var_after = (1.0 - float(np.var(ret_np - val_after_np)) / var_y) if var_y > 1e-8 else 0.0

    post_probe = _run_probe_forward(model, probe)
    round_model_id = f"{base_model_id}-r{ppo_round:04d}"
    ckpt_name = f"checkpoint_ppo_r{ppo_round:04d}.pt"

    round_rollout_entry = {
        "ppo_round": ppo_round,
        "behavior_model_id": sampling_onnx["model_id"],
        "behavior_onnx_sha256": sampling_onnx["onnx_sha256"],
        "behavior_onnx_manifest_sha256": sampling_onnx["manifest_sha256"],
        "dataset_dir": str(dataset_dir),
        "dataset_manifest_sha256": ds_manifest_sha,
        "sidecar_path": str(resolved_sidecar),
        "sidecar_sha256": sidecar_sha,
        "master_ppo_sample_seed_hex": observed_sample_seed_hex,
        "rollout_group_ids_sha256": rollout_group_ids_sha,
        "episodes": int(parity_summary["total_episodes"]),
        "total_samples": int(parity_summary["total_samples"]),
        "valid_transitions_all_splits": int(parity_summary["valid_transitions"]),
        "valid_transitions_trained": n_samples,
        "training_objective": training_objective,
        "matches_sampled": len(hanchan_matches) if hanchan_matches is not None else 0,
        "trained_splits": allowed_splits,
        "terminal_trajectories_all_splits": int(parity_summary["terminal_trajectories"]),
        "truncated_trajectories": int(parity_summary["truncated_trajectories"]),
        "truncated_or_excluded_steps": int(parity_summary["truncated_or_excluded_steps"]),
        "truncation_reasons": parity_summary["truncation_reasons"],
    }
    rollout_lineage = prior_lineage + [round_rollout_entry]

    total_episodes_seen = prev_total_episodes + int(parity_summary["total_episodes"])
    total_transitions_seen = prev_total_transitions + n_samples
    total_trunc_traj = prev_total_trunc_traj + int(parity_summary["truncated_trajectories"])
    total_trunc_steps = prev_total_trunc_steps + int(parity_summary["truncated_or_excluded_steps"])

    ckpt_payload = {
        "checkpoint_format_version": PPO_CHECKPOINT_FORMAT_VERSION,
        "training_objective": training_objective,
        "ordinary_logit_mode": logit_mode,
        "base_model_id": base_model_id,
        "model_id": round_model_id,
        "ppo_round": ppo_round,
        "model_state_dict": model.state_dict(),
        "optimizer_state_dict": optimizer.state_dict(),
        "optimizer_config": {
            "type": "AdamW",
            "lr": float(args.lr) if args.resume_checkpoint is None else float(optimizer.param_groups[0]["lr"]),
            "eps": 1e-5,
            "weight_decay": float(args.weight_decay) if args.resume_checkpoint is None else float(optimizer.param_groups[0]["weight_decay"]),
            "ppo_epochs": int(args.ppo_epochs),
            "minibatch_size": int(args.minibatch_size),
            "clip_eps": float(args.clip_eps),
            "vf_coef": float(args.vf_coef),
            "ent_coef": float(args.ent_coef),
            "gamma": float(gamma),
            "gae_lambda": float(gae_lambda),
            "max_grad_norm": float(args.max_grad_norm),
            "logit_reg_coef": float(args.logit_reg_coef),
            "logit_reg_threshold": float(args.logit_reg_threshold),
        },
        "model_config": model_config,
        "progress": {
            "ppo_round": ppo_round,
            "global_update_step": global_update_step,
            "total_episodes_seen": total_episodes_seen,
            "total_ppo_transitions_seen": total_transitions_seen,
            "total_truncated_trajectories": total_trunc_traj,
            "total_truncated_or_excluded_steps": total_trunc_steps,
        },
        "rng_state": {
            "base_seed": base_seed,
            "round_seed": round_seed,
            "torch": torch.get_rng_state(),
            "numpy_legacy": np.random.get_state(),
            "python": random.getstate(),
        },
        "contract": exp_contract,
        "bc_source": bc_source,
        "rollout_lineage": rollout_lineage,
        "toolchain_versions": {
            "python": sys.version.split()[0],
            "torch": torch.__version__,
            "onnxruntime": ort.__version__,
            "numpy": np.__version__,
        },
        "fixed_probe": {
            "sample_ids": probe_ids,
            "input_sha256": probe_input_sha,
            "outputs": post_probe,
        },
    }

    t_total = time.perf_counter() - t0
    peak_rss_mb = get_peak_rss_mb()

    def _build_summary(final_ckpt_path: Path, ckpt_sha: str, ckpt_size: int) -> Dict[str, Any]:
        return {
            "mode": "ppo_init_from_bc" if args.init_bc_checkpoint is not None else "ppo_resume",
            "status": "PASS",
            "training_objective": training_objective,
            "base_model_id": base_model_id,
            "model_id": round_model_id,
            "ppo_round": ppo_round,
            "resumed_from": resumed_from_info,
            "ordinary_logit_mode": logit_mode,
            "bc_source": bc_source,
            "rollout_verification": parity_summary,
            "rollout_binding": round_rollout_entry,
            "training_stats": {
                "splits_trained": allowed_splits,
                "trajectories_trained": batch["trajectories"],
                "terminal_trajectories_trained": batch["terminal_trajectories"],
                "transitions_trained": n_samples,
                "matches_trained": batch["matches_trained"],
                "excluded_match_seats": batch["excluded_match_seats"],
                "mean_final_rank": batch["mean_final_rank"],
                "mean_terminal_reward": batch["mean_terminal_reward"],
                "mean_terminal_score": batch["mean_terminal_score"],
                "advantage_raw_mean": batch["advantage_raw_mean"],
                "advantage_raw_std": batch["advantage_raw_std"],
                "return_mean": batch["return_mean"],
                "return_std": batch["return_std"],
                "explained_variance_before": batch["explained_variance_before"],
                "explained_variance_after": explained_var_after,
                "step0_pre_update_ratio_mean": step0_ratio_mean,
                "step0_pre_update_ratio_max_abs_dev_from_1": step0_ratio_max_dev,
                "step0_pre_update_value_max_abs_dev": step0_val_max_dev,
                "probe_restore_max_abs_diff": probe_restore_max_diff,
                "param_l2_delta_from_round_start": param_l2_delta,
                "param_l2_delta_from_bc": param_l2_delta_from_bc,
                "global_update_step": global_update_step,
                "epochs": epoch_logs,
            },
            "timing_and_memory": {
                "train_seconds": round(t_train, 4),
                "total_seconds": round(t_total, 4),
                "peak_rss_mb": peak_rss_mb,
            },
            "fixed_probe": {
                "sample_ids": probe_ids,
                "input_sha256": probe_input_sha,
                "output_sha256": {
                    k: sha256_bytes(v.tobytes(order="C")) for k, v in post_probe.items()
                },
            },
            "checkpoint": {
                "file": ckpt_name,
                "path": str(final_ckpt_path),
                "sha256": ckpt_sha,
                "size_bytes": ckpt_size,
            },
        }

    final_ckpt_path, ckpt_sha, _ = _publish_staged_artifacts(
        output_dir=out_dir,
        ckpt_name=ckpt_name,
        ckpt_payload=ckpt_payload,
        summary_name="ppo_round_summary.json",
        summary_builder=_build_summary,
        deadline=deadline,
        timeout_seconds=args.timeout_seconds,
    )

    last_ep = epoch_logs[-1]
    print(
        f"L1_PPO_ROUND_PASS round={ppo_round} model_id={round_model_id} "
        f"transitions={n_samples}/{parity_summary['valid_transitions']} "
        f"truncated={parity_summary['truncated_trajectories']} "
        f"policy_loss={last_ep['policy_loss']:.5f} value_loss={last_ep['value_loss']:.5f} "
        f"entropy={last_ep['entropy']:.5f} kl={last_ep['approx_kl']:.6f} "
        f"param_delta={param_l2_delta:.6f} ckpt={final_ckpt_path} sha256={ckpt_sha}"
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Resumable CPU L1 no-cheat PPO training step.")
    parser.add_argument("--init-bc-checkpoint", type=Path, default=None)
    parser.add_argument("--init-onnx-dir", type=Path, default=None)
    parser.add_argument("--expected-bc-checkpoint-sha256", type=str, default=None)
    parser.add_argument("--resume-checkpoint", type=Path, default=None)
    parser.add_argument("--sampling-onnx-dir", type=Path, required=True)
    parser.add_argument("--ppo-dataset", type=Path, required=True)
    parser.add_argument("--ppo-sidecar", type=Path, default=None)
    parser.add_argument("--expected-sampling-seed", type=str, default=None)
    parser.add_argument("--ppo-model-id", type=str, default=DEFAULT_PPO_BASE_MODEL_ID)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--samples-path", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--splits", type=str, default="train")
    parser.add_argument("--allow-no-terminal", action="store_true")
    parser.add_argument("--min-truncated-trajectories", type=int, default=0)
    parser.add_argument("--ppo-epochs", type=int, default=4)
    parser.add_argument("--minibatch-size", type=int, default=256)
    parser.add_argument("--lr", type=float, default=2e-5)
    parser.add_argument("--weight-decay", type=float, default=0.05)
    parser.add_argument("--clip-eps", type=float, default=0.2)
    parser.add_argument("--vf-coef", type=float, default=0.5)
    parser.add_argument("--ent-coef", type=float, default=0.01)
    parser.add_argument("--gamma", type=float, help="Discount (half-match default 1.0, single-hand default 0.99).")
    parser.add_argument("--gae-lambda", type=float, help="GAE lambda (half-match default 1.0, single-hand default 0.95).")
    parser.add_argument("--max-grad-norm", type=float, default=0.5)
    parser.add_argument("--logit-reg-coef", type=float, default=2e-3)
    parser.add_argument("--logit-reg-threshold", type=float, default=20.0)
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED)
    parser.add_argument("--num-threads", type=int, default=1)
    parser.add_argument("--timeout-seconds", type=float, default=600.0)
    parser.add_argument("--heartbeat-seconds", type=float, default=HEARTBEAT_INTERVAL_SECONDS)
    args = parser.parse_args()

    try:
        if args.timeout_seconds < 0.0 or not math.isfinite(args.timeout_seconds):
            raise L1PpoTrainingError("INVALID_TIMEOUT", "--timeout-seconds must be finite and >= 0.")
        if args.heartbeat_seconds <= 0.0 or not math.isfinite(args.heartbeat_seconds):
            raise L1PpoTrainingError("INVALID_HEARTBEAT", "--heartbeat-seconds must be finite and > 0.")
        if args.ppo_epochs < 1 or args.minibatch_size < 1:
            raise L1PpoTrainingError("INVALID_HYPERPARAM", "--ppo-epochs and --minibatch-size must be >= 1.")
        return run_ppo_round_step(args)
    except (
        DatasetValidationError,
        PpoProbeError,
        L1BcValidationError,
        L1PpoExportError,
        L1PpoTrainingError,
        TimeoutError,
    ) as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
