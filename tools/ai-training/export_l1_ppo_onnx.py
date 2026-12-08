"""Export a trained L1 PPO checkpoint to FP32 ONNX + model_manifest.v1.json + reference_outputs.v1.json.

Reuses M2-01 frozen contract samples (tests/ai-tensor-contract-v1/samples.v1.json) and M2-05
model topology/export contract (tools/ai-training/export_preflight_onnx.py) while strictly
binding PPO round provenance, BC origin checkpoint/ONNX identity, and 1e-4 PyTorch/ORT parity.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import sys
import tempfile
from collections import Counter
from pathlib import Path
from typing import Any, Dict, List

import numpy as np
import onnx
import onnxruntime as ort
import torch

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from dataset_reader import (
    EXPECTED_CAPABILITY_VERSION,
    EXPECTED_FEATURE_VERSION,
    EXPECTED_LAYOUT_VERSION,
    EXPECTED_RULESET_VERSION,
    EXPECTED_RULESET_VERSION_NUMBER,
    EXPECTED_SCHEMA_VERSION,
)
from export_preflight_onnx import (
    ABS_TOLERANCE,
    DEFAULT_OPSET,
    INPUT_SPECS,
    MASKED_LOGIT_VALUE,
    MahjongPreflightSmallNet,
    OUTPUT_SPECS,
    REL_TOLERANCE,
    canonicalize_f32,
    decode_masked_argmax,
    decode_sample_tensor,
    export_onnx_bytes,
    sha256_bytes,
    sha256_file,
    verify_suit_isolation,
)
from train_l1_bc import _model_config_dict

PPO_CHECKPOINT_FORMAT_VERSION = "mahjong-l1-ppo-checkpoint-v1"
RAW_ORDINARY_LOGITS = "raw-v1"
CENTERED_ORDINARY_LOGITS = "center-before-projection-v1"
ORDINARY_LOGIT_MODES = (RAW_ORDINARY_LOGITS, CENTERED_ORDINARY_LOGITS)
PPO_DEV_EXPORT_PURPOSE = "l1_no_cheat_ppo_dev_cpu"
PPO_FORMAL_EXPORT_PURPOSE = "l1_no_cheat_ppo_formal_cpu"
ALLOWED_PPO_EXPORT_PURPOSES = frozenset({PPO_DEV_EXPORT_PURPOSE, PPO_FORMAL_EXPORT_PURPOSE})

DEFAULT_PPO_DEV_DISCLAIMER = (
    "Development closed-loop CPU L1 no-cheat PPO checkpoint export (fine-tuned from M3-06 BC "
    "checkpoint; fixed contract sample and .NET ORT 1e-4 alignment only; long-run training, "
    "1000-round playing strength evaluation, Unity Player, Android, and G2 acceptance are separate and NOT_RUN)."
)
DEFAULT_PPO_FORMAL_DISCLAIMER = (
    "CPU L1 no-cheat PPO checkpoint export (fine-tuned from M3-06 BC checkpoint; "
    "contract sample and .NET ORT alignment only; playing strength, Unity Player, Android, "
    "and G2 acceptance are separate and NOT_RUN unless explicitly reported)."
)

_HEX64_RE = re.compile(r"^[0-9a-fA-F]{64}$")


class L1PpoExportError(ValueError):
    """Raised when L1 PPO checkpoint or ONNX export validation fails."""

    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


def _check_exclusive_empty_dir(output_dir: Path) -> Path:
    resolved = output_dir.resolve()
    if resolved.exists():
        if not resolved.is_dir():
            raise L1PpoExportError("OUTPUT_NOT_DIR", f"Output path exists and is not a directory: {resolved}")
        if any(resolved.iterdir()):
            raise L1PpoExportError("OUTPUT_DIR_OCCUPIED", f"Refusing to overwrite non-empty output directory: {resolved}")
    return resolved


def _is_hex64(value: Any) -> bool:
    return isinstance(value, str) and bool(_HEX64_RE.match(value))


def _is_pos_int(value: Any) -> bool:
    return type(value) is int and value >= 1


def _is_non_neg_int(value: Any) -> bool:
    return type(value) is int and value >= 0


def _validate_model_state_dict(sd: Any, ref_model: MahjongPreflightSmallNet) -> None:
    if not isinstance(sd, dict):
        raise L1PpoExportError("MODEL_STATE_INVALID", "Checkpoint model_state_dict must be a dict.")
    ref_sd = ref_model.state_dict()
    expected_keys = set(ref_sd.keys())
    actual_keys = set(sd.keys())
    if actual_keys != expected_keys:
        missing = sorted(expected_keys - actual_keys)
        extra = sorted(actual_keys - expected_keys)
        raise L1PpoExportError(
            "MODEL_STATE_KEYS_MISMATCH",
            f"model_state_dict key mismatch: missing={missing[:5]} extra={extra[:5]}",
        )
    for k, ref_t in ref_sd.items():
        val = sd[k]
        if not isinstance(val, torch.Tensor):
            raise L1PpoExportError("MODEL_STATE_INVALID", f"model_state_dict[{k!r}] is not a Tensor.")
        if val.device.type != "cpu":
            raise L1PpoExportError("MODEL_STATE_DEVICE_INVALID", f"model_state_dict[{k!r}] must be on CPU, got {val.device}.")
        if val.shape != ref_t.shape or val.dtype != ref_t.dtype:
            raise L1PpoExportError(
                "MODEL_STATE_SHAPE_DTYPE_MISMATCH",
                f"model_state_dict[{k!r}] expected shape={tuple(ref_t.shape)} dtype={ref_t.dtype}, "
                f"got shape={tuple(val.shape)} dtype={val.dtype}",
            )
        if val.is_floating_point() and not bool(torch.all(torch.isfinite(val)).item()):
            raise L1PpoExportError("NON_FINITE_MODEL_WEIGHT", f"model_state_dict[{k!r}] contains non-finite values.")


def _validate_optimizer_config_and_state(
    opt_cfg: Any,
    opt_sd: Any,
    ref_model: MahjongPreflightSmallNet,
    *,
    global_update_step: int,
) -> None:
    if not isinstance(opt_cfg, dict):
        raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", "Checkpoint optimizer_config must be a dict.")
    if opt_cfg.get("type") != "AdamW":
        raise L1PpoExportError("OPTIMIZER_TYPE_MISMATCH", f"Expected optimizer_config.type='AdamW', got {opt_cfg.get('type')!r}")

    req_cfg_keys = {
        "type",
        "lr",
        "eps",
        "weight_decay",
        "ppo_epochs",
        "minibatch_size",
        "clip_eps",
        "vf_coef",
        "ent_coef",
        "gamma",
        "gae_lambda",
        "max_grad_norm",
        "logit_reg_coef",
        "logit_reg_threshold",
    }
    missing_cfg = sorted(req_cfg_keys - set(opt_cfg.keys()))
    if missing_cfg:
        raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", f"Missing optimizer_config keys: {missing_cfg}")

    for int_k in ("ppo_epochs", "minibatch_size"):
        if not _is_pos_int(opt_cfg.get(int_k)):
            raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", f"optimizer_config.{int_k} must be >= 1 int, got {opt_cfg.get(int_k)!r}")

    def _finite_float(key: str) -> float:
        raw = opt_cfg.get(key)
        if isinstance(raw, bool) or not isinstance(raw, (int, float)) or not math.isfinite(float(raw)):
            raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", f"optimizer_config.{key} must be finite float, got {raw!r}")
        return float(raw)

    lr = _finite_float("lr")
    eps = _finite_float("eps")
    weight_decay = _finite_float("weight_decay")
    clip_eps = _finite_float("clip_eps")
    vf_coef = _finite_float("vf_coef")
    ent_coef = _finite_float("ent_coef")
    gamma = _finite_float("gamma")
    gae_lambda = _finite_float("gae_lambda")
    max_grad_norm = _finite_float("max_grad_norm")
    logit_reg_coef = _finite_float("logit_reg_coef")
    logit_reg_threshold = _finite_float("logit_reg_threshold")

    if lr <= 0.0 or eps <= 0.0 or weight_decay < 0.0 or max_grad_norm <= 0.0:
        raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", "Invalid AdamW lr/eps/weight_decay/max_grad_norm domain.")
    if not (0.0 < clip_eps < 1.0) or vf_coef < 0.0 or ent_coef < 0.0 or not (0.0 < gamma <= 1.0) or not (0.0 <= gae_lambda <= 1.0):
        raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", "Invalid PPO hyperparameter domain in optimizer_config.")
    if logit_reg_coef < 0.0 or logit_reg_threshold < 0.0:
        raise L1PpoExportError("OPTIMIZER_CONFIG_INVALID", "Invalid logit regularization domain in optimizer_config.")

    if not isinstance(opt_sd, dict):
        raise L1PpoExportError("OPTIMIZER_STATE_INVALID", "Checkpoint optimizer_state_dict must be a dict.")
    param_groups = opt_sd.get("param_groups")
    opt_state = opt_sd.get("state")
    if not isinstance(param_groups, list) or len(param_groups) != 1 or not isinstance(opt_state, dict):
        raise L1PpoExportError("OPTIMIZER_STATE_INVALID", "optimizer_state_dict must have 1 param_group and dict state.")

    named_params = list(ref_model.named_parameters())
    pg0 = param_groups[0]
    if not isinstance(pg0, dict):
        raise L1PpoExportError("OPTIMIZER_PARAM_GROUP_INVALID", "optimizer_state_dict.param_groups[0] must be a dict.")
    if pg0.get("params") != list(range(len(named_params))):
        raise L1PpoExportError(
            "OPTIMIZER_PARAM_GROUP_MISMATCH",
            f"param_groups[0]['params'] length={len(pg0.get('params', [])) if isinstance(pg0.get('params'), list) else None} "
            f"!= expected {len(named_params)} indices.",
        )

    for key, expected_val in (("lr", lr), ("eps", eps), ("weight_decay", weight_decay)):
        raw_pg_val = pg0.get(key)
        if isinstance(raw_pg_val, bool) or not isinstance(raw_pg_val, (int, float)) or not math.isfinite(float(raw_pg_val)):
            raise L1PpoExportError("OPTIMIZER_PARAM_GROUP_INVALID", f"param_groups[0][{key!r}] invalid: {raw_pg_val!r}")
        if not math.isclose(float(raw_pg_val), expected_val, rel_tol=1e-9, abs_tol=1e-12):
            raise L1PpoExportError(
                "OPTIMIZER_PARAM_GROUP_DRIFT",
                f"param_groups[0][{key!r}]={raw_pg_val} != optimizer_config[{key!r}]={expected_val}",
            )

    betas = pg0.get("betas")
    if (
        not isinstance(betas, (tuple, list))
        or len(betas) != 2
        or any(isinstance(b, bool) or not isinstance(b, (int, float)) or not math.isfinite(float(b)) or not (0.0 < float(b) < 1.0) for b in betas)
    ):
        raise L1PpoExportError("OPTIMIZER_PARAM_GROUP_INVALID", f"Invalid AdamW betas: {betas!r}")
    if pg0.get("amsgrad", False) is not False or pg0.get("maximize", False) is not False:
        raise L1PpoExportError("OPTIMIZER_PARAM_GROUP_INVALID", "Unsupported amsgrad/maximize flag in AdamW param_group.")

    no_grad_prefixes = ("cheat_q_proj.", "cheat_k_proj.", "cheat_pair_bias.")

    # L1 no-cheat PPO loss only differentiates ordinary_logits + value; only cheat_q_proj/k_proj/pair_bias receive None grads.
    expected_active = {
        idx: (name, param)
        for idx, (name, param) in enumerate(named_params)
        if param.requires_grad and not name.startswith(no_grad_prefixes)
    }
    actual_indices = set(opt_state.keys())
    expected_indices = set(expected_active.keys())
    if actual_indices != expected_indices:
        missing_idx = sorted(expected_indices - actual_indices)
        extra_idx = sorted(actual_indices - expected_indices)
        raise L1PpoExportError(
            "OPTIMIZER_STATE_INCOMPLETE",
            f"AdamW state parameter index mismatch (actual={len(actual_indices)}, expected={len(expected_indices)}): "
            f"missing={missing_idx[:8]} extra={extra_idx[:8]}",
        )

    req_entry_keys = {"step", "exp_avg", "exp_avg_sq"}
    for idx in sorted(expected_active.keys()):
        p_name, ref_param = expected_active[idx]
        entry = opt_state[idx]
        if not isinstance(entry, dict) or set(entry.keys()) != req_entry_keys:
            raise L1PpoExportError(
                "OPTIMIZER_STATE_ENTRY_INVALID",
                f"AdamW state[{idx}] ({p_name}) must have keys {sorted(req_entry_keys)}, "
                f"got {sorted(entry.keys()) if isinstance(entry, dict) else type(entry).__name__}",
            )
        step_val = entry["step"]
        if not isinstance(step_val, torch.Tensor) or step_val.device.type != "cpu" or step_val.shape != () or step_val.dtype != torch.float32:
            raise L1PpoExportError(
                "OPTIMIZER_STEP_INVALID",
                f"AdamW state[{idx}]['step'] ({p_name}) invalid tensor metadata.",
            )
        if not bool(torch.isfinite(step_val).item()) or float(step_val.item()) != float(global_update_step):
            raise L1PpoExportError(
                "OPTIMIZER_STEP_MISMATCH",
                f"AdamW state[{idx}]['step']={float(step_val.item()) if torch.isfinite(step_val).item() else 'nan'} "
                f"!= global_update_step={global_update_step}",
            )
        for mom_key in ("exp_avg", "exp_avg_sq"):
            mom = entry[mom_key]
            if not isinstance(mom, torch.Tensor):
                raise L1PpoExportError("OPTIMIZER_MOMENT_INVALID", f"AdamW state[{idx}][{mom_key!r}] is not a Tensor.")
            if mom.device.type != "cpu" or mom.shape != ref_param.shape or mom.dtype != ref_param.dtype:
                raise L1PpoExportError(
                    "OPTIMIZER_MOMENT_SHAPE_DTYPE_MISMATCH",
                    f"AdamW state[{idx}][{mom_key!r}] ({p_name}) expected shape={tuple(ref_param.shape)} dtype={ref_param.dtype}, "
                    f"got shape={tuple(mom.shape)} dtype={mom.dtype} device={mom.device}",
                )
            if not bool(torch.all(torch.isfinite(mom)).item()):
                raise L1PpoExportError(
                    "NON_FINITE_OPTIMIZER_MOMENT",
                    f"AdamW state[{idx}][{mom_key!r}] ({p_name}) contains non-finite values.",
                )
            if mom_key == "exp_avg_sq" and bool(torch.any(mom < 0.0).item()):
                min_val = float(torch.min(mom).item())
                raise L1PpoExportError(
                    "NEGATIVE_OPTIMIZER_SECOND_MOMENT",
                    f"AdamW state[{idx}]['exp_avg_sq'] ({p_name}) contains negative value (min={min_val}).",
                )


def _validate_rng_state(rng: Any, *, ppo_round: int) -> None:
    if not isinstance(rng, dict):
        raise L1PpoExportError("CHECKPOINT_RNG_INVALID", "Checkpoint rng_state must be a dict.")
    req_rng_keys = {"base_seed", "round_seed", "torch", "numpy_legacy", "python"}
    missing_rng = sorted(req_rng_keys - set(rng.keys()))
    if missing_rng:
        raise L1PpoExportError("CHECKPOINT_RNG_INVALID", f"Checkpoint rng_state missing keys: {missing_rng}")
    base_seed = rng.get("base_seed")
    round_seed = rng.get("round_seed")
    if not _is_non_neg_int(base_seed) or not _is_non_neg_int(round_seed):
        raise L1PpoExportError("CHECKPOINT_RNG_INVALID", "Checkpoint rng_state missing valid integer seeds.")
    if round_seed != base_seed + ppo_round - 1:
        raise L1PpoExportError(
            "CHECKPOINT_RNG_INVALID",
            f"Checkpoint rng_state round_seed={round_seed} != expected base_seed+round-1={base_seed + ppo_round - 1}",
        )

    torch_rng = rng.get("torch")
    expected_torch_shape = torch.get_rng_state().shape
    if (
        not isinstance(torch_rng, torch.Tensor)
        or torch_rng.device.type != "cpu"
        or torch_rng.dtype != torch.uint8
        or torch_rng.shape != expected_torch_shape
    ):
        raise L1PpoExportError(
            "CHECKPOINT_RNG_INVALID",
            f"Checkpoint rng_state['torch'] must be CPU uint8 shape={tuple(expected_torch_shape)}.",
        )

    np_rng = rng.get("numpy_legacy")
    if (
        not isinstance(np_rng, (tuple, list))
        or len(np_rng) != 5
        or np_rng[0] != "MT19937"
        or not isinstance(np_rng[1], np.ndarray)
        or np_rng[1].shape != (624,)
        or np_rng[1].dtype != np.uint32
        or type(np_rng[2]) is not int
        or not (0 <= np_rng[2] <= 624)
        or type(np_rng[3]) is not int
        or np_rng[3] not in (0, 1)
        or isinstance(np_rng[4], bool)
        or not isinstance(np_rng[4], (int, float))
        or not math.isfinite(float(np_rng[4]))
    ):
        raise L1PpoExportError("CHECKPOINT_RNG_INVALID", "Checkpoint rng_state['numpy_legacy'] is invalid or corrupt.")

    py_rng = rng.get("python")
    if (
        not isinstance(py_rng, (tuple, list))
        or len(py_rng) != 3
        or py_rng[0] != 3
        or not isinstance(py_rng[1], (tuple, list))
        or len(py_rng[1]) != 625
        or any(type(x) is not int for x in py_rng[1])
        or not (0 <= py_rng[1][-1] <= 624)
        or not (py_rng[2] is None or (not isinstance(py_rng[2], bool) and isinstance(py_rng[2], (int, float)) and math.isfinite(float(py_rng[2]))))
    ):
        raise L1PpoExportError("CHECKPOINT_RNG_INVALID", "Checkpoint rng_state['python'] is invalid or corrupt.")


def validate_ppo_checkpoint_payload(
    ckpt: Any,
    *,
    expected_model_id: str | None,
    expected_checkpoint_sha256: str | None,
    actual_checkpoint_sha256: str,
) -> None:
    if expected_checkpoint_sha256 and actual_checkpoint_sha256.lower() != expected_checkpoint_sha256.lower():
        raise L1PpoExportError(
            "CHECKPOINT_SHA256_MISMATCH",
            f"Expected checkpoint SHA-256 {expected_checkpoint_sha256}, got {actual_checkpoint_sha256}",
        )
    if not isinstance(ckpt, dict):
        raise L1PpoExportError("CORRUPT_CHECKPOINT", "Checkpoint payload must be a dict.")
    if ckpt.get("checkpoint_format_version") != PPO_CHECKPOINT_FORMAT_VERSION:
        raise L1PpoExportError(
            "CHECKPOINT_FORMAT_MISMATCH",
            f"Expected {PPO_CHECKPOINT_FORMAT_VERSION}, got {ckpt.get('checkpoint_format_version')!r}",
        )
    logit_mode = ckpt.get("ordinary_logit_mode", RAW_ORDINARY_LOGITS)
    if logit_mode not in ORDINARY_LOGIT_MODES:
        raise L1PpoExportError("INVALID_ORDINARY_LOGIT_MODE", f"Unsupported checkpoint ordinary_logit_mode: {logit_mode!r}")

    required = {
        "model_id",
        "base_model_id",
        "ppo_round",
        "model_state_dict",
        "optimizer_state_dict",
        "optimizer_config",
        "model_config",
        "progress",
        "rng_state",
        "contract",
        "bc_source",
        "rollout_lineage",
        "fixed_probe",
    }
    missing = sorted(required - set(ckpt.keys()))
    if missing:
        raise L1PpoExportError("CHECKPOINT_MISSING_FIELDS", f"Missing checkpoint fields: {missing}")

    if not isinstance(ckpt["model_id"], str) or not ckpt["model_id"].strip():
        raise L1PpoExportError("INVALID_MODEL_ID", "Checkpoint model_id must be a non-empty string.")
    if not isinstance(ckpt["base_model_id"], str) or not ckpt["base_model_id"].strip():
        raise L1PpoExportError("INVALID_MODEL_ID", "Checkpoint base_model_id must be a non-empty string.")
    if expected_model_id and ckpt.get("model_id") != expected_model_id:
        raise L1PpoExportError(
            "MODEL_ID_MISMATCH",
            f"Checkpoint model_id={ckpt.get('model_id')!r} != expected {expected_model_id!r}",
        )

    ppo_round = ckpt.get("ppo_round")
    if not _is_pos_int(ppo_round):
        raise L1PpoExportError("INVALID_PPO_ROUND", f"Checkpoint ppo_round must be >= 1 int, got {ppo_round!r}")
    if ckpt["model_id"] != f"{ckpt['base_model_id']}-r{ppo_round:04d}":
        raise L1PpoExportError(
            "INVALID_MODEL_ID",
            f"Checkpoint model_id={ckpt['model_id']!r} does not match base_model_id/round {ckpt['base_model_id']!r}/{ppo_round}.",
        )

    expected_contract = {
        "schema_version": EXPECTED_SCHEMA_VERSION,
        "layout_version": EXPECTED_LAYOUT_VERSION,
        "feature_version": EXPECTED_FEATURE_VERSION,
        "capability_contract_version": EXPECTED_CAPABILITY_VERSION,
        "ruleset_version": EXPECTED_RULESET_VERSION,
        "ruleset_version_number": EXPECTED_RULESET_VERSION_NUMBER,
    }
    if ckpt["contract"] != expected_contract:
        raise L1PpoExportError(
            "CHECKPOINT_CONTRACT_MISMATCH",
            f"Checkpoint contract={ckpt['contract']!r} != expected={expected_contract!r}",
        )

    bc_src = ckpt.get("bc_source")
    if not isinstance(bc_src, dict):
        raise L1PpoExportError("BC_SOURCE_PROVENANCE_MISSING", "Checkpoint bc_source must be a dict.")
    for req_sha in ("bc_checkpoint_sha256", "bc_dataset_manifest_sha256", "bc_onnx_sha256", "bc_onnx_manifest_sha256"):
        if not _is_hex64(bc_src.get(req_sha)):
            raise L1PpoExportError("BC_SOURCE_PROVENANCE_MISSING", f"bc_source.{req_sha} must be 64-hex, got {bc_src.get(req_sha)!r}")
    for req_str in ("bc_checkpoint_path", "bc_model_id", "bc_onnx_model_id"):
        if not isinstance(bc_src.get(req_str), str) or not str(bc_src.get(req_str)).strip():
            raise L1PpoExportError("BC_SOURCE_PROVENANCE_MISSING", f"bc_source.{req_str} missing or empty.")

    lineage = ckpt.get("rollout_lineage")
    if not isinstance(lineage, list) or len(lineage) != ppo_round:
        raise L1PpoExportError(
            "ROLLOUT_LINEAGE_INVALID",
            f"Checkpoint rollout_lineage length={len(lineage) if isinstance(lineage, list) else None} != ppo_round={ppo_round}",
        )
    for idx, entry in enumerate(lineage, start=1):
        if not isinstance(entry, dict) or entry.get("ppo_round") != idx:
            raise L1PpoExportError("ROLLOUT_LINEAGE_INVALID", f"rollout_lineage[{idx - 1}] missing or round mismatch.")
        for sha_key in ("dataset_manifest_sha256", "sidecar_sha256", "behavior_onnx_sha256", "behavior_onnx_manifest_sha256"):
            if not _is_hex64(entry.get(sha_key)):
                raise L1PpoExportError("ROLLOUT_LINEAGE_INVALID", f"rollout_lineage[{idx - 1}].{sha_key} invalid.")

    prog = ckpt.get("progress")
    if not isinstance(prog, dict) or prog.get("ppo_round") != ppo_round:
        raise L1PpoExportError("CHECKPOINT_PROGRESS_INVALID", "Checkpoint progress.ppo_round mismatch.")
    if not _is_pos_int(prog.get("global_update_step")) or not _is_pos_int(prog.get("total_ppo_transitions_seen")):
        raise L1PpoExportError("CHECKPOINT_PROGRESS_INVALID", f"Checkpoint progress counters invalid: {prog!r}")
    for non_neg in ("total_episodes_seen", "total_truncated_trajectories", "total_truncated_or_excluded_steps"):
        if not _is_non_neg_int(prog.get(non_neg)):
            raise L1PpoExportError("CHECKPOINT_PROGRESS_INVALID", f"Checkpoint progress.{non_neg} invalid: {prog.get(non_neg)!r}")

    ref_model = MahjongPreflightSmallNet()
    expected_cfg = _model_config_dict(ref_model)
    if ckpt.get("model_config") != expected_cfg:
        raise L1PpoExportError(
            "CHECKPOINT_MODEL_CONFIG_MISMATCH",
            f"Checkpoint model_config={ckpt.get('model_config')!r} != {expected_cfg!r}",
        )
    _validate_model_state_dict(ckpt.get("model_state_dict"), ref_model)
    _validate_optimizer_config_and_state(
        ckpt.get("optimizer_config"),
        ckpt.get("optimizer_state_dict"),
        ref_model,
        global_update_step=int(prog["global_update_step"]),
    )
    _validate_rng_state(ckpt.get("rng_state"), ppo_round=int(ppo_round))


def export_ppo_checkpoint_to_onnx(
    *,
    checkpoint_path: Path,
    output_dir: Path,
    samples_path: Path,
    manifest_path: Path,
    onnx_filename: str = "mahjong_l1_ppo_v1.onnx",
    expected_model_id: str | None = None,
    expected_checkpoint_sha256: str | None = None,
    opset: int = DEFAULT_OPSET,
    purpose: str = PPO_DEV_EXPORT_PURPOSE,
    disclaimer: str | None = None,
) -> Dict[str, Any]:
    ckpt_path = checkpoint_path.resolve()
    if not ckpt_path.is_file():
        raise L1PpoExportError("CHECKPOINT_MISSING", f"Checkpoint file not found: {ckpt_path}")
    actual_ckpt_sha = sha256_file(ckpt_path)

    ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
    validate_ppo_checkpoint_payload(
        ckpt,
        expected_model_id=expected_model_id,
        expected_checkpoint_sha256=expected_checkpoint_sha256,
        actual_checkpoint_sha256=actual_ckpt_sha,
    )

    if Path(onnx_filename).name != onnx_filename or not onnx_filename.endswith(".onnx"):
        raise L1PpoExportError("INVALID_ONNX_FILENAME", f"Unsafe or invalid onnx filename: {onnx_filename!r}")
    resolved_purpose = purpose.strip()
    if resolved_purpose not in ALLOWED_PPO_EXPORT_PURPOSES:
        raise L1PpoExportError(
            "INVALID_EXPORT_PURPOSE",
            f"Unsupported export purpose {resolved_purpose!r}; allowed={sorted(ALLOWED_PPO_EXPORT_PURPOSES)}.",
        )
    if disclaimer is not None:
        resolved_disclaimer = disclaimer.strip()
        if not resolved_disclaimer:
            raise L1PpoExportError("INVALID_EXPORT_DISCLAIMER", "Export manifest disclaimer must be non-empty when specified.")
    elif resolved_purpose == PPO_DEV_EXPORT_PURPOSE:
        resolved_disclaimer = DEFAULT_PPO_DEV_DISCLAIMER
    else:
        resolved_disclaimer = DEFAULT_PPO_FORMAL_DISCLAIMER

    out_dir = _check_exclusive_empty_dir(output_dir)

    contract_manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    samples_doc = json.loads(samples_path.read_text(encoding="utf-8"))

    model = MahjongPreflightSmallNet(center_ordinary_logits=True)
    expected_cfg = _model_config_dict(model)
    if ckpt["model_config"] != expected_cfg:
        raise L1PpoExportError(
            "CHECKPOINT_MODEL_CONFIG_MISMATCH",
            f"Checkpoint model_config={ckpt['model_config']!r} != {expected_cfg!r}",
        )

    model.load_state_dict(ckpt["model_state_dict"], strict=True)
    model.eval()
    non_man_diff = verify_suit_isolation(model)

    torch.manual_seed(0)
    onnx_bytes_a = export_onnx_bytes(model, opset)
    onnx_bytes_b = export_onnx_bytes(model, opset)
    if sha256_bytes(onnx_bytes_a) != sha256_bytes(onnx_bytes_b):
        raise L1PpoExportError("NON_DETERMINISTIC_ONNX_EXPORT", "Two ONNX exports from same PPO checkpoint differed!")

    onnx_sha = sha256_bytes(onnx_bytes_a)
    onnx_model = onnx.load_from_string(onnx_bytes_a)
    op_counts = Counter(node.op_type for node in onnx_model.graph.node)
    param_count = sum(int(p.numel()) for p in model.parameters())

    sess_opts = ort.SessionOptions()
    sess_opts.intra_op_num_threads = 1
    sess_opts.inter_op_num_threads = 1
    ort_sess = ort.InferenceSession(onnx_bytes_a, sess_options=sess_opts, providers=["CPUExecutionProvider"])

    model_id = str(ckpt["model_id"])
    sample_results: List[Dict[str, Any]] = []
    pt_s9_hashes: Dict[str, Dict[str, str]] = {}
    ort_s9_hashes: Dict[str, Dict[str, str]] = {}
    global_max_diff = 0.0

    for sample in samples_doc["samples"]:
        sid = sample["sample_id"]
        exp_dec = sample["expected_decode_and_fallback"]
        skip_inf = bool(exp_dec.get("skip_model_inference", False))

        tensors = {name: decode_sample_tensor(sample["expected_tensors"][name]) for name, _ in INPUT_SPECS}
        input_sha256 = {name: sha256_bytes(tensors[name].tobytes(order="C")) for name, _ in INPUT_SPECS}

        batched_torch = tuple(torch.from_numpy(tensors[name][None, ...].copy()) for name, _ in INPUT_SPECS)
        with torch.no_grad():
            pt_ord, pt_cheat, pt_val = model(*batched_torch)

        pt_outs = {
            "ordinary_logits": canonicalize_f32(pt_ord.numpy()[0]),
            "cheat_logits": canonicalize_f32(pt_cheat.numpy()[0]),
            "value": canonicalize_f32(pt_val.numpy()[0]),
        }

        ort_feed = {name: tensors[name][None, ...] for name, _ in INPUT_SPECS}
        ort_raw = ort_sess.run(["ordinary_logits", "cheat_logits", "value"], ort_feed)
        ort_outs = {
            "ordinary_logits": canonicalize_f32(ort_raw[0][0]),
            "cheat_logits": canonicalize_f32(ort_raw[1][0]),
            "value": canonicalize_f32(ort_raw[2][0]),
        }

        max_diff_per_output: Dict[str, float] = {}
        for out_name, _ in OUTPUT_SPECS:
            if not np.all(np.isfinite(pt_outs[out_name])) or not np.all(np.isfinite(ort_outs[out_name])):
                raise L1PpoExportError("NON_FINITE_OUTPUT", f"Non-finite output on {sid}/{out_name}")
            diff = float(np.max(np.abs(pt_outs[out_name] - ort_outs[out_name])))
            max_diff_per_output[out_name] = diff
            global_max_diff = max(global_max_diff, diff)
            if diff > ABS_TOLERANCE:
                raise L1PpoExportError(
                    "PYTORCH_ORT_DIFF_EXCEEDED",
                    f"PyTorch vs ORT diff exceeded tolerance on {sid}/{out_name}: {diff}",
                )

        ord_mask = tensors["legal_action_mask"]
        cheat_mask = tensors["cheat_option_mask"]

        for backend_name, out_map in (("pytorch", pt_outs), ("ort", ort_outs)):
            for m_val, out_arr, m_name in (
                (ord_mask, out_map["ordinary_logits"], "ordinary"),
                (cheat_mask, out_map["cheat_logits"], "cheat"),
            ):
                masked_positions = m_val == 0.0
                if np.any(masked_positions):
                    masked_max_err = float(np.max(np.abs(out_arr[masked_positions] - MASKED_LOGIT_VALUE)))
                    if masked_max_err > 0.0:
                        raise L1PpoExportError(
                            "MASKED_LOGIT_DRIFT",
                            f"Masked logit drift on {sid}/{backend_name}/{m_name}: {masked_max_err}",
                        )

        pt_ord_idx, pt_ord_reason = decode_masked_argmax(pt_outs["ordinary_logits"], ord_mask)
        pt_cheat_idx, pt_cheat_reason = decode_masked_argmax(pt_outs["cheat_logits"], cheat_mask)
        ort_ord_idx, ort_ord_reason = decode_masked_argmax(ort_outs["ordinary_logits"], ord_mask)
        ort_cheat_idx, ort_cheat_reason = decode_masked_argmax(ort_outs["cheat_logits"], cheat_mask)

        if (pt_ord_idx, pt_ord_reason) != (ort_ord_idx, ort_ord_reason):
            raise L1PpoExportError(
                "PYTORCH_ORT_SLOT_MISMATCH",
                f"Candidate slot mismatch on sample={sid} head=ordinary: "
                f"expected_pytorch_slot={pt_ord_idx} ({pt_ord_reason}) != actual_ort_slot={ort_ord_idx} ({ort_ord_reason})",
            )
        if (pt_cheat_idx, pt_cheat_reason) != (ort_cheat_idx, ort_cheat_reason):
            raise L1PpoExportError(
                "PYTORCH_ORT_SLOT_MISMATCH",
                f"Candidate slot mismatch on sample={sid} head=cheat: "
                f"expected_pytorch_slot={pt_cheat_idx} ({pt_cheat_reason}) != actual_ort_slot={ort_cheat_idx} ({ort_cheat_reason})",
            )

        selected_original_action = None
        selected_original_option_id = None
        if not skip_inf:
            head = exp_dec["head"]
            if head == "ordinary":
                if pt_ord_idx is None or pt_cheat_idx is not None or pt_cheat_reason != "NO_VALID_MASK_SLOT":
                    raise L1PpoExportError(
                        "HEAD_SELECTION_ERROR",
                        f"Unexpected PyTorch head selection for ordinary sample {sid}: ord={pt_ord_idx}, cheat={pt_cheat_idx}/{pt_cheat_reason}",
                    )
                legal_actions = sample["visible_input"]["LegalActions"]
                selected_original_action = legal_actions[pt_ord_idx]
                if legal_actions[ort_ord_idx] != selected_original_action:
                    raise L1PpoExportError(
                        "PYTORCH_ORT_CANDIDATE_MISMATCH",
                        f"Ordinary candidate identity mismatch on {sid}: pytorch={selected_original_action} vs ort={legal_actions[ort_ord_idx]}",
                    )
            elif head == "cheat":
                if pt_cheat_idx is None or pt_ord_idx is not None or pt_ord_reason != "NO_VALID_MASK_SLOT":
                    raise L1PpoExportError(
                        "HEAD_SELECTION_ERROR",
                        f"Unexpected PyTorch head selection for cheat sample {sid}: cheat={pt_cheat_idx}, ord={pt_ord_idx}/{pt_ord_reason}",
                    )
                if pt_cheat_idx == 0:
                    selected_original_option_id = None
                else:
                    cheat_opts = sample["visible_input"]["CheatOptions"]
                    selected_original_option_id = cheat_opts[pt_cheat_idx - 1]["OptionId"]
                    ort_opt_id = None if ort_cheat_idx == 0 else cheat_opts[ort_cheat_idx - 1]["OptionId"]
                    if ort_opt_id != selected_original_option_id:
                        raise L1PpoExportError(
                            "PYTORCH_ORT_CANDIDATE_MISMATCH",
                            f"Cheat candidate identity mismatch on {sid}: pytorch={selected_original_option_id} vs ort={ort_opt_id}",
                        )
        else:
            if pt_ord_idx is not None or pt_cheat_idx is not None or ort_ord_idx is not None or ort_cheat_idx is not None:
                raise L1PpoExportError(
                    "SKIP_INF_ACTIVE_SLOTS",
                    f"Skip-inference sample {sid} unexpectedly had valid mask slots!",
                )

        if sid in ("S09A_hidden_state_invariance_world_a", "S09B_hidden_state_invariance_world_b"):
            pt_s9_hashes[sid] = {name: sha256_bytes(pt_outs[name].tobytes(order="C")) for name, _ in OUTPUT_SPECS}
            ort_s9_hashes[sid] = {name: sha256_bytes(ort_outs[name].tobytes(order="C")) for name, _ in OUTPUT_SPECS}

        sample_results.append(
            {
                "sample_id": sid,
                "skip_model_inference": skip_inf,
                "expected_head": exp_dec.get("head"),
                "input_sha256": input_sha256,
                "ordinary_active_count": int(np.sum(ord_mask == 1.0)),
                "cheat_active_count": int(np.sum(cheat_mask == 1.0)),
                "ordinary_selected_slot": pt_ord_idx,
                "ordinary_decode_reason": pt_ord_reason,
                "cheat_selected_slot": pt_cheat_idx,
                "cheat_decode_reason": pt_cheat_reason,
                "selected_original_action": selected_original_action,
                "selected_original_option_id": selected_original_option_id,
                "max_abs_diff_pytorch_vs_ort": max_diff_per_output,
                "outputs": {
                    name: {
                        "shape": [int(x) for x in pt_outs[name].shape],
                        "dtype": "float32",
                        "dense_float32_le_sha256": sha256_bytes(pt_outs[name].tobytes(order="C")),
                        "values": [float(v) for v in pt_outs[name].tolist()],
                    }
                    for name, _ in OUTPUT_SPECS
                },
            }
        )

    for out_name, _ in OUTPUT_SPECS:
        if pt_s9_hashes["S09A_hidden_state_invariance_world_a"][out_name] != pt_s9_hashes["S09B_hidden_state_invariance_world_b"][out_name]:
            raise L1PpoExportError("PAIR01_INVARIANCE_FAILED", f"PAIR-01 PyTorch output invariance mismatch on {out_name}")
        if ort_s9_hashes["S09A_hidden_state_invariance_world_a"][out_name] != ort_s9_hashes["S09B_hidden_state_invariance_world_b"][out_name]:
            raise L1PpoExportError("PAIR01_INVARIANCE_FAILED", f"PAIR-01 ORT output invariance mismatch on {out_name}")

    ref_filename = "reference_outputs.v1.json"
    ref_doc = {
        "schema_version": "ai-model-preflight-reference-v1",
        "model_id": model_id,
        "model_sha256": onnx_sha,
        "source_checkpoint_sha256": actual_ckpt_sha,
        "samples_file": str(samples_path.as_posix()),
        "samples_sha256": sha256_file(samples_path),
        "tolerance": {
            "abs_tol": ABS_TOLERANCE,
            "rel_tol": REL_TOLERANCE,
        },
        "global_max_abs_diff_pytorch_vs_ort": global_max_diff,
        "sample_count": len(sample_results),
        "samples": sample_results,
    }
    ref_bytes = (json.dumps(ref_doc, indent=2) + "\n").encode("utf-8")
    ref_sha = sha256_bytes(ref_bytes)

    prog = ckpt["progress"]
    lineage = ckpt["rollout_lineage"]
    latest_rollout = lineage[-1]
    manifest_doc = {
        "schema_version": "ai-model-manifest-v1",
        "model_id": model_id,
        "ordinary_logit_mode": CENTERED_ORDINARY_LOGITS,
        "base_model_id": str(ckpt["base_model_id"]),
        "purpose": resolved_purpose,
        "disclaimer": resolved_disclaimer,
        "contract": {
            "schema_version": contract_manifest["schema_version"],
            "layout_version": contract_manifest["layout_version"],
            "feature_version": contract_manifest["feature_version"],
            "capability_contract_version": contract_manifest["capability_contract_version"],
            "ruleset_version": ckpt["contract"]["ruleset_version"],
            "ruleset_version_number": ckpt["contract"]["ruleset_version_number"],
            "contract_manifest_sha256": sha256_file(manifest_path),
            "samples_sha256": sha256_file(samples_path),
        },
        "source_checkpoint": {
            "checkpoint_format_version": ckpt["checkpoint_format_version"],
            "file": ckpt_path.name,
            "path": str(ckpt_path),
            "sha256": actual_ckpt_sha,
            "size_bytes": ckpt_path.stat().st_size,
            "ppo_round": int(ckpt["ppo_round"]),
            "global_update_step": int(prog["global_update_step"]),
            "total_ppo_transitions_seen": int(prog["total_ppo_transitions_seen"]),
            "seed": int(ckpt["rng_state"]["round_seed"]),
            "latest_rollout_dataset_manifest_sha256": latest_rollout["dataset_manifest_sha256"],
            "latest_rollout_sidecar_sha256": latest_rollout["sidecar_sha256"],
        },
        "bc_source": ckpt["bc_source"],
        "rollout_lineage": lineage,
        "reproducibility": {
            "base_seed": int(ckpt["rng_state"]["base_seed"]),
            "round_seed": int(ckpt["rng_state"]["round_seed"]),
            "deterministic_double_export_verified": True,
            "exporter_script": "tools/ai-training/export_l1_ppo_onnx.py",
            "dtype": "float32",
            "opset_version": opset,
            "suit_isolation_non_man_stem_max_diff": non_man_diff,
        },
        "toolchain_versions": {
            "python": sys.version.split()[0],
            "torch": torch.__version__,
            "onnx": onnx.__version__,
            "onnxruntime": ort.__version__,
            "numpy": np.__version__,
            "onnxruntime_cpu_config": {
                "intra_op_num_threads": 1,
                "inter_op_num_threads": 1,
                "provider": "CPUExecutionProvider",
            },
        },
        "architecture": {
            "parameter_count": param_count,
            "suit_partition_type_index": {
                "man": [0, 9],
                "sou": [9, 18],
                "pin": [18, 27],
                "honor": [27, 34],
            },
            "stem_channels": 64,
            "res_blocks": 2,
            "attn_blocks": 2,
            "attn_heads": 2,
            "state_dim": 128,
            "masked_logit_value": MASKED_LOGIT_VALUE,
        },
        "onnx_artifact": {
            "file": onnx_filename,
            "size_bytes": len(onnx_bytes_a),
            "sha256": onnx_sha,
            "ir_version": int(onnx_model.ir_version),
            "producer_name": onnx_model.producer_name,
            "producer_version": onnx_model.producer_version,
            "operators": dict(sorted(op_counts.items())),
            "operator_list": sorted(op_counts.keys()),
        },
        "inputs": [
            {"name": name, "batched_shape": ["B", *shape], "single_shape": list(shape), "dtype": "float32"}
            for name, shape in INPUT_SPECS
        ],
        "outputs": [
            {"name": name, "batched_shape": ["B", *shape], "single_shape": list(shape), "dtype": "float32"}
            for name, shape in OUTPUT_SPECS
        ],
        "reference_outputs": {
            "file": ref_filename,
            "size_bytes": len(ref_bytes),
            "sha256": ref_sha,
            "abs_tol": ABS_TOLERANCE,
            "rel_tol": REL_TOLERANCE,
            "global_max_abs_diff_pytorch_vs_ort": global_max_diff,
        },
    }
    manifest_bytes = (json.dumps(manifest_doc, indent=2) + "\n").encode("utf-8")
    manifest_out_name = "model_manifest.v1.json"
    manifest_sha = sha256_bytes(manifest_bytes)

    sha_lines = [
        f"{onnx_sha}  {onnx_filename}",
        f"{ref_sha}  {ref_filename}",
        f"{manifest_sha}  {manifest_out_name}",
    ]
    sha_bytes = ("\n".join(sha_lines) + "\n").encode("utf-8")

    # Stage all files before atomic publish into out_dir
    out_dir.parent.mkdir(parents=True, exist_ok=True)
    preexisting_empty = out_dir.exists()
    staging_dir = Path(tempfile.mkdtemp(dir=str(out_dir.parent), prefix=f".{out_dir.name}.staging-"))
    try:
        (staging_dir / onnx_filename).write_bytes(onnx_bytes_a)
        (staging_dir / ref_filename).write_bytes(ref_bytes)
        (staging_dir / manifest_out_name).write_bytes(manifest_bytes)
        (staging_dir / "sha256.txt").write_bytes(sha_bytes)
        _check_exclusive_empty_dir(out_dir)
        if preexisting_empty and out_dir.exists():
            out_dir.rmdir()
        os.replace(staging_dir, out_dir)
    finally:
        if staging_dir.exists():
            shutil.rmtree(staging_dir, ignore_errors=True)

    onnx_path = out_dir / onnx_filename
    print(
        f"L1_PPO_ONNX_EXPORT_PASS model_id={model_id} ppo_round={ckpt['ppo_round']} "
        f"onnx={onnx_path} onnx_sha256={onnx_sha} ckpt_sha256={actual_ckpt_sha} "
        f"max_pt_ort_diff={global_max_diff:.3e}"
    )
    return {
        "model_id": model_id,
        "base_model_id": str(ckpt["base_model_id"]),
        "ppo_round": int(ckpt["ppo_round"]),
        "output_dir": str(out_dir),
        "onnx_filename": onnx_filename,
        "onnx_path": str(onnx_path),
        "onnx_sha256": onnx_sha,
        "manifest_path": str(out_dir / manifest_out_name),
        "manifest_sha256": manifest_sha,
        "reference_path": str(out_dir / ref_filename),
        "reference_sha256": ref_sha,
        "checkpoint_path": str(ckpt_path),
        "checkpoint_sha256": actual_ckpt_sha,
        "global_max_abs_diff_pytorch_vs_ort": global_max_diff,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Export trained L1 PPO checkpoint to ONNX + manifest + reference outputs.")
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--samples-path", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--manifest-path", type=Path, default=Path("tests/ai-tensor-contract-v1/manifest.v1.json"))
    parser.add_argument("--onnx-filename", type=str, default="mahjong_l1_ppo_v1.onnx")
    parser.add_argument("--expected-model-id", type=str, default=None)
    parser.add_argument("--expected-checkpoint-sha256", type=str, default=None)
    parser.add_argument("--opset", type=int, default=DEFAULT_OPSET)
    parser.add_argument("--purpose", type=str, default=PPO_DEV_EXPORT_PURPOSE)
    parser.add_argument("--disclaimer", type=str, default=None)
    args = parser.parse_args()

    try:
        export_ppo_checkpoint_to_onnx(
            checkpoint_path=args.checkpoint,
            output_dir=args.output_dir,
            samples_path=args.samples_path,
            manifest_path=args.manifest_path,
            onnx_filename=args.onnx_filename,
            expected_model_id=args.expected_model_id,
            expected_checkpoint_sha256=args.expected_checkpoint_sha256,
            opset=args.opset,
            purpose=args.purpose,
            disclaimer=args.disclaimer,
        )
        return 0
    except L1PpoExportError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
