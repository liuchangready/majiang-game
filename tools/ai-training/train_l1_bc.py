"""Reproducible CPU Behavior Cloning (L1, no-cheat) trainer and checkpoint resume CLI.

Reuses M2-04 dataset contract validation (dataset_reader.py) and M2-05 verified
FP32 graph topology (export_preflight_onnx.py). Does NOT touch Unity, TPU, PPO,
or M2-05 preflight artifacts under tests/ai-model-preflight-v1/.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import random
import sys
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

import numpy as np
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
    load_and_verify_dataset,
)
from export_preflight_onnx import (
    INPUT_SPECS,
    MASKED_LOGIT_VALUE,
    MahjongPreflightSmallNet,
    OUTPUT_SPECS,
    canonicalize_f32,
    decode_sample_tensor,
    sha256_bytes,
    sha256_file,
    verify_suit_isolation,
)

CHECKPOINT_FORMAT_VERSION = "mahjong-l1-bc-checkpoint-v1"
DEFAULT_MODEL_ID = "mahjong-l1-bc-short-v1"
DEFAULT_SEED = 20261204


class L1BcValidationError(ValueError):
    """Raised when L1 BC dataset, checkpoint, or identity validation fails."""

    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


def set_deterministic_cpu(seed: int, num_threads: int = 1) -> None:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)
    torch.set_num_threads(num_threads)
    torch.use_deterministic_algorithms(True)


def _atomic_write_bytes(path: Path, payload: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_name(f".{path.name}.tmp-{os.getpid()}")
    tmp_path.write_bytes(payload)
    os.replace(tmp_path, path)


def _atomic_write_json(path: Path, doc: Any) -> bytes:
    payload = (json.dumps(doc, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    _atomic_write_bytes(path, payload)
    return payload


def _atomic_save_torch(path: Path, obj: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_name(f".{path.name}.tmp-{os.getpid()}")
    torch.save(obj, tmp_path)
    os.replace(tmp_path, path)


def _check_exclusive_empty_dir(output_dir: Path) -> Path:
    resolved = output_dir.resolve()
    if resolved.exists():
        if not resolved.is_dir():
            raise L1BcValidationError("OUTPUT_NOT_DIR", f"Output path exists and is not a directory: {resolved}")
        if any(resolved.iterdir()):
            raise L1BcValidationError("OUTPUT_DIR_OCCUPIED", f"Refusing to overwrite non-empty output directory: {resolved}")
    return resolved


def _ensure_exclusive_empty_dir(output_dir: Path) -> Path:
    resolved = _check_exclusive_empty_dir(output_dir)
    resolved.mkdir(parents=True, exist_ok=True)
    return resolved


def _compare_probe_outputs_strict(
    actual_outputs: Dict[str, np.ndarray],
    saved_outputs: Any,
) -> float:
    if not isinstance(saved_outputs, dict):
        raise L1BcValidationError(
            "CORRUPT_PROBE_OUTPUTS",
            f"Checkpoint fixed_probe.outputs must be a dict, got {type(saved_outputs).__name__}.",
        )
    max_diff = 0.0
    for out_name, _ in OUTPUT_SPECS:
        actual_arr = actual_outputs[out_name]
        if out_name not in saved_outputs:
            raise L1BcValidationError(
                "MISSING_PROBE_OUTPUT",
                f"Checkpoint fixed_probe.outputs missing '{out_name}'.",
            )
        saved_raw = saved_outputs[out_name]
        if not isinstance(saved_raw, np.ndarray):
            raise L1BcValidationError(
                "INVALID_PROBE_TYPE",
                f"Checkpoint fixed_probe.outputs['{out_name}'] must be numpy.ndarray, got {type(saved_raw).__name__}.",
            )
        if saved_raw.dtype != actual_arr.dtype:
            raise L1BcValidationError(
                "INVALID_PROBE_DTYPE",
                f"Checkpoint fixed_probe.outputs['{out_name}'] dtype={saved_raw.dtype} != expected {actual_arr.dtype}.",
            )
        if saved_raw.shape != actual_arr.shape:
            raise L1BcValidationError(
                "INVALID_PROBE_SHAPE",
                f"Checkpoint fixed_probe.outputs['{out_name}'] shape={saved_raw.shape} != expected {actual_arr.shape}.",
            )
        if not np.all(np.isfinite(actual_arr)):
            raise L1BcValidationError(
                "NON_FINITE_ACTUAL_PROBE",
                f"Actual model probe output '{out_name}' contains non-finite values.",
            )
        if not np.all(np.isfinite(saved_raw)):
            raise L1BcValidationError(
                "NON_FINITE_SAVED_PROBE",
                f"Saved checkpoint fixed_probe.outputs['{out_name}'] contains NaN or Inf.",
            )
        diff_arr = np.abs(actual_arr - saved_raw)
        if not np.all(np.isfinite(diff_arr)):
            raise L1BcValidationError(
                "NON_FINITE_PROBE_DIFF",
                f"Probe diff for '{out_name}' contains non-finite values.",
            )
        cur_max = float(np.max(diff_arr))
        if cur_max > max_diff:
            max_diff = cur_max
    return max_diff


def load_and_filter_l1_bc_splits(
    dataset_dir: Path,
) -> Tuple[LoadedDataset, Dict[str, Dict[str, np.ndarray]], Dict[str, Any], Dict[str, str]]:
    """Loads M2-04 dataset via dataset_reader.py and extracts validated L1 ordinary BC splits."""
    ds = load_and_verify_dataset(dataset_dir)
    manifest = ds.manifest

    policy_meta = manifest.get("policy_metadata")
    if not isinstance(policy_meta, dict) or policy_meta.get("ai_cheats_enabled", True) is not False:
        raise L1BcValidationError(
            "L1_CHEATS_ENABLED",
            "L1 no-cheat BC requires dataset_manifest.json policy_metadata.ai_cheats_enabled=false.",
        )

    split_data: Dict[str, Dict[str, np.ndarray]] = {}
    split_accounting: Dict[str, Any] = {}
    split_groups: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    split_episodes: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    split_base_seeds: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    shard_sha256s: Dict[str, str] = {}

    for split in ("train", "val", "test"):
        shards = ds.shards_for_split(split)
        tensor_chunks: Dict[str, List[np.ndarray]] = {name: [] for name, _ in INPUT_SPECS}
        label_chunks: List[np.ndarray] = []

        total_rows = 0
        eligible_rows = 0
        excl_non_eligible = 0
        excl_cheat_window = 0
        excl_fallback_or_overflow = 0
        excl_rejected = 0
        excl_soft_timeout = 0
        excl_auth_timeout = 0
        excl_optional_skip = 0
        excl_invalid_encoding = 0
        excl_not_accepted = 0

        for shard in shards:
            shard_sha256s[shard.shard_id] = sha256_file(shard.npz_path)
            n = shard.sample_count
            total_rows += n

            bc_elig = shard.arrays["bc_eligible"].to_numpy()
            bc_label = shard.arrays["bc_label_index"].to_numpy()
            action_head = shard.arrays["action_head"].to_numpy()
            window_kind = shard.arrays["window_kind"].to_numpy()
            enc_valid = shard.arrays["encoded_inputs_valid"].to_numpy()
            auth_acc = shard.arrays["authoritative_accepted"].to_numpy()
            is_fb = shard.arrays["is_fallback"].to_numpy()
            is_rej = shard.arrays["is_rejected"].to_numpy()
            is_soft = shard.arrays["is_soft_timeout"].to_numpy()
            is_auth_to = shard.arrays["is_authoritative_timeout"].to_numpy()
            ord_mask = shard.arrays["legal_action_mask"].to_numpy()

            for row_idx, rec in enumerate(shard.records):
                split_groups[split].add(rec["group_id"])
                split_episodes[split].add(rec["episode_id"])
                split_base_seeds[split].add(rec["base_seed_hex"])

                if bc_elig[row_idx] == 1:
                    if action_head[row_idx] != 0 or window_kind[row_idx] != 0:
                        raise L1BcValidationError(
                            "L1_CHEAT_SAMPLE_ELIGIBLE",
                            f"{shard.shard_id}[{row_idx}] marked bc_eligible=1 with action_head={action_head[row_idx]}, window_kind={window_kind[row_idx]}.",
                        )
                    if enc_valid[row_idx] != 1 or auth_acc[row_idx] != 1:
                        raise L1BcValidationError(
                            "INVALID_BC_ELIGIBLE_ROW",
                            f"{shard.shard_id}[{row_idx}] lacks encoded_inputs_valid=1 or authoritative_accepted=1.",
                        )
                    lbl = int(bc_label[row_idx])
                    if lbl < 0 or lbl >= 48 or ord_mask[row_idx, lbl] != 1.0:
                        raise L1BcValidationError(
                            "INVALID_BC_LABEL_OR_MASK",
                            f"{shard.shard_id}[{row_idx}] invalid bc_label_index={lbl}.",
                        )
                    if rec.get("policy_kind") != "teacher":
                        raise L1BcValidationError(
                            "NON_TEACHER_BC_LABEL",
                            f"{shard.shard_id}[{row_idx}] policy_kind={rec.get('policy_kind')!r}.",
                        )
                else:
                    excl_non_eligible += 1
                    if action_head[row_idx] != 0 or window_kind[row_idx] != 0:
                        excl_cheat_window += 1
                    if is_fb[row_idx] == 1 or bool(rec.get("is_capacity_overflow", False)):
                        excl_fallback_or_overflow += 1
                    if is_rej[row_idx] == 1:
                        excl_rejected += 1
                    if is_soft[row_idx] == 1:
                        excl_soft_timeout += 1
                    if is_auth_to[row_idx] == 1:
                        excl_auth_timeout += 1
                    if rec.get("decision_status") == "optional_skip":
                        excl_optional_skip += 1
                    if enc_valid[row_idx] == 0:
                        excl_invalid_encoding += 1
                    if auth_acc[row_idx] == 0:
                        excl_not_accepted += 1

            keep_mask = (bc_elig == 1) & (action_head == 0) & (window_kind == 0)
            kept = int(np.sum(keep_mask))
            if kept > 0:
                eligible_rows += kept
                for name, _ in INPUT_SPECS:
                    arr = shard.arrays[name].to_numpy()[keep_mask]
                    if not np.all(np.isfinite(arr)):
                        raise L1BcValidationError("NON_FINITE_INPUT", f"{shard.shard_id}/{name} has non-finite values.")
                    tensor_chunks[name].append(arr.astype(np.float32, copy=False))
                label_chunks.append(bc_label[keep_mask].astype(np.int64, copy=False))

        if eligible_rows > 0:
            packed = {name: np.ascontiguousarray(np.concatenate(tensor_chunks[name], axis=0)) for name, _ in INPUT_SPECS}
            packed["labels"] = np.ascontiguousarray(np.concatenate(label_chunks, axis=0))
        else:
            packed = {name: np.zeros((0, *shape), dtype=np.float32) for name, shape in INPUT_SPECS}
            packed["labels"] = np.zeros((0,), dtype=np.int64)

        split_data[split] = packed
        split_accounting[split] = {
            "groups": len(split_groups[split]),
            "episodes": len(split_episodes[split]),
            "base_seeds": len(split_base_seeds[split]),
            "total_samples": total_rows,
            "bc_eligible_ordinary_samples": eligible_rows,
            "excluded_total": excl_non_eligible,
            "excluded_breakdown": {
                "cheat_windows": excl_cheat_window,
                "fallback_or_overflow": excl_fallback_or_overflow,
                "rejected": excl_rejected,
                "soft_timeout": excl_soft_timeout,
                "authoritative_timeout": excl_auth_timeout,
                "optional_skip": excl_optional_skip,
                "invalid_encoding": excl_invalid_encoding,
                "not_authoritative_accepted": excl_not_accepted,
            },
        }

    # Independent explicit cross-split zero-leakage check
    for a, b in (("train", "val"), ("train", "test"), ("val", "test")):
        if split_groups[a] & split_groups[b]:
            raise L1BcValidationError("CROSS_SPLIT_GROUP_LEAK", f"Group overlap between {a} and {b}.")
        if split_episodes[a] & split_episodes[b]:
            raise L1BcValidationError("CROSS_SPLIT_EPISODE_LEAK", f"Episode overlap between {a} and {b}.")
        if split_base_seeds[a] & split_base_seeds[b]:
            raise L1BcValidationError("CROSS_SPLIT_SEED_LEAK", f"Base seed overlap between {a} and {b}.")

    if split_data["train"]["labels"].shape[0] <= 0:
        raise L1BcValidationError("EMPTY_TRAIN_SPLIT", "Train split has 0 bc_eligible ordinary samples.")

    holdout_total = split_data["val"]["labels"].shape[0] + split_data["test"]["labels"].shape[0]
    if holdout_total <= 0:
        raise L1BcValidationError("EMPTY_HOLDOUT_SPLIT", "Both val and test splits have 0 bc_eligible ordinary samples.")

    return ds, split_data, split_accounting, shard_sha256s


def build_fixed_probe(
    samples_json_path: Path,
    split_data: Dict[str, Dict[str, np.ndarray]],
) -> Tuple[Dict[str, np.ndarray], List[str], str]:
    """Builds a deterministic fixed input probe from ordinary frozen contract samples + holdout slice."""
    samples_doc = json.loads(samples_json_path.read_text(encoding="utf-8"))
    probe_lists: Dict[str, List[np.ndarray]] = {name: [] for name, _ in INPUT_SPECS}
    probe_ids: List[str] = []

    for sample in samples_doc["samples"]:
        exp_dec = sample["expected_decode_and_fallback"]
        if exp_dec.get("skip_model_inference", False):
            continue
        if exp_dec.get("head") != "ordinary":
            continue
        probe_ids.append(sample["sample_id"])
        for name, _ in INPUT_SPECS:
            probe_lists[name].append(decode_sample_tensor(sample["expected_tensors"][name]))

    holdout_split = "val" if split_data["val"]["labels"].shape[0] > 0 else "test"
    holdout_n = min(4, int(split_data[holdout_split]["labels"].shape[0]))
    for idx in range(holdout_n):
        probe_ids.append(f"{holdout_split}_row_{idx}")
        for name, _ in INPUT_SPECS:
            probe_lists[name].append(split_data[holdout_split][name][idx])

    probe = {name: np.ascontiguousarray(np.stack(probe_lists[name], axis=0)) for name, _ in INPUT_SPECS}
    hasher = hashlib.sha256()
    for name, _ in INPUT_SPECS:
        hasher.update(probe[name].tobytes(order="C"))
    return probe, probe_ids, hasher.hexdigest()


@torch.no_grad()
def run_probe_forward(model: MahjongPreflightSmallNet, probe: Dict[str, np.ndarray]) -> Dict[str, np.ndarray]:
    was_training = model.training
    model.eval()
    inputs = tuple(torch.from_numpy(probe[name].copy()) for name, _ in INPUT_SPECS)
    ord_logits, cheat_logits, value = model(*inputs)
    if was_training:
        model.train()
    return {
        "ordinary_logits": canonicalize_f32(ord_logits.cpu().numpy()),
        "cheat_logits": canonicalize_f32(cheat_logits.cpu().numpy()),
        "value": canonicalize_f32(value.cpu().numpy()),
    }


@torch.no_grad()
def evaluate_split(
    model: MahjongPreflightSmallNet,
    split_tensors: Dict[str, np.ndarray],
    batch_size: int = 128,
) -> Dict[str, Any]:
    n = int(split_tensors["labels"].shape[0])
    if n == 0:
        return {"sample_count": 0, "loss": None, "accuracy": None, "correct_count": 0}

    was_training = model.training
    model.eval()
    total_loss = 0.0
    total_correct = 0

    for start in range(0, n, batch_size):
        end = min(start + batch_size, n)
        inputs = tuple(torch.from_numpy(split_tensors[name][start:end].copy()) for name, _ in INPUT_SPECS)
        labels = torch.from_numpy(split_tensors["labels"][start:end].copy())
        masks = inputs[2]  # legal_action_mask

        ord_logits, _, _ = model(*inputs)
        if not torch.all(torch.isfinite(ord_logits)):
            raise L1BcValidationError("NON_FINITE_EVAL_LOGITS", "Evaluation produced non-finite ordinary_logits.")

        loss = F.cross_entropy(ord_logits, labels, reduction="sum")
        total_loss += float(loss.item())

        # Strict masked argmax (never pick masked slot)
        masked_for_argmax = torch.where(masks == 1.0, ord_logits, torch.tensor(-1e9, dtype=torch.float32))
        preds = masked_for_argmax.argmax(dim=-1)
        chosen_masks = masks.gather(1, preds.unsqueeze(1)).squeeze(1)
        if not torch.all(chosen_masks == 1.0):
            raise L1BcValidationError("MASKED_PREDICTION", "Evaluation argmax selected a masked slot.")
        total_correct += int((preds == labels).sum().item())

    if was_training:
        model.train()

    return {
        "sample_count": n,
        "loss": total_loss / float(n),
        "accuracy": total_correct / float(n),
        "correct_count": total_correct,
    }


def _clone_params(model: torch.nn.Module) -> List[torch.Tensor]:
    return [p.detach().clone() for p in model.parameters()]


def _param_l2_delta(params_a: Sequence[torch.Tensor], model_b: torch.nn.Module) -> float:
    sq = 0.0
    for pa, pb in zip(params_a, model_b.parameters()):
        diff = (pb.detach() - pa).float()
        sq += float(torch.sum(diff * diff).item())
    return math.sqrt(sq)


def _train_steps(
    model: MahjongPreflightSmallNet,
    optimizer: torch.optim.Optimizer,
    train_tensors: Dict[str, np.ndarray],
    *,
    num_steps: int,
    batch_size: int,
    start_step: int,
    start_epoch: int,
    start_cursor: int,
    start_samples_seen: int,
    batch_rng: np.random.Generator,
    order_perm: np.ndarray,
) -> Tuple[int, int, int, int, np.ndarray, List[Dict[str, Any]]]:
    n_train = int(train_tensors["labels"].shape[0])
    eff_bs = min(batch_size, n_train)
    model.train()

    global_step = start_step
    epoch = start_epoch
    cursor = start_cursor
    samples_seen = start_samples_seen
    step_logs: List[Dict[str, Any]] = []

    for _ in range(num_steps):
        if cursor >= n_train:
            epoch += 1
            cursor = 0
            order_perm = batch_rng.permutation(n_train)

        end = min(cursor + eff_bs, n_train)
        batch_idx = order_perm[cursor:end]
        if batch_idx.shape[0] < eff_bs and n_train >= eff_bs:
            # Wrap deterministically around shuffled epoch boundary to keep fixed batch size.
            need = eff_bs - batch_idx.shape[0]
            epoch += 1
            order_perm = batch_rng.permutation(n_train)
            extra = order_perm[:need]
            batch_idx = np.concatenate([batch_idx, extra], axis=0)
            cursor = need
        else:
            cursor = end

        inputs = tuple(torch.from_numpy(train_tensors[name][batch_idx].copy()) for name, _ in INPUT_SPECS)
        labels = torch.from_numpy(train_tensors["labels"][batch_idx].copy())

        optimizer.zero_grad(set_to_none=True)
        ord_logits, _, _ = model(*inputs)
        if not torch.all(torch.isfinite(ord_logits)):
            raise L1BcValidationError("NON_FINITE_TRAIN_LOGITS", f"Non-finite ordinary_logits at step {global_step + 1}.")

        loss = F.cross_entropy(ord_logits, labels)
        if not torch.isfinite(loss):
            raise L1BcValidationError("NON_FINITE_LOSS", f"Non-finite loss at step {global_step + 1}.")
        loss.backward()
        optimizer.step()

        with torch.no_grad():
            masks = inputs[2]
            masked_for_argmax = torch.where(masks == 1.0, ord_logits, torch.tensor(-1e9, dtype=torch.float32))
            preds = masked_for_argmax.argmax(dim=-1)
            batch_acc = float((preds == labels).float().mean().item())

        global_step += 1
        samples_seen += int(batch_idx.shape[0])
        step_logs.append(
            {
                "step": global_step,
                "epoch": epoch,
                "batch_size": int(batch_idx.shape[0]),
                "loss": float(loss.item()),
                "batch_accuracy": batch_acc,
            }
        )

    return global_step, epoch, cursor, samples_seen, order_perm, step_logs


def _contract_header(manifest: Dict[str, Any]) -> Dict[str, Any]:
    c = manifest["contract"]
    return {
        "schema_version": c["schema_version"],
        "layout_version": int(c["layout_version"]),
        "feature_version": int(c["feature_version"]),
        "capability_contract_version": int(c["capability_contract_version"]),
        "ruleset_version": c["ruleset_version"],
        "ruleset_version_number": int(c["ruleset_version_number"]),
    }


def _model_config_dict(model: MahjongPreflightSmallNet) -> Dict[str, Any]:
    return {
        "arch": "MahjongPreflightSmallNet",
        "channels": 64,
        "d_state": 128,
        "num_res_blocks": 2,
        "num_attn_blocks": 2,
        "attn_heads": 2,
        "masked_logit_value": MASKED_LOGIT_VALUE,
        "parameter_count": sum(int(p.numel()) for p in model.parameters()),
    }


def _build_checkpoint_payload(
    *,
    model_id: str,
    model: MahjongPreflightSmallNet,
    optimizer: torch.optim.Optimizer,
    lr: float,
    weight_decay: float,
    batch_size: int,
    seed: int,
    global_step: int,
    epoch: int,
    cursor: int,
    samples_seen: int,
    batch_rng: np.random.Generator,
    order_perm: np.ndarray,
    manifest_path: Path,
    manifest: Dict[str, Any],
    shard_sha256s: Dict[str, str],
    split_accounting: Dict[str, Any],
    metrics_at_save: Dict[str, Any],
    probe_ids: List[str],
    probe_input_sha256: str,
    probe_outputs: Dict[str, np.ndarray],
) -> Dict[str, Any]:
    return {
        "checkpoint_format_version": CHECKPOINT_FORMAT_VERSION,
        "model_id": model_id,
        "model_state_dict": model.state_dict(),
        "optimizer_state_dict": optimizer.state_dict(),
        "optimizer_config": {
            "type": "AdamW",
            "lr": lr,
            "weight_decay": weight_decay,
            "batch_size": batch_size,
        },
        "model_config": _model_config_dict(model),
        "progress": {
            "global_step": global_step,
            "epoch": epoch,
            "batch_cursor": cursor,
            "samples_seen": samples_seen,
            "order_perm": order_perm.tolist(),
        },
        "rng_state": {
            "seed": seed,
            "torch": torch.get_rng_state(),
            "numpy_legacy": np.random.get_state(),
            "batch_rng_bit_generator_state": batch_rng.bit_generator.state,
            "python": random.getstate(),
        },
        "contract": _contract_header(manifest),
        "dataset_identity": {
            "manifest_version": manifest["manifest_version"],
            "dataset_manifest_sha256": sha256_file(manifest_path),
            "shard_sha256s": shard_sha256s,
            "split_accounting": split_accounting,
        },
        "toolchain_versions": {
            "python": sys.version.split()[0],
            "torch": torch.__version__,
            "numpy": np.__version__,
        },
        "metrics_at_save": metrics_at_save,
        "fixed_probe": {
            "sample_ids": probe_ids,
            "input_sha256": probe_input_sha256,
            "outputs": probe_outputs,
        },
    }


def validate_checkpoint_for_dataset(
    ckpt: Any,
    *,
    manifest_path: Path,
    manifest: Dict[str, Any],
    shard_sha256s: Dict[str, str],
) -> None:
    if not isinstance(ckpt, dict):
        raise L1BcValidationError("CORRUPT_CHECKPOINT", "Checkpoint payload must be a dict.")
    if ckpt.get("checkpoint_format_version") != CHECKPOINT_FORMAT_VERSION:
        raise L1BcValidationError(
            "CHECKPOINT_FORMAT_MISMATCH",
            f"Expected {CHECKPOINT_FORMAT_VERSION}, got {ckpt.get('checkpoint_format_version')!r}",
        )

    required_keys = {
        "model_id",
        "model_state_dict",
        "optimizer_state_dict",
        "optimizer_config",
        "model_config",
        "progress",
        "rng_state",
        "contract",
        "dataset_identity",
        "fixed_probe",
    }
    missing = sorted(required_keys - set(ckpt.keys()))
    if missing:
        raise L1BcValidationError("CHECKPOINT_MISSING_FIELDS", f"Missing checkpoint fields: {missing}")

    expected_contract = {
        "schema_version": EXPECTED_SCHEMA_VERSION,
        "layout_version": EXPECTED_LAYOUT_VERSION,
        "feature_version": EXPECTED_FEATURE_VERSION,
        "capability_contract_version": EXPECTED_CAPABILITY_VERSION,
        "ruleset_version": EXPECTED_RULESET_VERSION,
        "ruleset_version_number": EXPECTED_RULESET_VERSION_NUMBER,
    }
    if ckpt["contract"] != expected_contract or ckpt["contract"] != _contract_header(manifest):
        raise L1BcValidationError(
            "CHECKPOINT_CONTRACT_MISMATCH",
            f"Checkpoint contract {ckpt['contract']!r} != dataset/expected contract {expected_contract!r}",
        )

    ds_id = ckpt["dataset_identity"]
    actual_manifest_sha = sha256_file(manifest_path)
    if ds_id.get("dataset_manifest_sha256") != actual_manifest_sha:
        raise L1BcValidationError(
            "CHECKPOINT_DATASET_MISMATCH",
            f"Checkpoint dataset_manifest_sha256={ds_id.get('dataset_manifest_sha256')} != {actual_manifest_sha}",
        )
    if ds_id.get("shard_sha256s") != shard_sha256s:
        raise L1BcValidationError(
            "CHECKPOINT_SHARD_MISMATCH",
            "Checkpoint shard_sha256s disagree with loaded dataset shards.",
        )


def run_fresh_train(args: argparse.Namespace) -> int:
    out_dir = _ensure_exclusive_empty_dir(args.output_dir)
    dataset_dir = args.dataset_dir.resolve()
    manifest_path = dataset_dir / "dataset_manifest.json"
    samples_path = args.samples_path.resolve()

    ds, split_data, split_accounting, shard_sha256s = load_and_filter_l1_bc_splits(dataset_dir)
    probe, probe_ids, probe_input_sha = build_fixed_probe(samples_path, split_data)

    set_deterministic_cpu(args.seed, args.num_threads)
    batch_rng = np.random.default_rng(args.seed)
    n_train = int(split_data["train"]["labels"].shape[0])
    order_perm = batch_rng.permutation(n_train)

    model = MahjongPreflightSmallNet()
    non_man_diff = verify_suit_isolation(model)
    init_params = _clone_params(model)

    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=args.weight_decay)

    init_eval = {
        "train": evaluate_split(model, split_data["train"]),
        "val": evaluate_split(model, split_data["val"]),
        "test": evaluate_split(model, split_data["test"]),
    }

    global_step, epoch, cursor, samples_seen, order_perm, step_logs = _train_steps(
        model,
        optimizer,
        split_data["train"],
        num_steps=args.max_steps,
        batch_size=args.batch_size,
        start_step=0,
        start_epoch=0,
        start_cursor=0,
        start_samples_seen=0,
        batch_rng=batch_rng,
        order_perm=order_perm,
    )

    param_delta = _param_l2_delta(init_params, model)
    if param_delta <= 0.0:
        raise L1BcValidationError("NO_PARAMETER_UPDATE", "Training finished with zero parameter update!")

    final_eval = {
        "train": evaluate_split(model, split_data["train"]),
        "val": evaluate_split(model, split_data["val"]),
        "test": evaluate_split(model, split_data["test"]),
    }
    probe_outputs = run_probe_forward(model, probe)

    ckpt_name = f"checkpoint_step_{global_step:06d}.pt"
    ckpt_path = out_dir / ckpt_name
    ckpt_payload = _build_checkpoint_payload(
        model_id=args.model_id,
        model=model,
        optimizer=optimizer,
        lr=args.lr,
        weight_decay=args.weight_decay,
        batch_size=args.batch_size,
        seed=args.seed,
        global_step=global_step,
        epoch=epoch,
        cursor=cursor,
        samples_seen=samples_seen,
        batch_rng=batch_rng,
        order_perm=order_perm,
        manifest_path=manifest_path,
        manifest=ds.manifest,
        shard_sha256s=shard_sha256s,
        split_accounting=split_accounting,
        metrics_at_save={"initial_eval": init_eval, "final_eval": final_eval},
        probe_ids=probe_ids,
        probe_input_sha256=probe_input_sha,
        probe_outputs=probe_outputs,
    )
    _atomic_save_torch(ckpt_path, ckpt_payload)
    ckpt_sha = sha256_file(ckpt_path)

    summary = {
        "mode": "fresh_train",
        "status": "PASS",
        "model_id": args.model_id,
        "seed": args.seed,
        "num_threads": args.num_threads,
        "suit_isolation_non_man_diff": non_man_diff,
        "dataset_dir": str(dataset_dir),
        "dataset_manifest_sha256": sha256_file(manifest_path),
        "split_accounting": split_accounting,
        "hyperparams": {
            "max_steps": args.max_steps,
            "batch_size": args.batch_size,
            "lr": args.lr,
            "weight_decay": args.weight_decay,
        },
        "progress": {
            "global_step": global_step,
            "epoch": epoch,
            "samples_seen": samples_seen,
        },
        "param_l2_delta_from_init": param_delta,
        "initial_eval": init_eval,
        "final_eval": final_eval,
        "step_logs": step_logs,
        "fixed_probe": {
            "sample_ids": probe_ids,
            "input_sha256": probe_input_sha,
            "output_sha256": {
                k: sha256_bytes(v.tobytes(order="C")) for k, v in probe_outputs.items()
            },
        },
        "checkpoint": {
            "file": ckpt_name,
            "path": str(ckpt_path),
            "sha256": ckpt_sha,
            "size_bytes": ckpt_path.stat().st_size,
        },
    }
    summary_path = out_dir / "train_summary.json"
    summary_bytes = _atomic_write_json(summary_path, summary)
    sha_lines = [
        f"{ckpt_sha}  {ckpt_name}",
        f"{sha256_bytes(summary_bytes)}  train_summary.json",
    ]
    _atomic_write_bytes(out_dir / "sha256.txt", ("\n".join(sha_lines) + "\n").encode("utf-8"))

    print(
        f"L1_BC_TRAIN_PASS step={global_step} param_delta={param_delta:.6f} "
        f"train_loss={init_eval['train']['loss']:.4f}->{final_eval['train']['loss']:.4f} "
        f"val_acc={init_eval['val']['accuracy'] if init_eval['val']['accuracy'] is not None else -1:.4f}->"
        f"{final_eval['val']['accuracy'] if final_eval['val']['accuracy'] is not None else -1:.4f} "
        f"ckpt={ckpt_path} sha256={ckpt_sha}"
    )
    return 0


def run_resume_train(args: argparse.Namespace) -> int:
    if args.additional_steps < 1:
        raise L1BcValidationError("INVALID_ADDITIONAL_STEPS", "--additional-steps must be >= 1.")

    _check_exclusive_empty_dir(args.output_dir)
    ckpt_in_path = args.resume.resolve()
    if not ckpt_in_path.is_file():
        raise L1BcValidationError("CHECKPOINT_MISSING", f"Checkpoint not found: {ckpt_in_path}")
    ckpt_in_sha = sha256_file(ckpt_in_path)

    dataset_dir = args.dataset_dir.resolve()
    manifest_path = dataset_dir / "dataset_manifest.json"
    samples_path = args.samples_path.resolve()

    ds, split_data, split_accounting, shard_sha256s = load_and_filter_l1_bc_splits(dataset_dir)
    ckpt = torch.load(ckpt_in_path, map_location="cpu", weights_only=False)
    validate_checkpoint_for_dataset(
        ckpt,
        manifest_path=manifest_path,
        manifest=ds.manifest,
        shard_sha256s=shard_sha256s,
    )

    model = MahjongPreflightSmallNet()
    expected_cfg = _model_config_dict(model)
    if ckpt["model_config"] != expected_cfg:
        raise L1BcValidationError(
            "CHECKPOINT_MODEL_CONFIG_MISMATCH",
            f"Checkpoint model_config={ckpt['model_config']!r} != {expected_cfg!r}",
        )

    set_deterministic_cpu(int(ckpt["rng_state"]["seed"]), args.num_threads)
    model.load_state_dict(ckpt["model_state_dict"], strict=True)
    non_man_diff = verify_suit_isolation(model)

    opt_cfg = ckpt["optimizer_config"]
    optimizer = torch.optim.AdamW(
        model.parameters(),
        lr=float(opt_cfg["lr"]),
        weight_decay=float(opt_cfg["weight_decay"]),
    )
    optimizer.load_state_dict(ckpt["optimizer_state_dict"])

    # Restore exact RNG states
    rng_state = ckpt["rng_state"]
    torch.set_rng_state(rng_state["torch"])
    np.random.set_state(rng_state["numpy_legacy"])
    random.setstate(rng_state["python"])
    batch_rng = np.random.default_rng(int(rng_state["seed"]))
    batch_rng.bit_generator.state = rng_state["batch_rng_bit_generator_state"]

    # Verify exact fixed-probe output match immediately upon resume (before any update)
    probe, probe_ids, probe_input_sha = build_fixed_probe(samples_path, split_data)
    saved_probe = ckpt["fixed_probe"]
    if not isinstance(saved_probe, dict) or saved_probe.get("input_sha256") != probe_input_sha or saved_probe.get("sample_ids") != probe_ids:
        raise L1BcValidationError("PROBE_INPUT_MISMATCH", "Fixed probe inputs changed between save and resume.")

    pre_resume_probe_outputs = run_probe_forward(model, probe)
    probe_restore_max_diff = _compare_probe_outputs_strict(
        pre_resume_probe_outputs,
        saved_probe.get("outputs"),
    )
    if probe_restore_max_diff != 0.0:
        raise L1BcValidationError(
            "RESUME_STATE_DRIFT",
            f"Loaded checkpoint outputs drifted on fixed probe before resume step: max_diff={probe_restore_max_diff}",
        )

    out_dir = _ensure_exclusive_empty_dir(args.output_dir)

    pre_resume_params = _clone_params(model)
    pre_resume_eval = {
        "train": evaluate_split(model, split_data["train"]),
        "val": evaluate_split(model, split_data["val"]),
        "test": evaluate_split(model, split_data["test"]),
    }

    prog = ckpt["progress"]
    order_perm = np.array(prog["order_perm"], dtype=np.int64)
    global_step, epoch, cursor, samples_seen, order_perm, step_logs = _train_steps(
        model,
        optimizer,
        split_data["train"],
        num_steps=args.additional_steps,
        batch_size=int(opt_cfg["batch_size"]),
        start_step=int(prog["global_step"]),
        start_epoch=int(prog["epoch"]),
        start_cursor=int(prog["batch_cursor"]),
        start_samples_seen=int(prog["samples_seen"]),
        batch_rng=batch_rng,
        order_perm=order_perm,
    )

    post_resume_param_delta = _param_l2_delta(pre_resume_params, model)
    if post_resume_param_delta <= 0.0:
        raise L1BcValidationError("NO_POST_RESUME_UPDATE", "Resumed training made zero parameter updates!")

    post_resume_probe_outputs = run_probe_forward(model, probe)
    probe_update_max_diff = _compare_probe_outputs_strict(
        post_resume_probe_outputs,
        pre_resume_probe_outputs,
    )
    if probe_update_max_diff <= 0.0:
        raise L1BcValidationError("NO_POST_RESUME_OUTPUT_CHANGE", "Fixed probe outputs did not change after resume steps!")

    post_resume_eval = {
        "train": evaluate_split(model, split_data["train"]),
        "val": evaluate_split(model, split_data["val"]),
        "test": evaluate_split(model, split_data["test"]),
    }

    ckpt_out_name = f"checkpoint_step_{global_step:06d}.pt"
    ckpt_out_path = out_dir / ckpt_out_name
    ckpt_out_payload = _build_checkpoint_payload(
        model_id=str(ckpt["model_id"]),
        model=model,
        optimizer=optimizer,
        lr=float(opt_cfg["lr"]),
        weight_decay=float(opt_cfg["weight_decay"]),
        batch_size=int(opt_cfg["batch_size"]),
        seed=int(rng_state["seed"]),
        global_step=global_step,
        epoch=epoch,
        cursor=cursor,
        samples_seen=samples_seen,
        batch_rng=batch_rng,
        order_perm=order_perm,
        manifest_path=manifest_path,
        manifest=ds.manifest,
        shard_sha256s=shard_sha256s,
        split_accounting=split_accounting,
        metrics_at_save={"pre_resume_eval": pre_resume_eval, "post_resume_eval": post_resume_eval},
        probe_ids=probe_ids,
        probe_input_sha256=probe_input_sha,
        probe_outputs=post_resume_probe_outputs,
    )
    _atomic_save_torch(ckpt_out_path, ckpt_out_payload)
    ckpt_out_sha = sha256_file(ckpt_out_path)

    summary = {
        "mode": "resume_train",
        "status": "PASS",
        "model_id": ckpt["model_id"],
        "suit_isolation_non_man_diff": non_man_diff,
        "resumed_from": {
            "path": str(ckpt_in_path),
            "sha256": ckpt_in_sha,
            "step": int(prog["global_step"]),
        },
        "additional_steps": args.additional_steps,
        "final_step": global_step,
        "dataset_dir": str(dataset_dir),
        "dataset_manifest_sha256": sha256_file(manifest_path),
        "split_accounting": split_accounting,
        "probe_restore_max_abs_diff": probe_restore_max_diff,
        "post_resume_param_l2_delta": post_resume_param_delta,
        "post_resume_probe_max_abs_diff": probe_update_max_diff,
        "pre_resume_eval": pre_resume_eval,
        "post_resume_eval": post_resume_eval,
        "step_logs": step_logs,
        "fixed_probe": {
            "sample_ids": probe_ids,
            "input_sha256": probe_input_sha,
            "pre_resume_output_sha256": {
                k: sha256_bytes(v.tobytes(order="C")) for k, v in pre_resume_probe_outputs.items()
            },
            "post_resume_output_sha256": {
                k: sha256_bytes(v.tobytes(order="C")) for k, v in post_resume_probe_outputs.items()
            },
        },
        "checkpoint": {
            "file": ckpt_out_name,
            "path": str(ckpt_out_path),
            "sha256": ckpt_out_sha,
            "size_bytes": ckpt_out_path.stat().st_size,
        },
    }
    summary_path = out_dir / "resume_summary.json"
    summary_bytes = _atomic_write_json(summary_path, summary)
    sha_lines = [
        f"{ckpt_out_sha}  {ckpt_out_name}",
        f"{sha256_bytes(summary_bytes)}  resume_summary.json",
    ]
    _atomic_write_bytes(out_dir / "sha256.txt", ("\n".join(sha_lines) + "\n").encode("utf-8"))

    print(
        f"L1_BC_RESUME_PASS from_step={prog['global_step']} to_step={global_step} "
        f"restore_diff={probe_restore_max_diff:.1e} param_delta={post_resume_param_delta:.6f} "
        f"val_loss={pre_resume_eval['val']['loss']:.4f}->{post_resume_eval['val']['loss']:.4f} "
        f"ckpt={ckpt_out_path} sha256={ckpt_out_sha}"
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="CPU L1 no-cheat Behavior Cloning trainer and checkpoint resume tool.")
    parser.add_argument("--dataset-dir", type=Path, required=True)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--samples-path", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--model-id", type=str, default=DEFAULT_MODEL_ID)
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED)
    parser.add_argument("--max-steps", type=int, default=24)
    parser.add_argument("--additional-steps", type=int, default=8)
    parser.add_argument("--batch-size", type=int, default=64)
    parser.add_argument("--lr", type=float, default=1e-3)
    parser.add_argument("--weight-decay", type=float, default=1e-4)
    parser.add_argument("--num-threads", type=int, default=1)
    parser.add_argument("--resume", type=Path, default=None)
    args = parser.parse_args()

    try:
        if args.resume is not None:
            return run_resume_train(args)
        return run_fresh_train(args)
    except (DatasetValidationError, L1BcValidationError) as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
