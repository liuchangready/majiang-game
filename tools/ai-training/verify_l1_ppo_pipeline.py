"""Verification suite for resumable L1 no-cheat PPO pipeline.

Covers:
  1. Incompatible checkpoint rejections (BC-as-PPO, contract/model_config/model_id mismatch, corrupt probe)
  2. Wrong-policy, wrong-hash, stale rollout, wrong-seed, tampered log-prob/value, masked action,
     missing sidecar digest, and corrupt shard rejections
  3. .NET ORT negative rejections on exported PPO ONNX
  4. Real .NET truncated rollout (--ppo-truncation-mode mixed) ingestion & truncation verification
  5. Shuffle seed isolation check against formal eval (2026120601) and BC 1M train (20261204)
  6. Exact state/optimizer/RNG/fixed-probe/ONNX comparison between continuous vs interrupted-resumed runs
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import math
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import zipfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

import numpy as np
import torch

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from export_l1_ppo_onnx import export_ppo_checkpoint_to_onnx, validate_ppo_checkpoint_payload
from npy_io import encode_npy_bytes, parse_npy_bytes
import run_l1_ppo_loop as ppo_loop

_MASK64 = (1 << 64) - 1
_DEFAULT_SAMPLES_PATH = SCRIPT_DIR.parent.parent / "tests" / "ai-tensor-contract-v1" / "samples.v1.json"


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _splitmix64(z: int) -> int:
    z &= _MASK64
    z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & _MASK64
    z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & _MASK64
    return (z ^ (z >> 31)) & _MASK64


def _derive_shuffle_seed(effective_seed: int) -> int:
    return _splitmix64((effective_seed ^ 0x517CC1B727220A95) & _MASK64)


def _derive_pair_seed(master_seed: int, pair_index: int) -> int:
    return _splitmix64((master_seed + ((pair_index * 0x9E3779B97F4A7C15) & _MASK64)) & _MASK64)


def _derive_rotation_seed(pair_seed: int, rotation_index: int) -> int:
    return _splitmix64((pair_seed + (((rotation_index + 1) * 0xBF58476D1CE4E5B9) & _MASK64)) & _MASK64)


def check_seed_isolation(
    run_dir: Path,
    *,
    target_rounds: int,
    expected_rounds_per_iter: Optional[int] = None,
) -> Dict[str, Any]:
    resolved_run_dir = Path(os.path.abspath(str(run_dir)))
    if ppo_loop._is_reparse_point(resolved_run_dir):
        raise AssertionError(f"Refusing reparse/junction run_dir: {resolved_run_dir}")
    state_path = resolved_run_dir / "loop_state.json"
    if not state_path.is_file():
        raise AssertionError(f"Missing loop_state.json for seed isolation check: {state_path}")
    state = json.loads(state_path.read_text(encoding="utf-8"))
    cfg = state["config"]
    init_info = ppo_loop._verify_initial_bc_and_onnx(cfg)
    ppo_loop._verify_sealed_rounds(resolved_run_dir, state, init_info)

    sealed = state["sealed_rounds"]
    if len(sealed) < target_rounds:
        raise AssertionError(f"Expected >= {target_rounds} sealed rounds in {resolved_run_dir}, found {len(sealed)}")
    cfg_rounds_per_iter = int(cfg["rounds_per_iter"])
    if cfg_rounds_per_iter <= 0:
        raise AssertionError(f"Invalid config rounds_per_iter={cfg_rounds_per_iter}")
    if expected_rounds_per_iter is not None and cfg_rounds_per_iter != int(expected_rounds_per_iter):
        raise AssertionError(
            f"Run config rounds_per_iter={cfg_rounds_per_iter} != expected {expected_rounds_per_iter}"
        )

    ppo_shuffle_seeds: set[int] = set()
    per_round_episodes: Dict[int, int] = {}
    observed_group_ids: List[str] = []

    for r_idx in range(1, target_rounds + 1):
        entry = sealed[r_idx - 1]
        rollout_dir = Path(entry["rollout_dir"])
        ds_manifest = json.loads((rollout_dir / "dataset_manifest.json").read_text(encoding="utf-8"))
        sidecar = json.loads((rollout_dir / "ppo_sidecar.json").read_text(encoding="utf-8"))

        manifest_ep_count = int(ds_manifest["counts"]["total_episodes"])
        group_assignments = ds_manifest["split_spec"]["group_assignments"]
        episodes = sidecar.get("episodes", [])
        if (
            manifest_ep_count <= 0
            or manifest_ep_count != cfg_rounds_per_iter
            or (expected_rounds_per_iter is not None and manifest_ep_count != int(expected_rounds_per_iter))
            or len(episodes) != manifest_ep_count
            or len(group_assignments) != manifest_ep_count
        ):
            raise AssertionError(
                f"Round {r_idx} episode count mismatch: actual={manifest_ep_count}, config_rounds_per_iter={cfg_rounds_per_iter}, "
                f"expected={expected_rounds_per_iter}, sidecar_episodes={len(episodes)}, group_assignments={len(group_assignments)}"
            )

        rollout_seed = int(entry["rollout_seed"])
        round_seen_groups: set[str] = set()
        for ep in episodes:
            gid = str(ep["group_id"])
            base_seed_int = int(str(ep["base_seed_hex"]), 16)
            ordinal = int(ep["round_sample_ordinal"])
            expected_base = (rollout_seed + ((ordinal * 0x9E3779B97F4A7C15) & _MASK64)) & _MASK64
            if base_seed_int != expected_base:
                raise AssertionError(
                    f"Round {r_idx} episode {ep['episode_id']} base_seed_hex={ep['base_seed_hex']} != expected 0x{expected_base:016X}"
                )
            if gid != f"base-0x{base_seed_int:016X}" or gid not in group_assignments or gid in round_seen_groups:
                raise AssertionError(f"Round {r_idx} invalid or duplicate episode group_id={gid!r}")
            round_seen_groups.add(gid)
            observed_group_ids.append(gid)
            ppo_shuffle_seeds.add(_derive_shuffle_seed(base_seed_int))
        per_round_episodes[r_idx] = manifest_ep_count

    expected_total_episodes = sum(per_round_episodes.values())
    if expected_total_episodes != target_rounds * cfg_rounds_per_iter or len(ppo_shuffle_seeds) != expected_total_episodes:
        raise AssertionError(
            f"Episode/seed denominator mismatch: unique={len(ppo_shuffle_seeds)}, actual={expected_total_episodes}, "
            f"expected={target_rounds * cfg_rounds_per_iter}"
        )

    eval_shuffle_seeds = set()
    for pair_idx in range(1, 126):
        ps = _derive_pair_seed(2026120601, pair_idx)
        for rot in range(4):
            eval_shuffle_seeds.add(_derive_shuffle_seed(_derive_rotation_seed(ps, rot)))

    bc_train_shuffle_seeds = set()
    for ep_idx in range(1, 14001):
        round_base = (20261204 + ((ep_idx * 0x9E3779B97F4A7C15) & _MASK64)) & _MASK64
        bc_train_shuffle_seeds.add(_derive_shuffle_seed(round_base))

    overlap_eval = len(ppo_shuffle_seeds & eval_shuffle_seeds)
    overlap_bc = len(ppo_shuffle_seeds & bc_train_shuffle_seeds)
    if overlap_eval != 0 or overlap_bc != 0:
        raise AssertionError(f"Seed overlap detected: eval={overlap_eval}, bc={overlap_bc}")
    return {
        "source": "verified_rollout_sidecar_and_manifest",
        "ppo_episode_count": expected_total_episodes,
        "ppo_shuffle_seed_count": len(ppo_shuffle_seeds),
        "per_round_episode_counts": per_round_episodes,
        "observed_group_ids_sha256": _sha256_bytes(("\n".join(observed_group_ids) + "\n").encode("utf-8")),
        "formal_eval_shuffle_seed_count": len(eval_shuffle_seeds),
        "bc_1m_shuffle_seed_count": len(bc_train_shuffle_seeds),
        "overlap_with_formal_eval": overlap_eval,
        "overlap_with_bc_1m": overlap_bc,
    }


def _check_finite_array_diff(name: str, a: np.ndarray, b: np.ndarray) -> float:
    if a.shape != b.shape or a.dtype != b.dtype:
        raise AssertionError(f"{name} shape/dtype mismatch: {a.shape}/{a.dtype} vs {b.shape}/{b.dtype}")
    if not (bool(np.all(np.isfinite(a))) and bool(np.all(np.isfinite(b)))):
        raise AssertionError(f"{name} contains non-finite values")
    diff = float(np.max(np.abs(a.astype(np.float64) - b.astype(np.float64))))
    if not math.isfinite(diff):
        raise AssertionError(f"{name} diff is non-finite")
    return diff


def _verify_external_interruption_receipt(
    res_dir: Path,
    state_doc: Dict[str, Any],
    stage_txt: str,
    *,
    r_idx: int,
    stage_label: str,
) -> tuple[bool, str]:
    attempt_id = str(state_doc.get("attempt_id") or "")
    if not attempt_id or "/" in attempt_id or "\\" in attempt_id or ".." in attempt_id:
        return False, "invalid_attempt_id"

    receipts_dir = res_dir / "external_interruption_receipts"
    if ppo_loop._is_reparse_point(receipts_dir) or not receipts_dir.is_dir():
        return False, "missing_external_interruption_receipts_dir"
    receipt_path = receipts_dir / f"attempt_{attempt_id}.json"
    if ppo_loop._is_reparse_point(receipt_path) or not receipt_path.is_file():
        return False, f"missing_receipt_for_attempt_{attempt_id}"

    try:
        receipt = json.loads(receipt_path.read_text(encoding="utf-8"))
    except Exception:
        return False, "corrupt_interruption_receipt_json"
    if not isinstance(receipt, dict) or receipt.get("schema_version") != "l1_ppo_external_interruption_receipt_v1":
        return False, "invalid_receipt_schema"

    expected_run = os.path.normcase(os.path.abspath(str(res_dir)))
    rec_run = os.path.normcase(os.path.abspath(str(receipt.get("run_dir") or "")))
    if rec_run != expected_run:
        return False, "receipt_run_dir_mismatch"
    if receipt.get("target_round") != r_idx or receipt.get("stage_name") != stage_label:
        return False, "receipt_round_or_stage_mismatch"
    if receipt.get("attempt_id") != attempt_id:
        return False, "receipt_attempt_id_mismatch"
    if receipt.get("coordinator_pid") != state_doc.get("coordinator_pid") or receipt.get("child_pid") != state_doc.get("child_pid"):
        return False, "receipt_pid_mismatch"
    if receipt.get("started_utc") != state_doc.get("started_utc"):
        return False, "receipt_started_utc_mismatch"
    if receipt.get("kill_exit_code") != 0:
        return False, "receipt_kill_exit_nonzero"
    native_exit = receipt.get("coordinator_native_exit_code")
    if type(native_exit) is not int or native_exit == 0:
        return False, "receipt_native_exit_zero_or_invalid"

    try:
        started_dt = dt.datetime.fromisoformat(str(state_doc["started_utc"]))
        killed_dt = dt.datetime.fromisoformat(str(receipt.get("killed_utc") or ""))
    except ValueError:
        return False, "receipt_invalid_timestamp"
    if killed_dt < started_dt:
        return False, "receipt_killed_before_started"

    # Must have real runtime output lines in stage log (not header-only) and no clean STAGE_TERMINAL trailer
    non_header_lines = [
        ln
        for ln in stage_txt.splitlines()
        if ln.strip()
        and not ln.startswith(("COMMAND:", "CWD:", "ATTEMPT_ID:", "COORDINATOR_PID:", "STAGE_TERMINAL:"))
    ]
    if not non_header_lines:
        return False, "stage_log_header_only"

    coord_rel = str(receipt.get("coordinator_log_relpath") or "").replace("\\", "/")
    coord_rel_p = Path(coord_rel)
    if not coord_rel or coord_rel_p.is_absolute() or ".." in coord_rel_p.parts:
        return False, "receipt_unsafe_coordinator_log_path"
    try:
        ppo_loop._assert_no_reparse_subpath(res_dir, coord_rel_p.parts, code="SEALED_OWNERSHIP_MISMATCH")
    except ppo_loop.PpoLoopError:
        return False, "receipt_reparse_coordinator_log"
    coord_log_path = res_dir / coord_rel_p
    if not coord_log_path.is_file():
        return False, "receipt_missing_coordinator_log"
    actual_coord_sha = _sha256_file(coord_log_path).lower()
    expected_coord_sha = str(receipt.get("coordinator_log_sha256") or "").lower()
    if actual_coord_sha != expected_coord_sha:
        return False, "receipt_coordinator_log_sha_mismatch"

    coord_txt = coord_log_path.read_text(encoding="utf-8", errors="replace")
    child_pid = state_doc["child_pid"]
    expected_hb = f"heartbeat stage={stage_label} pid={child_pid}"
    if expected_hb not in coord_txt:
        return False, "coordinator_log_missing_live_stage_heartbeat"

    return True, "verified_external_interruption_receipt"


def _classify_stage_attempt(
    *,
    res_dir: Path,
    state_path: Path,
    stage_txt: str,
    stage_label: str,
    stage_done: bool,
    r_idx: int,
) -> tuple[str, str]:
    non_header_lines = [
        ln
        for ln in stage_txt.splitlines()
        if ln.strip()
        and not ln.startswith(("COMMAND:", "CWD:", "ATTEMPT_ID:", "COORDINATOR_PID:", "STAGE_TERMINAL:"))
    ]
    if ppo_loop._is_reparse_point(state_path):
        raise AssertionError(f"Refusing reparse stage state file: {state_path}")
    if not state_path.is_file():
        if "STAGE_TERMINAL: status=launch_failed" in stage_txt:
            return "launch_failed", "log_launch_failed_without_state_json"
        if "STAGE_TERMINAL: status=timed_out" in stage_txt or "TimeoutError" in stage_txt:
            return "timed_out", "log_timed_out_without_state_json"
        if "STAGE_TERMINAL: status=aborted" in stage_txt:
            return "aborted", "log_aborted_without_state_json"
        if "STAGE_TERMINAL: status=exited_nonzero" in stage_txt or ("ERROR:" in stage_txt and not stage_done):
            return "failed_stage_retry", "log_nonzero_error_without_state_json"
        if not non_header_lines:
            return "unstarted_command_only", "header_only_without_state_json"
        return "missing_stage_state", "missing_state_json_unproven"

    try:
        st = json.loads(state_path.read_text(encoding="utf-8"))
    except Exception:
        return "corrupt_stage_state", "corrupt_state_json"
    if not isinstance(st, dict) or st.get("stage_name") != stage_label:
        raise AssertionError(f"Stage state {state_path} mismatch for {stage_label}: {st!r}")
    ib = st.get("input_binding")
    if isinstance(ib, dict) and "run_dir" in ib:
        if os.path.normcase(os.path.abspath(str(ib["run_dir"]))) != os.path.normcase(os.path.abspath(str(res_dir))):
            raise AssertionError(f"Stage state {state_path} bound to different run_dir: {ib['run_dir']!r} != {res_dir}")
        if ib.get("round") != r_idx:
            raise AssertionError(f"Stage state {state_path} bound to round={ib.get('round')!r} != {r_idx}")

    st_status = st.get("status")
    exit_code = st.get("exit_code")
    child_pid = st.get("child_pid")
    started_utc = st.get("started_utc")
    finished_utc = st.get("finished_utc")

    if st_status == "launch_failed" or "STAGE_TERMINAL: status=launch_failed" in stage_txt:
        return "launch_failed", f"persisted_launch_failed(native_exit={exit_code})"
    if st_status == "timed_out" or "STAGE_TERMINAL: status=timed_out" in stage_txt or ("TimeoutError" in stage_txt and st_status != "exited_nonzero"):
        return "timed_out", f"stage_timed_out(native_exit={exit_code})"
    if st_status == "aborted" or "STAGE_TERMINAL: status=aborted" in stage_txt:
        return "aborted", f"stage_aborted(native_exit={exit_code})"
    if (
        st_status == "exited_nonzero"
        or "STAGE_TERMINAL: status=exited_nonzero" in stage_txt
        or (st_status not in ("running", "spawning", "exited_zero", None) and exit_code is not None and exit_code != 0)
        or (st_status == "exited_zero" and exit_code is not None and exit_code != 0)
        or ("ERROR:" in stage_txt and not stage_done)
    ):
        return "failed_stage_retry", f"nonzero_exit_code={exit_code}"
    if st_status == "spawning" or type(child_pid) is not int or child_pid <= 0 or not isinstance(started_utc, str) or not started_utc:
        return "unstarted_command_only", "never_started_spawning_only"
    if st_status == "exited_zero" or exit_code == 0 or stage_done:
        return "interrupted_between_stages", "previous_stage_exited_zero"
    if st_status == "running" and exit_code is None and finished_utc is None and "STAGE_TERMINAL:" not in stage_txt:
        if not non_header_lines:
            return "unstarted_command_only", "header_only_log"
        ok_receipt, receipt_detail = _verify_external_interruption_receipt(
            res_dir,
            st,
            stage_txt,
            r_idx=r_idx,
            stage_label=stage_label,
        )
        if ok_receipt:
            return "interrupted_mid_stage", receipt_detail
        return "unknown_missing_terminal", receipt_detail
    return "unknown", f"unrecognized_state_status={st_status!r}"


def _verify_interruption_recovery_record(
    res_dir: Path,
    res_state: Dict[str, Any],
    rec: Any,
    *,
    target_round: int,
) -> Dict[str, Any]:
    if not isinstance(rec, dict) or rec.get("status") != "RECOVERED_AFTER_INTERRUPTION":
        raise AssertionError(f"Invalid interruption recovery record status: {rec!r}")
    r_idx = rec.get("target_round_restarted")
    if type(r_idx) is not int or not (1 <= r_idx <= target_round):
        raise AssertionError(f"Invalid target_round_restarted={r_idx!r} in recovery record")
    if rec.get("resumed_from_sealed_round") != r_idx - 1:
        raise AssertionError(
            f"Recovery record resumed_from_sealed_round={rec.get('resumed_from_sealed_round')!r} != {r_idx - 1}"
        )
    rec_ts = rec.get("recovered_utc")
    if not isinstance(rec_ts, str) or not rec_ts.strip():
        raise AssertionError(f"Recovery record missing recovered_utc timestamp: {rec!r}")
    try:
        dt.datetime.fromisoformat(rec_ts)
    except ValueError as exc:
        raise AssertionError(f"Invalid recovered_utc timestamp {rec_ts!r}") from exc

    attempts_root = Path(os.path.abspath(str(res_dir / "interrupted_attempts")))
    if ppo_loop._is_reparse_point(attempts_root):
        raise AssertionError(f"Refusing reparse/junction interrupted_attempts dir: {attempts_root}")
    raw_q = rec.get("quarantined_partial_dir")
    if not isinstance(raw_q, str) or not raw_q.strip():
        raise AssertionError("Recovery record missing quarantined_partial_dir")
    q_dir = Path(os.path.abspath(raw_q))
    if ppo_loop._is_reparse_point(q_dir) or not q_dir.is_dir():
        raise AssertionError(f"Quarantined directory missing or reparse point: {q_dir}")
    if os.path.normcase(str(q_dir.parent)) != os.path.normcase(str(attempts_root)):
        raise AssertionError(f"Quarantined dir {q_dir} is not directly under {attempts_root}")
    if not q_dir.name.startswith(f"round_{r_idx:04d}_"):
        raise AssertionError(f"Quarantined dir name {q_dir.name!r} does not bind round_{r_idx:04d}")

    q_round = q_dir / f"round_{r_idx:04d}"
    q_logs = q_round / "logs"
    rollout_log = q_logs / "01-rollout.log"
    if (
        ppo_loop._is_reparse_point(q_round)
        or not q_round.is_dir()
        or ppo_loop._is_reparse_point(q_logs)
        or not q_logs.is_dir()
        or ppo_loop._is_reparse_point(rollout_log)
        or not rollout_log.is_file()
    ):
        raise AssertionError(f"Quarantined attempt {q_dir} lacks genuine round_{r_idx:04d}/logs/01-rollout.log stage evidence")

    cfg = res_state["config"]
    expected_rollout_seed = int(cfg["base_seed"]) + (r_idx - 1) * int(cfg["seed_stride"])
    expected_sample_seed = int(cfg["base_sample_seed"]) + (r_idx - 1) * int(cfg["seed_stride"])
    expected_live_rollout_dir = os.path.abspath(str(res_dir / f"round_{r_idx:04d}" / "rollout-dataset"))
    expected_live_train_dir = os.path.abspath(str(res_dir / f"round_{r_idx:04d}" / "train"))
    expected_live_onnx_dir = os.path.abspath(str(res_dir / f"round_{r_idx:04d}" / "exported-onnx"))

    rollout_txt = rollout_log.read_text(encoding="utf-8", errors="replace")
    rollout_cmd_line = next((ln for ln in rollout_txt.splitlines() if ln.startswith("COMMAND:")), "")
    if (
        "--export-dataset" not in rollout_cmd_line
        or os.path.normcase(expected_live_rollout_dir) not in os.path.normcase(rollout_cmd_line)
        or f"--seed {expected_rollout_seed}" not in rollout_cmd_line
        or f"--ppo-sample-seed {expected_sample_seed}" not in rollout_cmd_line
        or f"--rounds {int(cfg['rounds_per_iter'])}" not in rollout_cmd_line
    ):
        raise AssertionError(
            f"Quarantined 01-rollout.log does not bind run_dir/round_{r_idx:04d}/seeds: {rollout_cmd_line!r}"
        )

    rollout_done = ("dataset_export_done" in rollout_txt) and (q_round / "rollout-dataset" / "dataset_manifest.json").is_file()
    train_log = q_logs / "02-train-ppo.log"
    export_log = q_logs / "03-export-onnx.log"

    train_started = train_log.is_file()
    train_done = False
    train_txt = ""
    if train_started:
        if ppo_loop._is_reparse_point(train_log):
            raise AssertionError(f"Refusing reparse point {train_log}")
        train_txt = train_log.read_text(encoding="utf-8", errors="replace")
        train_cmd_line = next((ln for ln in train_txt.splitlines() if ln.startswith("COMMAND:")), "")
        if (
            os.path.normcase(expected_live_train_dir) not in os.path.normcase(train_cmd_line)
            or os.path.normcase(expected_live_rollout_dir) not in os.path.normcase(train_cmd_line)
        ):
            raise AssertionError(f"Quarantined 02-train-ppo.log does not bind round_{r_idx:04d}: {train_cmd_line!r}")
        train_done = ("L1_PPO_ROUND_PASS" in train_txt) and (q_round / "train" / "ppo_round_summary.json").is_file()

    export_started = export_log.is_file()
    export_done = False
    export_txt = ""
    if export_started:
        if ppo_loop._is_reparse_point(export_log):
            raise AssertionError(f"Refusing reparse point {export_log}")
        export_txt = export_log.read_text(encoding="utf-8", errors="replace")
        export_cmd_line = next((ln for ln in export_txt.splitlines() if ln.startswith("COMMAND:")), "")
        if os.path.normcase(expected_live_onnx_dir) not in os.path.normcase(export_cmd_line):
            raise AssertionError(f"Quarantined 03-export-onnx.log does not bind round_{r_idx:04d}: {export_cmd_line!r}")
        export_done = ("L1_PPO_ONNX_EXPORT_PASS" in export_txt) and (q_round / "exported-onnx" / "model_manifest.v1.json").is_file()

    if train_started and not rollout_done:
        raise AssertionError(f"Contradictory quarantined logs in {q_dir}: train started without completed rollout")
    if export_started and not train_done:
        raise AssertionError(f"Contradictory quarantined logs in {q_dir}: export started without completed train")
    if rollout_done and train_done and export_done:
        raise AssertionError(f"Quarantined directory {q_dir} completed all 3 stages cleanly and is not an interrupted/failed attempt")

    if export_started:
        stage = f"round_{r_idx}:export_onnx"
        st_p = q_logs / "03-export-onnx.state.json"
        kind, reason = _classify_stage_attempt(
            res_dir=res_dir,
            state_path=st_p,
            stage_txt=export_txt,
            stage_label=stage,
            stage_done=export_done,
            r_idx=r_idx,
        )
    elif train_started:
        stage = f"round_{r_idx}:train_ppo"
        st_p = q_logs / "02-train-ppo.state.json"
        kind, reason = _classify_stage_attempt(
            res_dir=res_dir,
            state_path=st_p,
            stage_txt=train_txt,
            stage_label=stage,
            stage_done=train_done,
            r_idx=r_idx,
        )
    else:
        stage = f"round_{r_idx}:rollout"
        st_p = q_logs / "01-rollout.state.json"
        kind, reason = _classify_stage_attempt(
            res_dir=res_dir,
            state_path=st_p,
            stage_txt=rollout_txt,
            stage_label=stage,
            stage_done=rollout_done,
            r_idx=r_idx,
        )

    native_exit_code = None
    if st_p.is_file() and not ppo_loop._is_reparse_point(st_p):
        try:
            native_exit_code = json.loads(st_p.read_text(encoding="utf-8")).get("exit_code")
        except Exception:
            native_exit_code = None

    return {
        "target_round": r_idx,
        "quarantined_dir": str(q_dir),
        "stage": stage,
        "kind": kind,
        "classification_reason": reason,
        "native_exit_code": native_exit_code,
    }


def compare_continuous_vs_resumed(
    continuous_run_dir: Path,
    resumed_run_dir: Path,
    target_round: int,
    *,
    samples_path: Optional[Path] = None,
) -> Dict[str, Any]:
    cont_dir = Path(os.path.abspath(str(continuous_run_dir)))
    res_dir = Path(os.path.abspath(str(resumed_run_dir)))
    if ppo_loop._is_reparse_point(cont_dir) or ppo_loop._is_reparse_point(res_dir):
        raise AssertionError("Continuous or resumed run_dir cannot be a reparse/junction point")
    if cont_dir.resolve() == res_dir.resolve():
        raise AssertionError(f"Continuous and resumed run dirs must be distinct: {cont_dir}")
    if target_round < 1:
        raise AssertionError(f"target_round must be >= 1, got {target_round}")

    cont_state_path = cont_dir / "loop_state.json"
    res_state_path = res_dir / "loop_state.json"
    if not cont_state_path.is_file() or not res_state_path.is_file():
        raise AssertionError("Missing loop_state.json in continuous or resumed run dir")
    cont_state = json.loads(cont_state_path.read_text(encoding="utf-8"))
    res_state = json.loads(res_state_path.read_text(encoding="utf-8"))

    cont_init = ppo_loop._verify_initial_bc_and_onnx(cont_state["config"])
    res_init = ppo_loop._verify_initial_bc_and_onnx(res_state["config"])
    ppo_loop._verify_sealed_rounds(cont_dir, cont_state, cont_init)
    ppo_loop._verify_sealed_rounds(res_dir, res_state, res_init)

    if len(cont_state["sealed_rounds"]) < target_round or len(res_state["sealed_rounds"]) < target_round:
        raise AssertionError(
            f"Sealed round count < target_round={target_round}: cont={len(cont_state['sealed_rounds'])}, res={len(res_state['sealed_rounds'])}"
        )

    cfg_keys = (
        "ppo_model_id",
        "init_bc_checkpoint_sha256",
        "init_onnx_sha256",
        "base_seed",
        "base_sample_seed",
        "seed_stride",
        "train_seed",
        "rounds_per_iter",
        "export_workers",
        "seat_profiles",
        "character_ids",
        "authorized_seats",
        "shard_max_samples",
        "split_ratios",
        "splits",
        "ppo_epochs",
        "minibatch_size",
        "lr",
        "weight_decay",
        "clip_eps",
        "vf_coef",
        "ent_coef",
        "gamma",
        "gae_lambda",
        "max_grad_norm",
        "logit_reg_coef",
        "logit_reg_threshold",
        "num_threads",
    )
    for k in cfg_keys:
        if cont_state["config"].get(k) != res_state["config"].get(k):
            raise AssertionError(
                f"Run config mismatch on {k!r}: cont={cont_state['config'].get(k)!r} != res={res_state['config'].get(k)!r}"
            )

    recoveries = res_state.get("interruption_recoveries")
    if not isinstance(recoveries, list) or not recoveries:
        raise AssertionError(f"Resumed run {res_dir} has no RECOVERED_AFTER_INTERRUPTION evidence in loop_state.json")
    verified_recoveries = [
        _verify_interruption_recovery_record(res_dir, res_state, rec, target_round=target_round)
        for rec in recoveries
    ]
    actual_interrupted_attempts = sum(1 for item in verified_recoveries if item["kind"] == "interrupted_mid_stage")
    failed_stage_retries = sum(1 for item in verified_recoveries if item["kind"] == "failed_stage_retry")
    timed_out_attempts = sum(1 for item in verified_recoveries if item["kind"] == "timed_out")
    aborted_attempts = sum(1 for item in verified_recoveries if item["kind"] == "aborted")
    launch_failed_attempts = sum(1 for item in verified_recoveries if item["kind"] == "launch_failed")
    unstarted_command_only_attempts = sum(1 for item in verified_recoveries if item["kind"] == "unstarted_command_only")
    other_non_interrupted_attempts = sum(
        1
        for item in verified_recoveries
        if item["kind"] not in ("interrupted_mid_stage", "failed_stage_retry", "timed_out", "aborted", "launch_failed", "unstarted_command_only")
    )
    if actual_interrupted_attempts == 0:
        raise AssertionError(f"Resumed run {res_dir} has no actual mid-stage interrupted attempt (recoveries={verified_recoveries})")

    round_binding_keys = (
        "model_id",
        "behavior_model_id",
        "behavior_onnx_sha256",
        "rollout_seed",
        "sample_seed",
        "sample_seed_hex",
        "onnx_sha256",
    )
    for idx in range(target_round):
        cs = cont_state["sealed_rounds"][idx]
        rs = res_state["sealed_rounds"][idx]
        for bk in round_binding_keys:
            if cs.get(bk) != rs.get(bk):
                raise AssertionError(f"Round {idx + 1} binding mismatch on {bk!r}: {cs.get(bk)!r} != {rs.get(bk)!r}")

    cont_ckpt_path = cont_dir / f"round_{target_round:04d}" / "train" / f"checkpoint_ppo_r{target_round:04d}.pt"
    res_ckpt_path = res_dir / f"round_{target_round:04d}" / "train" / f"checkpoint_ppo_r{target_round:04d}.pt"
    cont_ckpt_sha = _sha256_file(cont_ckpt_path)
    res_ckpt_sha = _sha256_file(res_ckpt_path)
    c_ckpt = torch.load(cont_ckpt_path, map_location="cpu", weights_only=False)
    r_ckpt = torch.load(res_ckpt_path, map_location="cpu", weights_only=False)
    validate_ppo_checkpoint_payload(c_ckpt, expected_model_id=None, expected_checkpoint_sha256=None, actual_checkpoint_sha256=cont_ckpt_sha)
    validate_ppo_checkpoint_payload(r_ckpt, expected_model_id=None, expected_checkpoint_sha256=None, actual_checkpoint_sha256=res_ckpt_sha)

    if c_ckpt["ppo_round"] != r_ckpt["ppo_round"] or c_ckpt["model_id"] != r_ckpt["model_id"]:
        raise AssertionError("Round/model_id mismatch between continuous and resumed checkpoints")
    if c_ckpt["progress"] != r_ckpt["progress"]:
        raise AssertionError(f"Progress mismatch: {c_ckpt['progress']} != {r_ckpt['progress']}")
    if c_ckpt["optimizer_config"] != r_ckpt["optimizer_config"] or c_ckpt["bc_source"] != r_ckpt["bc_source"]:
        raise AssertionError("Optimizer config or bc_source mismatch between continuous and resumed checkpoints")
    if len(c_ckpt["rollout_lineage"]) != len(r_ckpt["rollout_lineage"]):
        raise AssertionError("Rollout lineage length mismatch between continuous and resumed checkpoints")
    for idx, (cl, rl) in enumerate(zip(c_ckpt["rollout_lineage"], r_ckpt["rollout_lineage"])):
        for lk in (
            "ppo_round",
            "behavior_model_id",
            "behavior_onnx_sha256",
            "master_ppo_sample_seed_hex",
            "rollout_group_ids_sha256",
            "episodes",
            "total_samples",
            "valid_transitions_all_splits",
            "valid_transitions_trained",
            "trained_splits",
            "terminal_trajectories_all_splits",
            "truncated_trajectories",
        ):
            if cl.get(lk) != rl.get(lk):
                raise AssertionError(f"Rollout lineage[{idx}].{lk} mismatch: {cl.get(lk)!r} != {rl.get(lk)!r}")

    c_sd = c_ckpt["model_state_dict"]
    r_sd = r_ckpt["model_state_dict"]
    if set(c_sd.keys()) != set(r_sd.keys()):
        raise AssertionError("Model state dict keys mismatch")
    max_param_diff = 0.0
    for k in c_sd:
        cv = c_sd[k]
        rv = r_sd[k]
        if cv.shape != rv.shape or cv.dtype != rv.dtype:
            raise AssertionError(f"Model parameter shape/dtype mismatch on {k!r}")
        if not (bool(torch.all(torch.isfinite(cv)).item()) and bool(torch.all(torch.isfinite(rv)).item())):
            raise AssertionError(f"Non-finite model weight on {k!r}")
        d = float(torch.max(torch.abs(cv.double() - rv.double())).item())
        if not math.isfinite(d):
            raise AssertionError(f"Non-finite model param diff on {k!r}")
        max_param_diff = max(max_param_diff, d)

    c_opt_full = c_ckpt["optimizer_state_dict"]
    r_opt_full = r_ckpt["optimizer_state_dict"]
    if len(c_opt_full["param_groups"]) != len(r_opt_full["param_groups"]) or len(c_opt_full["param_groups"]) != 1:
        raise AssertionError("Optimizer param_groups length mismatch")
    if c_opt_full["param_groups"] != r_opt_full["param_groups"]:
        raise AssertionError(f"Optimizer param_groups drift: {c_opt_full['param_groups']} != {r_opt_full['param_groups']}")

    max_opt_diff = 0.0
    c_opt = c_opt_full["state"]
    r_opt = r_opt_full["state"]
    if set(c_opt.keys()) != set(r_opt.keys()) or not c_opt:
        raise AssertionError("Optimizer state keys mismatch or empty")
    for p_idx in c_opt:
        if set(c_opt[p_idx].keys()) != set(r_opt[p_idx].keys()):
            raise AssertionError(f"Optimizer entry keys mismatch at param {p_idx}")
        for sk in c_opt[p_idx]:
            cv = c_opt[p_idx][sk]
            rv = r_opt[p_idx][sk]
            if isinstance(cv, torch.Tensor) and isinstance(rv, torch.Tensor):
                if cv.shape != rv.shape or cv.dtype != rv.dtype:
                    raise AssertionError(f"Optimizer state shape/dtype mismatch at {p_idx}/{sk}")
                if not (bool(torch.all(torch.isfinite(cv)).item()) and bool(torch.all(torch.isfinite(rv)).item())):
                    raise AssertionError(f"Non-finite optimizer tensor at {p_idx}/{sk}")
                d = float(torch.max(torch.abs(cv.double() - rv.double())).item())
                if not math.isfinite(d):
                    raise AssertionError(f"Non-finite optimizer diff at {p_idx}/{sk}")
                max_opt_diff = max(max_opt_diff, d)
            elif type(cv) is not type(rv) or cv != rv:
                raise AssertionError(f"Optimizer scalar mismatch at {p_idx}/{sk}: {cv} != {rv}")

    rng_seed_eq = (c_ckpt["rng_state"]["base_seed"] == r_ckpt["rng_state"]["base_seed"]) and (c_ckpt["rng_state"]["round_seed"] == r_ckpt["rng_state"]["round_seed"])
    torch_rng_eq = bool(torch.equal(c_ckpt["rng_state"]["torch"], r_ckpt["rng_state"]["torch"]))
    c_np = c_ckpt["rng_state"]["numpy_legacy"]
    r_np = r_ckpt["rng_state"]["numpy_legacy"]
    np_rng_eq = (c_np[0] == r_np[0]) and bool(np.array_equal(c_np[1], r_np[1])) and (c_np[2:] == r_np[2:])
    py_rng_eq = c_ckpt["rng_state"]["python"] == r_ckpt["rng_state"]["python"]
    if not (rng_seed_eq and torch_rng_eq and np_rng_eq and py_rng_eq):
        raise AssertionError(f"RNG state mismatch: seeds={rng_seed_eq}, torch={torch_rng_eq}, np={np_rng_eq}, py={py_rng_eq}")

    resolved_samples_path = (samples_path if samples_path is not None else _DEFAULT_SAMPLES_PATH).resolve()
    canonical_doc = json.loads(resolved_samples_path.read_text(encoding="utf-8"))
    expected_sample_ids = [str(s["sample_id"]) for s in canonical_doc["samples"]]
    if not expected_sample_ids or len(set(expected_sample_ids)) != len(expected_sample_ids):
        raise AssertionError(f"Invalid canonical contract samples in {resolved_samples_path}")

    c_fp = c_ckpt["fixed_probe"]
    r_fp = r_ckpt["fixed_probe"]
    if (
        not isinstance(c_fp.get("sample_ids"), list)
        or not c_fp["sample_ids"]
        or c_fp["sample_ids"] != expected_sample_ids
        or r_fp.get("sample_ids") != expected_sample_ids
        or c_fp.get("input_sha256") != r_fp.get("input_sha256")
    ):
        raise AssertionError("Fixed probe sample_ids or input_sha256 mismatch with canonical contract samples")

    expected_out_keys = {"ordinary_logits", "cheat_logits", "value"}
    if set(c_fp["outputs"].keys()) != expected_out_keys or set(r_fp["outputs"].keys()) != expected_out_keys:
        raise AssertionError("Fixed probe output tensor keys mismatch")
    max_probe_diff = 0.0
    for out_name in sorted(expected_out_keys):
        arr_c = np.asarray(c_fp["outputs"][out_name])
        arr_r = np.asarray(r_fp["outputs"][out_name])
        if arr_c.dtype != np.float32 or arr_r.dtype != np.float32:
            raise AssertionError(f"Fixed probe {out_name} dtype mismatch: {arr_c.dtype} vs {arr_r.dtype}")
        max_probe_diff = max(max_probe_diff, _check_finite_array_diff(f"fixed_probe.{out_name}", arr_c, arr_r))

    cont_onnx_dir = cont_dir / f"round_{target_round:04d}" / "exported-onnx"
    res_onnx_dir = res_dir / f"round_{target_round:04d}" / "exported-onnx"
    cont_manifest = json.loads((cont_onnx_dir / "model_manifest.v1.json").read_text(encoding="utf-8"))
    res_manifest = json.loads((res_onnx_dir / "model_manifest.v1.json").read_text(encoding="utf-8"))
    cont_onnx_sha = _sha256_file(cont_onnx_dir / cont_manifest["onnx_artifact"]["file"])
    res_onnx_sha = _sha256_file(res_onnx_dir / res_manifest["onnx_artifact"]["file"])

    cont_ref_path = cont_onnx_dir / cont_manifest["reference_outputs"]["file"]
    res_ref_path = res_onnx_dir / res_manifest["reference_outputs"]["file"]
    if _sha256_file(cont_ref_path) != cont_manifest["reference_outputs"]["sha256"] or _sha256_file(res_ref_path) != res_manifest["reference_outputs"]["sha256"]:
        raise AssertionError("reference_outputs file SHA-256 disagrees with model_manifest.v1.json")

    cont_ref = json.loads(cont_ref_path.read_text(encoding="utf-8"))
    res_ref = json.loads(res_ref_path.read_text(encoding="utf-8"))
    if cont_ref.get("model_sha256") != cont_onnx_sha or res_ref.get("model_sha256") != res_onnx_sha:
        raise AssertionError("reference_outputs model_sha256 disagrees with ONNX artifact")
    if cont_ref.get("samples_sha256") != res_ref.get("samples_sha256"):
        raise AssertionError("reference_outputs samples_sha256 mismatch")

    cont_samples = cont_ref.get("samples")
    res_samples = res_ref.get("samples")
    if (
        not isinstance(cont_samples, list)
        or not isinstance(res_samples, list)
        or not cont_samples
        or len(cont_samples) != len(expected_sample_ids)
        or len(res_samples) != len(expected_sample_ids)
        or cont_ref.get("sample_count") != len(expected_sample_ids)
        or res_ref.get("sample_count") != len(expected_sample_ids)
    ):
        raise AssertionError(
            f"Reference output samples empty or incomplete: cont={len(cont_samples) if isinstance(cont_samples, list) else None}, "
            f"res={len(res_samples) if isinstance(res_samples, list) else None}, expected={len(expected_sample_ids)}"
        )

    cont_ids = [str(s.get("sample_id")) for s in cont_samples]
    res_ids = [str(s.get("sample_id")) for s in res_samples]
    if len(set(cont_ids)) != len(cont_ids) or len(set(res_ids)) != len(res_ids):
        raise AssertionError("Duplicate sample_id in reference_outputs")
    if cont_ids != expected_sample_ids or res_ids != expected_sample_ids:
        raise AssertionError(f"Reference sample_id ordering/membership mismatch: cont={cont_ids}, res={res_ids}")

    max_ref_diff = 0.0
    for sc, sr in zip(cont_samples, res_samples):
        sid = str(sc["sample_id"])
        if sc.get("input_sha256") != sr.get("input_sha256"):
            raise AssertionError(f"Reference sample {sid} input_sha256 mismatch")
        c_outs = sc.get("outputs")
        r_outs = sr.get("outputs")
        if not isinstance(c_outs, dict) or not isinstance(r_outs, dict) or set(c_outs.keys()) != expected_out_keys or set(r_outs.keys()) != expected_out_keys:
            raise AssertionError(f"Reference sample {sid} output tensor keys mismatch")
        for out_name in sorted(expected_out_keys):
            oc = c_outs[out_name]
            ores = r_outs[out_name]
            if oc.get("dtype") != "float32" or ores.get("dtype") != "float32" or oc.get("shape") != ores.get("shape"):
                raise AssertionError(f"Reference sample {sid}/{out_name} metadata mismatch")
            vc = np.array(oc["values"], dtype=np.float32)
            vr = np.array(ores["values"], dtype=np.float32)
            if list(vc.shape) != list(oc["shape"]):
                raise AssertionError(f"Reference sample {sid}/{out_name} value shape mismatch")
            max_ref_diff = max(max_ref_diff, _check_finite_array_diff(f"ref[{sid}].{out_name}", vc, vr))

    if max_param_diff != 0.0 or max_opt_diff != 0.0 or max_probe_diff != 0.0 or max_ref_diff != 0.0 or cont_onnx_sha != res_onnx_sha:
        raise AssertionError(
            f"Continuous vs resumed drift: param={max_param_diff}, opt={max_opt_diff}, "
            f"probe={max_probe_diff}, ref={max_ref_diff}, onnx_eq={cont_onnx_sha == res_onnx_sha}"
        )

    return {
        "target_round": target_round,
        "verified_round_count": target_round,
        "resumed_interruption_recovery_count": len(verified_recoveries),
        "actual_interrupted_attempts": actual_interrupted_attempts,
        "failed_stage_retries": failed_stage_retries,
        "timed_out_attempts": timed_out_attempts,
        "aborted_attempts": aborted_attempts,
        "launch_failed_attempts": launch_failed_attempts,
        "unstarted_command_only_attempts": unstarted_command_only_attempts,
        "other_non_interrupted_attempts": other_non_interrupted_attempts,
        "verified_recovery_attempts": verified_recoveries,
        "verified_optimizer_param_group_count": len(c_opt_full["param_groups"]),
        "verified_optimizer_state_entry_count": len(c_opt),
        "verified_fixed_probe_sample_count": len(expected_sample_ids),
        "verified_reference_sample_count": len(expected_sample_ids),
        "continuous_checkpoint_path": str(cont_ckpt_path),
        "resumed_checkpoint_path": str(res_ckpt_path),
        "max_abs_param_diff": max_param_diff,
        "max_abs_optimizer_state_diff": max_opt_diff,
        "rng_state_exact_match": {"torch": torch_rng_eq, "numpy": np_rng_eq, "python": py_rng_eq},
        "max_abs_fixed_probe_diff": max_probe_diff,
        "max_abs_reference_outputs_diff": max_ref_diff,
        "continuous_onnx_sha256": cont_onnx_sha,
        "resumed_onnx_sha256": res_onnx_sha,
        "onnx_sha256_exact_match": cont_onnx_sha == res_onnx_sha,
    }


def _run_cmd(cmd: List[str], cwd: Path, env: Dict[str, str]) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        cmd,
        cwd=str(cwd),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=240,
        env=env,
    )


def _assert_rejected(name: str, proc: subprocess.CompletedProcess[str], expected_tokens: Tuple[str, ...]) -> Dict[str, Any]:
    combined = (proc.stdout or "") + "\n" + (proc.stderr or "")
    if proc.returncode == 0:
        raise AssertionError(f"Negative case {name} unexpectedly exited 0! output={combined}")
    matched = next((tok for tok in expected_tokens if tok in combined), None)
    if matched is None:
        raise AssertionError(
            f"Negative case {name} failed with unexpected error (rc={proc.returncode}); "
            f"expected one of {expected_tokens}, got:\n{combined}"
        )
    return {"case": name, "exit_code": proc.returncode, "matched": matched}


def _repack_npz_with_override(npz_path: Path, entry_name: str, new_bytes: bytes) -> Tuple[str, int]:
    with zipfile.ZipFile(npz_path, "r") as zin:
        entries = {info.filename: zin.read(info.filename) for info in zin.infolist()}
    entries[entry_name] = new_bytes
    commit = json.loads(entries["_shard_commit.json"].decode("utf-8"))
    commit["entry_sha256"][entry_name] = _sha256_bytes(new_bytes)
    entries["_shard_commit.json"] = json.dumps(commit, indent=2).encode("utf-8")
    with zipfile.ZipFile(npz_path, "w", compression=zipfile.ZIP_DEFLATED) as zout:
        for k, v in entries.items():
            zout.writestr(k, v)
    raw = npz_path.read_bytes()
    return _sha256_bytes(raw), len(raw)


def _resign_dataset(ds_dir: Path) -> None:
    sc_path = ds_dir / "ppo_sidecar.json"
    if sc_path.is_file():
        sc = json.loads(sc_path.read_text(encoding="utf-8"))
        sc["dataset_manifest_sha256"] = _sha256_file(ds_dir / "dataset_manifest.json")
        sc_bytes = (json.dumps(sc, indent=2) + "\n").encode("utf-8")
        sc_path.write_bytes(sc_bytes)
        (ds_dir / "ppo_sidecar.sha256").write_text(
            f"{_sha256_bytes(sc_bytes)}  ppo_sidecar.json\n",
            encoding="utf-8",
        )
    files = sorted(p for p in ds_dir.rglob("*") if p.is_file() and p.name != "sha256.txt")
    (ds_dir / "sha256.txt").write_text(
        "".join(f"{_sha256_file(p)}  {p.relative_to(ds_dir).as_posix()}\n" for p in files),
        encoding="utf-8",
    )


def run_suite(args: argparse.Namespace) -> Dict[str, Any]:
    repo_root = args.repo_root.resolve()
    python_exe = args.python_exe.resolve()
    dotnet_exe = args.dotnet_exe
    runner_dll = (repo_root / args.runner_dll).resolve()
    train_script = SCRIPT_DIR / "train_l1_ppo.py"
    export_script = SCRIPT_DIR / "export_l1_ppo_onnx.py"

    env = dict(os.environ)
    if args.pythonpath:
        env["PYTHONPATH"] = args.pythonpath

    r1_dir = args.run_dir / "round_0001"
    r2_dir = args.run_dir / "round_0002"
    r1_ckpt = r1_dir / "train" / "checkpoint_ppo_r0001.pt"
    r1_onnx_dir = r1_dir / "exported-onnx"
    r1_rollout_dir = r1_dir / "rollout-dataset"
    r2_ckpt = r2_dir / "train" / "checkpoint_ppo_r0002.pt"
    r2_onnx_dir = r2_dir / "exported-onnx"
    r2_rollout_dir = r2_dir / "rollout-dataset"

    bc_ckpt = args.bc_checkpoint.resolve()
    bc_onnx_dir = args.bc_onnx_dir.resolve()

    neg_results: List[Dict[str, Any]] = []
    with tempfile.TemporaryDirectory(prefix="l1-ppo-neg-") as tmp_str:
        tmp = Path(tmp_str)

        # 1. BC checkpoint rejected on PPO resume
        p1 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(bc_ckpt),
            "--sampling-onnx-dir", str(bc_onnx_dir),
            "--ppo-dataset", str(r1_rollout_dir),
            "--output-dir", str(tmp / "out1"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_resume_rejects_bc_checkpoint", p1, ("CHECKPOINT_FORMAT_MISMATCH",)))

        # 2. BC checkpoint rejected by PPO ONNX exporter
        p2 = _run_cmd([
            str(python_exe), "-B", str(export_script),
            "--checkpoint", str(bc_ckpt),
            "--output-dir", str(tmp / "out2"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_export_rejects_bc_checkpoint", p2, ("CHECKPOINT_FORMAT_MISMATCH",)))

        # 3. Wrong contract layout_version in PPO checkpoint
        c3 = tmp / "neg_bad_contract.pt"
        obj3 = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
        obj3["contract"]["layout_version"] = 2
        torch.save(obj3, c3)
        p3 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(c3),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(r2_rollout_dir),
            "--output-dir", str(tmp / "out3"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_resume_rejects_wrong_contract", p3, ("CHECKPOINT_CONTRACT_MISMATCH",)))

        # 4. Wrong model_config in PPO checkpoint
        c4 = tmp / "neg_bad_cfg.pt"
        obj4 = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
        obj4["model_config"]["channels"] = 32
        torch.save(obj4, c4)
        p4 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(c4),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(r2_rollout_dir),
            "--output-dir", str(tmp / "out4"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_resume_rejects_wrong_model_config", p4, ("CHECKPOINT_MODEL_CONFIG_MISMATCH",)))

        # 5. Wrong base_model_id on resume
        p5 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(r2_rollout_dir),
            "--ppo-model-id", "wrong-ppo-base-id",
            "--output-dir", str(tmp / "out5"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_resume_rejects_wrong_base_model_id", p5, ("MODEL_ID_MISMATCH",)))

        # 6. Corrupt fixed_probe NaN / wrong shape / wrong dtype (must fail & leave no output dir)
        for tag, mut_fn, exp_tok in (
            ("nan", lambda d: d["fixed_probe"]["outputs"]["ordinary_logits"].__setitem__((0, 0), float("nan")), ("NON_FINITE_SAVED_PROBE",)),
            ("shape", lambda d: d["fixed_probe"]["outputs"].__setitem__("ordinary_logits", d["fixed_probe"]["outputs"]["ordinary_logits"][:1, :].copy()), ("INVALID_PROBE_SHAPE",)),
            ("dtype", lambda d: d["fixed_probe"]["outputs"].__setitem__("ordinary_logits", d["fixed_probe"]["outputs"]["ordinary_logits"].astype("float64")), ("INVALID_PROBE_DTYPE",)),
        ):
            c_probe = tmp / f"neg_probe_{tag}.pt"
            obj_p = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
            mut_fn(obj_p)
            torch.save(obj_p, c_probe)
            onnx_p = tmp / f"neg_probe_onnx_{tag}"
            shutil.copytree(r1_onnx_dir, onnx_p)
            mp_p = onnx_p / "model_manifest.v1.json"
            mp_doc = json.loads(mp_p.read_text(encoding="utf-8"))
            mp_doc["source_checkpoint"]["sha256"] = _sha256_file(c_probe)
            mp_p.write_text(json.dumps(mp_doc, indent=2) + "\n", encoding="utf-8")
            out_p = tmp / f"out_probe_{tag}"
            pp = _run_cmd([
                str(python_exe), "-B", str(train_script),
                "--resume-checkpoint", str(c_probe),
                "--sampling-onnx-dir", str(onnx_p),
                "--ppo-dataset", str(r2_rollout_dir),
                "--output-dir", str(out_p),
            ], repo_root, env)
            neg_results.append(_assert_rejected(f"ppo_resume_rejects_corrupt_probe_{tag}", pp, exp_tok))
            if out_p.exists():
                raise AssertionError(f"Corrupt probe {tag} created output dir {out_p}")

        # 7. Init rejects model_id colliding with BC model_id
        p7 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--init-bc-checkpoint", str(bc_ckpt),
            "--init-onnx-dir", str(bc_onnx_dir),
            "--sampling-onnx-dir", str(bc_onnx_dir),
            "--ppo-dataset", str(r1_rollout_dir),
            "--ppo-model-id", "mahjong-l1-bc-1m-v1",
            "--output-dir", str(tmp / "out7"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_init_rejects_bc_model_id_collision", p7, ("PPO_MODEL_ID_COLLISION",)))

        # 8. Round 2 rejects Round 1 BC ONNX + BC rollout (wrong policy)
        p8 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(bc_onnx_dir),
            "--ppo-dataset", str(r1_rollout_dir),
            "--output-dir", str(tmp / "out8"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_round2_rejects_bc_policy_rollout", p8, ("SAMPLING_POLICY_MISMATCH",)))

        # 9. Round 2 rejects ONNX bound to a DIFFERENT checkpoint (even with same model_id!)
        c9 = tmp / "alt_r1.pt"
        obj9 = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
        obj9["model_state_dict"]["value_head.bias"] += 1e-3
        torch.save(obj9, c9)
        alt_onnx_dir = tmp / "alt_r1_onnx"
        export_ppo_checkpoint_to_onnx(
            checkpoint_path=c9,
            output_dir=alt_onnx_dir,
            samples_path=repo_root / "tests" / "ai-tensor-contract-v1" / "samples.v1.json",
            manifest_path=repo_root / "tests" / "ai-tensor-contract-v1" / "manifest.v1.json",
        )
        p9 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(alt_onnx_dir),
            "--ppo-dataset", str(r2_rollout_dir),
            "--output-dir", str(tmp / "out9"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_round2_rejects_wrong_ckpt_bound_onnx", p9, ("SAMPLING_ONNX_CHECKPOINT_MISMATCH",)))

        # 10. Stale / duplicate rollout rejected (checkpoint already consumed r2 dataset)
        c10 = tmp / "stale_ckpt.pt"
        obj10 = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
        dup_entry = dict(obj10["rollout_lineage"][0])
        dup_entry["dataset_manifest_sha256"] = _sha256_file(r2_rollout_dir / "dataset_manifest.json")
        dup_entry["sidecar_sha256"] = _sha256_file(r2_rollout_dir / "ppo_sidecar.json")
        obj10["rollout_lineage"][0] = dup_entry
        torch.save(obj10, c10)
        onnx10 = tmp / "stale_onnx"
        shutil.copytree(r1_onnx_dir, onnx10)
        mp10_p = onnx10 / "model_manifest.v1.json"
        mp10 = json.loads(mp10_p.read_text(encoding="utf-8"))
        mp10["source_checkpoint"]["sha256"] = _sha256_file(c10)
        mp10_p.write_text(json.dumps(mp10, indent=2) + "\n", encoding="utf-8")
        p10 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(c10),
            "--sampling-onnx-dir", str(onnx10),
            "--ppo-dataset", str(r2_rollout_dir),
            "--output-dir", str(tmp / "out10"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_stale_duplicate_rollout", p10, ("STALE_OR_DUPLICATE_ROLLOUT",)))

        # 11. Wrong expected sampling seed
        p11 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(r2_rollout_dir),
            "--expected-sampling-seed", "0x0000000000001234",
            "--output-dir", str(tmp / "out11"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_wrong_sampling_seed", p11, ("SAMPLING_SEED_MISMATCH",)))

        # 12. Dataset with ai_cheats_enabled=true
        d12 = tmp / "ds_cheats_enabled"
        shutil.copytree(r2_rollout_dir, d12)
        m12_path = d12 / "dataset_manifest.json"
        m12 = json.loads(m12_path.read_text(encoding="utf-8"))
        m12["policy_metadata"]["ai_cheats_enabled"] = True
        m12_path.write_text(json.dumps(m12, indent=2) + "\n", encoding="utf-8")
        _resign_dataset(d12)
        p12 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d12),
            "--output-dir", str(tmp / "out12"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_cheats_enabled_dataset", p12, ("L1_CHEATS_ENABLED",)))

        # 13. Tampered behavior_log_prob (re-signed) -> MODEL_LOG_PROB_MISMATCH
        d13 = tmp / "ds_tampered_lp"
        shutil.copytree(r2_rollout_dir, d13)
        m13_path = d13 / "dataset_manifest.json"
        m13 = json.loads(m13_path.read_text(encoding="utf-8"))
        sm13 = m13["shards"][0]
        npz13 = d13 / sm13["npz_path"]
        with zipfile.ZipFile(npz13, "r") as zin:
            lp13 = list(parse_npy_bytes(zin.read("ppo_behavior_log_prob.npy"), "lp").data)
            pv13 = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
        row13 = next(i for i, v in enumerate(pv13) if v == 1)
        lp13[row13] = -9.99
        sm13["sha256"], sm13["byte_size"] = _repack_npz_with_override(npz13, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lp13),), lp13))
        recs13 = [json.loads(ln) for ln in (d13 / sm13["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
        recs13[row13]["ppo_behavior_log_prob"] = -9.99
        rb13 = ("\n".join(json.dumps(r) for r in recs13) + "\n").encode("utf-8")
        (d13 / sm13["records_path"]).write_bytes(rb13)
        sm13["records_sha256"] = _sha256_bytes(rb13)
        m13_path.write_text(json.dumps(m13, indent=2) + "\n", encoding="utf-8")
        _resign_dataset(d13)
        p13 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d13),
            "--output-dir", str(tmp / "out13"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_tampered_log_prob", p13, ("MODEL_LOG_PROB_MISMATCH",)))

        # 14. Tampered ppo_value_estimate (re-signed) -> MODEL_VALUE_MISMATCH
        d14 = tmp / "ds_tampered_val"
        shutil.copytree(r2_rollout_dir, d14)
        m14_path = d14 / "dataset_manifest.json"
        m14 = json.loads(m14_path.read_text(encoding="utf-8"))
        sm14 = m14["shards"][0]
        npz14 = d14 / sm14["npz_path"]
        with zipfile.ZipFile(npz14, "r") as zin:
            val14 = list(parse_npy_bytes(zin.read("ppo_value_estimate.npy"), "val").data)
            pv14 = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
        row14 = next(i for i, v in enumerate(pv14) if v == 1 and i > 0)
        val14[row14] = float(val14[row14]) + 1.5
        sm14["sha256"], sm14["byte_size"] = _repack_npz_with_override(npz14, "ppo_value_estimate.npy", encode_npy_bytes("<f4", (len(val14),), val14))
        recs14 = [json.loads(ln) for ln in (d14 / sm14["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
        recs14[row14]["ppo_value_estimate"] = val14[row14]
        # Also update predecessor's bootstrap if row14 was chained
        prev_row14 = row14 - 1
        while prev_row14 >= 0:
            if (recs14[prev_row14]["episode_id"], recs14[prev_row14]["seat"]) == (recs14[row14]["episode_id"], recs14[row14]["seat"]) and recs14[prev_row14]["ppo_next_obs_index"] == row14:
                with zipfile.ZipFile(npz14, "r") as zin:
                    boot14 = list(parse_npy_bytes(zin.read("ppo_bootstrap_value.npy"), "boot").data)
                boot14[prev_row14] = val14[row14]
                sm14["sha256"], sm14["byte_size"] = _repack_npz_with_override(npz14, "ppo_bootstrap_value.npy", encode_npy_bytes("<f4", (len(boot14),), boot14))
                recs14[prev_row14]["ppo_bootstrap_value"] = val14[row14]
                break
            prev_row14 -= 1
        rb14 = ("\n".join(json.dumps(r) for r in recs14) + "\n").encode("utf-8")
        (d14 / sm14["records_path"]).write_bytes(rb14)
        sm14["records_sha256"] = _sha256_bytes(rb14)
        m14_path.write_text(json.dumps(m14, indent=2) + "\n", encoding="utf-8")
        _resign_dataset(d14)
        p14 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d14),
            "--output-dir", str(tmp / "out14"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_tampered_value", p14, ("MODEL_VALUE_MISMATCH",)))

        # 15. Masked selected_index -> PPO_ACTION_MASKED_SLOT
        d15 = tmp / "ds_masked_action"
        shutil.copytree(r2_rollout_dir, d15)
        m15_path = d15 / "dataset_manifest.json"
        m15 = json.loads(m15_path.read_text(encoding="utf-8"))
        sm15 = m15["shards"][0]
        npz15 = d15 / sm15["npz_path"]
        with zipfile.ZipFile(npz15, "r") as zin:
            sel15 = list(parse_npy_bytes(zin.read("selected_index.npy"), "sel").data)
            pv15 = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
            ah15 = list(parse_npy_bytes(zin.read("action_head.npy"), "ah").data)
            mask15 = np.array(parse_npy_bytes(zin.read("legal_action_mask.npy"), "mask").data, dtype=np.float32).reshape((-1, 48))
        row15 = next(i for i, (v, h) in enumerate(zip(pv15, ah15)) if v == 1 and h == 0)
        masked_slot15 = int(np.flatnonzero(mask15[row15] == 0.0)[0])
        sel15[row15] = masked_slot15
        sm15["sha256"], sm15["byte_size"] = _repack_npz_with_override(npz15, "selected_index.npy", encode_npy_bytes("<i4", (len(sel15),), sel15))
        recs15 = [json.loads(ln) for ln in (d15 / sm15["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
        recs15[row15]["selected_index"] = masked_slot15
        rb15 = ("\n".join(json.dumps(r) for r in recs15) + "\n").encode("utf-8")
        (d15 / sm15["records_path"]).write_bytes(rb15)
        sm15["records_sha256"] = _sha256_bytes(rb15)
        m15_path.write_text(json.dumps(m15, indent=2) + "\n", encoding="utf-8")
        _resign_dataset(d15)
        p15 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d15),
            "--output-dir", str(tmp / "out15"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_masked_action_slot", p15, ("PPO_ACTION_MASKED_SLOT",)))

        # 16. Missing sidecar digest -> SHA256_MANIFEST_MISSING_FILE
        d16 = tmp / "ds_missing_sidecar_sha"
        shutil.copytree(r2_rollout_dir, d16)
        (d16 / "ppo_sidecar.sha256").unlink()
        p16 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d16),
            "--output-dir", str(tmp / "out16"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_missing_sidecar_digest", p16, ("SHA256_MANIFEST_MISSING_FILE", "PPO_SIDECAR_DIGEST_MISSING")))

        # 17. Corrupted/truncated .npz shard -> CORRUPT_SHARD_ARCHIVE
        d17 = tmp / "ds_corrupt_npz"
        shutil.copytree(r2_rollout_dir, d17)
        m17 = json.loads((d17 / "dataset_manifest.json").read_text(encoding="utf-8"))
        npz17 = d17 / m17["shards"][0]["npz_path"]
        raw17 = npz17.read_bytes()
        npz17.write_bytes(raw17[: len(raw17) // 2])
        p17 = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d17),
            "--output-dir", str(tmp / "out17"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_corrupt_npz_shard", p17, ("FILE_SHA256_MISMATCH", "CORRUPT_SHARD_ARCHIVE", "SHARD_SIZE_MISMATCH", "SHARD_SHA256_MISMATCH")))

        # 17b. Corrupted/truncated .npz shard even with re-signed manifest/sha256.txt -> CORRUPT_SHARD_ARCHIVE
        d17b = tmp / "ds_corrupt_npz_resigned"
        shutil.copytree(r2_rollout_dir, d17b)
        m17b_path = d17b / "dataset_manifest.json"
        m17b = json.loads(m17b_path.read_text(encoding="utf-8"))
        npz17b = d17b / m17b["shards"][0]["npz_path"]
        raw17b = npz17b.read_bytes()
        trunc17b = raw17b[: len(raw17b) // 2]
        npz17b.write_bytes(trunc17b)
        m17b["shards"][0]["sha256"] = _sha256_bytes(trunc17b)
        m17b["shards"][0]["byte_size"] = len(trunc17b)
        m17b_path.write_text(json.dumps(m17b, indent=2) + "\n", encoding="utf-8")
        _resign_dataset(d17b)
        p17b = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(d17b),
            "--output-dir", str(tmp / "out17b"),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_rejects_corrupt_npz_resigned", p17b, ("CORRUPT_SHARD_ARCHIVE",)))

        # 18. Export rejects wrong expected checkpoint SHA-256
        p18 = _run_cmd([
            str(python_exe), "-B", str(export_script),
            "--checkpoint", str(r2_ckpt),
            "--output-dir", str(tmp / "out18"),
            "--expected-checkpoint-sha256", "0" * 64,
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_export_rejects_wrong_ckpt_sha", p18, ("CHECKPOINT_SHA256_MISMATCH",)))

        # 19. .NET ORT rejects tampered PPO ONNX
        m19_dir = tmp / "neg_ort_tampered_ppo_onnx"
        shutil.copytree(r2_onnx_dir, m19_dir)
        m19_manifest = json.loads((m19_dir / "model_manifest.v1.json").read_text(encoding="utf-8"))
        onnx19 = m19_dir / m19_manifest["onnx_artifact"]["file"]
        raw19 = bytearray(onnx19.read_bytes())
        raw19[len(raw19) // 2] ^= 0x01
        onnx19.write_bytes(bytes(raw19))
        p19 = _run_cmd([
            str(dotnet_exe), "exec", str(runner_dll),
            "--preflight-onnx",
            "--output", str(tmp / "ort19"),
            "--model-dir", str(m19_dir),
            "--iterations", "2",
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_dotnet_ort_rejects_tampered_onnx", p19, ("ONNX SHA-256 mismatch",)))

        # 20. .NET ORT rejects wrong contract layout_version in PPO manifest
        m20_dir = tmp / "neg_ort_bad_contract"
        shutil.copytree(r2_onnx_dir, m20_dir)
        m20_path = m20_dir / "model_manifest.v1.json"
        m20 = json.loads(m20_path.read_text(encoding="utf-8"))
        m20["contract"]["layout_version"] = 2
        m20_path.write_text(json.dumps(m20, indent=2) + "\n", encoding="utf-8")
        p20 = _run_cmd([
            str(dotnet_exe), "exec", str(runner_dll),
            "--preflight-onnx",
            "--output", str(tmp / "ort20"),
            "--model-dir", str(m20_dir),
            "--iterations", "2",
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_dotnet_ort_rejects_wrong_contract", p20, ("Model manifest contract mismatch",)))

        # Helper to build rebound checkpoint + ONNX manifest + sidecar so validation reaches optimizer/RNG checks
        def _run_rebound_resume_negative(case_name: str, mut_fn: Any, expected_tokens: Tuple[str, ...]) -> None:
            case_dir = tmp / f"rebound_{case_name}"
            case_dir.mkdir(parents=True, exist_ok=True)
            ckpt_copy = case_dir / "ckpt.pt"
            obj = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
            mut_fn(obj)
            torch.save(obj, ckpt_copy)
            onnx_copy = case_dir / "onnx"
            shutil.copytree(r1_onnx_dir, onnx_copy)
            mp_path = onnx_copy / "model_manifest.v1.json"
            mp_doc = json.loads(mp_path.read_text(encoding="utf-8"))
            mp_doc["source_checkpoint"]["sha256"] = _sha256_file(ckpt_copy)
            mp_path.write_text(json.dumps(mp_doc, indent=2) + "\n", encoding="utf-8")
            ds_copy = case_dir / "rollout"
            shutil.copytree(r2_rollout_dir, ds_copy)
            sc_path = ds_copy / "ppo_sidecar.json"
            sc_doc = json.loads(sc_path.read_text(encoding="utf-8"))
            sc_doc["model_binding"]["onnx_manifest_sha256"] = _sha256_file(mp_path)
            sc_path.write_text(json.dumps(sc_doc, indent=2) + "\n", encoding="utf-8")
            _resign_dataset(ds_copy)
            out_case = case_dir / "out"
            proc = _run_cmd([
                str(python_exe), "-B", str(train_script),
                "--resume-checkpoint", str(ckpt_copy),
                "--sampling-onnx-dir", str(onnx_copy),
                "--ppo-dataset", str(ds_copy),
                "--ppo-epochs", "1",
                "--minibatch-size", "64",
                "--output-dir", str(out_case),
            ], repo_root, env)
            neg_results.append(_assert_rejected(case_name, proc, expected_tokens))
            if out_case.exists():
                raise AssertionError(f"Negative case {case_name} unexpectedly created output dir {out_case}")

        def _mut_empty_opt(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["state"] = {}

        def _mut_opt_step(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["state"][0]["step"] = torch.tensor(0.0, dtype=torch.float32)

        def _mut_opt_shape(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["state"][0]["exp_avg"] = d["optimizer_state_dict"]["state"][0]["exp_avg"][..., :1].clone()

        def _mut_opt_nan(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["state"][0]["exp_avg_sq"].fill_(float("nan"))

        def _mut_opt_pg_lr(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["param_groups"][0]["lr"] = 0.5

        def _mut_rng_torch(d: Dict[str, Any]) -> None:
            d["rng_state"]["torch"] = torch.zeros((4,), dtype=torch.float32)

        def _mut_rng_numpy(d: Dict[str, Any]) -> None:
            np_tup = list(d["rng_state"]["numpy_legacy"])
            np_tup[0] = "CORRUPT_ALG"
            d["rng_state"]["numpy_legacy"] = tuple(np_tup)

        def _mut_rng_py(d: Dict[str, Any]) -> None:
            d["rng_state"]["python"] = (99, tuple(), None)

        def _mut_opt_neg_sq(d: Dict[str, Any]) -> None:
            d["optimizer_state_dict"]["state"][0]["exp_avg_sq"].view(-1)[0] = -1.0

        _run_rebound_resume_negative("ppo_resume_rejects_empty_optimizer_state", _mut_empty_opt, ("OPTIMIZER_STATE_INCOMPLETE",))
        _run_rebound_resume_negative("ppo_resume_rejects_negative_optimizer_exp_avg_sq", _mut_opt_neg_sq, ("NEGATIVE_OPTIMIZER_SECOND_MOMENT",))
        neg_sq_ckpt = tmp / "neg_export_sq_ckpt.pt"
        neg_sq_obj = torch.load(r1_ckpt, map_location="cpu", weights_only=False)
        _mut_opt_neg_sq(neg_sq_obj)
        torch.save(neg_sq_obj, neg_sq_ckpt)
        neg_sq_out = tmp / "neg_export_sq_out"
        p_neg_sq_exp = _run_cmd([
            str(python_exe), "-B", str(export_script),
            "--checkpoint", str(neg_sq_ckpt),
            "--output-dir", str(neg_sq_out),
        ], repo_root, env)
        neg_results.append(_assert_rejected("ppo_export_rejects_negative_optimizer_exp_avg_sq", p_neg_sq_exp, ("NEGATIVE_OPTIMIZER_SECOND_MOMENT",)))
        if neg_sq_out.exists():
            raise AssertionError(f"Negative export exp_avg_sq unexpectedly created {neg_sq_out}")
        _run_rebound_resume_negative("ppo_resume_rejects_corrupt_optimizer_step", _mut_opt_step, ("OPTIMIZER_STEP_MISMATCH",))
        _run_rebound_resume_negative("ppo_resume_rejects_corrupt_optimizer_moment_shape", _mut_opt_shape, ("OPTIMIZER_MOMENT_SHAPE_DTYPE_MISMATCH",))
        _run_rebound_resume_negative("ppo_resume_rejects_nan_optimizer_moment", _mut_opt_nan, ("NON_FINITE_OPTIMIZER_MOMENT",))
        _run_rebound_resume_negative("ppo_resume_rejects_optimizer_param_group_drift", _mut_opt_pg_lr, ("OPTIMIZER_PARAM_GROUP_DRIFT",))
        _run_rebound_resume_negative("ppo_resume_rejects_corrupt_rng_torch", _mut_rng_torch, ("CHECKPOINT_RNG_INVALID",))
        _run_rebound_resume_negative("ppo_resume_rejects_corrupt_rng_numpy", _mut_rng_numpy, ("CHECKPOINT_RNG_INVALID",))
        _run_rebound_resume_negative("ppo_resume_rejects_corrupt_rng_python", _mut_rng_py, ("CHECKPOINT_RNG_INVALID",))

        # Loop runner negative helper (copies sealed rounds with updated run_dir paths)
        src_run_dir = args.run_dir.resolve()
        loop_script = SCRIPT_DIR / "run_l1_ppo_loop.py"

        def _copy_run_for_neg(name: str, rounds_to_copy: int) -> Tuple[Path, Dict[str, Any]]:
            dest = tmp / name
            dest.mkdir(parents=True, exist_ok=True)
            st = json.loads((src_run_dir / "loop_state.json").read_text(encoding="utf-8"))
            st["run_dir"] = str(dest)
            st["sealed_rounds"] = st["sealed_rounds"][:rounds_to_copy]
            st["target_rounds"] = rounds_to_copy
            st["latest_sealed_round"] = rounds_to_copy
            for r_i, row in enumerate(st["sealed_rounds"], start=1):
                rd = f"round_{r_i:04d}"
                shutil.copytree(src_run_dir / rd, dest / rd)
                for key in ("rollout_dir", "train_dir", "onnx_dir", "checkpoint_path", "onnx_path", "onnx_manifest_path"):
                    row[key] = str(dest / Path(row[key]).relative_to(src_run_dir))
            if st["sealed_rounds"]:
                last = st["sealed_rounds"][-1]
                st["latest_checkpoint_path"] = last["checkpoint_path"]
                st["latest_checkpoint_sha256"] = last["checkpoint_sha256"]
                st["latest_onnx_dir"] = last["onnx_dir"]
                st["latest_onnx_sha256"] = last["onnx_sha256"]
            else:
                for k in ("latest_checkpoint_path", "latest_checkpoint_sha256", "latest_onnx_dir", "latest_onnx_sha256"):
                    st.pop(k, None)
            (dest / "loop_state.json").write_text(json.dumps(st, indent=2) + "\n", encoding="utf-8")
            return dest, st

        # Loop concurrent writer lock rejection
        conc_dir, _ = _copy_run_for_neg("loop_concurrent_lock", 1)
        entered = threading.Event()
        proceed = threading.Event()
        orig_runner_fn = ppo_loop._run_subprocess_with_heartbeat
        thread_rcs: List[int] = []

        def _paused_stage(*_a: Any, **_kw: Any) -> int:
            entered.set()
            assert proceed.wait(30)
            return 77

        ppo_loop._run_subprocess_with_heartbeat = _paused_stage
        orig_argv = list(sys.argv)

        def _first_writer() -> None:
            sys.argv = ["run_l1_ppo_loop.py", "--resume-dir", str(conc_dir), "--target-rounds", "2"]
            thread_rcs.append(ppo_loop.main())

        writer_thread = threading.Thread(target=_first_writer)
        writer_thread.start()
        try:
            if not entered.wait(20):
                raise AssertionError("First writer did not enter paused rollout stage cleanly")
            if not (conc_dir / "round_0002").is_dir():
                raise AssertionError("First writer did not create round_0002 before pausing")
            state_before_conc = (conc_dir / "loop_state.json").read_text(encoding="utf-8")
            p_conc = _run_cmd([
                str(python_exe), "-B", str(loop_script),
                "--resume-dir", str(conc_dir),
                "--target-rounds", "1",
            ], repo_root, env)
            neg_results.append(_assert_rejected("loop_resume_rejects_concurrent_writer", p_conc, ("RUN_LOCKED_BUSY",)))
            if not writer_thread.is_alive():
                raise AssertionError("Concurrent CLI caused first writer thread to exit unexpectedly")
            if not (conc_dir / "round_0002").is_dir():
                raise AssertionError("Concurrent CLI quarantined/deleted active round_0002")
            if (conc_dir / "loop_state.json").read_text(encoding="utf-8") != state_before_conc:
                raise AssertionError("Concurrent CLI mutated loop_state.json while locked")
        finally:
            proceed.set()
            writer_thread.join(20)
            ppo_loop._run_subprocess_with_heartbeat = orig_runner_fn
            sys.argv = orig_argv
        if thread_rcs != [1]:
            raise AssertionError(f"Expected first mocked writer return [1], got {thread_rcs}")

        # Loop round-0 modified init_onnx_sha256 rejected BEFORE creating round_0001
        r0_bad_dir, r0_state = _copy_run_for_neg("loop_round0_bad_init_onnx", 0)
        r0_state["config"]["init_onnx_sha256"] = "0" * 64
        r0_state_text = json.dumps(r0_state, indent=2) + "\n"
        (r0_bad_dir / "loop_state.json").write_text(r0_state_text, encoding="utf-8")
        p_r0 = _run_cmd([
            str(python_exe), "-B", str(loop_script),
            "--resume-dir", str(r0_bad_dir),
            "--target-rounds", "1",
        ], repo_root, env)
        neg_results.append(_assert_rejected("loop_resume_rejects_round0_init_onnx_mismatch", p_r0, ("ONNX_SHA_MISMATCH",)))
        if (r0_bad_dir / "round_0001").exists() or (r0_bad_dir / "loop_state.json").read_text(encoding="utf-8") != r0_state_text:
            raise AssertionError("Rejected round-0 resume modified state or created round_0001")

        # Loop modified sealed sidecar with self-resigned sha256.txt rejected
        bad_side_dir, _ = _copy_run_for_neg("loop_bad_sealed_sidecar", 1)
        bs_ds = bad_side_dir / "round_0001" / "rollout-dataset"
        bs_sc = bs_ds / "ppo_sidecar.json"
        bs_doc = json.loads(bs_sc.read_text(encoding="utf-8"))
        bs_doc["model_binding"]["master_ppo_sample_seed_hex"] = "0x0000000000000001"
        bs_sc.write_text(json.dumps(bs_doc, indent=2) + "\n", encoding="utf-8")
        (bs_ds / "ppo_sidecar.sha256").write_text(f"{_sha256_file(bs_sc)}  ppo_sidecar.json\n", encoding="utf-8")
        _resign_dataset_sha_only = [
            f"{_sha256_file(bs_ds / rel)}  {rel}\n"
            for rel in (ln.split("  ", 1)[1].strip() for ln in (bs_ds / "sha256.txt").read_text(encoding="utf-8").splitlines() if ln.strip())
        ]
        (bs_ds / "sha256.txt").write_text("".join(_resign_dataset_sha_only), encoding="utf-8")
        bs_state_before = (bad_side_dir / "loop_state.json").read_text(encoding="utf-8")
        p_side = _run_cmd([
            str(python_exe), "-B", str(loop_script),
            "--resume-dir", str(bad_side_dir),
            "--target-rounds", "1",
        ], repo_root, env)
        neg_results.append(_assert_rejected("loop_resume_rejects_tampered_sealed_sidecar", p_side, ("SEALED_SIDECAR_SHA_MISMATCH",)))
        if (bad_side_dir / "loop_state.json").read_text(encoding="utf-8") != bs_state_before:
            raise AssertionError("Rejected bad-sealed-sidecar modified loop_state.json")

        # Loop omitted required file in sealed sha256.txt rejected
        omit_dir, _ = _copy_run_for_neg("loop_omit_sha_entry", 1)
        omit_sha_path = omit_dir / "round_0001" / "rollout-dataset" / "sha256.txt"
        omit_lines = [ln for ln in omit_sha_path.read_text(encoding="utf-8").splitlines() if "ppo_sidecar.json" not in ln]
        omit_sha_path.write_text("\n".join(omit_lines) + "\n", encoding="utf-8")
        p_omit = _run_cmd([
            str(python_exe), "-B", str(loop_script),
            "--resume-dir", str(omit_dir),
            "--target-rounds", "1",
        ], repo_root, env)
        neg_results.append(_assert_rejected("loop_resume_rejects_omitted_sha256_entry", p_omit, ("SEALED_SHA_MANIFEST_MISSING_REQUIRED",)))

        # Loop sealed entry pointing outside run_dir/round_0001 rejected
        xrun_dir, xrun_st = _copy_run_for_neg("loop_cross_run_owner", 1)
        xrun_st["sealed_rounds"][0]["rollout_dir"] = str(src_run_dir / "round_0001" / "rollout-dataset")
        (xrun_dir / "loop_state.json").write_text(json.dumps(xrun_st, indent=2) + "\n", encoding="utf-8")
        p_xrun = _run_cmd([
            str(python_exe), "-B", str(loop_script),
            "--resume-dir", str(xrun_dir),
            "--target-rounds", "1",
        ], repo_root, env)
        neg_results.append(_assert_rejected("loop_resume_rejects_cross_run_sealed_path", p_xrun, ("SEALED_OWNERSHIP_MISMATCH",)))

        # Windows Junction sealed round_0001 rejected even if literal paths match
        if os.name == "nt":
            junc_dir = tmp / "loop_junction_sealed_round"
            junc_dir.mkdir(parents=True, exist_ok=True)
            mk_cp = subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(junc_dir / "round_0001"), str(src_run_dir / "round_0001")],
                capture_output=True,
                text=True,
                check=False,
            )
            if mk_cp.returncode != 0:
                raise AssertionError(f"Failed creating test Windows Junction: {mk_cp.stdout}\n{mk_cp.stderr}")
            try:
                j_st = json.loads((src_run_dir / "loop_state.json").read_text(encoding="utf-8"))
                j_st["run_dir"] = str(junc_dir)
                j_st["sealed_rounds"] = j_st["sealed_rounds"][:1]
                j_st["target_rounds"] = 1
                j_st["latest_sealed_round"] = 1
                j_row = j_st["sealed_rounds"][0]
                for key in ("rollout_dir", "train_dir", "onnx_dir", "checkpoint_path", "onnx_path", "onnx_manifest_path"):
                    j_row[key] = str(junc_dir / Path(j_row[key]).relative_to(src_run_dir))
                j_st["latest_checkpoint_path"] = j_row["checkpoint_path"]
                j_st["latest_checkpoint_sha256"] = j_row["checkpoint_sha256"]
                j_st["latest_onnx_dir"] = j_row["onnx_dir"]
                j_st["latest_onnx_sha256"] = j_row["onnx_sha256"]
                j_st_text = json.dumps(j_st, indent=2) + "\n"
                (junc_dir / "loop_state.json").write_text(j_st_text, encoding="utf-8")
                p_junc = _run_cmd([
                    str(python_exe), "-B", str(loop_script),
                    "--resume-dir", str(junc_dir),
                    "--target-rounds", "1",
                ], repo_root, env)
                neg_results.append(_assert_rejected("loop_resume_rejects_windows_junction_sealed_round", p_junc, ("SEALED_OWNERSHIP_MISMATCH",)))
                if (junc_dir / "loop_state.json").read_text(encoding="utf-8") != j_st_text:
                    raise AssertionError("Rejected junction resume mutated loop_state.json")
            finally:
                subprocess.run(["cmd", "/c", "rmdir", str(junc_dir / "round_0001")], capture_output=True, check=False)

        # Stage timeout kills detached grandchild tree BEFORE lock release (no post-timeout writes)
        tree_root = tmp / "stage_tree_timeout"
        tree_root.mkdir(parents=True, exist_ok=True)
        tree_gate = tree_root / "child-started.txt"
        tree_late = tree_root / "late-write.txt"
        tree_child = tree_root / "late_child.py"
        tree_parent = tree_root / "parent_stage.py"
        tree_child.write_text(
            "from pathlib import Path\nimport sys, time\nr = Path(sys.argv[1])\n"
            "(r / 'child-started.txt').write_text('started')\ntime.sleep(4)\n"
            "(r / 'late-write.txt').write_text('wrote after timeout')\n",
            encoding="utf-8",
        )
        tree_parent.write_text(
            "from pathlib import Path\nimport subprocess, sys, time\nr = Path(sys.argv[1])\n"
            "subprocess.Popen([sys.executable, '-B', str(r / 'late_child.py'), str(r)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)\n"
            "for _ in range(80):\n if (r / 'child-started.txt').exists(): break\n time.sleep(0.05)\ntime.sleep(8)\n",
            encoding="utf-8",
        )
        tree_case = tree_root / "run"
        tree_case.mkdir()
        timed_out_exc = None
        with ppo_loop._acquire_run_dir_lock(tree_case):
            try:
                ppo_loop._run_subprocess_with_heartbeat(
                    [str(python_exe), "-B", str(tree_parent), str(tree_root)],
                    cwd=repo_root,
                    log_path=tree_root / "stage-timeout.log",
                    stage_name="verify_nested_writer",
                    timeout_seconds=1.5,
                    heartbeat_seconds=0.5,
                )
                raise AssertionError("Expected TimeoutError on stage tree timeout")
            except TimeoutError as exc:
                timed_out_exc = str(exc)
        with ppo_loop._acquire_run_dir_lock(tree_case):
            time.sleep(3.5)
        if not tree_gate.exists() or tree_late.exists():
            raise AssertionError(f"Stage descendant survived timeout and wrote late file: started={tree_gate.exists()} late={tree_late.exists()}")
        neg_results.append({"case": "loop_timeout_kills_stage_descendant_tree", "exit_code": 1, "matched": timed_out_exc[:100]})

        # Single-PID kill of parent coordinator (taskkill /PID without /T) kills stage descendants via Win32 Job close
        if os.name == "nt":
            coord_root = tmp / "coord_single_kill"
            coord_root.mkdir(parents=True, exist_ok=True)
            c_gate = coord_root / "child-started.txt"
            c_late = coord_root / "late-write.txt"
            c_child = coord_root / "late_child.py"
            c_coord = coord_root / "coord.py"
            c_run = coord_root / "run"
            c_run.mkdir()
            c_child.write_text(
                "from pathlib import Path\nimport sys, time\nr = Path(sys.argv[1])\n"
                "(r / 'child-started.txt').write_text('started')\ntime.sleep(4)\n"
                "(r / 'late-write.txt').write_text('wrote after coord kill')\n",
                encoding="utf-8",
            )
            c_coord.write_text(
                "import sys\nfrom pathlib import Path\n"
                f"sys.path.insert(0, {repr(str(SCRIPT_DIR))})\n"
                "import run_l1_ppo_loop as loop\nr = Path(sys.argv[1])\n"
                "with loop._acquire_run_dir_lock(r / 'run'):\n"
                "    loop._run_subprocess_with_heartbeat([sys.executable, '-B', str(r / 'late_child.py'), str(r)], "
                "cwd=r, log_path=r / 'coord.log', stage_name='coord_stage', timeout_seconds=30.0, heartbeat_seconds=5.0)\n",
                encoding="utf-8",
            )
            coord_proc = subprocess.Popen([str(python_exe), "-B", str(c_coord), str(coord_root)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(300):
                if c_gate.exists():
                    break
                time.sleep(0.05)
            if not c_gate.exists():
                coord_proc.kill()
                raise AssertionError("Coordinator child did not start in time")
            subprocess.run(["taskkill", "/PID", str(coord_proc.pid), "/F"], capture_output=True, text=True, check=False)
            coord_proc.wait(timeout=10)
            with ppo_loop._acquire_run_dir_lock(c_run):
                time.sleep(4.2)
            if c_late.exists():
                raise AssertionError("Coordinator child survived parent-only kill and wrote late file!")
            neg_results.append({"case": "loop_coordinator_single_kill_kills_stage_tree", "exit_code": 1, "matched": "JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE"})

            # D-3-01 Repro A: Stage spawns late descendant and exits 0 before delayed attach runs
            pa_root = tmp / "pre_attach_exit"
            pa_root.mkdir(parents=True, exist_ok=True)
            pa_gate = pa_root / "descendant-started.txt"
            pa_late = pa_root / "late-write.txt"
            (pa_root / "payload.py").write_text(
                "from pathlib import Path\nimport sys, time\nr = Path(sys.argv[1])\n"
                "(r / 'descendant-started.txt').write_text('entered')\ntime.sleep(4)\n"
                "(r / 'late-write.txt').write_text('wrote after wrapper returned')\n",
                encoding="utf-8",
            )
            (pa_root / "stage.py").write_text(
                "from pathlib import Path\nimport subprocess, sys\nr = Path(sys.argv[1])\n"
                "subprocess.Popen([sys.executable, '-B', str(r / 'payload.py'), str(r)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)\n",
                encoding="utf-8",
            )
            pa_run = pa_root / "run-lock"
            pa_run.mkdir()
            pa_orig_attach = ppo_loop._StageProcessGroup.attach

            def _pa_delayed_attach(self_grp: Any, st_proc: Any) -> Any:
                dl = time.monotonic() + 2.0
                while (st_proc.poll() is None or not pa_gate.exists()) and time.monotonic() < dl:
                    time.sleep(0.02)
                return pa_orig_attach(self_grp, st_proc)

            ppo_loop._StageProcessGroup.attach = _pa_delayed_attach
            try:
                with ppo_loop._acquire_run_dir_lock(pa_run):
                    pa_rc = ppo_loop._run_subprocess_with_heartbeat(
                        [str(python_exe), "-B", str(pa_root / "stage.py"), str(pa_root)],
                        cwd=pa_root,
                        log_path=pa_root / "stage.log",
                        stage_name="pre_attach_exit_check",
                        timeout_seconds=8.0,
                        heartbeat_seconds=1.0,
                    )
            finally:
                ppo_loop._StageProcessGroup.attach = pa_orig_attach
            with ppo_loop._acquire_run_dir_lock(pa_run):
                time.sleep(4.5)
            if not pa_gate.exists() or pa_late.exists():
                raise AssertionError(f"D-3-01 pre-attach exit descendant leaked: started={pa_gate.exists()} late={pa_late.exists()}")
            neg_results.append({"case": "loop_pre_attach_exit_descendant_cleanup", "exit_code": 1, "matched": f"stage_rc={pa_rc}_late_write=False"})

            # D-3-01 Repro B: Native coordinator killed alone while paused inside attach before orig_attach runs
            pbc_root = tmp / "pre_attach_native_kill"
            pbc_root.mkdir(parents=True, exist_ok=True)
            pbc_run = pbc_root / "run-lock"
            pbc_run.mkdir()
            pbc_gate = pbc_root / "before-attach.txt"
            pbc_late = pbc_root / "late-after-coord.txt"
            (pbc_root / "delayed_stage.py").write_text(
                "from pathlib import Path\nimport sys, time\nr = Path(sys.argv[1])\n"
                "time.sleep(4)\n(r / 'late-after-coord.txt').write_text('wrote after coord kill')\n",
                encoding="utf-8",
            )
            (pbc_root / "coord.py").write_text(
                "import os, sys, time\nfrom pathlib import Path\n"
                f"sys.path.insert(0, {repr(str(SCRIPT_DIR))})\n"
                "import run_l1_ppo_loop as loop\nr = Path(sys.argv[1])\n"
                "def paused_attach(self, proc):\n"
                "    (r / 'before-attach.txt').write_text(f'{os.getpid()} {proc.pid}', encoding='utf-8')\n"
                "    time.sleep(12)\n"
                "loop._StageProcessGroup.attach = paused_attach\n"
                "with loop._acquire_run_dir_lock(r / 'run-lock'):\n"
                "    loop._run_subprocess_with_heartbeat([sys.executable, '-B', str(r / 'delayed_stage.py'), str(r)], "
                "cwd=r, log_path=r / 'stage.log', stage_name='pre_attach_native_kill', timeout_seconds=15.0, heartbeat_seconds=1.0)\n",
                encoding="utf-8",
            )
            pbc_proc = subprocess.Popen([str(python_exe), "-B", str(pbc_root / "coord.py"), str(pbc_root)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(300):
                if pbc_gate.exists():
                    break
                time.sleep(0.05)
            if not pbc_gate.exists():
                pbc_proc.kill()
                raise AssertionError("Pre-attach coordinator test did not reach attach gate")
            native_coord_pid = int(pbc_gate.read_text(encoding="utf-8").split()[0])
            subprocess.run(["taskkill", "/PID", str(native_coord_pid), "/F"], capture_output=True, text=True, check=False)
            pbc_proc.wait(timeout=10)
            with ppo_loop._acquire_run_dir_lock(pbc_run):
                time.sleep(4.5)
            if pbc_late.exists():
                raise AssertionError("D-3-01 writer survived coordinator-only stop during launch-to-attach window!")
            neg_results.append({"case": "loop_pre_attach_coordinator_native_kill", "exit_code": 1, "matched": "JOB_ATTACHED_CREATE_SUSPENDED"})

            # D-4-01: CreateProcess atomic PROC_THREAD_ATTRIBUTE_JOB_LIST prevents orphaned CREATE_SUSPENDED child when coordinator stops inside attach_handle
            sus_root = tmp / "create_to_attach_suspended"
            sus_root.mkdir(parents=True, exist_ok=True)
            sus_run = sus_root / "run-lock"
            sus_run.mkdir()
            sus_gate = sus_root / "just-created.json"
            sus_ran = sus_root / "stage-ran.txt"
            (sus_root / "sus_coord.py").write_text(
                "import json, os, sys, time\nfrom pathlib import Path\n"
                f"sys.path.insert(0, {repr(str(SCRIPT_DIR))})\n"
                "import run_l1_ppo_loop as loop\nr = Path(sys.argv[1])\n"
                "def delay_attach_handle(self, handle, pid):\n"
                "    (r / 'just-created.json').write_text(json.dumps({'coordinator': os.getpid(), 'stage': pid}), encoding='utf-8')\n"
                "    time.sleep(14)\n"
                "loop._StageProcessGroup.attach_handle = delay_attach_handle\n"
                "with loop._acquire_run_dir_lock(r / 'run-lock'):\n"
                "    loop._run_subprocess_with_heartbeat([sys.executable, '-B', '-c', "
                "'from pathlib import Path; import sys; Path(sys.argv[1]).write_text(\"entered\")', str(r / 'stage-ran.txt')], "
                "cwd=r, log_path=r / 'stage.log', stage_name='suspended_atomic_job', timeout_seconds=15.0, heartbeat_seconds=1.0)\n",
                encoding="utf-8",
            )
            sus_k32 = ppo_loop._k32
            sus_proc = subprocess.Popen([str(python_exe), "-B", str(sus_root / "sus_coord.py"), str(sus_root)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(300):
                if sus_gate.exists():
                    break
                time.sleep(0.05)
            if not sus_gate.exists():
                sus_proc.kill()
                raise AssertionError("D-4-01 suspended stage test did not reach attach_handle gate")
            sus_ids = json.loads(sus_gate.read_text(encoding="utf-8"))
            sus_h = sus_k32.OpenProcess(0x00100001, False, int(sus_ids["stage"]))
            if not sus_h:
                sus_proc.kill()
                raise AssertionError("D-4-01 OpenProcess failed on spawned suspended child")
            try:
                subprocess.run(["taskkill", "/PID", str(sus_ids["coordinator"]), "/F"], capture_output=True, text=True, check=False)
                sus_proc.wait(timeout=10)
                with ppo_loop._acquire_run_dir_lock(sus_run):
                    sus_wait_rc = int(sus_k32.WaitForSingleObject(sus_h, 1500))
                if sus_wait_rc != 0 or sus_ran.exists():
                    if sus_wait_rc == 258:
                        sus_k32.TerminateProcess(sus_h, 99)
                    raise AssertionError(f"D-4-01 suspended child survived coordinator kill: wait_rc={sus_wait_rc}, user_code_ran={sus_ran.exists()}")
            finally:
                sus_k32.CloseHandle(sus_h)
            neg_results.append({"case": "loop_create_to_attach_atomic_job_reaps_suspended_stage", "exit_code": 1, "matched": "PROC_THREAD_ATTRIBUTE_JOB_LIST"})

        # --overall-timeout-seconds 2 bounds --stage-timeout-seconds 0
        ov_root = tmp / "overall_bounds_zero_stage"
        ov_root.mkdir(parents=True, exist_ok=True)
        ov_sleeper = ov_root / "sleeper.py"
        ov_sleeper.write_text("import sys, time\ntime.sleep(6)\nprint('BAD_EXCEEDED_BUDGET')\nsys.exit(17)\n", encoding="utf-8")
        ov_runner = ppo_loop._run_subprocess_with_heartbeat
        ov_orig_argv = list(sys.argv)
        ov_seen_timeouts: List[float] = []

        def _ov_controlled(_cmd: Any, **kw: Any) -> int:
            ov_seen_timeouts.append(float(kw["timeout_seconds"]))
            return ov_runner([str(python_exe), "-B", str(ov_sleeper)], **kw)

        ppo_loop._run_subprocess_with_heartbeat = _ov_controlled
        try:
            sys.argv = [
                "run_l1_ppo_loop.py",
                "--run-dir", str(ov_root / "run"),
                "--target-rounds", "1",
                "--init-bc-checkpoint", str(bc_ckpt),
                "--init-onnx-dir", str(bc_onnx_dir),
                "--stage-timeout-seconds", "0",
                "--overall-timeout-seconds", "2",
                "--heartbeat-seconds", "0.5",
            ]
            ov_t0 = time.monotonic()
            ov_rc = ppo_loop.main()
            ov_elapsed = time.monotonic() - ov_t0
        finally:
            ppo_loop._run_subprocess_with_heartbeat = ov_runner
            sys.argv = ov_orig_argv
        if ov_rc == 0 or not ov_seen_timeouts or ov_seen_timeouts[0] <= 0.0 or ov_elapsed > 5.0:
            raise AssertionError(f"Overall timeout failed to bound zero stage timeout: rc={ov_rc}, seen={ov_seen_timeouts}, elapsed={ov_elapsed}")
        neg_results.append({"case": "loop_overall_timeout_bounds_zero_stage_timeout", "exit_code": ov_rc, "matched": f"bounded_timeout={ov_seen_timeouts[0]:.2f}s"})

        # Same-second repeated quarantine produces distinct unique dirs cleanly (never nesting or raising shutil.Error)
        dup_q_dir = tmp / "same_second_quarantine"
        dup_q_dir.mkdir(parents=True, exist_ok=True)
        real_dt = dt.datetime

        class _FrozenDt(real_dt):
            @classmethod
            def now(cls, tz=None):
                return cls(2026, 12, 7, 8, 0, 0, tzinfo=tz)

        ppo_loop.dt.datetime = _FrozenDt
        q_paths: List[str] = []
        try:
            for qi in range(3):
                rp = dup_q_dir / "round_0002"
                rp.mkdir()
                (rp / "attempt.txt").write_text(str(qi), encoding="utf-8")
                qp = ppo_loop._quarantine_unsealed_round(dup_q_dir, 2)
                if qp is None or (qp / "round_0002" / "round_0002").exists():
                    raise AssertionError(f"Invalid quarantine dir on attempt {qi}: {qp}")
                q_paths.append(str(qp.relative_to(dup_q_dir)))
        finally:
            ppo_loop.dt.datetime = real_dt
        if len(set(q_paths)) != 3:
            raise AssertionError(f"Quarantine dirs collided under frozen clock: {q_paths}")
        positive_resilience_checks = {
            "loop_quarantine_same_second_unique": {
                "status": "PASS",
                "attempts": 3,
                "unique_dirs": q_paths,
            }
        }

        # Seed denominator mismatch (config rounds_per_iter=13 vs actual 12) rejected
        denom_dir, denom_st = _copy_run_for_neg("seed_denom_mismatch", 2)
        denom_st["config"]["rounds_per_iter"] = 13
        (denom_dir / "loop_state.json").write_text(json.dumps(denom_st, indent=2) + "\n", encoding="utf-8")
        try:
            check_seed_isolation(denom_dir, target_rounds=2, expected_rounds_per_iter=13)
        except AssertionError as exc:
            neg_results.append({"case": "seed_isolation_rejects_rounds_per_iter_mismatch", "exit_code": 1, "matched": str(exc)[:120]})
        else:
            raise AssertionError("check_seed_isolation accepted mismatched rounds_per_iter=13 vs actual 12!")

        # 21. Real .NET truncated rollout (--ppo-truncation-mode mixed) processed by train_l1_ppo.py
        trunc_ds_dir = tmp / "ppo_truncated_mixed_ds"
        p_trunc_exp = _run_cmd([
            str(dotnet_exe), "exec", str(runner_dll),
            "--export-dataset",
            "--output", str(trunc_ds_dir),
            "--rounds", "3",
            "--seed", "2026120790",
            "--seat-profiles", "onnx-cpu,baseline-basic,baseline-basic,baseline-basic",
            "--character-ids", "octopus,octopus,octopus,octopus",
            "--disable-ai-cheats",
            "--authorized-seats", "0",
            "--shard-max-samples", "4096",
            "--split-ratios", "1.0,0.0,0.0",
            "--export-workers", "1",
            "--model-dir", str(r1_onnx_dir),
            "--ppo-sample-seed", "2026120791",
            "--ppo-truncation-mode", "mixed",
            "--round-timeout-seconds", "60",
            "--overall-timeout-minutes", "5",
        ], repo_root, env)
        if p_trunc_exp.returncode != 0:
            raise AssertionError(f"Truncated PPO rollout export failed: {p_trunc_exp.stdout}\n{p_trunc_exp.stderr}")

        trunc_train_out = tmp / "ppo_truncated_train_out"
        p_trunc_train = _run_cmd([
            str(python_exe), "-B", str(train_script),
            "--resume-checkpoint", str(r1_ckpt),
            "--sampling-onnx-dir", str(r1_onnx_dir),
            "--ppo-dataset", str(trunc_ds_dir),
            "--expected-sampling-seed", "2026120791",
            "--splits", "train",
            "--allow-no-terminal",
            "--min-truncated-trajectories", "2",
            "--ppo-epochs", "1",
            "--minibatch-size", "64",
            "--output-dir", str(trunc_train_out),
        ], repo_root, env)
        if p_trunc_train.returncode != 0:
            raise AssertionError(f"Truncated PPO training failed: {p_trunc_train.stdout}\n{p_trunc_train.stderr}")
        trunc_summary = json.loads((trunc_train_out / "ppo_round_summary.json").read_text(encoding="utf-8"))
        trunc_ckpt_published = (trunc_train_out / trunc_summary["checkpoint"]["file"]).is_file()
        if not trunc_ckpt_published:
            raise AssertionError("Truncated PPO training succeeded without publishing checkpoint")

        # Parity negative tests (when --resumed-run-dir is supplied)
        if args.resumed_run_dir is not None:
            res_orig = args.resumed_run_dir.resolve()

            def _copy_resumed_for_parity_neg(name: str) -> Path:
                dst = tmp / name
                dst.mkdir(parents=True, exist_ok=True)
                rs = json.loads((res_orig / "loop_state.json").read_text(encoding="utf-8"))
                rs["run_dir"] = str(dst)
                for r_i, row in enumerate(rs["sealed_rounds"], start=1):
                    rd = f"round_{r_i:04d}"
                    shutil.copytree(res_orig / rd, dst / rd)
                    for key in ("rollout_dir", "train_dir", "onnx_dir", "checkpoint_path", "onnx_path", "onnx_manifest_path"):
                        row[key] = str(dst / Path(row[key]).relative_to(res_orig))
                if (res_orig / "interrupted_attempts").is_dir():
                    shutil.copytree(res_orig / "interrupted_attempts", dst / "interrupted_attempts")
                    for log_p in (dst / "interrupted_attempts").rglob("*.log"):
                        log_p.write_text(
                            log_p.read_text(encoding="utf-8", errors="replace").replace(str(res_orig), str(dst)),
                            encoding="utf-8",
                        )
                    for st_p in (dst / "interrupted_attempts").rglob("*.state.json"):
                        st_doc = json.loads(st_p.read_text(encoding="utf-8"))
                        if isinstance(st_doc.get("input_binding"), dict) and "run_dir" in st_doc["input_binding"]:
                            st_doc["input_binding"]["run_dir"] = str(dst)
                        if isinstance(st_doc.get("command"), list):
                            st_doc["command"] = [str(c).replace(str(res_orig), str(dst)) for c in st_doc["command"]]
                        st_p.write_text(json.dumps(st_doc, indent=2) + "\n", encoding="utf-8")
                if (res_orig / "external_interruption_receipts").is_dir():
                    shutil.copytree(res_orig / "external_interruption_receipts", dst / "external_interruption_receipts")
                    for rcpt_p in (dst / "external_interruption_receipts").glob("attempt_*.json"):
                        rcpt_doc = json.loads(rcpt_p.read_text(encoding="utf-8"))
                        rcpt_doc["run_dir"] = str(dst)
                        rcpt_p.write_text(json.dumps(rcpt_doc, indent=2) + "\n", encoding="utf-8")
                for rec in rs.get("interruption_recoveries", []):
                    q = rec.get("quarantined_partial_dir")
                    if q:
                        rec["quarantined_partial_dir"] = str(dst / Path(q).relative_to(res_orig))
                last = rs["sealed_rounds"][-1]
                rs["latest_checkpoint_path"] = last["checkpoint_path"]
                rs["latest_checkpoint_sha256"] = last["checkpoint_sha256"]
                rs["latest_onnx_dir"] = last["onnx_dir"]
                rs["latest_onnx_sha256"] = last["onnx_sha256"]
                (dst / "loop_state.json").write_text(json.dumps(rs, indent=2) + "\n", encoding="utf-8")
                return dst

            def _assert_parity_raises(case_name: str, fn: Any, expected_substr: str = "") -> None:
                try:
                    fn()
                except (AssertionError, ppo_loop.PpoLoopError) as exc:
                    msg = str(exc)
                    if expected_substr and expected_substr not in msg:
                        raise AssertionError(f"Parity negative case {case_name} raised wrong error: {msg}") from exc
                    neg_results.append({"case": case_name, "exit_code": 1, "matched": msg.splitlines()[0][:120]})
                    return
                raise AssertionError(f"Parity negative case {case_name} unexpectedly succeeded!")

            # Empty reference_outputs.samples (even if re-manifested & re-sealed locally)
            p_empty_ref_dir = _copy_resumed_for_parity_neg("parity_empty_ref")
            onnx_e_dir = p_empty_ref_dir / f"round_{args.target_rounds:04d}" / "exported-onnx"
            ref_e = onnx_e_dir / "reference_outputs.v1.json"
            doc_e = json.loads(ref_e.read_text(encoding="utf-8"))
            doc_e["samples"] = []
            ref_e.write_text(json.dumps(doc_e, indent=2) + "\n", encoding="utf-8")
            man_e_p = onnx_e_dir / "model_manifest.v1.json"
            man_e = json.loads(man_e_p.read_text(encoding="utf-8"))
            man_e["reference_outputs"]["sha256"] = _sha256_file(ref_e)
            man_e_p.write_text(json.dumps(man_e, indent=2) + "\n", encoding="utf-8")
            st_e_p = p_empty_ref_dir / "loop_state.json"
            st_e = json.loads(st_e_p.read_text(encoding="utf-8"))
            st_e["sealed_rounds"][args.target_rounds - 1]["onnx_manifest_sha256"] = _sha256_file(man_e_p)
            st_e_p.write_text(json.dumps(st_e, indent=2) + "\n", encoding="utf-8")
            (onnx_e_dir / "sha256.txt").write_text(
                "\n".join(
                    f"{_sha256_file(onnx_e_dir / fn)}  {fn}"
                    for fn in (man_e["onnx_artifact"]["file"], "reference_outputs.v1.json", "model_manifest.v1.json")
                ) + "\n",
                encoding="utf-8",
            )
            _assert_parity_raises(
                "parity_rejects_empty_reference_outputs",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_empty_ref_dir, args.target_rounds),
                "Reference output samples empty or incomplete",
            )

            # Dropped / reordered sample ID in reference_outputs (even if re-manifested & re-sealed locally!)
            p_reorder_dir = _copy_resumed_for_parity_neg("parity_reorder_ref")
            onnx_r_dir = p_reorder_dir / f"round_{args.target_rounds:04d}" / "exported-onnx"
            ref_r = onnx_r_dir / "reference_outputs.v1.json"
            doc_r = json.loads(ref_r.read_text(encoding="utf-8"))
            doc_r["samples"][0], doc_r["samples"][1] = doc_r["samples"][1], doc_r["samples"][0]
            ref_r.write_text(json.dumps(doc_r, indent=2) + "\n", encoding="utf-8")
            man_r_p = onnx_r_dir / "model_manifest.v1.json"
            man_r = json.loads(man_r_p.read_text(encoding="utf-8"))
            man_r["reference_outputs"]["sha256"] = _sha256_file(ref_r)
            man_r_p.write_text(json.dumps(man_r, indent=2) + "\n", encoding="utf-8")
            st_r_p = p_reorder_dir / "loop_state.json"
            st_r = json.loads(st_r_p.read_text(encoding="utf-8"))
            st_r["sealed_rounds"][args.target_rounds - 1]["onnx_manifest_sha256"] = _sha256_file(man_r_p)
            st_r_p.write_text(json.dumps(st_r, indent=2) + "\n", encoding="utf-8")
            (onnx_r_dir / "sha256.txt").write_text(
                "\n".join(
                    f"{_sha256_file(onnx_r_dir / fn)}  {fn}"
                    for fn in (man_r["onnx_artifact"]["file"], "reference_outputs.v1.json", "model_manifest.v1.json")
                ) + "\n",
                encoding="utf-8",
            )
            _assert_parity_raises("parity_rejects_reordered_reference_samples", lambda: compare_continuous_vs_resumed(src_run_dir, p_reorder_dir, args.target_rounds))

            # NaN in reference_outputs (even if re-manifested locally)
            p_nan_dir = _copy_resumed_for_parity_neg("parity_nan_ref")
            onnx_n_dir = p_nan_dir / f"round_{args.target_rounds:04d}" / "exported-onnx"
            ref_n = onnx_n_dir / "reference_outputs.v1.json"
            doc_n = json.loads(ref_n.read_text(encoding="utf-8"))
            doc_n["samples"][0]["outputs"]["value"]["values"][0] = float("nan")
            ref_n.write_text(json.dumps(doc_n, indent=2) + "\n", encoding="utf-8")
            man_n_p = onnx_n_dir / "model_manifest.v1.json"
            man_n = json.loads(man_n_p.read_text(encoding="utf-8"))
            man_n["reference_outputs"]["sha256"] = _sha256_file(ref_n)
            man_n_p.write_text(json.dumps(man_n, indent=2) + "\n", encoding="utf-8")
            st_n_p = p_nan_dir / "loop_state.json"
            st_n = json.loads(st_n_p.read_text(encoding="utf-8"))
            st_n["sealed_rounds"][args.target_rounds - 1]["onnx_manifest_sha256"] = _sha256_file(man_n_p)
            st_n_p.write_text(json.dumps(st_n, indent=2) + "\n", encoding="utf-8")
            (onnx_n_dir / "sha256.txt").write_text(
                "\n".join(
                    f"{_sha256_file(onnx_n_dir / fn)}  {fn}"
                    for fn in (man_n["onnx_artifact"]["file"], "reference_outputs.v1.json", "model_manifest.v1.json")
                ) + "\n",
                encoding="utf-8",
            )
            _assert_parity_raises("parity_rejects_nan_reference_output", lambda: compare_continuous_vs_resumed(src_run_dir, p_nan_dir, args.target_rounds))

            # Missing interruption evidence in resumed loop_state.json
            p_no_int_dir = _copy_resumed_for_parity_neg("parity_no_interrupt_evidence")
            st_ni_p = p_no_int_dir / "loop_state.json"
            st_ni = json.loads(st_ni_p.read_text(encoding="utf-8"))
            st_ni["interruption_recoveries"] = []
            st_ni_p.write_text(json.dumps(st_ni, indent=2) + "\n", encoding="utf-8")
            _assert_parity_raises("parity_rejects_missing_interruption_evidence", lambda: compare_continuous_vs_resumed(src_run_dir, p_no_int_dir, args.target_rounds))

            # Copied continuous run + unrelated placeholder file in interrupted_attempts rejected
            p_ph_dir = _copy_resumed_for_parity_neg("parity_placeholder_interruption")
            if (p_ph_dir / "interrupted_attempts").is_dir():
                shutil.rmtree(p_ph_dir / "interrupted_attempts")
            ph_att = p_ph_dir / "interrupted_attempts" / "unrelated"
            ph_att.mkdir(parents=True, exist_ok=True)
            (ph_att / "placeholder.txt").write_text("No round directory, sampler, or interrupted process.", encoding="utf-8")
            st_ph_p = p_ph_dir / "loop_state.json"
            st_ph = json.loads(st_ph_p.read_text(encoding="utf-8"))
            st_ph["interruption_recoveries"] = [{
                "status": "RECOVERED_AFTER_INTERRUPTION",
                "resumed_from_sealed_round": 1,
                "target_round_restarted": 2,
                "quarantined_partial_dir": str(ph_att),
            }]
            st_ph_p.write_text(json.dumps(st_ph, indent=2) + "\n", encoding="utf-8")
            _assert_parity_raises("parity_rejects_placeholder_interruption_evidence", lambda: compare_continuous_vs_resumed(src_run_dir, p_ph_dir, args.target_rounds))

            # Quarantined attempt with rollout log bound to DIFFERENT run/round rejected
            p_wr_dir = _copy_resumed_for_parity_neg("parity_wrong_rollout_log_binding")
            wr_q = Path(json.loads((p_wr_dir / "loop_state.json").read_text(encoding="utf-8"))["interruption_recoveries"][0]["quarantined_partial_dir"])
            wr_log = wr_q / "round_0002" / "logs" / "01-rollout.log"
            wr_log.write_text("COMMAND: dotnet exec runner.dll --export-dataset --output C:\\other\\run\\round_0099\\rollout-dataset\nCWD: .\n", encoding="utf-8")
            _assert_parity_raises("parity_rejects_wrong_round_rollout_log_evidence", lambda: compare_continuous_vs_resumed(src_run_dir, p_wr_dir, args.target_rounds))

            # D-3-02 Case 1: Genuine .NET failed non-zero rollout (missing --model-dir) must NOT be classified as interrupted_mid_stage
            p_fail_ro_dir = _copy_resumed_for_parity_neg("parity_failed_nonzero_rollout")
            for sub_clean in ("interrupted_attempts", "external_interruption_receipts"):
                if (p_fail_ro_dir / sub_clean).is_dir():
                    shutil.rmtree(p_fail_ro_dir / sub_clean)
            fr_attempt = p_fail_ro_dir / "interrupted_attempts" / "round_0002_20261207T090000_000001Z_0001"
            fr_log = fr_attempt / "round_0002" / "logs" / "01-rollout.log"
            fr_st_doc = json.loads((p_fail_ro_dir / "loop_state.json").read_text(encoding="utf-8"))
            fr_cfg = fr_st_doc["config"]
            fr_cmd = [
                fr_cfg["dotnet_exe"], "exec", fr_cfg["runner_dll"],
                "--export-dataset",
                "--output", str(p_fail_ro_dir / "round_0002" / "rollout-dataset"),
                "--seed", str(int(fr_cfg["base_seed"]) + int(fr_cfg["seed_stride"])),
                "--ppo-sample-seed", str(int(fr_cfg["base_sample_seed"]) + int(fr_cfg["seed_stride"])),
                "--rounds", str(int(fr_cfg["rounds_per_iter"])),
                "--seat-profiles", str(fr_cfg["seat_profiles"]),
                "--disable-ai-cheats",
                "--model-dir", str(tmp / "nonexistent_absent_model_dir"),
            ]
            fr_rc = ppo_loop._run_subprocess_with_heartbeat(
                fr_cmd,
                cwd=repo_root,
                log_path=fr_log,
                stage_name="round_2:rollout",
                timeout_seconds=15.0,
                heartbeat_seconds=5.0,
                env=env,
                attempt_meta={"run_dir": str(p_fail_ro_dir), "round": 2, "stage": "rollout"},
            )
            if fr_rc == 0:
                raise AssertionError("Expected .NET missing model directory rollout to exit non-zero")
            fr_st_doc["interruption_recoveries"] = [{
                "status": "RECOVERED_AFTER_INTERRUPTION",
                "resumed_from_sealed_round": 1,
                "target_round_restarted": 2,
                "quarantined_partial_dir": str(fr_attempt),
                "recovered_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
            }]
            (p_fail_ro_dir / "loop_state.json").write_text(json.dumps(fr_st_doc, indent=2) + "\n", encoding="utf-8")
            fr_cls = _verify_interruption_recovery_record(p_fail_ro_dir, fr_st_doc, fr_st_doc["interruption_recoveries"][0], target_round=args.target_rounds)
            if fr_cls["kind"] != "failed_stage_retry" or fr_cls.get("native_exit_code") != fr_rc:
                raise AssertionError(f"Expected exact failed_stage_retry with native_exit_code={fr_rc}, got {fr_cls}")
            _assert_parity_raises(
                "parity_rejects_failed_nonzero_rollout_attempt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_fail_ro_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # D-4-02 Case A: Genuine timed_out stage (native exit 1) MUST classify strictly as timed_out (not failed_stage_retry)
            p_to_dir = _copy_resumed_for_parity_neg("parity_timed_out_rollout")
            for sub_clean in ("interrupted_attempts", "external_interruption_receipts"):
                if (p_to_dir / sub_clean).is_dir():
                    shutil.rmtree(p_to_dir / sub_clean)
            to_attempt = p_to_dir / "interrupted_attempts" / "round_0002_20261207T090100_000001Z_0001"
            to_log = to_attempt / "round_0002" / "logs" / "01-rollout.log"
            to_st_doc = json.loads((p_to_dir / "loop_state.json").read_text(encoding="utf-8"))
            to_cfg = to_st_doc["config"]
            to_cmd = [
                str(python_exe), "-B", "-c",
                "import time; time.sleep(8)",
                "--export-dataset",
                "--output", str(p_to_dir / "round_0002" / "rollout-dataset"),
                "--seed", str(int(to_cfg["base_seed"]) + int(to_cfg["seed_stride"])),
                "--ppo-sample-seed", str(int(to_cfg["base_sample_seed"]) + int(to_cfg["seed_stride"])),
                "--rounds", str(int(to_cfg["rounds_per_iter"])),
            ]
            try:
                ppo_loop._run_subprocess_with_heartbeat(
                    to_cmd,
                    cwd=repo_root,
                    log_path=to_log,
                    stage_name="round_2:rollout",
                    timeout_seconds=1.0,
                    heartbeat_seconds=0.5,
                    env=env,
                    attempt_meta={"run_dir": str(p_to_dir), "round": 2, "stage": "rollout"},
                )
                raise AssertionError("Expected 1s stage timeout to raise TimeoutError")
            except TimeoutError:
                pass
            to_st_doc["interruption_recoveries"] = [{
                "status": "RECOVERED_AFTER_INTERRUPTION",
                "resumed_from_sealed_round": 1,
                "target_round_restarted": 2,
                "quarantined_partial_dir": str(to_attempt),
                "recovered_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
            }]
            to_cls = _verify_interruption_recovery_record(p_to_dir, to_st_doc, to_st_doc["interruption_recoveries"][0], target_round=args.target_rounds)
            if to_cls["kind"] != "timed_out" or to_cls.get("native_exit_code") != 1:
                raise AssertionError(f"Expected exact timed_out with preserved native_exit_code=1, got {to_cls}")
            (p_to_dir / "loop_state.json").write_text(json.dumps(to_st_doc, indent=2) + "\n", encoding="utf-8")
            _assert_parity_raises(
                "parity_classifies_and_rejects_timed_out_attempt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_to_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # D-4-02 Case B: Genuine aborted/cancelled stage (native exit 1) MUST classify strictly as aborted (not failed_stage_retry)
            p_ab_dir = _copy_resumed_for_parity_neg("parity_aborted_rollout")
            for sub_clean in ("interrupted_attempts", "external_interruption_receipts"):
                if (p_ab_dir / sub_clean).is_dir():
                    shutil.rmtree(p_ab_dir / sub_clean)
            ab_attempt = p_ab_dir / "interrupted_attempts" / "round_0002_20261207T090200_000001Z_0001"
            ab_log = ab_attempt / "round_0002" / "logs" / "01-rollout.log"
            ab_st_doc = json.loads((p_ab_dir / "loop_state.json").read_text(encoding="utf-8"))
            ab_cfg = ab_st_doc["config"]
            ab_cmd = [
                str(python_exe), "-B", "-c",
                "import time; time.sleep(8)",
                "--export-dataset",
                "--output", str(p_ab_dir / "round_0002" / "rollout-dataset"),
                "--seed", str(int(ab_cfg["base_seed"]) + int(ab_cfg["seed_stride"])),
                "--ppo-sample-seed", str(int(ab_cfg["base_sample_seed"]) + int(ab_cfg["seed_stride"])),
                "--rounds", str(int(ab_cfg["rounds_per_iter"])),
            ]
            ab_orig_sleep = ppo_loop.time.sleep

            def _ab_cancel_sleep(sec: float) -> None:
                ab_orig_sleep(sec)
                raise KeyboardInterrupt("simulated caller cancel")

            ppo_loop.time.sleep = _ab_cancel_sleep
            try:
                try:
                    ppo_loop._run_subprocess_with_heartbeat(
                        ab_cmd,
                        cwd=repo_root,
                        log_path=ab_log,
                        stage_name="round_2:rollout",
                        timeout_seconds=10.0,
                        heartbeat_seconds=1.0,
                        env=env,
                        attempt_meta={"run_dir": str(p_ab_dir), "round": 2, "stage": "rollout"},
                    )
                    raise AssertionError("Expected simulated cancel KeyboardInterrupt")
                except KeyboardInterrupt:
                    pass
            finally:
                ppo_loop.time.sleep = ab_orig_sleep
            ab_st_doc["interruption_recoveries"] = [{
                "status": "RECOVERED_AFTER_INTERRUPTION",
                "resumed_from_sealed_round": 1,
                "target_round_restarted": 2,
                "quarantined_partial_dir": str(ab_attempt),
                "recovered_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
            }]
            ab_cls = _verify_interruption_recovery_record(p_ab_dir, ab_st_doc, ab_st_doc["interruption_recoveries"][0], target_round=args.target_rounds)
            if ab_cls["kind"] != "aborted" or ab_cls.get("native_exit_code") != 1:
                raise AssertionError(f"Expected exact aborted with preserved native_exit_code=1, got {ab_cls}")
            (p_ab_dir / "loop_state.json").write_text(json.dumps(ab_st_doc, indent=2) + "\n", encoding="utf-8")
            _assert_parity_raises(
                "parity_classifies_and_rejects_aborted_attempt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_ab_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # D-3-02 Case 2: Unstarted command-only log (no state JSON / no runtime lines) must NOT pass as interrupted_mid_stage
            p_cmd_only_dir = _copy_resumed_for_parity_neg("parity_unstarted_cmd_only")
            if (p_cmd_only_dir / "external_interruption_receipts").is_dir():
                shutil.rmtree(p_cmd_only_dir / "external_interruption_receipts")
            co_q = Path(json.loads((p_cmd_only_dir / "loop_state.json").read_text(encoding="utf-8"))["interruption_recoveries"][0]["quarantined_partial_dir"])
            co_logs = co_q / "round_0002" / "logs"
            co_st_p = co_logs / "01-rollout.state.json"
            if co_st_p.exists():
                co_st_p.unlink()
            co_cfg = json.loads((p_cmd_only_dir / "loop_state.json").read_text(encoding="utf-8"))["config"]
            (co_logs / "01-rollout.log").write_text(
                f"COMMAND: dotnet exec runner.dll --export-dataset --output {p_cmd_only_dir / 'round_0002' / 'rollout-dataset'} "
                f"--seed {int(co_cfg['base_seed']) + int(co_cfg['seed_stride'])} "
                f"--ppo-sample-seed {int(co_cfg['base_sample_seed']) + int(co_cfg['seed_stride'])} "
                f"--rounds {int(co_cfg['rounds_per_iter'])}\nCWD: {repo_root}\n",
                encoding="utf-8",
            )
            _assert_parity_raises(
                "parity_rejects_unstarted_command_only_attempt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_cmd_only_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # D-3-02 Case 3: Running state missing terminal record WITHOUT bound external interruption receipt must NOT pass
            p_no_rcpt_dir = _copy_resumed_for_parity_neg("parity_missing_terminal_without_receipt")
            if (p_no_rcpt_dir / "external_interruption_receipts").is_dir():
                shutil.rmtree(p_no_rcpt_dir / "external_interruption_receipts")
            _assert_parity_raises(
                "parity_rejects_missing_terminal_without_receipt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_no_rcpt_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # D-3-02 Case 4: Failed/timed-out train_ppo and export_onnx also classify uniformly (never interrupted_mid_stage)
            p_fail_tr_dir = _copy_resumed_for_parity_neg("parity_failed_train_nonzero")
            if (p_fail_tr_dir / "external_interruption_receipts").is_dir():
                shutil.rmtree(p_fail_tr_dir / "external_interruption_receipts")
            ft_q = Path(json.loads((p_fail_tr_dir / "loop_state.json").read_text(encoding="utf-8"))["interruption_recoveries"][0]["quarantined_partial_dir"])
            ft_round = ft_q / "round_0002"
            shutil.copytree(src_run_dir / "round_0002" / "rollout-dataset", ft_round / "rollout-dataset", dirs_exist_ok=True)
            ft_ro_log = ft_round / "logs" / "01-rollout.log"
            ft_ro_log.write_text(ft_ro_log.read_text(encoding="utf-8") + "\ndataset_export_done\n", encoding="utf-8")
            (ft_round / "logs" / "02-train-ppo.log").write_text(
                f"COMMAND: python -B train_l1_ppo.py --ppo-dataset {p_fail_tr_dir / 'round_0002' / 'rollout-dataset'} --output-dir {p_fail_tr_dir / 'round_0002' / 'train'}\n"
                "STAGE_TERMINAL: status=timed_out exit_code=None\n",
                encoding="utf-8",
            )
            ppo_loop._atomic_write_json(
                ft_round / "logs" / "02-train-ppo.state.json",
                {
                    "schema_version": "l1_ppo_stage_attempt_v1",
                    "attempt_id": "synthetic-train-timeout",
                    "stage_name": "round_2:train_ppo",
                    "coordinator_pid": os.getpid(),
                    "child_pid": 99999,
                    "status": "timed_out",
                    "exit_code": None,
                    "started_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
                    "finished_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
                    "input_binding": {"run_dir": str(p_fail_tr_dir), "round": 2, "stage": "train_ppo"},
                },
            )
            _assert_parity_raises(
                "parity_rejects_failed_or_timed_out_train_attempt",
                lambda: compare_continuous_vs_resumed(src_run_dir, p_fail_tr_dir, args.target_rounds),
                "no actual mid-stage interrupted attempt",
            )

            # Optimizer param_groups drift between continuous and resumed checkpoints (even if self-rebound!)
            p_opt_drift_dir = _copy_resumed_for_parity_neg("parity_opt_pg_drift")
            r_train_d = p_opt_drift_dir / f"round_{args.target_rounds:04d}" / "train"
            r_ckpt_d = r_train_d / f"checkpoint_ppo_r{args.target_rounds:04d}.pt"
            d_obj = torch.load(r_ckpt_d, map_location="cpu", weights_only=False)
            d_obj["optimizer_config"]["lr"] = 0.9
            d_obj["optimizer_state_dict"]["param_groups"][0]["lr"] = 0.9
            torch.save(d_obj, r_ckpt_d)
            d_ckpt_sha = _sha256_file(r_ckpt_d)
            d_sum_p = r_train_d / "ppo_round_summary.json"
            d_sum = json.loads(d_sum_p.read_text(encoding="utf-8"))
            d_sum["checkpoint"]["sha256"] = d_ckpt_sha
            d_sum_p.write_text(json.dumps(d_sum, indent=2) + "\n", encoding="utf-8")
            (r_train_d / "sha256.txt").write_text(
                f"{d_ckpt_sha}  {r_ckpt_d.name}\n{_sha256_file(d_sum_p)}  ppo_round_summary.json\n",
                encoding="utf-8",
            )
            d_onnx_dir = p_opt_drift_dir / f"round_{args.target_rounds:04d}" / "exported-onnx"
            d_man_p = d_onnx_dir / "model_manifest.v1.json"
            d_man = json.loads(d_man_p.read_text(encoding="utf-8"))
            d_man["source_checkpoint"]["sha256"] = d_ckpt_sha
            d_man_p.write_text(json.dumps(d_man, indent=2) + "\n", encoding="utf-8")
            (d_onnx_dir / "sha256.txt").write_text(
                "\n".join(
                    f"{_sha256_file(d_onnx_dir / fn)}  {fn}"
                    for fn in (d_man["onnx_artifact"]["file"], d_man["reference_outputs"]["file"], "model_manifest.v1.json")
                ) + "\n",
                encoding="utf-8",
            )
            d_st_p = p_opt_drift_dir / "loop_state.json"
            d_st = json.loads(d_st_p.read_text(encoding="utf-8"))
            d_st["sealed_rounds"][args.target_rounds - 1]["checkpoint_sha256"] = d_ckpt_sha
            d_st["sealed_rounds"][args.target_rounds - 1]["onnx_manifest_sha256"] = _sha256_file(d_man_p)
            d_st["latest_checkpoint_sha256"] = d_ckpt_sha
            d_st_p.write_text(json.dumps(d_st, indent=2) + "\n", encoding="utf-8")
            _assert_parity_raises("parity_rejects_optimizer_param_group_drift", lambda: compare_continuous_vs_resumed(src_run_dir, p_opt_drift_dir, args.target_rounds))

    seed_iso = check_seed_isolation(
        args.run_dir.resolve(),
        target_rounds=args.target_rounds,
        expected_rounds_per_iter=args.rounds_per_iter,
    )

    parity_cmp: Dict[str, Any]
    verification_scope: str
    if args.resumed_run_dir is not None:
        verification_scope = "full_with_resume_comparison"
        parity_cmp = compare_continuous_vs_resumed(args.run_dir.resolve(), args.resumed_run_dir.resolve(), args.target_rounds)
    else:
        verification_scope = "partial_no_resume_comparison"
        parity_cmp = {
            "status": "NOT_RUN",
            "reason": "--resumed-run-dir not provided; continuous vs resumed parity not checked.",
        }

    report = {
        "status": "PASS",
        "verification_scope": verification_scope,
        "negative_case_count": len(neg_results),
        "negative_cases": neg_results,
        "positive_resilience_checks": positive_resilience_checks,
        "truncated_rollout_check": {
            "status": "PASS",
            "checkpoint_published": trunc_ckpt_published,
            "onnx_exported": False,
            "episodes": trunc_summary["rollout_verification"]["total_episodes"],
            "total_samples": trunc_summary["rollout_verification"]["total_samples"],
            "valid_transitions": trunc_summary["rollout_verification"]["valid_transitions"],
            "truncated_trajectories": trunc_summary["rollout_verification"]["truncated_trajectories"],
            "truncated_or_excluded_steps": trunc_summary["rollout_verification"]["truncated_or_excluded_steps"],
            "truncation_reasons": trunc_summary["rollout_verification"]["truncation_reasons"],
            "fault_rows_checked": trunc_summary["rollout_verification"]["fault_rows_checked"],
            "post_fault_rows_checked": trunc_summary["rollout_verification"]["post_fault_rows_checked"],
        },
        "seed_isolation": seed_iso,
        "continuous_vs_resumed_comparison": parity_cmp,
    }
    args.output_json.parent.mkdir(parents=True, exist_ok=True)
    args.output_json.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    tag = "L1_PPO_PIPELINE_VERIFY_PASS" if args.resumed_run_dir is not None else "L1_PPO_PIPELINE_VERIFY_PARTIAL"
    print(f"{tag} scope={verification_scope} negatives={len(neg_results)} report={args.output_json}")
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify L1 PPO training pipeline, negatives, truncation, and resume parity.")
    parser.add_argument("--repo-root", type=Path, default=Path("."))
    parser.add_argument("--python-exe", type=Path, default=Path(sys.executable))
    parser.add_argument("--dotnet-exe", type=Path, default=Path("D:/game_dev_tools/dotnet/dotnet.exe"))
    parser.add_argument("--runner-dll", type=str, default="dotnet/tools/CheatAiBatchRunner/bin/Release/net8.0/CheatAiBatchRunner.dll")
    parser.add_argument("--pythonpath", type=str, default=None)
    parser.add_argument("--run-dir", type=Path, required=True)
    parser.add_argument("--resumed-run-dir", type=Path, default=None)
    parser.add_argument("--bc-checkpoint", type=Path, required=True)
    parser.add_argument("--bc-onnx-dir", type=Path, required=True)
    parser.add_argument("--target-rounds", type=int, default=2)
    parser.add_argument("--rounds-per-iter", type=int, default=None)
    parser.add_argument("--output-json", type=Path, required=True)
    args = parser.parse_args()

    run_suite(args)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
