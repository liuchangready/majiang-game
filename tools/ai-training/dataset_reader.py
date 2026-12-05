"""Versioned dataset shard reader and contract validator for M2-04 (Mahjong Character AI).

Works with pure Python 3.11 standard library (no third-party dependencies required) and
provides optional NumPy/PyTorch tensor conversion via NpyArray.to_numpy() / .to_torch().
"""

from __future__ import annotations

import hashlib
import json
import math
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable, Dict, Iterable, List, Optional, Set, Tuple

from npy_io import NpyArray, NpyFormatError, parse_npy_bytes, read_npz_with_hashes

try:
    import numpy as _np  # type: ignore
except ImportError:  # pragma: no cover - pure-Python fallback
    _np = None


EXPECTED_SCHEMA_VERSION = "ai-tensor-contract-v1"
EXPECTED_LAYOUT_VERSION = 1
EXPECTED_FEATURE_VERSION = 1
EXPECTED_CAPABILITY_VERSION = 1
EXPECTED_RULESET_VERSION = "v5-riichi-standard-1"
EXPECTED_RULESET_VERSION_NUMBER = 1
EXPECTED_SHARD_FORMAT_VERSION = "mahjong-ai-npz-shard-v1"
EXPECTED_MANIFEST_VERSION = "mahjong-ai-dataset-manifest-v1"

BINARY_U1_ARRAYS: Set[str] = {
    "encoded_inputs_valid",
    "bc_eligible",
    "authoritative_accepted",
    "is_rejected",
    "is_fallback",
    "is_soft_timeout",
    "is_authoritative_timeout",
    "is_replayed",
    "has_terminal_settlement",
    "ppo_has_behavior_log_prob",
    "ppo_has_value_estimate",
    "ppo_done",
    "ppo_truncated",
    "ppo_has_bootstrap_value",
    "ppo_valid_step",
}

ALLOWED_POLICY_KINDS: Set[str] = {"teacher", "model", "fallback", "recovered_sourceless"}
DECISION_STATUS_TO_CODE: Dict[str, int] = {
    "accepted": 0,
    "optional_skip": 1,
    "rejected": 2,
    "reconciled_sourceless_rejected": 2,
    "fallback": 3,
    "soft_timeout": 4,
    "authoritative_timeout": 5,
    "invalidated": 6,
    "capacity_overflow_fallback": 7,
    "pending": 8,
    "reconciled_sourceless": 9,
}
REQUIRED_RECORD_FIELDS: Tuple[str, ...] = (
    "sample_index",
    "sample_uid",
    "episode_id",
    "episode_local_id",
    "group_id",
    "split",
    "provenance",
    "base_seed_hex",
    "seat",
    "step_index_in_seat_episode",
    "window_kind",
    "action_head",
    "state_version",
    "policy_kind",
    "teacher_or_model_version",
    "selected_index",
    "bc_label_index",
    "bc_eligible",
    "decision_status",
    "authoritative_accepted",
    "receipt_status",
    "is_rejected",
    "is_fallback",
    "is_soft_timeout",
    "is_authoritative_timeout",
    "replayed",
    "encoded_inputs_valid",
    "ppo_valid_step",
    "ppo_has_behavior_log_prob",
    "ppo_behavior_log_prob",
    "ppo_has_value_estimate",
    "ppo_value_estimate",
    "ppo_reward",
    "ppo_done",
    "ppo_truncated",
    "ppo_next_obs_index",
    "ppo_has_bootstrap_value",
    "ppo_bootstrap_value",
    "terminal",
    "seat_final_score",
    "seat_score_delta_norm",
)

EXPECTED_INPUT_TENSOR_SHAPES: Dict[str, Tuple[int, ...]] = {
    "board_features": (76, 34),
    "legal_action_features": (48, 24),
    "legal_action_mask": (48,),
    "cheat_context": (20,),
    "character_style": (5,),
    "cheat_option_features": (65, 28),
    "cheat_option_mask": (65,),
}

REQUIRED_SCALAR_ARRAYS: Dict[str, str] = {
    "encoded_inputs_valid": "|u1",
    "window_kind": "|u1",
    "action_head": "|u1",
    "selected_index": "<i4",
    "bc_label_index": "<i4",
    "bc_eligible": "|u1",
    "authoritative_accepted": "|u1",
    "is_rejected": "|u1",
    "is_fallback": "|u1",
    "is_soft_timeout": "|u1",
    "is_authoritative_timeout": "|u1",
    "is_replayed": "|u1",
    "decision_status_code": "<i4",
    "round_terminal_score": "<f4",
    "round_score_delta_norm": "<f4",
    "has_terminal_settlement": "|u1",
    "cheat_cost": "<i4",
    "ppo_has_behavior_log_prob": "|u1",
    "ppo_behavior_log_prob": "<f4",
    "ppo_has_value_estimate": "|u1",
    "ppo_value_estimate": "<f4",
    "ppo_reward": "<f4",
    "ppo_done": "|u1",
    "ppo_truncated": "|u1",
    "ppo_next_obs_index": "<i4",
    "ppo_bootstrap_value": "<f4",
    "ppo_has_bootstrap_value": "|u1",
    "ppo_valid_step": "|u1",
    "step_index_in_seat_episode": "<i4",
    "episode_local_id": "<i4",
    "seat": "|u1",
}

FORBIDDEN_METADATA_KEYS: Set[str] = {
    "wallOrder",
    "wall_order",
    "wallTiles",
    "wall_tiles",
    "deadWall",
    "dead_wall",
    "uraDora",
    "ura_dora",
    "opponentClosedHand",
    "opponent_closed_hand",
    "hiddenTiles",
    "hidden_tiles",
    "tilePositionMap",
}


class DatasetValidationError(ValueError):
    """Raised when a dataset manifest, write boundary, shard, mask, label, or split is invalid."""

    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


@dataclass(frozen=True)
class LoadedShard:
    shard_id: str
    split: str
    npz_path: Path
    records_path: Path
    sample_count: int
    bc_eligible_count: int
    ppo_valid_count: int
    arrays: Dict[str, NpyArray]
    records: List[Dict[str, Any]]
    commit_info: Dict[str, Any]

    def sample_tensor_bytes(self, tensor_name: str, row_index: int) -> bytes:
        return self.arrays[tensor_name].row_slice_bytes(row_index)

    def sample_tensor_sha256(self, tensor_name: str, row_index: int) -> str:
        return hashlib.sha256(self.sample_tensor_bytes(tensor_name, row_index)).hexdigest()


@dataclass(frozen=True)
class LoadedDataset:
    root_dir: Path
    manifest: Dict[str, Any]
    shards: List[LoadedShard]

    def shards_for_split(self, split: str) -> List[LoadedShard]:
        return [s for s in self.shards if s.split == split]


@dataclass(frozen=True)
class PpoTransition:
    shard_id: str
    row_index: int
    episode_id: str
    seat: int
    step_index: int
    action_head: int
    selected_index: int
    behavior_log_prob: float
    value_estimate: float
    reward: float
    done: bool
    truncated: bool
    next_obs_index: int
    bootstrap_value: float


@dataclass(frozen=True)
class PpoTrajectoryReport:
    transitions: List[PpoTransition]
    truncated_trajectories: int
    truncated_or_excluded_steps: int
    truncation_reasons: Dict[str, str]


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1024 * 1024)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


_CANONICAL_HEX_U64_RE = re.compile(r"^0x[0-9A-F]{16}$")
_STAGING_NAME_RE = re.compile(r"\.staging-")
_WRITER_TMP_NAME_RE = re.compile(r"\.tmp-(?:[0-9a-fA-F]{32}|aborted)$")


def _is_reserved_root_name(name: str) -> bool:
    return (
        bool(_STAGING_NAME_RE.search(name))
        or name.endswith(".partial")
        or name.endswith(".lock")
        or name.endswith(".tmp")
        or bool(_WRITER_TMP_NAME_RE.search(name))
    )


def _is_partial_child_name(name: str) -> bool:
    return (
        _is_reserved_root_name(name)
        or ".tmp-" in name
    )


def _check_no_partial_artifacts(root: Path, raw_input: Path) -> None:
    if _is_reserved_root_name(raw_input.name) or _is_reserved_root_name(root.name):
        raise DatasetValidationError(
            "PARTIAL_WRITE_BOUNDARY",
            f"Detected uncommitted staging/temporary dataset root: {raw_input}",
        )
    for item in root.rglob("*"):
        if _is_partial_child_name(item.name):
            raise DatasetValidationError(
                "PARTIAL_WRITE_BOUNDARY",
                f"Detected uncommitted temporary/staging artifact: {item}",
            )


def _require_bool(rec: Dict[str, Any], key: str, ctx: str) -> bool:
    val = rec[key]
    if type(val) is not bool:
        raise DatasetValidationError(
            "INVALID_RECORD_TYPE",
            f"{ctx} field {key!r} must be JSON bool, got {type(val).__name__} ({val!r}).",
        )
    return val


def _require_int(rec: Dict[str, Any], key: str, ctx: str) -> int:
    val = rec[key]
    if type(val) is not int:
        raise DatasetValidationError(
            "INVALID_RECORD_TYPE",
            f"{ctx} field {key!r} must be JSON int, got {type(val).__name__} ({val!r}).",
        )
    return val


def _require_optional_int(rec: Dict[str, Any], key: str, ctx: str) -> Optional[int]:
    val = rec.get(key)
    if val is None:
        return None
    if type(val) is not int:
        raise DatasetValidationError(
            "INVALID_RECORD_TYPE",
            f"{ctx} field {key!r} must be JSON int or null, got {type(val).__name__} ({val!r}).",
        )
    return val


def _require_finite_num(rec: Dict[str, Any], key: str, ctx: str) -> float:
    val = rec[key]
    if type(val) not in (int, float):
        raise DatasetValidationError(
            "INVALID_RECORD_TYPE",
            f"{ctx} field {key!r} must be JSON number, got {type(val).__name__} ({val!r}).",
        )
    fval = float(val)
    if not math.isfinite(fval):
        raise DatasetValidationError(
            "INVALID_RECORD_VALUE",
            f"{ctx} field {key!r} must be finite, got {val!r}.",
        )
    return fval


def _require_str(rec: Dict[str, Any], key: str, ctx: str, *, non_empty: bool = False) -> str:
    val = rec[key]
    if type(val) is not str:
        raise DatasetValidationError(
            "INVALID_RECORD_TYPE",
            f"{ctx} field {key!r} must be JSON string, got {type(val).__name__} ({val!r}).",
        )
    if non_empty and not val.strip():
        raise DatasetValidationError(
            "EMPTY_REQUIRED_STRING",
            f"{ctx} field {key!r} must be a non-empty string.",
        )
    return val


def _expected_primary_decision_status(
    *,
    auth_acc: int,
    is_rej: int,
    is_fb: int,
    is_soft: int,
    is_auth_to: int,
    is_cap_overflow: bool,
    policy_kind: str,
    cur_status: str,
) -> Optional[str]:
    if is_auth_to == 1:
        return "authoritative_timeout"
    if is_soft == 1:
        return "soft_timeout"
    if is_cap_overflow:
        return "capacity_overflow_fallback"
    if policy_kind == "recovered_sourceless":
        return "reconciled_sourceless_rejected" if is_rej == 1 else "reconciled_sourceless"
    if is_rej == 1:
        return "rejected"
    if is_fb == 1:
        return "fallback"
    if cur_status in ("invalidated", "optional_skip"):
        return cur_status
    if cur_status == "pending" and auth_acc == 0:
        return "pending"
    if auth_acc == 1:
        return "accepted"
    return None


def _sha256_bucket_split(group_id: str, train_ratio: float, val_ratio: float) -> str:
    digest = hashlib.sha256(group_id.encode("utf-8")).digest()
    bucket_int = int.from_bytes(digest[:4], "little") % 10000
    bucket = bucket_int / 10000.0
    if bucket < train_ratio:
        return "train"
    if bucket < train_ratio + val_ratio:
        return "val"
    return "test"


def _check_finite_floats(arr: NpyArray, array_name: str, shard_id: str) -> None:
    if _np is not None:
        if arr.size == 0:
            return
        view = _np.frombuffer(arr.raw_bytes, dtype=_np.dtype("<f4"))
        if not bool(_np.all(_np.isfinite(view))):
            bad_idx = int(_np.flatnonzero(~_np.isfinite(view))[0])
            raise DatasetValidationError(
                "NON_FINITE_FLOAT",
                f"{shard_id}/{array_name}[{bad_idx}]={float(view[bad_idx])!r} is not finite.",
            )
        return
    for idx, val in enumerate(arr.data):
        if not math.isfinite(val):  # type: ignore[arg-type]
            raise DatasetValidationError(
                "NON_FINITE_FLOAT",
                f"{shard_id}/{array_name}[{idx}]={val!r} is not finite.",
            )


def _validate_mask_and_padding(
    mask_arr: NpyArray,
    feat_arr: NpyArray,
    mask_name: str,
    feat_name: str,
    num_slots: int,
    feat_dim: int,
    shard_id: str,
) -> None:
    n = mask_arr.shape[0]
    if _np is not None:
        if n == 0:
            return
        m = _np.frombuffer(mask_arr.raw_bytes, dtype=_np.dtype("<f4")).reshape(n, num_slots)
        f = _np.frombuffer(feat_arr.raw_bytes, dtype=_np.dtype("<f4")).reshape(n, num_slots, feat_dim)
        bad_bin = (m != 0.0) & (m != 1.0)
        bad_pad = (m[:, :, None] == 0.0) & (f != 0.0)
        has_bin = bool(_np.any(bad_bin))
        has_pad = bool(_np.any(bad_pad))
        if not has_bin and not has_pad:
            return
        bin_pos: Optional[Tuple[int, int]] = None
        pad_pos: Optional[Tuple[int, int, int]] = None
        if has_bin:
            b_r, b_s = (int(x[0]) for x in _np.nonzero(bad_bin))
            bin_pos = (b_r, b_s)
        if has_pad:
            p_r, p_s, p_k = (int(x[0]) for x in _np.nonzero(bad_pad))
            pad_pos = (p_r, p_s, p_k)
        # Preserve exact row-major (row, slot) first-error precedence matching the pure-Python loop.
        if bin_pos is not None and (pad_pos is None or bin_pos < (pad_pos[0], pad_pos[1])):
            mv = float(m[bin_pos[0], bin_pos[1]])
            raise DatasetValidationError(
                "NON_BINARY_MASK",
                f"{shard_id}/{mask_name}[{bin_pos[0]},{bin_pos[1]}]={mv!r} is not strictly 0.0 or 1.0.",
            )
        assert pad_pos is not None
        raise DatasetValidationError(
            "NON_ZERO_MASKED_PADDING",
            f"{shard_id}/{feat_name}[{pad_pos[0]},{pad_pos[1]},{pad_pos[2]}] is non-zero while masked.",
        )
    for row in range(n):
        m_vals = mask_arr.data[row * num_slots : (row + 1) * num_slots]
        f_start = row * num_slots * feat_dim
        for slot in range(num_slots):
            mv = m_vals[slot]
            if mv != 0.0 and mv != 1.0:
                raise DatasetValidationError(
                    "NON_BINARY_MASK",
                    f"{shard_id}/{mask_name}[{row},{slot}]={mv!r} is not strictly 0.0 or 1.0.",
                )
            if mv == 0.0:
                row_slot_start = f_start + slot * feat_dim
                for k in range(feat_dim):
                    if feat_arr.data[row_slot_start + k] != 0.0:
                        raise DatasetValidationError(
                            "NON_ZERO_MASKED_PADDING",
                            f"{shard_id}/{feat_name}[{row},{slot},{k}] is non-zero while masked.",
                        )


def _validate_ppo_trajectories_for_shard(
    shard_id: str,
    n: int,
    arrays: Dict[str, NpyArray],
    records: List[Dict[str, Any]],
) -> List[PpoTransition]:
    by_ep_seat: Dict[Tuple[str, int], List[int]] = {}
    for i, rec in enumerate(records):
        key = (str(rec["episode_id"]), int(rec["seat"]))
        by_ep_seat.setdefault(key, []).append(i)

    transitions: List[PpoTransition] = []
    for (ep_id, seat), row_indices in by_ep_seat.items():
        row_indices.sort(key=lambda idx: int(arrays["step_index_in_seat_episode"].data[idx]))
        steps = [int(arrays["step_index_in_seat_episode"].data[idx]) for idx in row_indices]
        if steps != list(range(len(row_indices))):
            raise DatasetValidationError(
                "NON_CONTIGUOUS_STEP_INDEX",
                f"{shard_id} episode={ep_id} seat={seat} non-contiguous step_index_in_seat_episode={steps}",
            )

        l_steps = len(row_indices)
        fault_pos = l_steps
        for pos, row_idx in enumerate(row_indices):
            rec = records[row_idx]
            enc_ok = arrays["encoded_inputs_valid"].data[row_idx] == 1
            is_model = rec.get("policy_kind") == "model"
            no_fault = (
                arrays["is_rejected"].data[row_idx] == 0
                and arrays["is_fallback"].data[row_idx] == 0
                and arrays["is_soft_timeout"].data[row_idx] == 0
                and arrays["is_authoritative_timeout"].data[row_idx] == 0
                and not bool(rec.get("is_capacity_overflow", False))
            )
            sel_idx = int(arrays["selected_index"].data[row_idx])
            auth_ok = arrays["authoritative_accepted"].data[row_idx] == 1
            has_lp = arrays["ppo_has_behavior_log_prob"].data[row_idx] == 1
            has_val = arrays["ppo_has_value_estimate"].data[row_idx] == 1
            if not (enc_ok and is_model and no_fault and auth_ok and has_lp and has_val and sel_idx >= 0):
                fault_pos = pos
                break

        # Validate every step from fault_pos onward has ppo_valid_step=0 and zeroed reward/bootstrap/next_obs.
        for pos in range(fault_pos, l_steps):
            r_idx = row_indices[pos]
            if arrays["ppo_valid_step"].data[r_idx] != 0:
                raise DatasetValidationError(
                    "UNTRUNCATED_FAULT_STEP",
                    f"{shard_id}[{r_idx}] at/after fault_pos={fault_pos} still has ppo_valid_step=1.",
                )
            if (
                arrays["ppo_done"].data[r_idx] != 0
                or int(arrays["ppo_next_obs_index"].data[r_idx]) != -1
                or arrays["ppo_has_bootstrap_value"].data[r_idx] != 0
                or abs(float(arrays["ppo_bootstrap_value"].data[r_idx])) > 1e-6
                or abs(float(arrays["ppo_reward"].data[r_idx])) > 1e-6
            ):
                raise DatasetValidationError(
                    "INVALID_POST_FAULT_PPO_FIELDS",
                    f"{shard_id}[{r_idx}] post-fault row has non-zero reward/bootstrap/done/next_obs.",
                )

        if fault_pos == 0:
            continue

        # Steps 0 .. fault_pos - 2 must chain strictly to row_indices[pos + 1] with next value estimate bootstrap.
        for pos in range(fault_pos - 1):
            r_idx = row_indices[pos]
            r_next = row_indices[pos + 1]
            if arrays["ppo_valid_step"].data[r_idx] != 1:
                raise DatasetValidationError(
                    "MISSING_PPO_VALID_FLAG",
                    f"{shard_id}[{r_idx}] clean step before fault_pos={fault_pos} has ppo_valid_step=0.",
                )
            if arrays["ppo_done"].data[r_idx] != 0 or arrays["ppo_truncated"].data[r_idx] != 0:
                raise DatasetValidationError(
                    "INVALID_PPO_INTERMEDIATE_FLAGS",
                    f"{shard_id}[{r_idx}] intermediate clean step has done/truncated set.",
                )
            if abs(float(arrays["ppo_reward"].data[r_idx])) > 1e-6:
                raise DatasetValidationError(
                    "INVALID_PPO_REWARD",
                    f"{shard_id}[{r_idx}] non-terminal PPO step has non-zero reward={arrays['ppo_reward'].data[r_idx]!r}.",
                )
            next_idx = int(arrays["ppo_next_obs_index"].data[r_idx])
            if next_idx != r_next:
                raise DatasetValidationError(
                    "INVALID_PPO_TRANSITION",
                    f"{shard_id}[{r_idx}] expected ppo_next_obs_index={r_next}, got {next_idx}.",
                )
            if arrays["ppo_has_bootstrap_value"].data[r_idx] != 1:
                raise DatasetValidationError(
                    "MISSING_PPO_NEXT_OR_BOOTSTRAP",
                    f"{shard_id}[{r_idx}] missing bootstrap flag.",
                )
            exp_boot = float(arrays["ppo_value_estimate"].data[r_next])
            act_boot = float(arrays["ppo_bootstrap_value"].data[r_idx])
            if arrays["ppo_has_value_estimate"].data[r_next] != 1 or abs(act_boot - exp_boot) > 1e-4:
                raise DatasetValidationError(
                    "INVALID_PPO_BOOTSTRAP",
                    f"{shard_id}[{r_idx}] bootstrap={act_boot} != next value_estimate={exp_boot}.",
                )

        # Last clean step (pos = fault_pos - 1):
        r_last = row_indices[fault_pos - 1]
        last_valid = arrays["ppo_valid_step"].data[r_last] == 1
        last_done = arrays["ppo_done"].data[r_last] == 1
        last_trunc = arrays["ppo_truncated"].data[r_last] == 1
        last_next = int(arrays["ppo_next_obs_index"].data[r_last])
        last_has_boot = arrays["ppo_has_bootstrap_value"].data[r_last] == 1
        last_boot = float(arrays["ppo_bootstrap_value"].data[r_last])
        last_rew = float(arrays["ppo_reward"].data[r_last])

        if fault_pos == l_steps:
            has_term = arrays["has_terminal_settlement"].data[r_last] == 1
            if has_term:
                exp_rew = float(arrays["round_score_delta_norm"].data[r_last])
                if not last_valid or not last_done or last_trunc or last_next != -1 or not last_has_boot or abs(last_boot) > 1e-6 or abs(last_rew - exp_rew) > 1e-4:
                    raise DatasetValidationError(
                        "INVALID_PPO_TERMINAL_STEP",
                        f"{shard_id}[{r_last}] invalid terminal PPO step.",
                    )
            else:
                if last_valid or last_done or not last_trunc or last_next != -1 or last_has_boot or abs(last_boot) > 1e-6 or abs(last_rew) > 1e-6:
                    raise DatasetValidationError(
                        "UNSETTLED_TERMINAL_MISMATCH",
                        f"{shard_id}[{r_last}] unsettled last step cannot be done or ppo_valid.",
                    )
        else:
            r_fault = row_indices[fault_pos]
            fault_has_obs_val = (
                arrays["encoded_inputs_valid"].data[r_fault] == 1
                and arrays["ppo_has_value_estimate"].data[r_fault] == 1
            )
            if fault_has_obs_val:
                exp_boot = float(arrays["ppo_value_estimate"].data[r_fault])
                if (
                    not last_valid
                    or last_done
                    or not last_trunc
                    or abs(last_rew) > 1e-6
                    or last_next != r_fault
                    or not last_has_boot
                    or abs(last_boot - exp_boot) > 1e-4
                ):
                    raise DatasetValidationError(
                        "INVALID_PPO_PRE_FAULT_STEP",
                        f"{shard_id}[{r_last}] invalid pre-fault bootstrap step.",
                    )
            else:
                if (
                    last_valid
                    or last_done
                    or not last_trunc
                    or abs(last_rew) > 1e-6
                    or last_next != -1
                    or last_has_boot
                    or abs(last_boot) > 1e-6
                ):
                    raise DatasetValidationError(
                        "INVALID_PPO_PRE_FAULT_STEP",
                        f"{shard_id}[{r_last}] fault next step lacks value/obs so pre-fault step must be excluded.",
                    )

        for pos in range(fault_pos):
            r_idx = row_indices[pos]
            if arrays["ppo_valid_step"].data[r_idx] != 1:
                continue
            transitions.append(
                PpoTransition(
                    shard_id=shard_id,
                    row_index=r_idx,
                    episode_id=ep_id,
                    seat=seat,
                    step_index=int(arrays["step_index_in_seat_episode"].data[r_idx]),
                    action_head=int(arrays["action_head"].data[r_idx]),
                    selected_index=int(arrays["selected_index"].data[r_idx]),
                    behavior_log_prob=float(arrays["ppo_behavior_log_prob"].data[r_idx]),
                    value_estimate=float(arrays["ppo_value_estimate"].data[r_idx]),
                    reward=float(arrays["ppo_reward"].data[r_idx]),
                    done=arrays["ppo_done"].data[r_idx] == 1,
                    truncated=arrays["ppo_truncated"].data[r_idx] == 1,
                    next_obs_index=int(arrays["ppo_next_obs_index"].data[r_idx]),
                    bootstrap_value=float(arrays["ppo_bootstrap_value"].data[r_idx]),
                )
            )
    return transitions


def load_and_verify_dataset(
    dataset_dir: Path | str,
    *,
    expected_schema_version: str = EXPECTED_SCHEMA_VERSION,
    expected_layout_version: int = EXPECTED_LAYOUT_VERSION,
    expected_feature_version: int = EXPECTED_FEATURE_VERSION,
    expected_capability_version: int = EXPECTED_CAPABILITY_VERSION,
    expected_ruleset_version: Optional[str] = EXPECTED_RULESET_VERSION,
    retain_arrays: bool = True,
    on_manifest_ready: Optional[Callable[[Dict[str, Any]], None]] = None,
    on_shard_verified: Optional[Callable[[LoadedShard], None]] = None,
) -> LoadedDataset:
    raw_input = Path(dataset_dir)
    root = raw_input.resolve()
    if _is_reserved_root_name(raw_input.name) or _is_reserved_root_name(root.name):
        raise DatasetValidationError("PARTIAL_WRITE_BOUNDARY", f"Refusing staging/temporary dataset path: {dataset_dir}")
    if not root.is_dir():
        raise DatasetValidationError("DATASET_DIR_MISSING", f"Directory does not exist: {root}")

    _check_no_partial_artifacts(root, raw_input)

    manifest_path = root / "dataset_manifest.json"
    if not manifest_path.is_file():
        raise DatasetValidationError("MANIFEST_MISSING", f"Missing dataset_manifest.json in {root}")

    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except Exception as exc:
        raise DatasetValidationError("MANIFEST_CORRUPT_JSON", f"Failed to parse manifest: {exc}") from exc

    if manifest.get("manifest_version") != EXPECTED_MANIFEST_VERSION:
        raise DatasetValidationError(
            "MANIFEST_VERSION_MISMATCH",
            f"Expected {EXPECTED_MANIFEST_VERSION}, got {manifest.get('manifest_version')!r}",
        )
    if manifest.get("write_boundary") != "committed":
        raise DatasetValidationError(
            "PARTIAL_WRITE_BOUNDARY",
            f"Manifest write_boundary={manifest.get('write_boundary')!r} != 'committed'",
        )

    contract = manifest.get("contract")
    if not isinstance(contract, dict):
        raise DatasetValidationError("MANIFEST_CONTRACT_MISSING", "Missing contract section.")

    if (
        contract.get("schema_version") != expected_schema_version
        or contract.get("layout_version") != expected_layout_version
        or contract.get("feature_version") != expected_feature_version
        or contract.get("capability_contract_version") != expected_capability_version
        or contract.get("shard_format_version") != EXPECTED_SHARD_FORMAT_VERSION
    ):
        raise DatasetValidationError(
            "CONTRACT_VERSION_MISMATCH",
            f"Incompatible contract header: {contract!r}",
        )

    ruleset_ver = contract.get("ruleset_version")
    ruleset_num = contract.get("ruleset_version_number")
    if not isinstance(ruleset_ver, str) or not ruleset_ver.strip():
        raise DatasetValidationError("RULESET_VERSION_MISSING", "Manifest missing ruleset_version.")
    if ruleset_num != EXPECTED_RULESET_VERSION_NUMBER:
        raise DatasetValidationError(
            "RULESET_VERSION_MISMATCH",
            f"Expected ruleset_version_number={EXPECTED_RULESET_VERSION_NUMBER}, got {ruleset_num!r}",
        )
    if expected_ruleset_version is not None and ruleset_ver != expected_ruleset_version:
        raise DatasetValidationError(
            "RULESET_VERSION_MISMATCH",
            f"Expected ruleset_version={expected_ruleset_version!r}, got {ruleset_ver!r}",
        )

    counts = manifest.get("counts", {})
    policy_meta = manifest.get("policy_metadata", {})
    versions = policy_meta.get("teacher_or_model_versions")
    if counts.get("total_samples", 0) > 0 and (not isinstance(versions, list) or len(versions) == 0):
        raise DatasetValidationError("POLICY_VERSION_MISSING", "Non-empty dataset lacks teacher_or_model_versions.")

    split_spec = manifest.get("split_spec")
    if not isinstance(split_spec, dict) or split_spec.get("algorithm") != "deterministic-sha256-group-bucket-v1":
        raise DatasetValidationError("INVALID_SPLIT_SPEC", f"Invalid split_spec: {split_spec!r}")
    ratios = split_spec.get("ratios")
    if not isinstance(ratios, dict):
        raise DatasetValidationError("INVALID_SPLIT_SPEC", "Missing split_spec.ratios.")
    try:
        train_ratio = float(ratios["train"])
        val_ratio = float(ratios["val"])
        test_ratio = float(ratios["test"])
    except (KeyError, TypeError, ValueError) as exc:
        raise DatasetValidationError("INVALID_SPLIT_SPEC", f"Invalid split ratios: {ratios!r}") from exc
    if (
        not math.isfinite(train_ratio)
        or not math.isfinite(val_ratio)
        or not math.isfinite(test_ratio)
        or train_ratio < 0.0
        or val_ratio < 0.0
        or test_ratio < 0.0
        or abs((train_ratio + val_ratio + test_ratio) - 1.0) > 1e-5
    ):
        raise DatasetValidationError("INVALID_SPLIT_SPEC", f"Invalid split ratios sum/finite check: {ratios!r}")
    group_assignments = split_spec.get("group_assignments", {})
    if not isinstance(group_assignments, dict):
        raise DatasetValidationError("INVALID_SPLIT_SPEC", "split_spec.group_assignments must be a dict.")

    tensor_specs = manifest.get("tensor_specs")
    if not isinstance(tensor_specs, list) or len(tensor_specs) != len(EXPECTED_INPUT_TENSOR_SHAPES):
        raise DatasetValidationError("TENSOR_SPECS_MISMATCH", "Manifest tensor_specs count mismatch.")
    spec_by_name = {spec.get("name"): spec for spec in tensor_specs if isinstance(spec, dict)}
    for t_name, exp_shape in EXPECTED_INPUT_TENSOR_SHAPES.items():
        spec = spec_by_name.get(t_name)
        if not spec or tuple(spec.get("sample_shape", ())) != exp_shape or spec.get("dtype") != "float32" or spec.get("endianness") != "little" or spec.get("memory_order") != "C":
            raise DatasetValidationError("TENSOR_SPEC_INVALID", f"Invalid tensor spec for {t_name}: {spec!r}")

    sha_manifest_path = root / "sha256.txt"
    if sha_manifest_path.is_file():
        for line in sha_manifest_path.read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            parts = line.split("  ", 1)
            if len(parts) != 2:
                raise DatasetValidationError("SHA256_MANIFEST_FORMAT_ERROR", f"Bad sha256.txt line: {line!r}")
            exp_hex, rel_path = parts
            target = root / rel_path
            if not target.is_file():
                raise DatasetValidationError("SHA256_MANIFEST_MISSING_FILE", f"Missing file in sha256.txt: {rel_path}")
            if _sha256_file(target) != exp_hex:
                raise DatasetValidationError("FILE_SHA256_MISMATCH", f"sha256.txt mismatch on {rel_path}")

    shards_meta = manifest.get("shards")
    if not isinstance(shards_meta, list):
        raise DatasetValidationError("SHARDS_LIST_MISSING", "Manifest missing shards list.")

    if on_manifest_ready is not None:
        on_manifest_ready(manifest)

    loaded_shards: List[LoadedShard] = []
    group_to_split: Dict[str, str] = {}
    episode_to_split_group: Dict[str, Tuple[str, str]] = {}
    base_seed_to_split_group: Dict[str, Tuple[str, str]] = {}
    base_seed_num_to_split_group: Dict[int, Tuple[str, str]] = {}
    ep_seat_to_shard: Dict[Tuple[str, int], str] = {}
    ep_settlements: Dict[str, Tuple[bool, str, Tuple[int, ...], Optional[int]]] = {}
    observed_versions: Set[str] = set()
    observed_episodes_by_split: Dict[str, Set[str]] = {"train": set(), "val": set(), "test": set()}
    observed_groups_by_split: Dict[str, Set[str]] = {"train": set(), "val": set(), "test": set()}
    observed_counts_by_split: Dict[str, Tuple[int, int, int]] = {"train": (0, 0, 0), "val": (0, 0, 0), "test": (0, 0, 0)}
    seen_global_req_keys: Set[Tuple[str, int, str, str]] = set()
    total_samples_seen = 0
    total_bc_seen = 0
    total_ppo_seen = 0

    for sm in shards_meta:
        shard_id = sm["shard_id"]
        split = sm["split"]
        if split not in ("train", "val", "test"):
            raise DatasetValidationError("INVALID_SPLIT_NAME", f"Unknown split {split!r} on {shard_id}")

        npz_path = root / sm["npz_path"]
        rec_path = root / sm["records_path"]
        if not npz_path.is_file() or not rec_path.is_file():
            raise DatasetValidationError("SHARD_FILE_MISSING", f"Missing shard files for {shard_id}")

        if npz_path.stat().st_size != sm["byte_size"]:
            raise DatasetValidationError(
                "SHARD_SIZE_MISMATCH",
                f"{shard_id} size={npz_path.stat().st_size} != expected={sm['byte_size']}",
            )
        if _sha256_file(npz_path) != sm["sha256"]:
            raise DatasetValidationError("SHARD_SHA256_MISMATCH", f"{shard_id} .npz SHA-256 mismatch.")
        if _sha256_file(rec_path) != sm["records_sha256"]:
            raise DatasetValidationError("RECORDS_SHA256_MISMATCH", f"{shard_id} .records.jsonl SHA-256 mismatch.")

        try:
            raw_entries, entry_hashes = read_npz_with_hashes(npz_path)
        except NpyFormatError as exc:
            raise DatasetValidationError("CORRUPT_SHARD_ARCHIVE", str(exc)) from exc

        if "_shard_commit.json" not in raw_entries:
            raise DatasetValidationError("PARTIAL_WRITE_BOUNDARY", f"{shard_id} missing _shard_commit.json")

        try:
            commit_info = json.loads(raw_entries["_shard_commit.json"].decode("utf-8"))
        except Exception as exc:
            raise DatasetValidationError("CORRUPT_SHARD_COMMIT", f"{shard_id} invalid _shard_commit.json: {exc}") from exc

        if commit_info.get("write_status") != "committed" or commit_info.get("format_version") != EXPECTED_SHARD_FORMAT_VERSION:
            raise DatasetValidationError("PARTIAL_WRITE_BOUNDARY", f"{shard_id} _shard_commit not committed.")
        if (
            commit_info.get("schema_version") != expected_schema_version
            or commit_info.get("layout_version") != expected_layout_version
            or commit_info.get("feature_version") != expected_feature_version
            or commit_info.get("capability_contract_version") != expected_capability_version
        ):
            raise DatasetValidationError("SHARD_CONTRACT_VERSION_MISMATCH", f"{shard_id} contract version mismatch.")
        if commit_info.get("ruleset_version") != ruleset_ver:
            raise DatasetValidationError(
                "SHARD_RULESET_VERSION_MISMATCH",
                f"{shard_id} commit ruleset_version={commit_info.get('ruleset_version')!r} != {ruleset_ver!r}.",
            )
        if "ruleset_version_number" in commit_info and (
            type(commit_info["ruleset_version_number"]) is not int
            or commit_info["ruleset_version_number"] != EXPECTED_RULESET_VERSION_NUMBER
        ):
            raise DatasetValidationError(
                "SHARD_RULESET_VERSION_MISMATCH",
                f"{shard_id} commit ruleset_version_number={commit_info.get('ruleset_version_number')!r} invalid.",
            )

        n = int(sm["sample_count"])
        if n <= 0 or commit_info.get("sample_count") != n:
            raise DatasetValidationError("SAMPLE_COUNT_MISMATCH", f"{shard_id} sample_count mismatch.")

        declared_entry_hashes = commit_info.get("entry_sha256", {})
        if not isinstance(declared_entry_hashes, dict):
            raise DatasetValidationError("MISSING_ENTRY_HASHES", f"{shard_id} missing entry_sha256.")

        arrays: Dict[str, NpyArray] = {}
        expected_all: Dict[str, Tuple[Tuple[int, ...], str]] = {
            k: ((n,) + shape, "<f4") for k, shape in EXPECTED_INPUT_TENSOR_SHAPES.items()
        }
        for k, dtype in REQUIRED_SCALAR_ARRAYS.items():
            expected_all[k] = ((n,), dtype)

        for arr_name, (exp_shape, exp_descr) in expected_all.items():
            entry_key = f"{arr_name}.npy"
            if entry_key not in raw_entries:
                raise DatasetValidationError("MISSING_SHARD_ARRAY", f"{shard_id} missing {entry_key}")
            if declared_entry_hashes.get(entry_key) != entry_hashes.get(entry_key):
                raise DatasetValidationError("SHARD_ENTRY_SHA256_MISMATCH", f"{shard_id}/{entry_key} digest mismatch.")
            try:
                parsed = parse_npy_bytes(raw_entries[entry_key], f"{shard_id}/{entry_key}")
            except NpyFormatError as exc:
                raise DatasetValidationError("CORRUPT_NPY_ARRAY", str(exc)) from exc
            if parsed.shape != exp_shape or parsed.descr != exp_descr:
                raise DatasetValidationError(
                    "SHAPE_OR_DTYPE_MISMATCH",
                    f"{shard_id}/{arr_name}: expected shape={exp_shape} descr={exp_descr}, got shape={parsed.shape} descr={parsed.descr}",
                )
            if exp_descr == "<f4":
                _check_finite_floats(parsed, arr_name, shard_id)
            arrays[arr_name] = parsed

        for arr_name in BINARY_U1_ARRAYS:
            arr_obj = arrays[arr_name]
            if _np is not None:
                bview = _np.frombuffer(arr_obj.raw_bytes, dtype=_np.uint8)
                bad = (bview != 0) & (bview != 1)
                if bool(_np.any(bad)):
                    idx = int(_np.flatnonzero(bad)[0])
                    raise DatasetValidationError(
                        "NON_BINARY_FLAG_ARRAY",
                        f"{shard_id}/{arr_name}[{idx}]={int(bview[idx])!r} is not 0 or 1.",
                    )
            else:
                arr_vals = arr_obj.data
                for idx, bval in enumerate(arr_vals):
                    if bval not in (0, 1):
                        raise DatasetValidationError(
                            "NON_BINARY_FLAG_ARRAY",
                            f"{shard_id}/{arr_name}[{idx}]={bval!r} is not 0 or 1.",
                        )

        _validate_mask_and_padding(
            arrays["legal_action_mask"],
            arrays["legal_action_features"],
            "legal_action_mask",
            "legal_action_features",
            48,
            24,
            shard_id,
        )
        _validate_mask_and_padding(
            arrays["cheat_option_mask"],
            arrays["cheat_option_features"],
            "cheat_option_mask",
            "cheat_option_features",
            65,
            28,
            shard_id,
        )

        # Read and validate records.jsonl
        rec_lines = [ln for ln in rec_path.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if len(rec_lines) != n:
            raise DatasetValidationError(
                "RECORDS_COUNT_MISMATCH",
                f"{shard_id} records count={len(rec_lines)} != sample_count={n}",
            )
        records: List[Dict[str, Any]] = []
        shard_eps: Set[str] = set()
        shard_groups: Set[str] = set()
        for row_idx, line in enumerate(rec_lines):
            ctx = f"{shard_id}[{row_idx}]"
            rec = json.loads(line)
            if not isinstance(rec, dict):
                raise DatasetValidationError("CORRUPT_RECORD_JSON", f"{ctx} is not a JSON object.")
            if any(k in rec for k in FORBIDDEN_METADATA_KEYS):
                raise DatasetValidationError("FORBIDDEN_HIDDEN_STATE_FIELD", f"{ctx} leaks hidden field.")
            for req_key in REQUIRED_RECORD_FIELDS:
                if req_key not in rec:
                    raise DatasetValidationError(
                        "MISSING_RECORD_FIELD",
                        f"{ctx} missing required record field {req_key!r}.",
                    )

            if _require_int(rec, "sample_index", ctx) != row_idx:
                raise DatasetValidationError("RECORD_INDEX_MISMATCH", f"{ctx} sample_index mismatch.")
            if _require_str(rec, "split", ctx, non_empty=True) != split:
                raise DatasetValidationError("RECORD_SPLIT_MISMATCH", f"{ctx} split mismatch.")
            gid = _require_str(rec, "group_id", ctx, non_empty=True)
            eid = _require_str(rec, "episode_id", ctx, non_empty=True)
            prov = _require_str(rec, "provenance", ctx, non_empty=True)
            base_seed = _require_str(rec, "base_seed_hex", ctx, non_empty=True)
            ver = _require_str(rec, "teacher_or_model_version", ctx, non_empty=True)
            observed_versions.add(ver)
            _require_str(rec, "sample_uid", ctx, non_empty=True)
            _require_str(rec, "action_head", ctx, non_empty=True)
            _require_str(rec, "decision_status", ctx, non_empty=True)
            _require_str(rec, "receipt_status", ctx)
            _require_str(rec, "policy_kind", ctx, non_empty=True)
            _require_str(rec, "profile_id", ctx, non_empty=True)
            _require_str(rec, "strategy_id", ctx, non_empty=True)

            # Enforce strict integer, bool, and finite number types on all required record fields.
            for int_field in (
                "episode_local_id",
                "step_index_in_seat_episode",
                "seat",
                "window_kind",
                "state_version",
                "selected_index",
                "bc_label_index",
                "ppo_next_obs_index",
            ):
                _require_int(rec, int_field, ctx)
            if "option_cost" in rec:
                _require_int(rec, "option_cost", ctx)
            if "replay_dedup_count" in rec:
                _require_int(rec, "replay_dedup_count", ctx)
            _require_optional_int(rec, "authoritative_state_version_after", ctx)
            _require_optional_int(rec, "event_seq", ctx)
            if "remaining_riichi_sticks" in rec:
                sticks = _require_int(rec, "remaining_riichi_sticks", ctx)
                if sticks < 0:
                    raise DatasetValidationError("INVALID_SETTLEMENT_STICKS", f"{ctx} negative remaining_riichi_sticks={sticks}")

            for bool_field in (
                "bc_eligible",
                "authoritative_accepted",
                "is_rejected",
                "is_fallback",
                "is_soft_timeout",
                "is_authoritative_timeout",
                "replayed",
                "encoded_inputs_valid",
                "ppo_valid_step",
                "ppo_has_behavior_log_prob",
                "ppo_has_value_estimate",
                "ppo_done",
                "ppo_truncated",
                "ppo_has_bootstrap_value",
                "terminal",
            ):
                _require_bool(rec, bool_field, ctx)
            if "is_capacity_overflow" in rec:
                _require_bool(rec, "is_capacity_overflow", ctx)

            for num_field in ("ppo_reward", "seat_final_score", "seat_score_delta_norm"):
                _require_finite_num(rec, num_field, ctx)
            for opt_num_field, has_key in (
                ("ppo_behavior_log_prob", "ppo_has_behavior_log_prob"),
                ("ppo_value_estimate", "ppo_has_value_estimate"),
                ("ppo_bootstrap_value", "ppo_has_bootstrap_value"),
            ):
                if rec[has_key]:
                    _require_finite_num(rec, opt_num_field, ctx)
                elif rec[opt_num_field] is not None:
                    raise DatasetValidationError(
                        "INVALID_RECORD_TYPE",
                        f"{ctx} {opt_num_field} must be null when {has_key}=false, got {rec[opt_num_field]!r}.",
                    )

            if not _CANONICAL_HEX_U64_RE.match(base_seed):
                raise DatasetValidationError(
                    "INVALID_BASE_SEED_HEX",
                    f"{ctx} invalid canonical uint64 base_seed_hex={base_seed!r} (expected ^0x[0-9A-F]{{16}}$).",
                )
            seed_num = int(base_seed, 16)
            if prov in ("real-localhost-paired", "real-localhost-rounds", "synthetic-ppo-fixture", "self-test"):
                expected_gid = f"base-{base_seed}"
                if gid != expected_gid:
                    raise DatasetValidationError(
                        "NON_CANONICAL_GROUP_ID",
                        f"{ctx} provenance={prov!r} expected group_id={expected_gid!r}, got {gid!r}",
                    )

            prev_split = group_to_split.get(gid)
            if prev_split is not None and prev_split != split:
                raise DatasetValidationError(
                    "CROSS_SPLIT_GROUP_LEAKAGE",
                    f"group_id {gid!r} appears in both {prev_split!r} and {split!r}",
                )
            group_to_split[gid] = split

            for prev_seed_sg in (base_seed_to_split_group.get(base_seed), base_seed_num_to_split_group.get(seed_num)):
                if prev_seed_sg is not None:
                    if prev_seed_sg[0] != split:
                        raise DatasetValidationError(
                            "CROSS_SPLIT_BASE_SEED_LEAKAGE",
                            f"base_seed_hex {base_seed!r} appears in both {prev_seed_sg[0]!r} and {split!r}",
                        )
                    if prev_seed_sg[1] != gid:
                        raise DatasetValidationError(
                            "BASE_SEED_GROUP_MISMATCH",
                            f"base_seed_hex {base_seed!r} maps to conflicting groups {prev_seed_sg[1]!r} and {gid!r}",
                        )
            base_seed_to_split_group[base_seed] = (split, gid)
            base_seed_num_to_split_group[seed_num] = (split, gid)

            expected_bucket_split = _sha256_bucket_split(gid, train_ratio, val_ratio)
            if expected_bucket_split != split:
                raise DatasetValidationError(
                    "SPLIT_ASSIGNMENT_MISMATCH",
                    f"group_id {gid!r} hashed to split={expected_bucket_split!r} under ratios, got {split!r}",
                )
            if group_assignments.get(gid) != split:
                raise DatasetValidationError(
                    "SPLIT_ASSIGNMENT_MISMATCH",
                    f"manifest split_spec.group_assignments[{gid!r}]={group_assignments.get(gid)!r} != {split!r}",
                )

            prev_ep = episode_to_split_group.get(eid)
            if prev_ep is not None and prev_ep != (split, gid):
                raise DatasetValidationError(
                    "CROSS_SPLIT_EPISODE_LEAKAGE",
                    f"episode_id {eid!r} appears in conflicting split/group {prev_ep!r} vs {(split, gid)!r}",
                )
            episode_to_split_group[eid] = (split, gid)
            shard_eps.add(eid)
            shard_groups.add(gid)
            observed_episodes_by_split[split].add(eid)
            observed_groups_by_split[split].add(gid)

            ep_seat_key = (eid, rec["seat"])
            prev_shard = ep_seat_to_shard.get(ep_seat_key)
            if prev_shard is not None and prev_shard != shard_id:
                raise DatasetValidationError(
                    "EPISODE_SEAT_SPLIT_ACROSS_SHARDS",
                    f"Episode/seat {ep_seat_key} appears in both {prev_shard!r} and {shard_id!r}",
                )
            ep_seat_to_shard[ep_seat_key] = shard_id

            req_id = _require_str(rec, "request_id", ctx) if "request_id" in rec else ""
            if req_id:
                win_key = str(rec.get("window_key") or f"{rec.get('decision_id','') }@{rec.get('state_version','')}")
                dedup_tuple = (str(rec.get("round_id", "")), rec["seat"], win_key, req_id)
                if dedup_tuple in seen_global_req_keys:
                    raise DatasetValidationError(
                        "DUPLICATE_REQUEST_REPLAY",
                        f"Duplicate request key across dataset in {shard_id}: {dedup_tuple}",
                    )
                seen_global_req_keys.add(dedup_tuple)
            records.append(rec)

        sm_ep_ids = sm.get("episode_ids")
        sm_grp_ids = sm.get("group_ids")
        if (
            not isinstance(sm_ep_ids, list)
            or any(type(x) is not str for x in sm_ep_ids)
            or len(sm_ep_ids) != len(shard_eps)
            or set(sm_ep_ids) != shard_eps
        ):
            raise DatasetValidationError(
                "SHARD_EPISODE_LIST_MISMATCH",
                f"{shard_id} manifest episode_ids={sm_ep_ids!r} != actual {sorted(shard_eps)!r}",
            )
        if (
            not isinstance(sm_grp_ids, list)
            or any(type(x) is not str for x in sm_grp_ids)
            or len(sm_grp_ids) != len(shard_groups)
            or set(sm_grp_ids) != shard_groups
        ):
            raise DatasetValidationError(
                "SHARD_GROUP_LIST_MISMATCH",
                f"{shard_id} manifest group_ids={sm_grp_ids!r} != actual {sorted(shard_groups)!r}",
            )

        # Validate per-row mask, slot-0 rule, NPZ-vs-record cross checks, authoritative receipts, BC labels, and PPO step invariants.
        actual_bc = 0
        actual_ppo = 0
        if _np is not None:
            ord_mask_view = _np.frombuffer(arrays["legal_action_mask"].raw_bytes, dtype=_np.dtype("<f4")).reshape(n, 48)
            cheat_mask_view = _np.frombuffer(arrays["cheat_option_mask"].raw_bytes, dtype=_np.dtype("<f4")).reshape(n, 65)
        else:
            ord_mask_view = None
            cheat_mask_view = None
        for row_idx in range(n):
            enc_valid = int(arrays["encoded_inputs_valid"].data[row_idx])
            w_kind = int(arrays["window_kind"].data[row_idx])
            head = int(arrays["action_head"].data[row_idx])
            sel_idx = int(arrays["selected_index"].data[row_idx])
            bc_label = int(arrays["bc_label_index"].data[row_idx])
            bc_elig = int(arrays["bc_eligible"].data[row_idx])
            auth_acc = int(arrays["authoritative_accepted"].data[row_idx])
            is_rej = int(arrays["is_rejected"].data[row_idx])
            is_fb = int(arrays["is_fallback"].data[row_idx])
            is_soft = int(arrays["is_soft_timeout"].data[row_idx])
            is_auth_to = int(arrays["is_authoritative_timeout"].data[row_idx])
            is_rep = int(arrays["is_replayed"].data[row_idx])
            dec_code = int(arrays["decision_status_code"].data[row_idx])
            has_term = int(arrays["has_terminal_settlement"].data[row_idx])
            term_score = float(arrays["round_terminal_score"].data[row_idx])
            delta_norm = float(arrays["round_score_delta_norm"].data[row_idx])
            has_lp = int(arrays["ppo_has_behavior_log_prob"].data[row_idx])
            lp_val = float(arrays["ppo_behavior_log_prob"].data[row_idx])
            has_val = int(arrays["ppo_has_value_estimate"].data[row_idx])
            val_est = float(arrays["ppo_value_estimate"].data[row_idx])
            ppo_rew = float(arrays["ppo_reward"].data[row_idx])
            ppo_done = int(arrays["ppo_done"].data[row_idx])
            ppo_trunc = int(arrays["ppo_truncated"].data[row_idx])
            ppo_next = int(arrays["ppo_next_obs_index"].data[row_idx])
            ppo_has_boot = int(arrays["ppo_has_bootstrap_value"].data[row_idx])
            ppo_boot = float(arrays["ppo_bootstrap_value"].data[row_idx])
            ppo_valid = int(arrays["ppo_valid_step"].data[row_idx])
            step_idx = int(arrays["step_index_in_seat_episode"].data[row_idx])
            ep_local_id = int(arrays["episode_local_id"].data[row_idx])
            seat = int(arrays["seat"].data[row_idx])
            rec = records[row_idx]

            if w_kind not in (0, 1, 2) or head not in (0, 1) or seat not in (0, 1, 2, 3) or step_idx < 0 or ep_local_id < 0:
                raise DatasetValidationError("INVALID_ENUM_VALUE", f"{shard_id}[{row_idx}] out-of-range enum/index.")
            if (w_kind == 0 and head != 0) or (w_kind in (1, 2) and head != 1):
                raise DatasetValidationError("WINDOW_HEAD_MISMATCH", f"{shard_id}[{row_idx}] w_kind={w_kind} head={head}")

            expected_head_str = "ordinary" if head == 0 else "cheat"
            if (
                int(rec["window_kind"]) != w_kind
                or rec["action_head"] != expected_head_str
                or int(rec["seat"]) != seat
                or int(rec["episode_local_id"]) != ep_local_id
                or int(rec["step_index_in_seat_episode"]) != step_idx
                or int(rec["selected_index"]) != sel_idx
                or int(rec["bc_label_index"]) != bc_label
                or bool(rec["bc_eligible"]) != (bc_elig == 1)
                or bool(rec["authoritative_accepted"]) != (auth_acc == 1)
                or bool(rec["is_rejected"]) != (is_rej == 1)
                or bool(rec["is_fallback"]) != (is_fb == 1)
                or bool(rec["is_soft_timeout"]) != (is_soft == 1)
                or bool(rec["is_authoritative_timeout"]) != (is_auth_to == 1)
                or bool(rec["replayed"]) != (is_rep == 1)
                or bool(rec["encoded_inputs_valid"]) != (enc_valid == 1)
                or bool(rec["terminal"]) != (has_term == 1)
                or bool(rec["ppo_valid_step"]) != (ppo_valid == 1)
                or bool(rec["ppo_has_behavior_log_prob"]) != (has_lp == 1)
                or bool(rec["ppo_has_value_estimate"]) != (has_val == 1)
                or bool(rec["ppo_done"]) != (ppo_done == 1)
                or bool(rec["ppo_truncated"]) != (ppo_trunc == 1)
                or int(rec["ppo_next_obs_index"]) != ppo_next
                or bool(rec["ppo_has_bootstrap_value"]) != (ppo_has_boot == 1)
                or abs(float(rec["ppo_reward"]) - ppo_rew) > 1e-4
                or abs(float(rec["seat_score_delta_norm"]) - delta_norm) > 1e-4
                or abs(float(rec["seat_final_score"]) - term_score) > 1.0
            ):
                raise DatasetValidationError(
                    "RECORD_NPZ_MISMATCH",
                    f"{shard_id}[{row_idx}] .records.jsonl disagrees with NPZ arrays.",
                )

            if (has_lp == 1 and (rec["ppo_behavior_log_prob"] is None or abs(float(rec["ppo_behavior_log_prob"]) - lp_val) > 1e-4)) or (
                has_lp == 0 and (rec["ppo_behavior_log_prob"] is not None or abs(lp_val) > 1e-6)
            ):
                raise DatasetValidationError("RECORD_NPZ_MISMATCH", f"{shard_id}[{row_idx}] ppo_behavior_log_prob mismatch.")
            if (has_val == 1 and (rec["ppo_value_estimate"] is None or abs(float(rec["ppo_value_estimate"]) - val_est) > 1e-4)) or (
                has_val == 0 and (rec["ppo_value_estimate"] is not None or abs(val_est) > 1e-6)
            ):
                raise DatasetValidationError("RECORD_NPZ_MISMATCH", f"{shard_id}[{row_idx}] ppo_value_estimate mismatch.")
            if (ppo_has_boot == 1 and (rec["ppo_bootstrap_value"] is None or abs(float(rec["ppo_bootstrap_value"]) - ppo_boot) > 1e-4)) or (
                ppo_has_boot == 0 and (rec["ppo_bootstrap_value"] is not None or abs(ppo_boot) > 1e-6)
            ):
                raise DatasetValidationError("RECORD_NPZ_MISMATCH", f"{shard_id}[{row_idx}] ppo_bootstrap_value mismatch.")

            policy_kind = rec["policy_kind"]
            dec_status = rec["decision_status"]
            if policy_kind not in ALLOWED_POLICY_KINDS:
                raise DatasetValidationError("INVALID_POLICY_KIND", f"{shard_id}[{row_idx}] policy_kind={policy_kind!r}")
            if dec_status not in DECISION_STATUS_TO_CODE or DECISION_STATUS_TO_CODE[dec_status] != dec_code:
                raise DatasetValidationError(
                    "DECISION_STATUS_MISMATCH",
                    f"{shard_id}[{row_idx}] decision_status={dec_status!r} conflicts with code={dec_code}.",
                )

            is_cap_overflow = bool(rec.get("is_capacity_overflow", False))
            expected_status = _expected_primary_decision_status(
                auth_acc=auth_acc,
                is_rej=is_rej,
                is_fb=is_fb,
                is_soft=is_soft,
                is_auth_to=is_auth_to,
                is_cap_overflow=is_cap_overflow,
                policy_kind=policy_kind,
                cur_status=dec_status,
            )
            if expected_status is None or dec_status != expected_status:
                raise DatasetValidationError(
                    "DECISION_STATUS_MISMATCH",
                    f"{shard_id}[{row_idx}] decision_status={dec_status!r} != expected={expected_status!r} from outcome flags.",
                )

            if auth_acc == 1 and is_rej == 1:
                raise DatasetValidationError("CONFLICTING_AUTH_FLAGS", f"{shard_id}[{row_idx}] accepted & rejected both 1.")
            has_any_fault = (
                is_rej == 1
                or is_fb == 1
                or is_soft == 1
                or is_auth_to == 1
                or is_cap_overflow
                or policy_kind in ("fallback", "recovered_sourceless")
            )
            if has_any_fault and (bc_elig != 0 or ppo_valid != 0):
                raise DatasetValidationError(
                    "FAULT_STEP_ELIGIBLE",
                    f"{shard_id}[{row_idx}] fault/fallback/sourceless row cannot have bc_eligible=1 or ppo_valid_step=1.",
                )
            if is_rej == 1 and (auth_acc != 0 or has_lp != 0 or has_val != 0):
                raise DatasetValidationError(
                    "REJECTED_STEP_ELIGIBLE_OR_WRONG_STATUS",
                    f"{shard_id}[{row_idx}] rejected step must have authoritative_accepted=0 and no PPO telemetry.",
                )
            if dec_status == "optional_skip" and (
                auth_acc != 0 or bc_elig != 0 or ppo_valid != 0 or is_rej != 0 or head != 1 or sel_idx != 0
            ):
                raise DatasetValidationError(
                    "INVALID_OPTIONAL_SKIP_ROW",
                    f"{shard_id}[{row_idx}] optional_skip must have auth=0, bc=0, ppo=0, rej=0, head=1, sel=0.",
                )
            if dec_status == "pending" and (auth_acc != 0 or is_rej != 0 or bc_elig != 0 or ppo_valid != 0):
                raise DatasetValidationError(
                    "INVALID_PENDING_ROW",
                    f"{shard_id}[{row_idx}] pending row cannot have auth=1/rej=1/bc=1/ppo=1.",
                )
            if policy_kind == "recovered_sourceless" and (enc_valid != 0 or bc_elig != 0 or ppo_valid != 0):
                raise DatasetValidationError(
                    "SOURCELESS_RECONCILE_LEAK",
                    f"{shard_id}[{row_idx}] recovered_sourceless row cannot enter BC or PPO.",
                )
            if policy_kind == "fallback" and ((is_fb == 0 and is_soft == 0 and is_auth_to == 0 and not is_cap_overflow) or bc_elig != 0 or ppo_valid != 0):
                raise DatasetValidationError(
                    "INVALID_FALLBACK_POLICY_ROW",
                    f"{shard_id}[{row_idx}] fallback policy row has inconsistent flags.",
                )

            if auth_acc == 1:
                rec_status = rec["receipt_status"]
                req_val = str(rec.get("request_id") or "")
                ev_seq = rec.get("event_seq")
                sv_after = rec.get("authoritative_state_version_after")
                sv_before = rec["state_version"]
                if (
                    rec_status not in ("Applied", "Recorded", "Accepted", "Replayed")
                    or not req_val
                    or ev_seq is None
                    or ev_seq < 0
                    or sv_after is None
                    or sv_after < sv_before
                ):
                    raise DatasetValidationError(
                        "MISSING_AUTHORITATIVE_RECEIPT",
                        f"{shard_id}[{row_idx}] authoritative_accepted=1 lacks valid receipt evidence "
                        f"(receipt_status={rec_status!r}, request_id={req_val!r}, event_seq={ev_seq!r}, sv_after={sv_after!r} vs sv={sv_before!r}).",
                    )

            rec_term = rec["terminal"]
            rec_outcome = rec.get("outcome_code", "")
            rec_scores = rec.get("final_scores")
            rec_sticks = rec.get("remaining_riichi_sticks")
            if type(rec_outcome) is not str or not isinstance(rec_scores, list) or any(type(x) is not int for x in rec_scores):
                raise DatasetValidationError(
                    "INVALID_RECORD_TYPE",
                    f"{shard_id}[{row_idx}] invalid outcome_code/final_scores type.",
                )
            ep_id = rec["episode_id"]
            settlement_sig = (rec_term, rec_outcome, tuple(rec_scores), rec_sticks)
            prev_sig = ep_settlements.get(ep_id)
            if prev_sig is not None and prev_sig != settlement_sig:
                raise DatasetValidationError(
                    "EPISODE_SETTLEMENT_CONFLICT",
                    f"{shard_id}[{row_idx}] episode={ep_id!r} has conflicting settlement metadata {settlement_sig!r} vs {prev_sig!r}.",
                )
            ep_settlements[ep_id] = settlement_sig

            if has_term == 1:
                if not rec_outcome.strip() or len(rec_scores) != 4:
                    raise DatasetValidationError(
                        "INVALID_TERMINAL_SETTLEMENT",
                        f"{shard_id}[{row_idx}] terminal row requires non-empty outcome_code and 4 final_scores.",
                    )
                if rec_sticks is not None:
                    if sum(rec_scores) + rec_sticks * 1000 != 100000:
                        raise DatasetValidationError(
                            "SETTLEMENT_CONSERVATION_ERROR",
                            f"{shard_id}[{row_idx}] point conservation failed: sum({rec_scores}) + {rec_sticks}*1000 != 100000.",
                        )
                else:
                    diff = 100000 - sum(rec_scores)
                    if diff < 0 or diff % 1000 != 0:
                        raise DatasetValidationError(
                            "SETTLEMENT_CONSERVATION_ERROR",
                            f"{shard_id}[{row_idx}] point conservation failed on final_scores={rec_scores}.",
                        )
                expected_seat_score = rec_scores[seat]
                if abs(term_score - float(expected_seat_score)) > 1.0 or abs(float(rec["seat_final_score"]) - float(expected_seat_score)) > 1.0:
                    raise DatasetValidationError(
                        "SETTLEMENT_SCORE_MISMATCH",
                        f"{shard_id}[{row_idx}] seat={seat} round_terminal_score={term_score} != final_scores[seat]={expected_seat_score}.",
                    )
                exp_dn = max(-2.0, min(2.0, (expected_seat_score - 25000.0) / 50000.0))
                if abs(delta_norm - exp_dn) > 1e-4:
                    raise DatasetValidationError(
                        "TERMINAL_SETTLEMENT_MISMATCH",
                        f"{shard_id}[{row_idx}] delta_norm={delta_norm} != expected={exp_dn}.",
                    )
            else:
                if len(rec_scores) != 0 or (rec_sticks is not None and rec_sticks != 0) or abs(term_score) > 1e-6 or abs(delta_norm) > 1e-6 or ppo_done != 0:
                    raise DatasetValidationError(
                        "UNSETTLED_TERMINAL_MISMATCH",
                        f"{shard_id}[{row_idx}] non-terminal row has non-zero settlement/done.",
                    )

            cheat_mask0 = float(cheat_mask_view[row_idx, 0]) if cheat_mask_view is not None else arrays["cheat_option_mask"].data[row_idx * 65]
            if (w_kind != 1 or enc_valid == 0) and cheat_mask0 != 0.0:
                raise DatasetValidationError(
                    "SLOT0_MUST_BE_MASKED",
                    f"{shard_id}[{row_idx}] w_kind={w_kind} enc_valid={enc_valid} cheat_mask[0]={cheat_mask0}",
                )

            if enc_valid == 0 and (bc_elig != 0 or ppo_valid != 0):
                raise DatasetValidationError(
                    "INVALID_ELIGIBILITY_ON_BAD_ENCODING",
                    f"{shard_id}[{row_idx}] encoded_inputs_valid=0 cannot be BC or PPO eligible.",
                )

            if bc_elig == 1:
                actual_bc += 1
                if is_fb or is_rej or is_soft or is_auth_to or policy_kind != "teacher":
                    raise DatasetValidationError(
                        "INVALID_BC_LABEL_SOURCE",
                        f"{shard_id}[{row_idx}] fallback/rejected/timeout/non-teacher marked bc_eligible=1.",
                    )
                if auth_acc != 1:
                    raise DatasetValidationError(
                        "BC_LABEL_NOT_AUTHORITATIVELY_ACCEPTED",
                        f"{shard_id}[{row_idx}] bc_eligible=1 without authoritative_accepted=1.",
                    )
                if bc_label != sel_idx or bc_label < 0:
                    raise DatasetValidationError(
                        "BC_LABEL_INDEX_MISMATCH",
                        f"{shard_id}[{row_idx}] bc_label={bc_label} selected_index={sel_idx}",
                    )
                if head == 0:
                    ord_val = float(ord_mask_view[row_idx, bc_label]) if (ord_mask_view is not None and bc_label < 48) else (arrays["legal_action_mask"].data[row_idx * 48 + bc_label] if bc_label < 48 else 0.0)
                    if bc_label >= 48 or ord_val != 1.0:
                        raise DatasetValidationError(
                            "BC_LABEL_MASKED_SLOT",
                            f"{shard_id}[{row_idx}] ordinary bc_label={bc_label} is masked.",
                        )
                else:
                    cheat_val = float(cheat_mask_view[row_idx, bc_label]) if (cheat_mask_view is not None and bc_label < 65) else (arrays["cheat_option_mask"].data[row_idx * 65 + bc_label] if bc_label < 65 else 0.0)
                    if bc_label >= 65 or cheat_val != 1.0:
                        raise DatasetValidationError(
                            "BC_LABEL_MASKED_SLOT",
                            f"{shard_id}[{row_idx}] cheat bc_label={bc_label} is masked.",
                        )
            else:
                if bc_label != -1:
                    raise DatasetValidationError(
                        "INELIGIBLE_BC_LABEL_NOT_MINUS_ONE",
                        f"{shard_id}[{row_idx}] bc_eligible=0 must have bc_label_index=-1, got {bc_label}",
                    )

            if ppo_valid == 1:
                actual_ppo += 1
                if is_fb or is_rej or is_soft or is_auth_to or policy_kind != "model" or auth_acc != 1:
                    raise DatasetValidationError(
                        "INVALID_PPO_STEP_SOURCE",
                        f"{shard_id}[{row_idx}] fault/fallback/non-model/unaccepted marked ppo_valid_step=1.",
                    )
                if has_lp != 1 or has_val != 1:
                    raise DatasetValidationError(
                        "MISSING_PPO_EVIDENCE",
                        f"{shard_id}[{row_idx}] ppo_valid_step=1 lacks behavior_log_prob or value_estimate.",
                    )
                if lp_val > 1e-5:
                    raise DatasetValidationError(
                        "INVALID_PPO_LOG_PROB",
                        f"{shard_id}[{row_idx}] ppo_behavior_log_prob > 0.",
                    )
                ord_sel_val = float(ord_mask_view[row_idx, sel_idx]) if (ord_mask_view is not None and 0 <= sel_idx < 48) else (arrays["legal_action_mask"].data[row_idx * 48 + sel_idx] if 0 <= sel_idx < 48 else 0.0)
                cheat_sel_val = float(cheat_mask_view[row_idx, sel_idx]) if (cheat_mask_view is not None and 0 <= sel_idx < 65) else (arrays["cheat_option_mask"].data[row_idx * 65 + sel_idx] if 0 <= sel_idx < 65 else 0.0)
                if sel_idx < 0 or (
                    head == 0 and (sel_idx >= 48 or ord_sel_val != 1.0)
                ) or (
                    head == 1 and (sel_idx >= 65 or cheat_sel_val != 1.0)
                ):
                    raise DatasetValidationError(
                        "PPO_ACTION_MASKED_SLOT",
                        f"{shard_id}[{row_idx}] ppo action {sel_idx} is masked.",
                    )

        _validate_ppo_trajectories_for_shard(shard_id, n, arrays, records)

        if actual_bc != sm["bc_eligible_count"] or actual_bc != commit_info.get("bc_eligible_count"):
            raise DatasetValidationError("BC_COUNT_MISMATCH", f"{shard_id} bc_eligible_count mismatch.")
        if actual_ppo != sm["ppo_valid_count"] or actual_ppo != commit_info.get("ppo_valid_count"):
            raise DatasetValidationError("PPO_COUNT_MISMATCH", f"{shard_id} ppo_valid_count mismatch.")

        total_samples_seen += n
        total_bc_seen += actual_bc
        total_ppo_seen += actual_ppo
        prev_s, prev_bc, prev_p = observed_counts_by_split[split]
        observed_counts_by_split[split] = (prev_s + n, prev_bc + actual_bc, prev_p + actual_ppo)

        shard_obj = LoadedShard(
            shard_id=shard_id,
            split=split,
            npz_path=npz_path,
            records_path=rec_path,
            sample_count=n,
            bc_eligible_count=actual_bc,
            ppo_valid_count=actual_ppo,
            arrays=arrays,
            records=records,
            commit_info=commit_info,
        )
        if on_shard_verified is not None:
            on_shard_verified(shard_obj)
        if retain_arrays:
            loaded_shards.append(shard_obj)

    zero_sample_eps = split_spec.get("zero_sample_episodes", [])
    if not isinstance(zero_sample_eps, list):
        raise DatasetValidationError("INVALID_SPLIT_SPEC", "split_spec.zero_sample_episodes must be a list.")
    zero_groups: Dict[str, str] = {}
    all_sampled_eps = set().union(*observed_episodes_by_split.values())
    for z in zero_sample_eps:
        if not isinstance(z, dict):
            raise DatasetValidationError("INVALID_SPLIT_SPEC", "zero_sample_episodes entry must be object.")
        zeid = _require_str(z, "episode_id", "zero_sample_episodes", non_empty=True)
        zgid = _require_str(z, "group_id", "zero_sample_episodes", non_empty=True)
        zsplit = _require_str(z, "split", "zero_sample_episodes", non_empty=True)
        if zeid in all_sampled_eps or zsplit not in ("train", "val", "test"):
            raise DatasetValidationError("INVALID_SPLIT_SPEC", f"Invalid zero_sample_episodes entry {z!r}.")
        zero_groups[zgid] = zsplit

    expected_total_episodes = len(all_sampled_eps) + len(zero_sample_eps)
    if (
        type(counts.get("total_episodes")) is not int
        or counts.get("total_episodes") != expected_total_episodes
        or type(counts.get("total_samples")) is not int
        or counts.get("total_samples") != total_samples_seen
        or type(counts.get("bc_eligible_samples")) is not int
        or counts.get("bc_eligible_samples") != total_bc_seen
        or type(counts.get("ppo_valid_steps")) is not int
        or counts.get("ppo_valid_steps") != total_ppo_seen
    ):
        raise DatasetValidationError(
            "MANIFEST_TOTAL_COUNTS_MISMATCH",
            f"Manifest counts={counts!r} != actual episodes={expected_total_episodes}, samples={total_samples_seen}, bc={total_bc_seen}, ppo={total_ppo_seen}",
        )

    if total_samples_seen > 0:
        if any(type(v) is not str or not v.strip() for v in versions) or set(versions) != observed_versions:
            raise DatasetValidationError(
                "POLICY_VERSION_MISMATCH",
                f"manifest policy_metadata.teacher_or_model_versions={versions!r} != observed {sorted(observed_versions)!r}.",
            )

    split_counts = split_spec.get("split_counts")
    if not isinstance(split_counts, dict) or set(split_counts.keys()) != {"train", "val", "test"}:
        raise DatasetValidationError("MANIFEST_SPLIT_COUNTS_MISMATCH", f"Invalid split_counts keys: {split_counts!r}")
    for s_name in ("train", "val", "test"):
        sc = split_counts[s_name]
        exp_s, exp_bc, exp_p = observed_counts_by_split[s_name]
        if (
            not isinstance(sc, dict)
            or sc.get("groups") != len(observed_groups_by_split[s_name])
            or sc.get("episodes") != len(observed_episodes_by_split[s_name])
            or sc.get("samples") != exp_s
            or sc.get("bc_eligible") != exp_bc
            or sc.get("ppo_valid") != exp_p
        ):
            raise DatasetValidationError(
                "MANIFEST_SPLIT_COUNTS_MISMATCH",
                f"split_counts[{s_name!r}]={sc!r} disagrees with actual samples/groups/episodes.",
            )

    expected_group_assignments = dict(zero_groups)
    expected_group_assignments.update(group_to_split)
    if group_assignments != expected_group_assignments:
        raise DatasetValidationError(
            "MANIFEST_GROUP_ASSIGNMENTS_MISMATCH",
            f"split_spec.group_assignments disagrees with observed shard groups.",
        )

    return LoadedDataset(root_dir=root, manifest=manifest, shards=loaded_shards)


def iter_bc_samples(dataset: LoadedDataset, split: str = "train") -> Iterable[Dict[str, Any]]:
    """Yields validated BC-eligible samples with exact M2-01 tensor slices and label index."""
    for shard in dataset.shards_for_split(split):
        bc_flags = shard.arrays["bc_eligible"].data
        for i in range(shard.sample_count):
            if bc_flags[i] != 1:
                continue
            yield {
                "shard_id": shard.shard_id,
                "row_index": i,
                "board_features": shard.arrays["board_features"].row_values(i),
                "legal_action_features": shard.arrays["legal_action_features"].row_values(i),
                "legal_action_mask": shard.arrays["legal_action_mask"].row_values(i),
                "cheat_context": shard.arrays["cheat_context"].row_values(i),
                "character_style": shard.arrays["character_style"].row_values(i),
                "cheat_option_features": shard.arrays["cheat_option_features"].row_values(i),
                "cheat_option_mask": shard.arrays["cheat_option_mask"].row_values(i),
                "action_head": int(shard.arrays["action_head"].data[i]),
                "label_index": int(shard.arrays["bc_label_index"].data[i]),
                "record": shard.records[i],
            }


def build_ppo_trajectories(dataset: LoadedDataset, split: Optional[str] = None) -> PpoTrajectoryReport:
    """Reconstructs and strictly validates PPO trajectories per (episode_id, seat).

    Any rejection, fallback, soft timeout, authoritative timeout, or missing PPO evidence
    truncates that seat's trajectory starting from the faulty step (never fabricating
    log-probs, bootstrap values, or using fallback actions as model labels).
    """
    transitions: List[PpoTransition] = []
    truncated_trajectories = 0
    truncated_or_excluded = 0
    truncation_reasons: Dict[str, str] = {}

    for shard in dataset.shards:
        if split is not None and shard.split != split:
            continue

        shard_transitions = _validate_ppo_trajectories_for_shard(
            shard.shard_id, shard.sample_count, shard.arrays, shard.records
        )
        transitions.extend(shard_transitions)

        by_ep_seat: Dict[Tuple[str, int], List[int]] = {}
        for i, rec in enumerate(shard.records):
            key = (str(rec["episode_id"]), int(rec["seat"]))
            by_ep_seat.setdefault(key, []).append(i)

        for (ep_id, seat), row_indices in by_ep_seat.items():
            row_indices.sort(key=lambda idx: int(shard.arrays["step_index_in_seat_episode"].data[idx]))
            fault_pos = len(row_indices)
            fault_reason = ""
            for pos, row_idx in enumerate(row_indices):
                rec = shard.records[row_idx]
                enc_ok = shard.arrays["encoded_inputs_valid"].data[row_idx] == 1
                is_model = rec.get("policy_kind") == "model"
                no_fault = (
                    shard.arrays["is_rejected"].data[row_idx] == 0
                    and shard.arrays["is_fallback"].data[row_idx] == 0
                    and shard.arrays["is_soft_timeout"].data[row_idx] == 0
                    and shard.arrays["is_authoritative_timeout"].data[row_idx] == 0
                    and not bool(rec.get("is_capacity_overflow", False))
                )
                sel_idx = int(shard.arrays["selected_index"].data[row_idx])
                auth_ok = shard.arrays["authoritative_accepted"].data[row_idx] == 1
                has_lp = shard.arrays["ppo_has_behavior_log_prob"].data[row_idx] == 1
                has_val = shard.arrays["ppo_has_value_estimate"].data[row_idx] == 1
                ppo_flag = shard.arrays["ppo_valid_step"].data[row_idx] == 1

                if not (enc_ok and is_model and no_fault and auth_ok and has_lp and has_val and sel_idx >= 0):
                    fault_pos = pos
                    fault_reason = (
                        rec.get("fallback_reason_code")
                        or rec.get("reason_code")
                        or rec.get("decision_status")
                        or "MISSING_OR_FAULT_STEP"
                    )
                    break

                if not ppo_flag:
                    fault_pos = pos
                    fault_reason = "PPO_FLAG_TRUNCATED"
                    break

            if fault_pos < len(row_indices):
                truncated_trajectories += 1
                truncated_or_excluded += len(row_indices) - fault_pos
                truncation_reasons[f"{ep_id}:s{seat}"] = fault_reason

    return PpoTrajectoryReport(
        transitions=transitions,
        truncated_trajectories=truncated_trajectories,
        truncated_or_excluded_steps=truncated_or_excluded,
        truncation_reasons=truncation_reasons,
    )
