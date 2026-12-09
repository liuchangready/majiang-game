"""Independent PPO trajectory verification, negative matrix, and bounded CPU PPO probe."""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import re
import shutil
import sys
import tempfile
import time
import zipfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

import numpy as np
import onnxruntime as ort
import torch
import torch.nn.functional as F

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from hanchan_ppo import HANCHAN_EXPORT_MODE
from dataset_reader import (
    DatasetValidationError,
    LoadedDataset,
    PpoTrajectoryReport,
    PpoTransition,
    build_ppo_trajectories,
    load_and_verify_dataset,
)
from export_preflight_onnx import (
    INPUT_SPECS,
    MahjongV5Policy,
    batched_policy_forward,
    begin_ppo_updates,
    build_checkpoint_model,
    sha256_bytes,
    sha256_file,
)
from npy_io import encode_npy_bytes, parse_npy_bytes
from train_l1_bc import CHECKPOINT_FORMAT_VERSION

_MASK64 = (1 << 64) - 1
_HEX64_RE = re.compile(r"^[0-9a-fA-F]{64}$")
_EXPECTED_SIDECAR_SCHEMA = "mahjong-ppo-action-sidecar-v1"
_ACTION_KIND_COL = {
    "Pass": 0,
    "Discard": 1,
    "Tsumo": 2,
    "Ron": 3,
    "Chi": 4,
    "Pon": 5,
    "Riichi": 9,
    "Draw": 10,
}
_KAN_KIND_COL = {"Closed": 6, "Open": 7, "Added": 8}


class PpoProbeError(ValueError):
    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


def _heartbeat(
    stage: str,
    hb_state: Dict[str, float],
    interval: float,
    deadline: Optional[float],
    timeout_seconds: float = 0.0,
) -> None:
    now = time.perf_counter()
    if deadline is not None and now > deadline:
        raise TimeoutError(
            f"verify_and_probe_ppo exceeded --timeout-seconds={timeout_seconds}s at {stage}."
        )
    if interval > 0.0 and (now - hb_state["last_hb"] >= interval):
        hb_state["last_hb"] = now
        print(f"heartbeat stage={stage} elapsed_s={now - hb_state['t0']:.1f}", file=sys.stderr, flush=True)


def _compute_masked_log_probs_torch(logits: torch.Tensor, mask: torch.Tensor) -> torch.Tensor:
    masked = logits.masked_fill(mask == 0.0, float("-inf"))
    return F.log_softmax(masked, dim=-1)


def _compute_masked_log_probs_np(logits: np.ndarray, mask: np.ndarray) -> np.ndarray:
    if not bool(np.all(np.isfinite(logits))):
        raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", "NumPy/ORT logits contain NaN or Inf")
    valid = mask == 1.0
    if not np.any(valid):
        raise PpoProbeError("NO_VALID_MASK", "Row has zero valid mask slots")
    masked = np.where(valid, logits.astype(np.float64), -np.inf)
    max_val = float(np.max(masked))
    exp_shifted = np.where(valid, np.exp(masked - max_val), 0.0)
    sum_exp = float(np.sum(exp_shifted))
    if not math.isfinite(sum_exp) or sum_exp <= 0.0:
        raise PpoProbeError("NON_FINITE_SOFTMAX", f"Invalid softmax denominator {sum_exp!r}")
    log_z = max_val + math.log(sum_exp)
    return np.where(valid, logits.astype(np.float64) - log_z, -np.inf)


def _splitmix64_step(z: int) -> int:
    z = (z & _MASK64)
    z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & _MASK64
    z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & _MASK64
    return (z ^ (z >> 31)) & _MASK64


def _derive_round_sampling_seed(master_seed: int, round_ordinal: int) -> int:
    return _splitmix64_step((master_seed ^ ((round_ordinal * 0x9E3779B97F4A7C15) & _MASK64)) & _MASK64)


def _require_strict_int(val: Any, label: str, code: str = "INVALID_INT") -> int:
    if isinstance(val, bool):
        raise PpoProbeError(code, f"{label} cannot be bool: {val!r}")
    if isinstance(val, int):
        return val
    if isinstance(val, str):
        s = val.strip()
        if re.match(r"^-?\d+$", s):
            return int(s)
    raise PpoProbeError(code, f"{label} is not a valid integer: {val!r}")


def _recompute_rng_unit_draw(round_sample_seed: int, rng_draw_index: int) -> float:
    if isinstance(rng_draw_index, bool) or not isinstance(rng_draw_index, int) or rng_draw_index < 1 or rng_draw_index > 4096:
        raise PpoProbeError("INVALID_RNG_DRAW_INDEX", f"rng_draw_index={rng_draw_index!r} must be an integer in [1, 4096]")
    state = (round_sample_seed ^ 0x9E3779B97F4A7C15) & _MASK64
    z = 0
    for _ in range(rng_draw_index):
        state = (state + 0x9E3779B97F4A7C15) & _MASK64
        z = _splitmix64_step(state)
    return float((z >> 11) * (1.0 / (1 << 53)))


def _replay_masked_cdf_sample(logits: np.ndarray, mask: np.ndarray, u: float) -> int:
    if not bool(np.all(np.isfinite(logits))):
        raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", "Logits contain NaN/Inf during RNG replay")
    valid_slots = [i for i in range(48) if float(mask[i]) == 1.0]
    if not valid_slots:
        raise PpoProbeError("NO_VALID_MASK", "No valid slots for RNG replay")
    max_logit = max(float(logits[i]) for i in valid_slots)
    sum_exp = sum(math.exp(float(logits[i]) - max_logit) for i in valid_slots)
    log_z = max_logit + math.log(sum_exp)
    cum = 0.0
    chosen = valid_slots[-1]
    for i in valid_slots:
        cum += math.exp(float(logits[i]) - log_z)
        if u < cum:
            chosen = i
            break
    return chosen


def _default_sidecar_path(dataset_dir: Path) -> Path:
    resolved = dataset_dir.resolve()
    colocated = resolved / "ppo_sidecar.json"
    if colocated.is_file():
        return colocated
    legacy_sibling = resolved.with_name(resolved.name + ".ppo_sidecar.json")
    if legacy_sibling.is_file():
        return legacy_sibling
    return colocated


def _default_sidecar_sha_path(sidecar_path: Path) -> Path:
    if sidecar_path.name.endswith(".json"):
        return sidecar_path.with_name(sidecar_path.name[:-5] + ".sha256")
    return sidecar_path.with_suffix(".sha256")


def _compute_expected_authority_payload_sha(
    candidate: Dict[str, Any],
    request_id: str,
    round_id: str,
    state_version: int,
    seat: int,
) -> Tuple[str, str, Optional[int], List[int], str]:
    kind = str(candidate["kind"])
    tile_id = candidate.get("tile_id")
    tile_ids = [int(x) for x in candidate.get("tile_ids", [])]
    kan_kind = candidate.get("kan_kind")
    abortive_draw = candidate.get("abortive_draw")

    if kind == "Tsumo":
        api = "AI_TSUMO"
        business = f"{api}|{request_id}|{round_id}|{state_version}|{seat}|-"
        return api, "Tsumo", None, [], hashlib.sha256(business.encode("utf-8")).hexdigest()
    if kind == "Ron":
        api = "AI_RON"
        business = f"{api}|{request_id}|{round_id}|{state_version}|{seat}|-"
        return api, "Ron", None, [], hashlib.sha256(business.encode("utf-8")).hexdigest()
    if kind == "Other" and abortive_draw == "NineTerminals":
        api = "AI_ABORTIVE_DRAW"
        business = f"{api}|{request_id}|{round_id}|{state_version}|{seat}|NineTerminals"
        return api, "AbortiveDraw", None, [], hashlib.sha256(business.encode("utf-8")).hexdigest()

    if kind == "Discard":
        api, cmd_action = "AI_DISCARD", "DiscardTile"
        cmd_tile, meld_tiles = int(tile_id), []
    elif kind == "Riichi":
        api, cmd_action = "AI_RIICHI", "DeclareRiichi"
        cmd_tile, meld_tiles = int(tile_id), []
    elif kind == "Pass":
        api, cmd_action = "AI_PASS", "Pass"
        cmd_tile, meld_tiles = None, []
    elif kind == "Draw":
        api, cmd_action = "AI_DRAW", "DrawTile"
        cmd_tile, meld_tiles = None, []
    elif kind == "Chi":
        api, cmd_action = "AI_CHI", "DeclareChi"
        cmd_tile, meld_tiles = int(tile_ids[0]), tile_ids[1:]
    elif kind == "Pon":
        api, cmd_action = "AI_PON", "DeclarePon"
        cmd_tile, meld_tiles = int(tile_ids[0]), tile_ids[1:]
    elif kind == "Kan":
        if kan_kind == "Closed":
            api, cmd_action = "AI_CLOSED_KAN", "DeclareClosedKan"
            cmd_tile, meld_tiles = int(tile_ids[0]), tile_ids
        elif kan_kind == "Open":
            api, cmd_action = "AI_OPEN_KAN", "DeclareOpenKan"
            cmd_tile, meld_tiles = int(tile_ids[0]), tile_ids[1:]
        elif kan_kind == "Added":
            api, cmd_action = "AI_ADDED_KAN", "DeclareAddedKan"
            cmd_tile, meld_tiles = int(tile_id), []
        else:
            raise PpoProbeError("UNSUPPORTED_KAN_KIND", f"Unexpected kan_kind={kan_kind!r}")
    else:
        raise PpoProbeError("UNSUPPORTED_ACTION_KIND", f"Unexpected action kind={kind!r}")

    tile_str = str(cmd_tile) if cmd_tile is not None else "-"
    meld_str = ",".join(str(x) for x in meld_tiles) if meld_tiles else "-"
    business = f"{api}|{request_id}|{round_id}|{state_version}|{seat}|{cmd_action}|{tile_str}|{meld_str}"
    return api, cmd_action, cmd_tile, meld_tiles, hashlib.sha256(business.encode("utf-8")).hexdigest()


def _verify_frozen_candidates_match_features(
    frozen_actions: List[Dict[str, Any]],
    legal_action_features: np.ndarray,
    legal_action_mask: np.ndarray,
    legal_option_count: int,
    ctx_label: str,
) -> None:
    if len(frozen_actions) != legal_option_count:
        raise PpoProbeError(
            "FROZEN_CANDIDATE_COUNT_MISMATCH",
            f"{ctx_label} frozen_legal_actions={len(frozen_actions)} != legal_option_count={legal_option_count}",
        )
    active_slots = [i for i in range(48) if float(legal_action_mask[i]) == 1.0]
    if len(active_slots) != len(frozen_actions) or active_slots != list(range(len(frozen_actions))):
        raise PpoProbeError(
            "FROZEN_CANDIDATE_MASK_MISMATCH",
            f"{ctx_label} active mask slots {active_slots} != [0..{len(frozen_actions) - 1}]",
        )
    for slot, cand in enumerate(frozen_actions):
        if int(cand["slot"]) != slot:
            raise PpoProbeError("FROZEN_CANDIDATE_SLOT_MISMATCH", f"{ctx_label} slot={cand['slot']} != {slot}")
        kind = str(cand["kind"])
        if kind == "Kan":
            expected_col = _KAN_KIND_COL.get(str(cand.get("kan_kind") or ""))
        elif kind == "Other":
            expected_col = 11 if cand.get("abortive_draw") == "NineTerminals" else 12
        else:
            expected_col = _ACTION_KIND_COL.get(kind)
        if expected_col is None or abs(float(legal_action_features[slot, expected_col]) - 1.0) > 1e-5:
            raise PpoProbeError(
                "CANDIDATE_FEATURE_KIND_MISMATCH",
                f"{ctx_label}[{slot}] kind={kind!r} disagrees with legal_action_features[{slot}, {expected_col}]",
            )
        tile_id = cand.get("tile_id")
        tile_ids = cand.get("tile_ids") or []
        primary_tile = int(tile_id) if tile_id is not None else (int(tile_ids[0]) if tile_ids else None)
        if primary_tile is not None:
            exp_type_norm = ((primary_tile >> 2) + 1) / 34.0
            exp_red = 1.0 if ((primary_tile & 3) == 3 and (primary_tile >> 2) in (4, 13, 22)) else 0.0
            if abs(float(legal_action_features[slot, 13]) - exp_type_norm) > 1e-5:
                raise PpoProbeError(
                    "CANDIDATE_FEATURE_TILE_MISMATCH",
                    f"{ctx_label}[{slot}] primary_tile={primary_tile} disagrees with col 13={legal_action_features[slot, 13]}",
                )
            if abs(float(legal_action_features[slot, 14]) - exp_red) > 1e-5:
                raise PpoProbeError(
                    "CANDIDATE_FEATURE_RED_MISMATCH",
                    f"{ctx_label}[{slot}] red={exp_red} disagrees with col 14={legal_action_features[slot, 14]}",
                )
        elif abs(float(legal_action_features[slot, 13])) > 1e-5:
            raise PpoProbeError(
                "CANDIDATE_FEATURE_TILE_MISMATCH",
                f"{ctx_label}[{slot}] expected col 13=0.0 for tileless action {kind}",
            )


def _load_and_verify_sidecar(
    dataset_dir: Path,
    sidecar_path: Path,
    *,
    expected_model_id: str,
    expected_onnx_sha256: str,
    expected_onnx_manifest_sha256: Optional[str],
) -> Tuple[Dict[str, Dict[str, Any]], Dict[Tuple[str, int, int], Dict[str, Any]]]:
    if not sidecar_path.is_file():
        raise PpoProbeError("PPO_SIDECAR_MISSING", f"Missing required PPO action-binding sidecar: {sidecar_path}")
    sidecar_sha_path = _default_sidecar_sha_path(sidecar_path)
    if not sidecar_sha_path.is_file():
        raise PpoProbeError("PPO_SIDECAR_DIGEST_MISSING", f"Missing required PPO sidecar digest: {sidecar_sha_path}")

    sha_lines = [ln for ln in sidecar_sha_path.read_text(encoding="utf-8").splitlines() if ln.strip()]
    if len(sha_lines) != 1:
        raise PpoProbeError("PPO_SIDECAR_SHA256_MISMATCH", f"Invalid line count in {sidecar_sha_path}")
    parts = sha_lines[0].split(None, 1)
    if len(parts) != 2 or not _HEX64_RE.match(parts[0]) or parts[1].strip() != sidecar_path.name:
        raise PpoProbeError("PPO_SIDECAR_SHA256_MISMATCH", f"Malformed sidecar digest entry in {sidecar_sha_path}: {sha_lines[0]!r}")
    if parts[0].lower() != sha256_file(sidecar_path).lower():
        raise PpoProbeError("PPO_SIDECAR_SHA256_MISMATCH", f"{sidecar_path} digest mismatch vs {sidecar_sha_path}")

    doc = json.loads(sidecar_path.read_text(encoding="utf-8"))
    if doc.get("schema_version") != _EXPECTED_SIDECAR_SCHEMA:
        raise PpoProbeError("PPO_SIDECAR_SCHEMA_MISMATCH", f"Unexpected sidecar schema {doc.get('schema_version')!r}")

    ds_manifest_path = dataset_dir / "dataset_manifest.json"
    actual_ds_manifest_sha = sha256_file(ds_manifest_path)
    if str(doc.get("dataset_manifest_sha256") or "").lower() != actual_ds_manifest_sha.lower():
        raise PpoProbeError(
            "PPO_SIDECAR_MANIFEST_MISMATCH",
            f"Sidecar dataset_manifest_sha256={doc.get('dataset_manifest_sha256')!r} != actual={actual_ds_manifest_sha!r}",
        )
    if sidecar_path.resolve().parent == dataset_dir.resolve():
        ds_sha_path = dataset_dir / "sha256.txt"
        if not ds_sha_path.is_file():
            raise PpoProbeError("PPO_SIDECAR_SHA256_MISMATCH", f"Missing dataset sha256.txt for co-located sidecar in {dataset_dir}")
        ds_sha_entries: Dict[str, str] = {}
        for ln in ds_sha_path.read_text(encoding="utf-8").splitlines():
            if not ln.strip():
                continue
            sp = ln.split("  ", 1)
            if len(sp) == 2:
                ds_sha_entries[sp[1].strip()] = sp[0].strip().lower()
        for needed in (sidecar_path.name, sidecar_sha_path.name):
            needed_path = dataset_dir / needed
            if needed not in ds_sha_entries or ds_sha_entries[needed] != sha256_file(needed_path).lower():
                raise PpoProbeError("PPO_SIDECAR_SHA256_MISMATCH", f"Dataset sha256.txt missing/mismatched entry for {needed}")
    ds_manifest_doc = json.loads(ds_manifest_path.read_text(encoding="utf-8"))
    export_mode = str(ds_manifest_doc.get("export_mode") or "")
    expected_rotation_count = 4 if "rotated" in export_mode else 1
    is_hanchan = export_mode == HANCHAN_EXPORT_MODE

    mb = doc.get("model_binding")
    if not isinstance(mb, dict):
        raise PpoProbeError("PPO_SIDECAR_MISSING_MODEL_BINDING", "Sidecar missing model_binding")
    if mb.get("model_id") != expected_model_id:
        raise PpoProbeError("MODEL_ID_MISMATCH", f"Sidecar model_id={mb.get('model_id')!r} != {expected_model_id!r}")
    if str(mb.get("onnx_sha256") or "").lower() != expected_onnx_sha256.lower():
        raise PpoProbeError("MODEL_HASH_MISMATCH", f"Sidecar onnx_sha256={mb.get('onnx_sha256')!r} != {expected_onnx_sha256!r}")
    if expected_onnx_manifest_sha256 and str(mb.get("onnx_manifest_sha256") or "").lower() != expected_onnx_manifest_sha256.lower():
        raise PpoProbeError("MODEL_MANIFEST_HASH_MISMATCH", "Sidecar onnx_manifest_sha256 mismatch")
    if "rotation_count" in mb and _require_strict_int(mb.get("rotation_count"), "model_binding.rotation_count", "PPO_SIDECAR_ROTATION_MISMATCH") != expected_rotation_count:
        raise PpoProbeError("PPO_SIDECAR_ROTATION_MISMATCH", f"Sidecar rotation_count={mb.get('rotation_count')!r} != {expected_rotation_count}")
    if "paired_rotations" in mb and bool(mb.get("paired_rotations")) != (expected_rotation_count == 4):
        raise PpoProbeError("PPO_SIDECAR_ROTATION_MISMATCH", f"Sidecar paired_rotations={mb.get('paired_rotations')!r} disagrees with export_mode")

    master_seed_hex = str(mb.get("master_ppo_sample_seed_hex") or "")
    if not re.match(r"^0x[0-9a-fA-F]{16}$", master_seed_hex):
        raise PpoProbeError("PPO_SIDECAR_BAD_SEED", f"Invalid master_ppo_sample_seed_hex={master_seed_hex!r}")
    master_seed = int(master_seed_hex, 16)

    episodes_by_id: Dict[str, Dict[str, Any]] = {}
    records_by_key: Dict[Tuple[str, int, int], Dict[str, Any]] = {}
    for _ep_idx, ep in enumerate(doc.get("episodes", []), start=1):
        ep_id = str(ep["episode_id"])
        save_sha = str(ep.get("authority_save_sha256") or "")
        if not _HEX64_RE.match(save_sha):
            raise PpoProbeError("PPO_SIDECAR_MISSING_SAVE_HASH", f"Episode {ep_id} missing valid authority_save_sha256")
        round_seed_hex = str(ep.get("round_sample_seed_hex") or "")
        if not re.match(r"^0x[0-9a-fA-F]{16}$", round_seed_hex):
            raise PpoProbeError("PPO_SIDECAR_BAD_ROUND_SEED", f"Episode {ep_id} invalid round_sample_seed_hex")
        rotation_idx = _require_strict_int(ep.get("rotation_index", 0), f"Episode {ep_id}.rotation_index", "PPO_SIDECAR_ROTATION_MISMATCH")
        if rotation_idx < 0 or rotation_idx >= expected_rotation_count:
            raise PpoProbeError("PPO_SIDECAR_ROTATION_MISMATCH", f"Episode {ep_id} rotation_index={rotation_idx} OOB for rotation_count={expected_rotation_count}")

        room_id = str(ep.get("room_id") or "")
        m_room = re.match(r"^ds-(\d{4})-r(\d+)$", room_id)
        expected_round_ordinal = None
        if is_hanchan:
            if re.fullmatch(r"hc-\d{4,}-r\d+", room_id) is None or room_id != ep_id:
                raise PpoProbeError("PPO_SIDECAR_SEED_DERIVATION_MISMATCH", f"Unexpected half-match room for {ep_id!r}")
            expected_round_ordinal = _ep_idx
        elif m_room:
            ord_idx = int(m_room.group(1))
            rot_idx = int(m_room.group(2))
            if rot_idx != rotation_idx or ord_idx < 1:
                raise PpoProbeError("PPO_SIDECAR_ROTATION_MISMATCH", f"Episode {ep_id} room_id={room_id!r} disagrees with rotation_index={rotation_idx}")
            expected_round_ordinal = ((ord_idx - 1) * expected_rotation_count) + rot_idx + 1
        if expected_round_ordinal is not None:
            if (is_hanchan or "round_sample_ordinal" in ep) and _require_strict_int(ep.get("round_sample_ordinal"), f"Episode {ep_id}.round_sample_ordinal", "PPO_SIDECAR_SEED_DERIVATION_MISMATCH") != expected_round_ordinal:
                raise PpoProbeError(
                    "PPO_SIDECAR_SEED_DERIVATION_MISMATCH",
                    f"Episode {ep_id} round_sample_ordinal={ep.get('round_sample_ordinal')!r} != expected {expected_round_ordinal}",
                )
            expected_round_seed = _derive_round_sampling_seed(master_seed, expected_round_ordinal)
            if int(round_seed_hex, 16) != expected_round_seed:
                raise PpoProbeError(
                    "PPO_SIDECAR_SEED_DERIVATION_MISMATCH",
                    f"Episode {ep_id} round_sample_seed_hex={round_seed_hex} != expected 0x{expected_round_seed:016X}",
                )

        if ep_id in episodes_by_id:
            raise PpoProbeError("PPO_SIDECAR_DUPLICATE_EPISODE", f"Duplicate sidecar episode {ep_id}")
        episodes_by_id[ep_id] = ep
        for srec in ep.get("records", []):
            key = (ep_id, int(srec["seat"]), int(srec["step_index_in_seat_episode"]))
            if key in records_by_key:
                raise PpoProbeError("PPO_SIDECAR_DUPLICATE_RECORD", f"Duplicate sidecar record {key}")
            records_by_key[key] = srec

    return episodes_by_id, records_by_key


def _verify_dataset_model_identity(
    ds: LoadedDataset,
    *,
    expected_model_id: str,
    expected_onnx_sha256: str,
) -> None:
    manifest = ds.manifest
    policy_meta = manifest.get("policy_metadata", {})
    if policy_meta.get("ai_cheats_enabled") is not False:
        raise PpoProbeError("L1_CHEATS_ENABLED", "PPO L1 dataset must have ai_cheats_enabled=false")

    versions = policy_meta.get("teacher_or_model_versions", [])
    if expected_model_id not in versions:
        raise PpoProbeError(
            "MODEL_VERSION_MISMATCH",
            f"Manifest teacher_or_model_versions={versions!r} does not include {expected_model_id!r}",
        )

    seat_profiles = policy_meta.get("seat_profiles")
    if not isinstance(seat_profiles, list) or len(seat_profiles) != 4:
        raise PpoProbeError("MISSING_SEAT_PROFILES", "Manifest policy_metadata missing 4 seat_profiles")

    seat_profiles_by_seat: Dict[int, Dict[str, Any]] = {}
    bound_model_seats = 0
    allowed_non_model_versions: set[str] = set()
    for sp in seat_profiles:
        if not isinstance(sp, dict):
            continue
        seat_num = _require_strict_int(sp.get("seat"), "seat_profile.seat", "MISSING_SEAT_PROFILES")
        seat_profiles_by_seat[seat_num] = sp
        pid = str(sp.get("profile_id") or "")
        if pid in ("onnx-cpu", "model-inference") or sp.get("ppo_sampling") is True:
            bound_model_seats += 1
            if sp.get("model_id") != expected_model_id:
                raise PpoProbeError(
                    "MODEL_ID_MISMATCH",
                    f"Manifest seat_profile model_id={sp.get('model_id')!r} != {expected_model_id!r}",
                )
            declared_sha = str(sp.get("onnx_sha256") or "").lower()
            if not _HEX64_RE.match(declared_sha) or declared_sha != expected_onnx_sha256.lower():
                raise PpoProbeError(
                    "MODEL_HASH_MISMATCH",
                    f"Manifest seat_profile onnx_sha256={declared_sha!r} != verified={expected_onnx_sha256!r}",
                )
            if sp.get("ppo_sampling") is not True or sp.get("cheat_enabled") is not False:
                raise PpoProbeError("INVALID_MODEL_SEAT_CONFIG", f"Seat {seat_num} model profile config invalid: {sp!r}")
        else:
            if sp.get("model_id") is not None or sp.get("onnx_sha256") is not None or sp.get("ppo_sampling") is not False:
                raise PpoProbeError("UNEXPECTED_NONMODEL_SEAT_BINDING", f"Non-model seat {seat_num} has model fields: {sp!r}")
            allowed_non_model_versions.add(f"{pid}@heuristic-v1")

    if bound_model_seats == 0 or len(seat_profiles_by_seat) != 4:
        raise PpoProbeError("NO_MODEL_SEAT_DECLARED", "Manifest seat_profiles invalid or declared no model seat")

    allowed_versions = {expected_model_id} | allowed_non_model_versions
    unexpected_versions = [v for v in versions if v not in allowed_versions]
    if unexpected_versions:
        raise PpoProbeError(
            "MODEL_VERSION_MISMATCH",
            f"Unexpected teacher_or_model_versions entries {unexpected_versions!r}; allowed={sorted(allowed_versions)!r}",
        )

    export_mode = str(manifest.get("export_mode") or "")
    is_rotated = "rotated" in export_mode
    observed_versions: set[str] = set()
    for sh in ds.shards:
        for row_idx, rec in enumerate(sh.records):
            seat = int(rec["seat"])
            rot = int(rec.get("rotation_index", 0))
            base_seat = (seat - rot + 4) % 4 if is_rotated else seat
            base_sp = seat_profiles_by_seat[base_seat]
            base_pid = str(base_sp.get("profile_id") or "")
            ver = str(rec.get("teacher_or_model_version") or "")
            observed_versions.add(ver)

            if base_pid in ("onnx-cpu", "model-inference"):
                if rec.get("policy_kind") == "teacher" or rec.get("bc_eligible"):
                    raise PpoProbeError(
                        "MODEL_SEAT_CONTAMINATED_BY_TEACHER",
                        f"{sh.shard_id}[{row_idx}] model seat s{seat} (rot={rot}) emitted teacher/bc row",
                    )
                if (
                    rec.get("policy_kind") == "model"
                    or rec.get("ppo_valid_step")
                    or rec.get("strategy_id") == "model-inference"
                    or rec.get("ppo_has_behavior_log_prob")
                    or rec.get("ppo_has_value_estimate")
                ):
                    if ver != expected_model_id or rec.get("profile_id") != base_pid:
                        raise PpoProbeError(
                            "MODEL_VERSION_MISMATCH",
                            f"{sh.shard_id}[{row_idx}] teacher_or_model_version={ver!r} profile={rec.get('profile_id')!r} != ({expected_model_id!r}, {base_pid!r})",
                        )
            else:
                if (
                    rec.get("ppo_valid_step")
                    or rec.get("policy_kind") == "model"
                    or rec.get("ppo_has_behavior_log_prob")
                    or rec.get("ppo_has_value_estimate")
                    or rec.get("ppo_done")
                    or int(rec.get("ppo_next_obs_index", -1)) != -1
                    or abs(float(rec.get("ppo_reward", 0.0))) > 1e-6
                ):
                    raise PpoProbeError(
                        "NONMODEL_SEAT_IN_PPO",
                        f"{sh.shard_id}[{row_idx}] non-model seat {base_pid} leaked into PPO",
                    )
                if ver == expected_model_id or ver not in allowed_non_model_versions or rec.get("profile_id") != base_pid:
                    raise PpoProbeError(
                        "MODEL_VERSION_MISMATCH",
                        f"{sh.shard_id}[{row_idx}] non-model row version={ver!r}/profile={rec.get('profile_id')!r} mismatches {base_pid!r}",
                    )

    if set(versions) != observed_versions:
        raise PpoProbeError(
            "MODEL_VERSION_MISMATCH",
            f"Manifest teacher_or_model_versions={versions!r} != observed={sorted(observed_versions)!r}",
        )


def verify_dataset_model_parity(
    ds: LoadedDataset,
    model: MahjongV5Policy,
    ort_sess: Any,
    *,
    expected_model_id: str,
    expected_onnx_sha256: str,
    expected_onnx_manifest_sha256: Optional[str] = None,
    sidecar_path: Optional[Path] = None,
    require_terminal: bool,
    min_truncated_trajectories: int = 0,
    hb_state: Dict[str, float],
    hb_interval: float,
    deadline: Optional[float],
    timeout_seconds: float = 0.0,
) -> Tuple[PpoTrajectoryReport, Dict[str, Any]]:
    _heartbeat("parity:identity", hb_state, hb_interval, deadline, timeout_seconds)
    _verify_dataset_model_identity(
        ds,
        expected_model_id=expected_model_id,
        expected_onnx_sha256=expected_onnx_sha256,
    )

    resolved_sidecar = sidecar_path if sidecar_path is not None else _default_sidecar_path(ds.root_dir)
    episodes_by_id, sidecar_records = _load_and_verify_sidecar(
        ds.root_dir,
        resolved_sidecar,
        expected_model_id=expected_model_id,
        expected_onnx_sha256=expected_onnx_sha256,
        expected_onnx_manifest_sha256=expected_onnx_manifest_sha256,
    )

    manifest = ds.manifest
    report = build_ppo_trajectories(ds)
    if len(report.transitions) == 0:
        raise PpoProbeError("EMPTY_PPO_TRANSITIONS", "Dataset yielded 0 valid PPO transitions")

    done_count = sum(1 for t in report.transitions if t.done)
    if require_terminal and done_count == 0:
        raise PpoProbeError("MISSING_TERMINAL_TRAJECTORY", "Expected >= 1 clean terminal PPO trajectory")
    if report.truncated_trajectories < min_truncated_trajectories:
        raise PpoProbeError(
            "INSUFFICIENT_TRUNCATED_TRAJECTORIES",
            f"Expected >= {min_truncated_trajectories} truncated trajectories, got {report.truncated_trajectories}",
        )

    shard_map = {s.shard_id: s for s in ds.shards}

    split_groups: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    split_seeds: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    split_eps: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    fault_rows_checked = 0
    post_fault_rows_checked = 0

    for sh in ds.shards:
        by_ep_seat: Dict[Tuple[str, int], List[int]] = {}
        for row_idx, rec in enumerate(sh.records):
            split_groups[sh.split].add(rec["group_id"])
            split_seeds[sh.split].add(rec["base_seed_hex"])
            split_eps[sh.split].add(rec["episode_id"])
            key = (str(rec["episode_id"]), int(rec["seat"]))
            by_ep_seat.setdefault(key, []).append(row_idx)
            if rec["terminal"]:
                scores = tuple(int(x) for x in rec["final_scores"])
                sticks = int(rec["remaining_riichi_sticks"])
                if len(scores) != 4 or sum(scores) + sticks * 1000 != 100000:
                    raise PpoProbeError("POINT_CONSERVATION_ERROR", f"Bad settlement on {rec['episode_id']}")

        for (ep_id, seat), idxs in by_ep_seat.items():
            idxs.sort(key=lambda r: int(sh.arrays["step_index_in_seat_episode"].data[r]))
            first_fault_pos = None
            for pos, r_idx in enumerate(idxs):
                rec = sh.records[r_idx]
                is_fault = bool(
                    rec["is_rejected"]
                    or rec["is_fallback"]
                    or rec["is_soft_timeout"]
                    or rec["is_authoritative_timeout"]
                    or rec.get("is_capacity_overflow", False)
                )
                if is_fault:
                    fault_rows_checked += 1
                    if first_fault_pos is None:
                        first_fault_pos = pos
                    if rec["ppo_valid_step"] or rec["ppo_has_behavior_log_prob"]:
                        raise PpoProbeError("FAULT_BORROWED_MODEL_LOG_PROB", f"{ep_id}:s{seat} fault row {r_idx} leaked PPO eligibility or log_prob")
                elif first_fault_pos is not None:
                    post_fault_rows_checked += 1
                    if rec["ppo_valid_step"] or not rec["ppo_truncated"] or rec["ppo_done"]:
                        raise PpoProbeError("POST_FAULT_NOT_TRUNCATED", f"{ep_id}:s{seat} post-fault row {r_idx} not truncated")

    for a, b in (("train", "val"), ("train", "test"), ("val", "test")):
        if split_groups[a] & split_groups[b]:
            raise PpoProbeError("CROSS_SPLIT_LEAK", f"Group leak {a}/{b}")
        if split_seeds[a] & split_seeds[b]:
            raise PpoProbeError("CROSS_SPLIT_LEAK", f"Base seed leak {a}/{b}")
        if split_eps[a] & split_eps[b]:
            raise PpoProbeError("CROSS_SPLIT_LEAK", f"Episode leak {a}/{b}")

    max_lp_diff_pt = 0.0
    max_lp_diff_ort = 0.0
    max_val_diff_pt = 0.0
    max_val_diff_ort = 0.0
    max_reward_diff = 0.0
    recomputed_steps = 0
    rng_verified_steps = 0
    authority_verified_steps = 0
    sample_trace_preview: List[Dict[str, Any]] = []

    prev_draw_idx_by_ep_seat: Dict[Tuple[str, int], int] = {}

    model.eval()
    for idx_t, tr in enumerate(report.transitions):
        _heartbeat(f"parity:{idx_t}", hb_state, hb_interval, deadline, timeout_seconds)
        sh = shard_map[tr.shard_id]
        r = tr.row_index
        rec = sh.records[r]

        if tr.action_head != 0:
            raise PpoProbeError("UNEXPECTED_CHEAT_HEAD", f"L1 PPO transition {tr.shard_id}[{r}] has action_head={tr.action_head}")

        inputs_np: Dict[str, np.ndarray] = {}
        for name, shape in INPUT_SPECS:
            raw = np.frombuffer(sh.arrays[name].row_slice_bytes(r), dtype=np.dtype("<f4")).reshape((1,) + shape).copy()
            if not bool(np.all(np.isfinite(raw))):
                raise PpoProbeError("NON_FINITE_INPUT", f"{tr.shard_id}[{r}]/{name} contains non-finite value")
            inputs_np[name] = raw

        mask_row = inputs_np["legal_action_mask"][0]
        feat_row = inputs_np["legal_action_features"][0]
        if tr.selected_index < 0 or tr.selected_index >= 48 or mask_row[tr.selected_index] != 1.0:
            raise PpoProbeError("INVALID_SELECTED_SLOT", f"{tr.shard_id}[{r}] selected_index={tr.selected_index} masked/OOB")

        # 1. Verify sidecar candidate binding, authority payload SHA-256, and receipt linkage
        ep_sidecar = episodes_by_id.get(tr.episode_id)
        srec = sidecar_records.get((tr.episode_id, tr.seat, tr.step_index))
        if ep_sidecar is None or srec is None:
            raise PpoProbeError("PPO_SIDECAR_MISSING_RECORD", f"Missing sidecar record for {(tr.episode_id, tr.seat, tr.step_index)}")

        if (
            int(srec["selected_index"]) != tr.selected_index
            or int(srec["sampled_slot"]) != tr.selected_index
            or str(srec.get("round_id") or "") != str(rec["round_id"])
            or str(srec.get("decision_id") or "") != str(rec["decision_id"])
            or str(srec["request_id"]) != str(rec["request_id"])
            or str(srec.get("receipt_status") or "") != str(rec.get("receipt_status") or "")
            or str(srec.get("receipt_status") or "") not in ("Applied", "Recorded", "Accepted", "Replayed")
            or rec.get("authoritative_accepted") is not True
            or rec.get("decision_status") != "accepted"
            or int(srec["event_seq"]) != int(rec["event_seq"])
            or int(srec["state_version"]) != int(rec["state_version"])
            or int(srec["authoritative_state_version_after"]) != int(rec["authoritative_state_version_after"])
        ):
            raise PpoProbeError(
                "PPO_SIDECAR_SLOT_MISMATCH",
                f"{tr.shard_id}[{r}] disagrees with sidecar slot/receipt: "
                f"row_slot={tr.selected_index} sidecar_slot={srec['sampled_slot']} req={rec['request_id']}/{srec['request_id']}",
            )

        frozen_actions = srec.get("frozen_legal_actions", [])
        _verify_frozen_candidates_match_features(
            frozen_actions,
            feat_row,
            mask_row,
            int(rec["legal_option_count"]),
            f"{tr.shard_id}[{r}]",
        )
        chosen_cand = frozen_actions[tr.selected_index]
        exp_api, exp_cmd_action, exp_tile, exp_meld_tiles, exp_payload_sha = _compute_expected_authority_payload_sha(
            chosen_cand,
            str(rec["request_id"]),
            str(rec["round_id"]),
            int(rec["state_version"]),
            tr.seat,
        )
        applied = srec.get("applied_action")
        auth_fact = srec.get("authority_request_fact")
        if not isinstance(applied, dict) or not isinstance(auth_fact, dict):
            raise PpoProbeError("AUTHORITY_RECEIPT_CONFLICT", f"{tr.shard_id}[{r}] missing applied_action or authority_request_fact")

        auth_receipt_id = str(auth_fact.get("receipt_id") or "").strip()
        auth_account_id = str(auth_fact.get("account_id") or "").strip()
        auth_scope_id = str(auth_fact.get("scope_id") or "").strip()
        auth_status = str(auth_fact.get("status") or "").strip().upper()
        auth_eval_sv = _require_strict_int(auth_fact.get("evaluated_state_version"), f"{tr.shard_id}[{r}].evaluated_state_version", "AUTHORITY_RECEIPT_CONFLICT")
        auth_cmd_ver = _require_strict_int(auth_fact.get("command_version"), f"{tr.shard_id}[{r}].command_version", "AUTHORITY_RECEIPT_CONFLICT")
        auth_event_seq = _require_strict_int(auth_fact.get("event_seq"), f"{tr.shard_id}[{r}].event_seq", "AUTHORITY_RECEIPT_CONFLICT")
        if (
            auth_fact.get("confirmed") is not True
            or auth_status not in ("APPLIED", "RECORDED", "ACCEPTED", "REPLAYED")
            or not auth_receipt_id
            or not auth_account_id
            or not auth_scope_id
            or str(auth_fact.get("request_id") or "") != str(rec["request_id"])
            or auth_eval_sv != int(rec["state_version"])
            or auth_cmd_ver != int(rec["authoritative_state_version_after"])
            or auth_cmd_ver < auth_eval_sv
            or auth_event_seq != int(rec["event_seq"])
            or auth_event_seq < 0
        ):
            raise PpoProbeError(
                "AUTHORITY_RECEIPT_CONFLICT",
                f"{tr.shard_id}[{r}] invalid/contradictory authority receipt: status={auth_status!r} "
                f"receipt_id={auth_receipt_id!r} confirmed={auth_fact.get('confirmed')!r} "
                f"eval_sv={auth_eval_sv} cmd_ver={auth_cmd_ver} event_seq={auth_event_seq}",
            )

        if "authority_event_seq" in ep_sidecar:
            ep_max_ev = _require_strict_int(ep_sidecar.get("authority_event_seq"), f"{tr.episode_id}.authority_event_seq", "AUTHORITY_RECEIPT_CONFLICT")
            if auth_event_seq > ep_max_ev:
                raise PpoProbeError(
                    "AUTHORITY_RECEIPT_CONFLICT",
                    f"{tr.shard_id}[{r}] step event_seq={auth_event_seq} exceeds authority_event_seq={ep_max_ev}",
                )

        if (
            applied.get("command_api") != exp_api
            or applied.get("command_action") != exp_cmd_action
            or applied.get("command_tile_id") != exp_tile
            or list(applied.get("command_meld_tile_ids", [])) != exp_meld_tiles
            or str(applied.get("payload_sha256", "")).lower() != exp_payload_sha
            or str(auth_fact.get("payload_sha256", "")).lower() != exp_payload_sha
        ):
            raise PpoProbeError(
                "AUTHORITY_PAYLOAD_DIGEST_MISMATCH",
                f"{tr.shard_id}[{r}] selected candidate {chosen_cand} payload SHA {exp_payload_sha} "
                f"disagrees with applied={applied.get('payload_sha256')} / authority={auth_fact.get('payload_sha256')}",
            )
        authority_verified_steps += 1

        # 2. Independent PyTorch & ORT forward + strict finiteness BEFORE any tolerance check
        with torch.no_grad():
            pt_in = tuple(torch.from_numpy(inputs_np[name]) for name, _ in INPUT_SPECS)
            pt_ord, pt_cheat, pt_val = model(*pt_in)
            if not (
                bool(torch.all(torch.isfinite(pt_ord)).item())
                and bool(torch.all(torch.isfinite(pt_cheat)).item())
                and bool(torch.all(torch.isfinite(pt_val)).item())
            ):
                raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", f"{tr.shard_id}[{r}] PyTorch emitted non-finite output")
            pt_lp_vec = _compute_masked_log_probs_torch(pt_ord, torch.from_numpy(inputs_np["legal_action_mask"]))
            pt_lp = float(pt_lp_vec[0, tr.selected_index].item())
            pt_v = float(pt_val[0, 0].item())

        ort_raw = ort_sess.run(["ordinary_logits", "cheat_logits", "value"], inputs_np)
        if len(ort_raw) < 3:
            raise PpoProbeError("INVALID_ORT_OUTPUTS", f"{tr.shard_id}[{r}] expected 3 outputs from ORT")
        for out_idx, out_arr in enumerate(ort_raw[:3]):
            if not bool(np.all(np.isfinite(out_arr))):
                raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", f"{tr.shard_id}[{r}] ORT output[{out_idx}] contains NaN/Inf")

        ort_lp_vec = _compute_masked_log_probs_np(ort_raw[0][0], mask_row)
        ort_lp = float(ort_lp_vec[tr.selected_index])
        ort_v = float(ort_raw[2][0, 0])

        for label, fval in (
            ("pt_lp", pt_lp),
            ("ort_lp", ort_lp),
            ("pt_v", pt_v),
            ("ort_v", ort_v),
            ("recorded_lp", tr.behavior_log_prob),
            ("recorded_val", tr.value_estimate),
        ):
            if not math.isfinite(fval):
                raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", f"{tr.shard_id}[{r}] {label}={fval!r} is not finite")

        lp_diff_pt = abs(pt_lp - tr.behavior_log_prob)
        lp_diff_ort = abs(ort_lp - tr.behavior_log_prob)
        val_diff_pt = abs(pt_v - tr.value_estimate)
        val_diff_ort = abs(ort_v - tr.value_estimate)
        for d_name, d_val in (
            ("lp_diff_pt", lp_diff_pt),
            ("lp_diff_ort", lp_diff_ort),
            ("val_diff_pt", val_diff_pt),
            ("val_diff_ort", val_diff_ort),
        ):
            if not math.isfinite(d_val):
                raise PpoProbeError("NON_FINITE_DIFF", f"{tr.shard_id}[{r}] {d_name}={d_val!r} is not finite")

        max_lp_diff_pt = max(max_lp_diff_pt, lp_diff_pt)
        max_lp_diff_ort = max(max_lp_diff_ort, lp_diff_ort)
        max_val_diff_pt = max(max_val_diff_pt, val_diff_pt)
        max_val_diff_ort = max(max_val_diff_ort, val_diff_ort)

        if lp_diff_pt > 1e-4 or lp_diff_ort > 1e-4:
            raise PpoProbeError(
                "MODEL_LOG_PROB_MISMATCH",
                f"{tr.shard_id}[{r}] recorded_lp={tr.behavior_log_prob} pt_lp={pt_lp} ort_lp={ort_lp}",
            )
        if val_diff_pt > 1e-4 or val_diff_ort > 1e-4:
            raise PpoProbeError(
                "MODEL_VALUE_MISMATCH",
                f"{tr.shard_id}[{r}] recorded_val={tr.value_estimate} pt_val={pt_v} ort_val={ort_v}",
            )

        # 3. Independent deterministic RNG replay from fixed round_sample_seed & rng_draw_index
        _heartbeat(f"rng:{idx_t}", hb_state, hb_interval, deadline, timeout_seconds)
        round_sample_seed_str = str(ep_sidecar.get("round_sample_seed_hex") or "")
        if not re.match(r"^0x[0-9a-fA-F]{16}$", round_sample_seed_str):
            raise PpoProbeError("PPO_SIDECAR_BAD_ROUND_SEED", f"{tr.episode_id} invalid round_sample_seed_hex")
        round_sample_seed = int(round_sample_seed_str, 16)

        rng_draw_idx = _require_strict_int(srec.get("rng_draw_index"), f"{tr.shard_id}[{r}].rng_draw_index", "INVALID_RNG_DRAW_INDEX")
        if rng_draw_idx < 1 or rng_draw_idx > 4096:
            raise PpoProbeError("INVALID_RNG_DRAW_INDEX", f"{tr.shard_id}[{r}] rng_draw_index={rng_draw_idx} out of bounds [1, 4096]")
        ep_seat_key = (tr.episode_id, tr.seat)
        prev_draw_idx = prev_draw_idx_by_ep_seat.get(ep_seat_key, 0)
        if rng_draw_idx <= prev_draw_idx:
            raise PpoProbeError("INVALID_RNG_DRAW_INDEX", f"{tr.shard_id}[{r}] non-increasing rng_draw_index={rng_draw_idx} <= {prev_draw_idx}")
        prev_draw_idx_by_ep_seat[ep_seat_key] = rng_draw_idx

        raw_u = srec.get("rng_unit_draw")
        if isinstance(raw_u, bool) or not isinstance(raw_u, (int, float)) or not math.isfinite(float(raw_u)):
            raise PpoProbeError("NON_FINITE_RNG_DRAW", f"{tr.shard_id}[{r}] non-finite rng_unit_draw={raw_u!r}")
        recorded_u = float(raw_u)
        if recorded_u < 0.0 or recorded_u >= 1.0:
            raise PpoProbeError("NON_FINITE_RNG_DRAW", f"{tr.shard_id}[{r}] out-of-range rng_unit_draw={recorded_u!r}")

        expected_u = _recompute_rng_unit_draw(round_sample_seed, rng_draw_idx)
        if abs(expected_u - recorded_u) > 1e-15:
            raise PpoProbeError(
                "PPO_RNG_DRAW_MISMATCH",
                f"{tr.shard_id}[{r}] expected_u={expected_u} != sidecar={recorded_u}",
            )
        replayed_slot = _replay_masked_cdf_sample(ort_raw[0][0], mask_row, expected_u)
        if replayed_slot != tr.selected_index:
            raise PpoProbeError(
                "PPO_RNG_SAMPLE_MISMATCH",
                f"{tr.shard_id}[{r}] deterministic RNG u={expected_u} sampled slot {replayed_slot} != recorded {tr.selected_index}",
            )
        rng_verified_steps += 1

        # 4. Verify L1 terminal reward & bootstrap independently
        if tr.done:
            if not rec["terminal"]:
                raise PpoProbeError("DONE_WITHOUT_TERMINAL", f"{tr.shard_id}[{r}] done=True without terminal settlement")
            seat_score = float(rec["final_scores"][tr.seat])
            exp_reward = max(-2.0, min(2.0, (seat_score - 25000.0) / 50000.0))
            if not math.isfinite(tr.bootstrap_value) or abs(tr.bootstrap_value) > 1e-6:
                raise PpoProbeError("NONZERO_TERMINAL_BOOTSTRAP", f"{tr.shard_id}[{r}] bootstrap={tr.bootstrap_value}")
        else:
            exp_reward = 0.0
            next_val = float(sh.arrays["ppo_value_estimate"].data[tr.next_obs_index])
            if not math.isfinite(tr.bootstrap_value) or not math.isfinite(next_val) or abs(tr.bootstrap_value - next_val) > 1e-5:
                raise PpoProbeError("BOOTSTRAP_MISMATCH", f"{tr.shard_id}[{r}] boot={tr.bootstrap_value} != next_val={next_val}")

        rew_diff = abs(tr.reward - exp_reward)
        if not math.isfinite(rew_diff) or rew_diff > 1e-5:
            raise PpoProbeError("REWARD_FORMULA_MISMATCH", f"{tr.shard_id}[{r}] reward={tr.reward} != expected={exp_reward}")
        max_reward_diff = max(max_reward_diff, rew_diff)

        recomputed_steps += 1
        if len(sample_trace_preview) < 8:
            sample_trace_preview.append(
                {
                    "episode_id": tr.episode_id,
                    "split": sh.split,
                    "seat": tr.seat,
                    "step_index": tr.step_index,
                    "selected_index": tr.selected_index,
                    "chosen_candidate": chosen_cand,
                    "command_api": exp_api,
                    "payload_sha256": exp_payload_sha,
                    "receipt_status": rec.get("receipt_status"),
                    "request_id": rec.get("request_id"),
                    "event_seq": rec.get("event_seq"),
                    "rng_draw_index": rng_draw_idx,
                    "rng_unit_draw": expected_u,
                    "replayed_rng_slot": replayed_slot,
                    "recorded_log_prob": tr.behavior_log_prob,
                    "recomputed_pt_log_prob": pt_lp,
                    "recomputed_ort_log_prob": ort_lp,
                    "recorded_value": tr.value_estimate,
                    "recomputed_pt_value": pt_v,
                    "reward": tr.reward,
                    "done": tr.done,
                    "truncated": tr.truncated,
                    "next_obs_index": tr.next_obs_index,
                    "bootstrap_value": tr.bootstrap_value,
                }
            )

    return report, {
        "total_episodes": manifest["counts"]["total_episodes"],
        "total_samples": manifest["counts"]["total_samples"],
        "valid_transitions": len(report.transitions),
        "terminal_trajectories": done_count,
        "truncated_trajectories": report.truncated_trajectories,
        "truncated_or_excluded_steps": report.truncated_or_excluded_steps,
        "truncation_reasons": report.truncation_reasons,
        "fault_rows_checked": fault_rows_checked,
        "post_fault_rows_checked": post_fault_rows_checked,
        "recomputed_steps": recomputed_steps,
        "authority_verified_steps": authority_verified_steps,
        "rng_verified_steps": rng_verified_steps,
        "max_abs_diff_log_prob_pytorch": max_lp_diff_pt,
        "max_abs_diff_log_prob_ort": max_lp_diff_ort,
        "max_abs_diff_value_pytorch": max_val_diff_pt,
        "max_abs_diff_value_ort": max_val_diff_ort,
        "max_abs_diff_reward": max_reward_diff,
        "split_counts": manifest["split_spec"]["split_counts"],
        "sample_trace_preview": sample_trace_preview,
    }


def _repack_npz_with_override(npz_path: Path, entry_name: str, new_bytes: bytes) -> tuple[str, int]:
    with zipfile.ZipFile(npz_path, "r") as zin:
        entries = {info.filename: zin.read(info.filename) for info in zin.infolist()}
    entries[entry_name] = new_bytes
    commit = json.loads(entries["_shard_commit.json"].decode("utf-8"))
    commit["entry_sha256"][entry_name] = hashlib.sha256(new_bytes).hexdigest()
    entries["_shard_commit.json"] = json.dumps(commit, indent=2).encode("utf-8")
    with zipfile.ZipFile(npz_path, "w", compression=zipfile.ZIP_DEFLATED) as zout:
        for k, v in entries.items():
            zout.writestr(k, v)
    raw = npz_path.read_bytes()
    return hashlib.sha256(raw).hexdigest(), len(raw)


def _rewrite_manifest(case_dir: Path, mutator) -> None:
    manifest_path = case_dir / "dataset_manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    mutator(case_dir, manifest)
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    sha_txt = case_dir / "sha256.txt"
    if sha_txt.is_file():
        sha_txt.unlink()


def _copy_dataset_with_sidecar(src_dir: Path, dst_dir: Path) -> Path:
    shutil.copytree(src_dir, dst_dir)
    src_sidecar = _default_sidecar_path(src_dir)
    if src_sidecar.resolve().parent == src_dir.resolve():
        return dst_dir.resolve() / src_sidecar.name
    dst_sidecar = dst_dir.resolve().with_name(dst_dir.resolve().name + ".ppo_sidecar.json")
    shutil.copy2(src_sidecar, dst_sidecar)
    src_sha = _default_sidecar_sha_path(src_sidecar)
    if src_sha.is_file():
        shutil.copy2(src_sha, _default_sidecar_sha_path(dst_sidecar))
    return dst_sidecar


def _resign_all_hashes_and_sidecar(case_dir: Path, sidecar_path: Path) -> None:
    sc = json.loads(sidecar_path.read_text(encoding="utf-8"))
    sc["dataset_manifest_sha256"] = sha256_file(case_dir / "dataset_manifest.json")
    sidecar_bytes = (json.dumps(sc, indent=2) + "\n").encode("utf-8")
    sidecar_path.write_bytes(sidecar_bytes)
    _default_sidecar_sha_path(sidecar_path).write_text(
        f"{sha256_bytes(sidecar_bytes)}  {sidecar_path.name}\n",
        encoding="utf-8",
    )
    files = sorted(p for p in case_dir.rglob("*") if p.is_file() and p.name != "sha256.txt")
    (case_dir / "sha256.txt").write_text(
        "".join(f"{sha256_file(p)}  {p.relative_to(case_dir).as_posix()}\n" for p in files),
        encoding="utf-8",
    )


def run_real_ppo_negative_matrix(
    real_ppo_dir: Path,
    truncated_ppo_dir: Path,
    model: MahjongV5Policy,
    ort_sess: ort.InferenceSession,
    expected_model_id: str,
    expected_onnx_sha256: str,
    expected_onnx_manifest_sha256: str,
    hb_state: Dict[str, float],
    hb_interval: float,
    deadline: Optional[float],
    timeout_seconds: float,
) -> List[Dict[str, str]]:
    results: List[Dict[str, str]] = []
    ds_real = load_and_verify_dataset(real_ppo_dir)
    sh_idx, valid_row = next(
        (s_i, r_i)
        for s_i, sh in enumerate(ds_real.shards)
        for r_i in range(sh.sample_count)
        if sh.arrays["ppo_valid_step"].data[r_i] == 1
        and sh.arrays["ppo_done"].data[r_i] == 0
        and float(np.sum(np.frombuffer(sh.arrays["legal_action_mask"].row_slice_bytes(r_i), dtype="<f4"))) > 1.0
    )
    done_sh_idx, done_row = next(
        (s_i, r_i)
        for s_i, sh in enumerate(ds_real.shards)
        for r_i in range(sh.sample_count)
        if sh.arrays["ppo_done"].data[r_i] == 1
    )

    ds_trunc = load_and_verify_dataset(truncated_ppo_dir)
    trunc_sh_idx = 0
    trunc_sh = ds_trunc.shards[trunc_sh_idx]
    fault_row = next(
        i for i in range(trunc_sh.sample_count)
        if trunc_sh.arrays["is_soft_timeout"].data[i] == 1 or trunc_sh.arrays["is_fallback"].data[i] == 1
    )
    fault_ep = trunc_sh.records[fault_row]["episode_id"]
    fault_seat = trunc_sh.records[fault_row]["seat"]
    fault_step = trunc_sh.records[fault_row]["step_index_in_seat_episode"]
    post_fault_row = next(
        i for i in range(trunc_sh.sample_count)
        if trunc_sh.records[i]["episode_id"] == fault_ep
        and trunc_sh.records[i]["seat"] == fault_seat
        and trunc_sh.records[i]["step_index_in_seat_episode"] > fault_step
    )

    def _expect_reader_reject(name: str, case_dir: Path, expected: Tuple[str, ...]) -> None:
        _heartbeat(f"neg:{name}", hb_state, hb_interval, deadline, timeout_seconds)
        try:
            load_and_verify_dataset(case_dir)
        except DatasetValidationError as exc:
            if exc.code not in expected:
                raise AssertionError(f"{name}: got {exc.code}, expected {expected}: {exc}") from exc
            results.append({"case": name, "rejected_code": exc.code})
            return
        raise AssertionError(f"{name}: was NOT rejected!")

    def _expect_parity_reject(
        name: str,
        case_dir: Path,
        sidecar: Path,
        expected: Tuple[str, ...],
        ort_override: Any = None,
    ) -> None:
        _heartbeat(f"neg:{name}", hb_state, hb_interval, deadline, timeout_seconds)
        ds_case = load_and_verify_dataset(case_dir)
        try:
            verify_dataset_model_parity(
                ds_case,
                model,
                ort_override if ort_override is not None else ort_sess,
                expected_model_id=expected_model_id,
                expected_onnx_sha256=expected_onnx_sha256,
                expected_onnx_manifest_sha256=expected_onnx_manifest_sha256,
                sidecar_path=sidecar,
                require_terminal=True,
                hb_state=hb_state,
                hb_interval=hb_interval,
                deadline=deadline,
                timeout_seconds=timeout_seconds,
            )
        except PpoProbeError as exc:
            if exc.code not in expected:
                raise AssertionError(f"{name}: got {exc.code}, expected {expected}: {exc}") from exc
            results.append({"case": name, "rejected_code": exc.code})
            return
        raise AssertionError(f"{name}: was NOT rejected by parity verifier!")

    with tempfile.TemporaryDirectory(prefix="ppo-neg-") as tmp_root:
        tmp = Path(tmp_root)

        # 1. Out-of-bounds selected_index (48)
        c1 = tmp / "neg_oob_selected_index"
        _copy_dataset_with_sidecar(real_ppo_dir, c1)
        def _mut_oob(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                sel = list(parse_npy_bytes(zin.read("selected_index.npy"), "sel").data)
            sel[valid_row] = 48
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "selected_index.npy", encode_npy_bytes("<i4", (len(sel),), sel))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["selected_index"] = 48
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c1, _mut_oob)
        _expect_reader_reject("real_ppo_oob_selected_index", c1, ("PPO_ACTION_MASKED_SLOT",))

        # 2. Masked slot selected_index
        c2 = tmp / "neg_masked_slot_selected"
        _copy_dataset_with_sidecar(real_ppo_dir, c2)
        mask_row = np.frombuffer(ds_real.shards[sh_idx].arrays["legal_action_mask"].row_slice_bytes(valid_row), dtype=np.dtype("<f4"))
        masked_slot = int(np.flatnonzero(mask_row == 0.0)[0])
        def _mut_masked(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                sel = list(parse_npy_bytes(zin.read("selected_index.npy"), "sel").data)
            sel[valid_row] = masked_slot
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "selected_index.npy", encode_npy_bytes("<i4", (len(sel),), sel))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["selected_index"] = masked_slot
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c2, _mut_masked)
        _expect_reader_reject("real_ppo_masked_slot_action", c2, ("PPO_ACTION_MASKED_SLOT",))

        # 3. Positive fabricated log_prob (+0.25)
        c3 = tmp / "neg_positive_log_prob"
        _copy_dataset_with_sidecar(real_ppo_dir, c3)
        def _mut_pos_lp(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                lp = list(parse_npy_bytes(zin.read("ppo_behavior_log_prob.npy"), "lp").data)
            lp[valid_row] = 0.25
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lp),), lp))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["ppo_behavior_log_prob"] = 0.25
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c3, _mut_pos_lp)
        _expect_reader_reject("real_ppo_positive_fabricated_log_prob", c3, ("INVALID_PPO_LOG_PROB",))

        # 4. Mismatched finite negative log_prob (-9.99)
        c4 = tmp / "neg_mismatched_log_prob"
        sc4 = _copy_dataset_with_sidecar(real_ppo_dir, c4)
        def _mut_mis_lp(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                lp = list(parse_npy_bytes(zin.read("ppo_behavior_log_prob.npy"), "lp").data)
            lp[valid_row] = -9.99
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lp),), lp))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["ppo_behavior_log_prob"] = -9.99
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c4, _mut_mis_lp)
        _resign_all_hashes_and_sidecar(c4, sc4)
        _expect_parity_reject("real_ppo_mismatched_finite_log_prob", c4, sc4, ("MODEL_LOG_PROB_MISMATCH",))

        # 5. Missing behavior evidence
        c5 = tmp / "neg_missing_evidence"
        _copy_dataset_with_sidecar(real_ppo_dir, c5)
        def _mut_miss_ev(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                hlp = list(parse_npy_bytes(zin.read("ppo_has_behavior_log_prob.npy"), "hlp").data)
                lp = list(parse_npy_bytes(zin.read("ppo_behavior_log_prob.npy"), "lp").data)
            hlp[valid_row] = 0
            lp[valid_row] = 0.0
            _repack_npz_with_override(npz, "ppo_has_behavior_log_prob.npy", encode_npy_bytes("|u1", (len(hlp),), hlp))
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lp),), lp))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["ppo_has_behavior_log_prob"] = False
            recs[valid_row]["ppo_behavior_log_prob"] = None
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c5, _mut_miss_ev)
        _expect_reader_reject("real_ppo_missing_behavior_evidence", c5, ("MISSING_PPO_EVIDENCE",))

        # 6. Post-fault training sample marked ppo_valid_step = 1
        c6 = tmp / "neg_post_fault_eligible"
        _copy_dataset_with_sidecar(truncated_ppo_dir, c6)
        def _mut_post_fault(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][trunc_sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                pv = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
            pv[post_fault_row] = 1
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "ppo_valid_step.npy", encode_npy_bytes("|u1", (len(pv),), pv))
            sm["ppo_valid_count"] = int(sm["ppo_valid_count"]) + 1
            m["counts"]["ppo_valid_steps"] = int(m["counts"]["ppo_valid_steps"]) + 1
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[post_fault_row]["ppo_valid_step"] = True
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c6, _mut_post_fault)
        _expect_reader_reject("real_ppo_post_fault_step_eligible", c6, ("UNTRUNCATED_FAULT_STEP", "FAULT_STEP_ELIGIBLE"))

        # 7. Wrong terminal reward
        c7 = tmp / "neg_wrong_reward"
        _copy_dataset_with_sidecar(real_ppo_dir, c7)
        def _mut_rew(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][done_sh_idx]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                rw = list(parse_npy_bytes(zin.read("ppo_reward.npy"), "rw").data)
            rw[done_row] = 0.777
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(npz, "ppo_reward.npy", encode_npy_bytes("<f4", (len(rw),), rw))
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[done_row]["ppo_reward"] = 0.777
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c7, _mut_rew)
        _expect_reader_reject("real_ppo_wrong_terminal_reward", c7, ("INVALID_PPO_TERMINAL_STEP",))

        # 8. [D-1-01] Keep real receipt (Applied / request_id / event_seq), replace slot with another legal slot,
        #    recompute valid log_prob & full hashes (incl. sidecar dataset_manifest_sha256) -> MUST REJECT!
        c8 = tmp / "neg_accepted_slot_swapped"
        sc8 = _copy_dataset_with_sidecar(real_ppo_dir, c8)
        sh_src = ds_real.shards[sh_idx]
        inp8 = {
            n: np.frombuffer(sh_src.arrays[n].row_slice_bytes(valid_row), dtype="<f4").reshape((1,) + shape)
            for n, shape in INPUT_SPECS
        }
        logits8 = ort_sess.run(["ordinary_logits"], inp8)[0][0]
        old_slot8 = int(sh_src.records[valid_row]["selected_index"])
        new_slot8 = next(int(x) for x in np.flatnonzero(mask_row == 1.0) if int(x) != old_slot8)
        new_lp8 = float(np.float32(_compute_masked_log_probs_np(logits8, mask_row)[new_slot8]))
        def _mut_swap_slot(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][sh_idx]
            npz = d / sm["npz_path"]
            sel = list(sh_src.arrays["selected_index"].data)
            sel[valid_row] = new_slot8
            lps = list(sh_src.arrays["ppo_behavior_log_prob"].data)
            lps[valid_row] = new_lp8
            _repack_npz_with_override(npz, "selected_index.npy", encode_npy_bytes("<i4", (len(sel),), sel))
            sm["sha256"], sm["byte_size"] = _repack_npz_with_override(
                npz, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lps),), lps)
            )
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["selected_index"] = new_slot8
            recs[valid_row]["ppo_behavior_log_prob"] = new_lp8
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest(c8, _mut_swap_slot)
        _resign_all_hashes_and_sidecar(c8, sc8)
        _expect_parity_reject("real_ppo_accepted_slot_swapped_with_valid_prob", c8, sc8, ("PPO_SIDECAR_SLOT_MISMATCH",))

        # 9. [D-1-02] Keep model_id, tamper seat_profiles[*].onnx_sha256 to 64 zeros & resign -> MUST REJECT!
        c9 = tmp / "neg_same_model_id_wrong_onnx_sha"
        sc9 = _copy_dataset_with_sidecar(real_ppo_dir, c9)
        def _mut_model_sha(_d: Path, m: Dict[str, Any]) -> None:
            for sp in m["policy_metadata"]["seat_profiles"]:
                if sp.get("onnx_sha256"):
                    sp["onnx_sha256"] = "0" * 64
        _rewrite_manifest(c9, _mut_model_sha)
        _resign_all_hashes_and_sidecar(c9, sc9)
        _expect_parity_reject("real_ppo_same_model_id_wrong_onnx_sha", c9, sc9, ("MODEL_HASH_MISMATCH",))

        # 10. [D-1-02] Non-finite ORT output (NaN logits & value) -> MUST REJECT!
        class _NanOrtSession:
            def run(self, outputs: List[str], inputs: Dict[str, np.ndarray]) -> List[np.ndarray]:
                ordinary, cheat, value = ort_sess.run(outputs, inputs)
                ordinary = ordinary.copy()
                value = value.copy()
                ordinary[:] = np.nan
                value[:] = np.nan
                return [ordinary, cheat, value]

        _expect_parity_reject(
            "real_ppo_nonfinite_ort_output",
            real_ppo_dir,
            _default_sidecar_path(real_ppo_dir),
            ("NON_FINITE_MODEL_OUTPUT",),
            ort_override=_NanOrtSession(),
        )

        # 11a. [D-3-01] Missing co-located sidecar digest without altering sha256.txt -> reader rejects cleanly!
        c11a = tmp / "neg_missing_sidecar_digest_reader"
        sc11a = _copy_dataset_with_sidecar(real_ppo_dir, c11a)
        sha11a = _default_sidecar_sha_path(sc11a)
        if sha11a.is_file():
            sha11a.unlink()
        if sc11a.resolve().parent == c11a.resolve():
            _expect_reader_reject("real_ppo_missing_sidecar_digest_manifest", c11a, ("SHA256_MANIFEST_MISSING_FILE",))

        # 11b. [D-2-02] Missing sidecar .sha256 digest -> verifier MUST REJECT!
        c11 = tmp / "neg_missing_sidecar_digest"
        sc11 = _copy_dataset_with_sidecar(real_ppo_dir, c11)
        sha11 = _default_sidecar_sha_path(sc11)
        if sha11.is_file():
            sha11.unlink()
        if sc11.resolve().parent == c11.resolve():
            # Strip ppo_sidecar.sha256 from sha256.txt so reader succeeds and verifier must reject digest absence.
            sha_lines = [ln for ln in (c11 / "sha256.txt").read_text(encoding="utf-8").splitlines() if not ln.endswith("  " + sha11.name)]
            (c11 / "sha256.txt").write_text("\n".join(sha_lines) + "\n", encoding="utf-8")
        _expect_parity_reject("real_ppo_missing_sidecar_digest", c11, sc11, ("PPO_SIDECAR_DIGEST_MISSING",))

        # 12. [D-2-02] Contradictory authority_request_fact (Rejected / empty receipt_id / wrong evaluated_state_version) -> MUST REJECT!
        c12 = tmp / "neg_contradictory_authority_receipt"
        sc12 = _copy_dataset_with_sidecar(real_ppo_dir, c12)
        sc12_doc = json.loads(sc12.read_text(encoding="utf-8"))
        row12 = ds_real.shards[sh_idx].records[valid_row]
        ep12 = next(e for e in sc12_doc["episodes"] if e["episode_id"] == row12["episode_id"])
        sr12 = next(s for s in ep12["records"] if s["seat"] == row12["seat"] and s["step_index_in_seat_episode"] == row12["step_index_in_seat_episode"])
        sr12["authority_request_fact"]["status"] = "Rejected"
        sr12["authority_request_fact"]["receipt_id"] = ""
        sr12["authority_request_fact"]["evaluated_state_version"] = str(int(row12["state_version"]) + 1)
        sc12.write_text(json.dumps(sc12_doc, indent=2) + "\n", encoding="utf-8")
        _resign_all_hashes_and_sidecar(c12, sc12)
        _expect_parity_reject("real_ppo_contradictory_authority_receipt", c12, sc12, ("AUTHORITY_RECEIPT_CONFLICT",))

        # 13. [D-2-02] Non-finite rng_unit_draw (NaN) -> MUST REJECT!
        c13 = tmp / "neg_nonfinite_rng_draw"
        sc13 = _copy_dataset_with_sidecar(real_ppo_dir, c13)
        sc13_doc = json.loads(sc13.read_text(encoding="utf-8"))
        ep13 = next(e for e in sc13_doc["episodes"] if e["episode_id"] == row12["episode_id"])
        sr13 = next(s for s in ep13["records"] if s["seat"] == row12["seat"] and s["step_index_in_seat_episode"] == row12["step_index_in_seat_episode"])
        sr13["rng_unit_draw"] = float("nan")
        sc13.write_text(json.dumps(sc13_doc, indent=2) + "\n", encoding="utf-8")
        _resign_all_hashes_and_sidecar(c13, sc13)
        _expect_parity_reject("real_ppo_nonfinite_rng_draw", c13, sc13, ("NON_FINITE_RNG_DRAW",))

        # 14. [D-2-02] Unbounded rng_draw_index (10**9) -> MUST REJECT immediately within bounded budget!
        c14 = tmp / "neg_unbounded_rng_draw_index"
        sc14 = _copy_dataset_with_sidecar(real_ppo_dir, c14)
        sc14_doc = json.loads(sc14.read_text(encoding="utf-8"))
        ep14 = next(e for e in sc14_doc["episodes"] if e["episode_id"] == row12["episode_id"])
        sr14 = next(s for s in ep14["records"] if s["seat"] == row12["seat"] and s["step_index_in_seat_episode"] == row12["step_index_in_seat_episode"])
        sr14["rng_draw_index"] = 1_000_000_000
        sc14.write_text(json.dumps(sc14_doc, indent=2) + "\n", encoding="utf-8")
        _resign_all_hashes_and_sidecar(c14, sc14)
        _expect_parity_reject("real_ppo_unbounded_rng_draw_index", c14, sc14, ("INVALID_RNG_DRAW_INDEX",))

    return results


def _build_gae_batch(
    ds: LoadedDataset,
    report: PpoTrajectoryReport,
    split: str,
    gamma: float = 0.99,
    gae_lambda: float = 0.95,
) -> Dict[str, Any]:
    if ds.manifest.get("export_mode") == HANCHAN_EXPORT_MODE:
        raise PpoProbeError("SINGLE_HAND_PROBE_REQUIRED", "Use train_l1_ppo.py for half-match PPO verification and updates.")
    shard_map = {s.shard_id: s for s in ds.shards}
    split_transitions = [t for t in report.transitions if shard_map[t.shard_id].split == split]
    if not split_transitions:
        raise PpoProbeError("EMPTY_PPO_TRAIN_SPLIT", f"No valid PPO transitions in split={split!r}")

    by_traj: Dict[Tuple[str, int], List[PpoTransition]] = {}
    for tr in split_transitions:
        by_traj.setdefault((tr.episode_id, tr.seat), []).append(tr)

    ordered: List[Tuple[PpoTransition, float, float]] = []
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

    if n > 1 and float(np.std(advantages)) > 1e-8:
        adv_norm = (advantages - float(np.mean(advantages))) / (float(np.std(advantages)) + 1e-8)
    else:
        adv_norm = advantages.copy()

    return {
        "n": n,
        "trajectories": len(by_traj),
        "terminal_trajectories": sum(1 for tr in split_transitions if tr.done),
        "inputs": {k: torch.from_numpy(v) for k, v in tensors.items()},
        "actions": torch.from_numpy(actions),
        "old_log_probs": torch.from_numpy(old_lps),
        "old_values": torch.from_numpy(old_vals),
        "advantages": torch.from_numpy(adv_norm.astype(np.float32)),
        "returns": torch.from_numpy(returns),
    }


def run_bounded_ppo_probe(
    ds: LoadedDataset,
    report: PpoTrajectoryReport,
    checkpoint_path: Path,
    *,
    split: str,
    steps: int,
    seed: int,
    lr: float = 1e-4,
    clip_eps: float = 0.2,
    vf_coef: float = 0.5,
    ent_coef: float = 0.01,
    hb_state: Optional[Dict[str, float]] = None,
    hb_interval: float = 30.0,
    deadline: Optional[float] = None,
    timeout_seconds: float = 0.0,
) -> Dict[str, Any]:
    if hb_state is None:
        now = time.perf_counter()
        hb_state = {"t0": now, "last_hb": now}
    _heartbeat("ppo_probe:entry", hb_state, hb_interval, deadline, timeout_seconds)

    torch.manual_seed(seed)
    np.random.seed(seed)
    torch.set_num_threads(1)
    torch.use_deterministic_algorithms(True)

    ckpt = torch.load(checkpoint_path, map_location="cpu", weights_only=False)
    if ckpt.get("checkpoint_format_version") != CHECKPOINT_FORMAT_VERSION:
        raise PpoProbeError("CHECKPOINT_FORMAT_MISMATCH", f"Unexpected format {ckpt.get('checkpoint_format_version')!r}")

    try:
        model = build_checkpoint_model(ckpt.get("model_config"))
    except ValueError as exc:
        raise PpoProbeError("CHECKPOINT_CONFIG_MISMATCH", str(exc)) from exc
    model.load_state_dict(ckpt["model_state_dict"], strict=True)

    _heartbeat("ppo_probe:build_batch", hb_state, hb_interval, deadline, timeout_seconds)
    batch = _build_gae_batch(ds, report, split=split)
    inp = batch["inputs"]
    actions = batch["actions"]
    old_lps = batch["old_log_probs"]
    adv = batch["advantages"]
    rets = batch["returns"]

    model_inputs = tuple(inp[name] for name, _ in INPUT_SPECS)
    mask = inp["legal_action_mask"]

    initial_params = [p.detach().clone() for p in model.parameters()]

    _heartbeat("ppo_probe:pre_step0", hb_state, hb_interval, deadline, timeout_seconds)
    prev_draw_idx_by_ep_seat: Dict[Tuple[str, int], int] = {}

    model.eval()
    with torch.no_grad():
        ord0, val0 = batched_policy_forward(model, model_inputs)
        if not (bool(torch.all(torch.isfinite(ord0)).item()) and bool(torch.all(torch.isfinite(val0)).item())):
            raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", "Step 0 pre-update check yielded non-finite outputs")
        lp_vec0 = _compute_masked_log_probs_torch(ord0, mask)
        new_lp0 = lp_vec0.gather(1, actions.unsqueeze(1)).squeeze(1)
        ratio0 = torch.exp(new_lp0 - old_lps)
        if not bool(torch.all(torch.isfinite(ratio0)).item()):
            raise PpoProbeError("NON_FINITE_STEP0_RATIO", "Step 0 ratio contains non-finite values")
        step0_ratio_mean = float(ratio0.mean().item())
        step0_ratio_max_dev = float(torch.max(torch.abs(ratio0 - 1.0)).item())
        step0_val_max_dev = float(torch.max(torch.abs(val0.squeeze(-1) - batch["old_values"])).item())

    for label, fval in (
        ("step0_ratio_mean", step0_ratio_mean),
        ("step0_ratio_max_dev", step0_ratio_max_dev),
        ("step0_val_max_dev", step0_val_max_dev),
    ):
        if not math.isfinite(fval):
            raise PpoProbeError("NON_FINITE_STEP0_METRIC", f"{label}={fval!r} is not finite")
    if step0_ratio_max_dev > 1e-4:
        raise PpoProbeError("STEP0_RATIO_MISMATCH", f"Pre-update ratio deviated from 1.0 by {step0_ratio_max_dev}")

    begin_ppo_updates(model)
    optimizer = torch.optim.Adam(model.parameters(), lr=lr)
    step_logs: List[Dict[str, Any]] = []

    for step_idx in range(1, steps + 1):
        _heartbeat(f"ppo_probe:step_{step_idx}_start", hb_state, hb_interval, deadline, timeout_seconds)
        optimizer.zero_grad(set_to_none=True)
        # Accumulate a full-batch gradient while releasing each chunk's activations.
        metrics = torch.zeros(4, dtype=torch.float64)
        log_ratios = []
        for start in range(0, len(actions), 128):
            _heartbeat(f"ppo_probe:step_{step_idx}_batch", hb_state, hb_interval, deadline, timeout_seconds)
            chunk = slice(start, min(start + 128, len(actions)))
            ord_logits, _, values = model(*(tensor[chunk] for tensor in model_inputs))
            if not (bool(torch.all(torch.isfinite(ord_logits)).item()) and bool(torch.all(torch.isfinite(values)).item())):
                raise PpoProbeError("NON_FINITE_MODEL_OUTPUT", f"Step {step_idx} emitted non-finite forward outputs")
            chunk_mask = mask[chunk]
            lp_vec = _compute_masked_log_probs_torch(ord_logits, chunk_mask)
            probs = torch.where(chunk_mask == 1.0, torch.exp(lp_vec), torch.zeros_like(lp_vec))
            entropy = -(probs * torch.where(chunk_mask == 1.0, lp_vec, torch.zeros_like(lp_vec))).sum(dim=-1).mean()

            new_lp = lp_vec.gather(1, actions[chunk].unsqueeze(1)).squeeze(1)
            log_ratio = new_lp - old_lps[chunk]
            ratio = torch.exp(log_ratio)

            surr1 = ratio * adv[chunk]
            surr2 = torch.clamp(ratio, 1.0 - clip_eps, 1.0 + clip_eps) * adv[chunk]
            policy_loss = -torch.min(surr1, surr2).mean()
            value_loss = 0.5 * F.mse_loss(values.squeeze(-1), rets[chunk])
            loss = policy_loss + vf_coef * value_loss - ent_coef * entropy

            if not torch.isfinite(loss):
                raise PpoProbeError("NON_FINITE_PPO_LOSS", f"Step {step_idx} produced non-finite loss={loss.item()}")

            fraction = (chunk.stop - chunk.start) / len(actions)
            (loss * fraction).backward()
            metrics += torch.stack((policy_loss, value_loss, entropy, loss)).detach().double() * fraction
            log_ratios.append(log_ratio.detach())

        policy_loss, value_loss, entropy, loss = metrics.tolist()
        log_ratio = torch.cat(log_ratios)
        ratio = torch.exp(log_ratio)
        for p_name, param in model.named_parameters():
            if param.grad is not None and not torch.all(torch.isfinite(param.grad)):
                raise PpoProbeError("NON_FINITE_PPO_GRAD", f"Step {step_idx} non-finite grad in {p_name}")

        grad_norm = float(torch.nn.utils.clip_grad_norm_(model.parameters(), 0.5).item())
        if not math.isfinite(grad_norm):
            raise PpoProbeError("NON_FINITE_GRAD_NORM", f"Step {step_idx} grad_norm={grad_norm}")

        optimizer.step()

        with torch.no_grad():
            approx_kl = float(((ratio - 1.0) - log_ratio).mean().item())
            clip_frac = float(((torch.abs(ratio - 1.0) > clip_eps).float().mean()).item())
            step_doc = {
                "step": step_idx,
                "ratio_mean": float(ratio.mean().item()),
                "ratio_min": float(ratio.min().item()),
                "ratio_max": float(ratio.max().item()),
                "policy_loss": policy_loss,
                "value_loss": value_loss,
                "entropy": entropy,
                "total_loss": loss,
                "grad_norm": grad_norm,
                "approx_kl": approx_kl,
                "clip_fraction": clip_frac,
            }
            for k, v in step_doc.items():
                if k != "step" and not math.isfinite(float(v)):
                    raise PpoProbeError("NON_FINITE_STEP_METRIC", f"Step {step_idx} {k}={v!r} is not finite")
            step_logs.append(step_doc)
        _heartbeat(f"ppo_probe:step_{step_idx}_end", hb_state, hb_interval, deadline, timeout_seconds)

    sq_delta = 0.0
    for p0, p1 in zip(initial_params, model.parameters()):
        if not torch.all(torch.isfinite(p1)):
            raise PpoProbeError("NON_FINITE_UPDATED_PARAM", "Parameter became non-finite after PPO step")
        diff = (p1.detach() - p0).double()
        sq_delta += float(torch.sum(diff * diff).item())
    param_l2_delta = math.sqrt(sq_delta)
    if not math.isfinite(param_l2_delta) or param_l2_delta <= 0.0:
        raise PpoProbeError("NO_PARAM_UPDATE", f"Invalid param_l2_delta={param_l2_delta}")

    return {
        "split": split,
        "trajectories_consumed": batch["trajectories"],
        "terminal_trajectories_consumed": batch["terminal_trajectories"],
        "eligible_steps_consumed": batch["n"],
        "probe_steps": steps,
        "lr": lr,
        "clip_eps": clip_eps,
        "step0_pre_update_ratio_mean": step0_ratio_mean,
        "step0_pre_update_ratio_max_abs_dev_from_1": step0_ratio_max_dev,
        "step0_pre_update_value_max_abs_dev": step0_val_max_dev,
        "all_losses_finite": True,
        "all_grads_finite": True,
        "param_l2_delta": param_l2_delta,
        "steps": step_logs,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify real PPO trajectories and run bounded CPU PPO update probe.")
    parser.add_argument("--real-ppo-dataset", type=Path, required=True)
    parser.add_argument("--truncated-ppo-dataset", type=Path, required=True)
    parser.add_argument("--real-sidecar", type=Path, default=None)
    parser.add_argument("--truncated-sidecar", type=Path, default=None)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--onnx-dir", type=Path, required=True)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--probe-split", type=str, default="train")
    parser.add_argument("--probe-steps", type=int, default=4)
    parser.add_argument("--seed", type=int, default=20261205)
    parser.add_argument("--timeout-seconds", type=float, default=300.0)
    parser.add_argument("--heartbeat-seconds", type=float, default=30.0)
    args = parser.parse_args()

    if not math.isfinite(args.timeout_seconds) or args.timeout_seconds <= 0.0:
        print(f"ERROR: --timeout-seconds must be finite and > 0, got {args.timeout_seconds!r}.", file=sys.stderr)
        return 1
    if not math.isfinite(args.heartbeat_seconds) or args.heartbeat_seconds <= 0.0:
        print(f"ERROR: --heartbeat-seconds must be finite and > 0, got {args.heartbeat_seconds!r}.", file=sys.stderr)
        return 1
    if args.probe_steps <= 0:
        print(f"ERROR: --probe-steps must be > 0, got {args.probe_steps!r}.", file=sys.stderr)
        return 1

    out_dir = args.output_dir.resolve()
    if out_dir.exists() and any(out_dir.iterdir()):
        print(f"ERROR: OUTPUT_DIR_OCCUPIED: {out_dir}", file=sys.stderr)
        return 2

    t0 = time.perf_counter()
    deadline = t0 + float(args.timeout_seconds)
    hb_state: Dict[str, float] = {"t0": t0, "last_hb": t0}

    staging: Optional[Path] = None
    try:
        _heartbeat("init:load_model_identity", hb_state, args.heartbeat_seconds, deadline, args.timeout_seconds)
        ckpt_path = args.checkpoint.resolve()
        onnx_manifest_path = args.onnx_dir.resolve() / "model_manifest.v1.json"
        onnx_model_path = args.onnx_dir.resolve() / "mahjong_l1_bc_v1.onnx"
        ckpt_sha = sha256_file(ckpt_path)
        onnx_manifest_sha = sha256_file(onnx_manifest_path)
        onnx_sha = sha256_file(onnx_model_path)

        manifest_doc = json.loads(onnx_manifest_path.read_text(encoding="utf-8"))
        expected_model_id = str(manifest_doc["model_id"])
        if manifest_doc["source_checkpoint"]["sha256"] != ckpt_sha:
            raise PpoProbeError("CHECKPOINT_MANIFEST_MISMATCH", "ONNX manifest source_checkpoint sha256 mismatch")
        if manifest_doc["onnx_artifact"]["sha256"] != onnx_sha:
            raise PpoProbeError("ONNX_SHA_MISMATCH", "ONNX sha256 mismatch")

        ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
        try:
            model = build_checkpoint_model(ckpt.get("model_config"))
        except ValueError as exc:
            raise PpoProbeError("CHECKPOINT_CONFIG_MISMATCH", str(exc)) from exc
        model.load_state_dict(ckpt["model_state_dict"], strict=True)
        model.eval()

        sess_opts = ort.SessionOptions()
        sess_opts.intra_op_num_threads = 1
        sess_opts.inter_op_num_threads = 1
        ort_sess = ort.InferenceSession(str(onnx_model_path), sess_options=sess_opts, providers=["CPUExecutionProvider"])

        ds_real = load_and_verify_dataset(args.real_ppo_dataset)
        real_report, real_summary = verify_dataset_model_parity(
            ds_real,
            model,
            ort_sess,
            expected_model_id=expected_model_id,
            expected_onnx_sha256=onnx_sha,
            expected_onnx_manifest_sha256=onnx_manifest_sha,
            sidecar_path=args.real_sidecar,
            require_terminal=True,
            hb_state=hb_state,
            hb_interval=args.heartbeat_seconds,
            deadline=deadline,
            timeout_seconds=args.timeout_seconds,
        )

        ds_trunc = load_and_verify_dataset(args.truncated_ppo_dataset)
        _, trunc_summary = verify_dataset_model_parity(
            ds_trunc,
            model,
            ort_sess,
            expected_model_id=expected_model_id,
            expected_onnx_sha256=onnx_sha,
            expected_onnx_manifest_sha256=onnx_manifest_sha,
            sidecar_path=args.truncated_sidecar,
            require_terminal=False,
            min_truncated_trajectories=2,
            hb_state=hb_state,
            hb_interval=args.heartbeat_seconds,
            deadline=deadline,
            timeout_seconds=args.timeout_seconds,
        )

        neg_results = run_real_ppo_negative_matrix(
            args.real_ppo_dataset,
            args.truncated_ppo_dataset,
            model,
            ort_sess,
            expected_model_id,
            onnx_sha,
            onnx_manifest_sha,
            hb_state=hb_state,
            hb_interval=args.heartbeat_seconds,
            deadline=deadline,
            timeout_seconds=args.timeout_seconds,
        )

        probe_summary = run_bounded_ppo_probe(
            ds_real,
            real_report,
            ckpt_path,
            split=args.probe_split,
            steps=args.probe_steps,
            seed=args.seed,
            hb_state=hb_state,
            hb_interval=args.heartbeat_seconds,
            deadline=deadline,
            timeout_seconds=args.timeout_seconds,
        )

        _heartbeat("publish:pre_staging", hb_state, args.heartbeat_seconds, deadline, args.timeout_seconds)
        summary_doc = {
            "status": "PASS",
            "source_model": {
                "model_id": expected_model_id,
                "checkpoint_path": str(ckpt_path),
                "checkpoint_sha256": ckpt_sha,
                "onnx_manifest_path": str(onnx_manifest_path),
                "onnx_manifest_sha256": onnx_manifest_sha,
                "onnx_path": str(onnx_model_path),
                "onnx_sha256": onnx_sha,
            },
            "real_ppo_verification": real_summary,
            "truncated_ppo_verification": trunc_summary,
            "ppo_negative_matrix": neg_results,
            "bounded_ppo_update_probe": probe_summary,
        }

        out_dir.parent.mkdir(parents=True, exist_ok=True)
        staging = Path(tempfile.mkdtemp(dir=str(out_dir.parent), prefix=f".{out_dir.name}.staging-"))
        sum_bytes = (json.dumps(summary_doc, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
        sum_path = staging / "ppo_verification_and_probe_summary.json"
        sum_path.write_bytes(sum_bytes)
        (staging / "sha256.txt").write_text(
            f"{sha256_bytes(sum_bytes)}  ppo_verification_and_probe_summary.json\n",
            encoding="utf-8",
        )
        _heartbeat("publish:pre_replace", hb_state, args.heartbeat_seconds, deadline, args.timeout_seconds)
        if out_dir.exists():
            out_dir.rmdir()
        os.replace(staging, out_dir)
        staging = None
    except TimeoutError as exc:
        print(f"ERROR: TIMEOUT: {exc}", file=sys.stderr, flush=True)
        return 1
    finally:
        if staging is not None and staging.exists():
            shutil.rmtree(staging, ignore_errors=True)

    print(json.dumps(summary_doc, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
