"""Export a trained L1 BC checkpoint to FP32 ONNX + model_manifest.v1.json + reference_outputs.v1.json.

Reuses M2-01 frozen samples (tests/ai-tensor-contract-v1/samples.v1.json) and M2-05
model topology/export contract (tools/ai-training/export_preflight_onnx.py) without
modifying frozen rule expectations or M2-05 preflight artifacts.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import sys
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
from train_l1_bc import CHECKPOINT_FORMAT_VERSION, L1BcValidationError, _model_config_dict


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


def _atomic_write_bytes(path: Path, payload: bytes) -> None:
    tmp_path = path.with_name(f".{path.name}.tmp-{os.getpid()}")
    tmp_path.write_bytes(payload)
    os.replace(tmp_path, path)


def _validate_checkpoint_for_export(
    ckpt: Any,
    *,
    expected_model_id: str | None,
    expected_checkpoint_sha256: str | None,
    actual_checkpoint_sha256: str,
) -> None:
    if expected_checkpoint_sha256 and actual_checkpoint_sha256.lower() != expected_checkpoint_sha256.lower():
        raise L1BcValidationError(
            "CHECKPOINT_SHA256_MISMATCH",
            f"Expected checkpoint SHA-256 {expected_checkpoint_sha256}, got {actual_checkpoint_sha256}",
        )
    if not isinstance(ckpt, dict):
        raise L1BcValidationError("CORRUPT_CHECKPOINT", "Checkpoint payload must be a dict.")
    if ckpt.get("checkpoint_format_version") != CHECKPOINT_FORMAT_VERSION:
        raise L1BcValidationError(
            "CHECKPOINT_FORMAT_MISMATCH",
            f"Expected {CHECKPOINT_FORMAT_VERSION}, got {ckpt.get('checkpoint_format_version')!r}",
        )
    required = {
        "model_id",
        "model_state_dict",
        "model_config",
        "progress",
        "rng_state",
        "contract",
        "dataset_identity",
    }
    missing = sorted(required - set(ckpt.keys()))
    if missing:
        raise L1BcValidationError("CHECKPOINT_MISSING_FIELDS", f"Missing checkpoint fields: {missing}")

    if expected_model_id and ckpt.get("model_id") != expected_model_id:
        raise L1BcValidationError(
            "MODEL_ID_MISMATCH",
            f"Checkpoint model_id={ckpt.get('model_id')!r} != expected {expected_model_id!r}",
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
        raise L1BcValidationError(
            "CHECKPOINT_CONTRACT_MISMATCH",
            f"Checkpoint contract={ckpt['contract']!r} != expected={expected_contract!r}",
        )


DEFAULT_EXPORT_PURPOSE = "l1_no_cheat_bc_short_train_cpu"
FORMAL_EXPORT_PURPOSE = "l1_no_cheat_bc_formal_cpu"
ALLOWED_EXPORT_PURPOSES = frozenset({DEFAULT_EXPORT_PURPOSE, FORMAL_EXPORT_PURPOSE})
FORMAL_MIN_BC_SAMPLES = 1_000_000
DEFAULT_SHORT_DISCLAIMER = (
    "Short CPU L1 no-cheat BC trained checkpoint export for pipeline/parity verification; "
    "not formal full-scale training or playing-strength/G2 acceptance."
)
DEFAULT_FORMAL_DISCLAIMER = (
    "Formal CPU L1 no-cheat BC trained checkpoint export (>=1M Basic teacher samples; "
    "held-out evaluation and .NET ORT alignment only; PPO, 1000-round playing strength, "
    "Unity Player, Android, and G2 acceptance are separate and NOT_RUN)."
)


def _is_non_neg_int(val: Any) -> bool:
    return type(val) is int and val >= 0


def _validate_formal_export_eligibility(ckpt: Dict[str, Any]) -> int:
    ds_id = ckpt.get("dataset_identity")
    if not isinstance(ds_id, dict):
        raise L1BcValidationError("FORMAL_EXPORT_DATASET_INELIGIBLE", "Checkpoint dataset_identity must be a dict.")

    ds_manifest_sha = ds_id.get("dataset_manifest_sha256")
    if not isinstance(ds_manifest_sha, str) or len(ds_manifest_sha) != 64:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            "Checkpoint dataset_identity.dataset_manifest_sha256 must be a 64-char hex string.",
        )
    try:
        int(ds_manifest_sha, 16)
    except ValueError as exc:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            f"Invalid dataset_manifest_sha256 hex: {ds_manifest_sha!r}",
        ) from exc

    shard_shas = ds_id.get("shard_sha256s")
    if not isinstance(shard_shas, dict) or len(shard_shas) < 1:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            "Checkpoint dataset_identity.shard_sha256s must be a non-empty dict.",
        )

    split_acc = ds_id.get("split_accounting")
    if not isinstance(split_acc, dict) or set(split_acc.keys()) != {"train", "val", "test"}:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            f"Checkpoint dataset_identity.split_accounting must have exact splits {{'train','val','test'}}, got {sorted(split_acc.keys()) if isinstance(split_acc, dict) else type(split_acc).__name__}.",
        )

    total_bc_eligible = 0
    for split_name in ("train", "val", "test"):
        entry = split_acc[split_name]
        if not isinstance(entry, dict):
            raise L1BcValidationError(
                "FORMAL_EXPORT_DATASET_INELIGIBLE",
                f"split_accounting[{split_name!r}] must be a dict.",
            )
        for field in ("groups", "episodes", "total_samples", "bc_eligible_ordinary_samples", "excluded_total"):
            if not _is_non_neg_int(entry.get(field)):
                raise L1BcValidationError(
                    "FORMAL_EXPORT_DATASET_INELIGIBLE",
                    f"split_accounting[{split_name!r}].{field} must be a non-negative int, got {entry.get(field)!r}.",
                )
        s_total = entry["total_samples"]
        s_bc = entry["bc_eligible_ordinary_samples"]
        s_excl = entry["excluded_total"]
        if s_bc > s_total or (s_total - s_bc) != s_excl:
            raise L1BcValidationError(
                "FORMAL_EXPORT_DATASET_INELIGIBLE",
                f"split_accounting[{split_name!r}] inconsistent counts: total={s_total}, bc_eligible={s_bc}, excluded={s_excl}.",
            )
        if s_bc <= 0 or entry["episodes"] <= 0 or entry["groups"] <= 0:
            raise L1BcValidationError(
                "FORMAL_EXPORT_DATASET_INELIGIBLE",
                f"split_accounting[{split_name!r}] must be non-empty for formal export (groups={entry['groups']}, episodes={entry['episodes']}, bc_eligible={s_bc}).",
            )
        total_bc_eligible += s_bc

    if total_bc_eligible < FORMAL_MIN_BC_SAMPLES:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            f"Formal export requires at least {FORMAL_MIN_BC_SAMPLES} verified bc_eligible_ordinary_samples "
            f"across train/val/test, but checkpoint dataset_identity records only {total_bc_eligible} "
            f"(train={split_acc['train']['bc_eligible_ordinary_samples']}, "
            f"val={split_acc['val']['bc_eligible_ordinary_samples']}, "
            f"test={split_acc['test']['bc_eligible_ordinary_samples']}).",
        )

    prog = ckpt.get("progress")
    if not isinstance(prog, dict) or not _is_non_neg_int(prog.get("global_step")) or prog["global_step"] < 1:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            f"Checkpoint progress.global_step must be >= 1 for formal export, got {prog.get('global_step') if isinstance(prog, dict) else None!r}.",
        )
    if not _is_non_neg_int(prog.get("samples_seen")) or prog["samples_seen"] < 1:
        raise L1BcValidationError(
            "FORMAL_EXPORT_DATASET_INELIGIBLE",
            f"Checkpoint progress.samples_seen must be >= 1 for formal export, got {prog.get('samples_seen')!r}.",
        )

    return total_bc_eligible


def export_checkpoint_to_onnx(
    *,
    checkpoint_path: Path,
    output_dir: Path,
    samples_path: Path,
    manifest_path: Path,
    onnx_filename: str = "mahjong_l1_bc_v1.onnx",
    expected_model_id: str | None = None,
    expected_checkpoint_sha256: str | None = None,
    opset: int = DEFAULT_OPSET,
    purpose: str = DEFAULT_EXPORT_PURPOSE,
    disclaimer: str | None = None,
) -> Dict[str, Any]:
    ckpt_path = checkpoint_path.resolve()
    if not ckpt_path.is_file():
        raise L1BcValidationError("CHECKPOINT_MISSING", f"Checkpoint file not found: {ckpt_path}")
    actual_ckpt_sha = sha256_file(ckpt_path)

    ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
    _validate_checkpoint_for_export(
        ckpt,
        expected_model_id=expected_model_id,
        expected_checkpoint_sha256=expected_checkpoint_sha256,
        actual_checkpoint_sha256=actual_ckpt_sha,
    )

    if Path(onnx_filename).name != onnx_filename or not onnx_filename.endswith(".onnx"):
        raise L1BcValidationError("INVALID_ONNX_FILENAME", f"Unsafe or invalid onnx filename: {onnx_filename!r}")
    resolved_purpose = purpose.strip()
    if resolved_purpose not in ALLOWED_EXPORT_PURPOSES:
        raise L1BcValidationError(
            "INVALID_EXPORT_PURPOSE",
            f"Unsupported export purpose {resolved_purpose!r}; allowed={sorted(ALLOWED_EXPORT_PURPOSES)}.",
        )
    if resolved_purpose == FORMAL_EXPORT_PURPOSE:
        _validate_formal_export_eligibility(ckpt)
    if disclaimer is not None:
        resolved_disclaimer = disclaimer.strip()
        if not resolved_disclaimer:
            raise L1BcValidationError("INVALID_EXPORT_DISCLAIMER", "Export manifest disclaimer must be non-empty when specified.")
    elif resolved_purpose == DEFAULT_EXPORT_PURPOSE:
        resolved_disclaimer = DEFAULT_SHORT_DISCLAIMER
    else:
        resolved_disclaimer = DEFAULT_FORMAL_DISCLAIMER

    _check_exclusive_empty_dir(output_dir)

    contract_manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    samples_doc = json.loads(samples_path.read_text(encoding="utf-8"))

    model = MahjongPreflightSmallNet()
    expected_cfg = _model_config_dict(model)
    if ckpt["model_config"] != expected_cfg:
        raise L1BcValidationError(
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
        raise L1BcValidationError("NON_DETERMINISTIC_ONNX_EXPORT", "Two ONNX exports from same checkpoint differed!")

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

        tensors = {
            name: decode_sample_tensor(sample["expected_tensors"][name])
            for name, _ in INPUT_SPECS
        }
        input_sha256 = {
            name: sha256_bytes(tensors[name].tobytes(order="C"))
            for name, _ in INPUT_SPECS
        }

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
                raise L1BcValidationError("NON_FINITE_OUTPUT", f"Non-finite output on {sid}/{out_name}")
            diff = float(np.max(np.abs(pt_outs[out_name] - ort_outs[out_name])))
            max_diff_per_output[out_name] = diff
            global_max_diff = max(global_max_diff, diff)
            if diff > ABS_TOLERANCE:
                raise L1BcValidationError(
                    "PYTORCH_ORT_DIFF_EXCEEDED",
                    f"PyTorch vs ORT diff exceeded tolerance on {sid}/{out_name}: {diff}",
                )

        ord_mask = tensors["legal_action_mask"]
        cheat_mask = tensors["cheat_option_mask"]

        # Check masked slots strictly equal MASKED_LOGIT_VALUE on BOTH PyTorch and ORT
        for backend_name, out_map in (("pytorch", pt_outs), ("ort", ort_outs)):
            for m_val, out_arr, m_name in (
                (ord_mask, out_map["ordinary_logits"], "ordinary"),
                (cheat_mask, out_map["cheat_logits"], "cheat"),
            ):
                masked_positions = m_val == 0.0
                if np.any(masked_positions):
                    masked_max_err = float(np.max(np.abs(out_arr[masked_positions] - MASKED_LOGIT_VALUE)))
                    if masked_max_err > 0.0:
                        raise L1BcValidationError(
                            "MASKED_LOGIT_DRIFT",
                            f"Masked logit drift on {sid}/{backend_name}/{m_name}: {masked_max_err}",
                        )

        # Decode BOTH heads for BOTH PyTorch and Python ORT, then enforce exact slot/reason & candidate parity
        pt_ord_idx, pt_ord_reason = decode_masked_argmax(pt_outs["ordinary_logits"], ord_mask)
        pt_cheat_idx, pt_cheat_reason = decode_masked_argmax(pt_outs["cheat_logits"], cheat_mask)
        ort_ord_idx, ort_ord_reason = decode_masked_argmax(ort_outs["ordinary_logits"], ord_mask)
        ort_cheat_idx, ort_cheat_reason = decode_masked_argmax(ort_outs["cheat_logits"], cheat_mask)

        if (pt_ord_idx, pt_ord_reason) != (ort_ord_idx, ort_ord_reason):
            raise L1BcValidationError(
                "PYTORCH_ORT_SLOT_MISMATCH",
                f"Candidate slot mismatch on sample={sid} head=ordinary: "
                f"expected_pytorch_slot={pt_ord_idx} ({pt_ord_reason}) != actual_ort_slot={ort_ord_idx} ({ort_ord_reason})",
            )
        if (pt_cheat_idx, pt_cheat_reason) != (ort_cheat_idx, ort_cheat_reason):
            raise L1BcValidationError(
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
                    raise L1BcValidationError(
                        "HEAD_SELECTION_ERROR",
                        f"Unexpected PyTorch head selection for ordinary sample {sid}: ord={pt_ord_idx}, cheat={pt_cheat_idx}/{pt_cheat_reason}",
                    )
                legal_actions = sample["visible_input"]["LegalActions"]
                selected_original_action = legal_actions[pt_ord_idx]
                if legal_actions[ort_ord_idx] != selected_original_action:
                    raise L1BcValidationError(
                        "PYTORCH_ORT_CANDIDATE_MISMATCH",
                        f"Ordinary candidate identity mismatch on {sid}: pytorch={selected_original_action} vs ort={legal_actions[ort_ord_idx]}",
                    )
            elif head == "cheat":
                if pt_cheat_idx is None or pt_ord_idx is not None or pt_ord_reason != "NO_VALID_MASK_SLOT":
                    raise L1BcValidationError(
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
                        raise L1BcValidationError(
                            "PYTORCH_ORT_CANDIDATE_MISMATCH",
                            f"Cheat candidate identity mismatch on {sid}: pytorch={selected_original_option_id} vs ort={ort_opt_id}",
                        )
        else:
            if pt_ord_idx is not None or pt_cheat_idx is not None or ort_ord_idx is not None or ort_cheat_idx is not None:
                raise L1BcValidationError(
                    "SKIP_INF_ACTIVE_SLOTS",
                    f"Skip-inference sample {sid} unexpectedly had valid mask slots!",
                )

        if sid in ("S09A_hidden_state_invariance_world_a", "S09B_hidden_state_invariance_world_b"):
            pt_s9_hashes[sid] = {
                name: sha256_bytes(pt_outs[name].tobytes(order="C"))
                for name, _ in OUTPUT_SPECS
            }
            ort_s9_hashes[sid] = {
                name: sha256_bytes(ort_outs[name].tobytes(order="C"))
                for name, _ in OUTPUT_SPECS
            }

        # Reference outputs & candidate slots come from checkpoint PyTorch model + frozen masks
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
            raise L1BcValidationError("PAIR01_INVARIANCE_FAILED", f"PAIR-01 PyTorch output invariance mismatch on {out_name}")
        if ort_s9_hashes["S09A_hidden_state_invariance_world_a"][out_name] != ort_s9_hashes["S09B_hidden_state_invariance_world_b"][out_name]:
            raise L1BcValidationError("PAIR01_INVARIANCE_FAILED", f"PAIR-01 ORT output invariance mismatch on {out_name}")

    out_dir = _ensure_exclusive_empty_dir(output_dir)
    onnx_path = out_dir / onnx_filename
    _atomic_write_bytes(onnx_path, onnx_bytes_a)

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
    _atomic_write_bytes(out_dir / ref_filename, ref_bytes)
    ref_sha = sha256_bytes(ref_bytes)

    prog = ckpt["progress"]
    ds_id = ckpt["dataset_identity"]
    manifest_doc = {
        "schema_version": "ai-model-manifest-v1",
        "model_id": model_id,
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
            "global_step": int(prog["global_step"]),
            "epoch": int(prog["epoch"]),
            "samples_seen": int(prog["samples_seen"]),
            "seed": int(ckpt["rng_state"]["seed"]),
            "dataset_manifest_sha256": ds_id["dataset_manifest_sha256"],
            "shard_sha256s": ds_id["shard_sha256s"],
        },
        "reproducibility": {
            "seed": int(ckpt["rng_state"]["seed"]),
            "deterministic_double_export_verified": True,
            "exporter_script": "tools/ai-training/export_l1_bc_onnx.py",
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
    _atomic_write_bytes(out_dir / manifest_out_name, manifest_bytes)
    manifest_sha = sha256_bytes(manifest_bytes)

    sha_lines = [
        f"{onnx_sha}  {onnx_filename}",
        f"{ref_sha}  {ref_filename}",
        f"{manifest_sha}  {manifest_out_name}",
    ]
    _atomic_write_bytes(out_dir / "sha256.txt", ("\n".join(sha_lines) + "\n").encode("utf-8"))

    print(
        f"L1_BC_ONNX_EXPORT_PASS model_id={model_id} onnx={onnx_path} "
        f"onnx_sha256={onnx_sha} ckpt_sha256={actual_ckpt_sha} "
        f"max_pt_ort_diff={global_max_diff:.3e}"
    )
    return {
        "model_id": model_id,
        "onnx_path": str(onnx_path),
        "onnx_sha256": onnx_sha,
        "manifest_sha256": manifest_sha,
        "reference_sha256": ref_sha,
        "checkpoint_sha256": actual_ckpt_sha,
        "global_max_abs_diff_pytorch_vs_ort": global_max_diff,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Export trained L1 BC checkpoint to ONNX + manifest + reference outputs.")
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--samples-path", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--manifest-path", type=Path, default=Path("tests/ai-tensor-contract-v1/manifest.v1.json"))
    parser.add_argument("--onnx-filename", type=str, default="mahjong_l1_bc_v1.onnx")
    parser.add_argument("--expected-model-id", type=str, default=None)
    parser.add_argument("--expected-checkpoint-sha256", type=str, default=None)
    parser.add_argument("--opset", type=int, default=DEFAULT_OPSET)
    parser.add_argument("--purpose", type=str, default=DEFAULT_EXPORT_PURPOSE)
    parser.add_argument("--disclaimer", type=str, default=None)
    args = parser.parse_args()

    try:
        export_checkpoint_to_onnx(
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
    except L1BcValidationError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
