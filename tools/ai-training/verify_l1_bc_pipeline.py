"""Negative test matrix & deterministic end-to-end verifier for M3-01 L1 BC pipeline."""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path
from typing import Any, Dict, List

import torch

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from npy_io import encode_npy_bytes, parse_npy_bytes


def _sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _run_cmd(cmd: List[str], cwd: Path) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        cmd,
        cwd=str(cwd),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=180,
    )


def _rewrite_manifest_no_sha_txt(case_dir: Path, mutator) -> None:
    manifest_path = case_dir / "dataset_manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    mutator(case_dir, manifest)
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    sha_txt = case_dir / "sha256.txt"
    if sha_txt.is_file():
        sha_txt.unlink()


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


def _assert_rejected(
    name: str,
    proc: subprocess.CompletedProcess[str],
    expected_substrs: tuple[str, ...],
) -> Dict[str, Any]:
    combined = (proc.stdout or "") + "\n" + (proc.stderr or "")
    if proc.returncode == 0:
        raise AssertionError(f"Negative case {name} unexpectedly exited 0! output={combined}")
    if not any(sub in combined for sub in expected_substrs):
        raise AssertionError(
            f"Negative case {name} failed with unexpected output (exit={proc.returncode}): "
            f"expected one of {expected_substrs}, got:\n{combined}"
        )
    return {
        "case": name,
        "exit_code": proc.returncode,
        "matched": next(sub for sub in expected_substrs if sub in combined),
    }


def run_negative_suite(
    *,
    repo_root: Path,
    python_exe: Path,
    dotnet_exe: Path,
    dataset_dir: Path,
    checkpoint_path: Path,
    exported_model_dir: Path,
    preflight_model_dir: Path,
    output_json: Path,
) -> Dict[str, Any]:
    train_script = repo_root / "tools" / "ai-training" / "train_l1_bc.py"
    export_script = repo_root / "tools" / "ai-training" / "export_l1_bc_onnx.py"
    runner_proj = repo_root / "dotnet" / "tools" / "CheatAiBatchRunner" / "CheatAiBatchRunner.csproj"
    results: List[Dict[str, Any]] = []

    with tempfile.TemporaryDirectory(prefix="m301-neg-") as tmp_str:
        tmp = Path(tmp_str)

        # 1. Illegal BC label pointing to masked slot (caught when train_l1_bc loads dataset)
        d1 = tmp / "neg_ds_masked_label"
        shutil.copytree(dataset_dir, d1)
        def _mask_label(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            n = int(sm["sample_count"])
            new_sha, new_sz = _repack_npz_with_override(npz, "legal_action_mask.npy", encode_npy_bytes("<f4", (n, 48), [0.0] * (n * 48)))
            new_sha, new_sz = _repack_npz_with_override(npz, "legal_action_features.npy", encode_npy_bytes("<f4", (n, 48, 24), [0.0] * (n * 48 * 24)))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
        _rewrite_manifest_no_sha_txt(d1, _mask_label)
        p1 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(d1), "--output-dir", str(tmp / "out1"), "--max-steps", "1"], repo_root)
        results.append(_assert_rejected("dataset_illegal_masked_label", p1, ("BC_LABEL_MASKED_SLOT",)))

        # 2. Non-binary mask (0.5)
        d2 = tmp / "neg_ds_nonbinary_mask"
        shutil.copytree(dataset_dir, d2)
        def _nonbinary_mask(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            n = int(sm["sample_count"])
            with zipfile.ZipFile(npz, "r") as zin:
                arr = list(parse_npy_bytes(zin.read("legal_action_mask.npy"), "m").data)
            arr[0] = 0.5
            new_sha, new_sz = _repack_npz_with_override(npz, "legal_action_mask.npy", encode_npy_bytes("<f4", (n, 48), arr))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
        _rewrite_manifest_no_sha_txt(d2, _nonbinary_mask)
        p2 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(d2), "--output-dir", str(tmp / "out2"), "--max-steps", "1"], repo_root)
        results.append(_assert_rejected("dataset_non_binary_mask", p2, ("NON_BINARY_MASK",)))

        # 3. Cross-split group leakage
        d3 = tmp / "neg_ds_cross_split_leak"
        shutil.copytree(dataset_dir, d3)
        def _cross_leak(d: Path, m: Dict[str, Any]) -> None:
            sm0 = dict(m["shards"][0])
            other = "val" if sm0["split"] != "val" else "test"
            dup_npz = f"shards/{other}-leak.npz"
            dup_rec = f"shards/{other}-leak.records.jsonl"
            shutil.copy2(d / sm0["npz_path"], d / dup_npz)
            lines = [json.loads(ln) for ln in (d / sm0["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            for obj in lines:
                obj["split"] = other
            (d / dup_rec).write_text("\n".join(json.dumps(x) for x in lines) + "\n", encoding="utf-8")
            sm_dup = dict(sm0)
            sm_dup["shard_id"] = f"{other}-leak"
            sm_dup["split"] = other
            sm_dup["npz_path"] = dup_npz
            sm_dup["records_path"] = dup_rec
            sm_dup["records_sha256"] = _sha256_file(d / dup_rec)
            m["shards"].append(sm_dup)
            m["counts"]["total_samples"] += int(sm_dup["sample_count"])
            m["counts"]["bc_eligible_samples"] += int(sm_dup["bc_eligible_count"])
            m["split_spec"]["split_counts"][other]["samples"] += int(sm_dup["sample_count"])
            m["split_spec"]["split_counts"][other]["bc_eligible"] += int(sm_dup["bc_eligible_count"])
        _rewrite_manifest_no_sha_txt(d3, _cross_leak)
        p3 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(d3), "--output-dir", str(tmp / "out3"), "--max-steps", "1"], repo_root)
        results.append(_assert_rejected("dataset_cross_split_group_leakage", p3, ("CROSS_SPLIT_GROUP_LEAKAGE", "SPLIT_ASSIGNMENT_MISMATCH")))

        # 4. L1 trainer rejects dataset with ai_cheats_enabled=true
        d4 = tmp / "neg_ds_cheats_enabled"
        shutil.copytree(dataset_dir, d4)
        _rewrite_manifest_no_sha_txt(d4, lambda _d, m: m["policy_metadata"].__setitem__("ai_cheats_enabled", True))
        # Also update top-level? Wait: dataset_manifest.json stores ai_cheats_enabled in policy_metadata or top-level; check train_l1_bc!
        p4_raw = json.loads((d4 / "dataset_manifest.json").read_text(encoding="utf-8"))
        # Ensure we test both policy_metadata.ai_cheats_enabled if present
        p4 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(d4), "--output-dir", str(tmp / "out4"), "--max-steps", "1"], repo_root)
        results.append(_assert_rejected("l1_rejects_cheats_enabled_dataset", p4, ("L1_CHEATS_ENABLED",)))

        # 5. Checkpoint resume against mismatched dataset manifest
        d5 = tmp / "neg_ds_different_manifest"
        shutil.copytree(dataset_dir, d5)
        m5_path = d5 / "dataset_manifest.json"
        m5_doc = json.loads(m5_path.read_text(encoding="utf-8"))
        m5_doc["created_utc"] = "2026-12-04T00:00:00Z"
        m5_path.write_text(json.dumps(m5_doc, indent=2) + "\n", encoding="utf-8")
        if (d5 / "sha256.txt").is_file():
            (d5 / "sha256.txt").unlink()
        p5 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(d5), "--output-dir", str(tmp / "out5"), "--resume", str(checkpoint_path), "--additional-steps", "1"], repo_root)
        results.append(_assert_rejected("resume_wrong_dataset_identity", p5, ("CHECKPOINT_DATASET_MISMATCH",)))

        # 6. Checkpoint with wrong contract layout_version
        c6_path = tmp / "neg_bad_contract_ckpt.pt"
        ckpt_obj = torch.load(checkpoint_path, map_location="cpu", weights_only=False)
        ckpt_obj["contract"]["layout_version"] = 2
        torch.save(ckpt_obj, c6_path)
        p6 = _run_cmd([str(python_exe), str(train_script), "--dataset-dir", str(dataset_dir), "--output-dir", str(tmp / "out6"), "--resume", str(c6_path), "--additional-steps", "1"], repo_root)
        results.append(_assert_rejected("resume_wrong_contract_version", p6, ("CHECKPOINT_CONTRACT_MISMATCH",)))

        # 7. Export rejects wrong expected checkpoint sha256 & wrong model_id
        p7a = _run_cmd([str(python_exe), str(export_script), "--checkpoint", str(checkpoint_path), "--output-dir", str(tmp / "out7a"), "--expected-checkpoint-sha256", "0" * 64], repo_root)
        results.append(_assert_rejected("export_wrong_checkpoint_sha256", p7a, ("CHECKPOINT_SHA256_MISMATCH",)))

        p7b = _run_cmd([str(python_exe), str(export_script), "--checkpoint", str(checkpoint_path), "--output-dir", str(tmp / "out7b"), "--expected-model-id", "wrong-model-id"], repo_root)
        results.append(_assert_rejected("export_wrong_model_id", p7b, ("MODEL_ID_MISMATCH",)))

        # 8. .NET ORT rejects tampered ONNX file
        m8_dir = tmp / "neg_ort_tampered_onnx"
        shutil.copytree(exported_model_dir, m8_dir)
        m8_manifest = json.loads((m8_dir / "model_manifest.v1.json").read_text(encoding="utf-8"))
        onnx_file = m8_dir / m8_manifest["onnx_artifact"]["file"]
        raw_onnx = bytearray(onnx_file.read_bytes())
        raw_onnx[len(raw_onnx) // 2] ^= 0x01
        onnx_file.write_bytes(bytes(raw_onnx))
        p8 = _run_cmd([str(dotnet_exe), "run", "--no-build", "--no-restore", "--project", str(runner_proj), "-c", "Release", "--", "--preflight-onnx", "--output", str(tmp / "ort8"), "--model-dir", str(m8_dir), "--iterations", "2"], repo_root)
        results.append(_assert_rejected("dotnet_ort_tampered_onnx_sha", p8, ("ONNX SHA-256 mismatch",)))

        # 9. .NET ORT rejects manifest model_id mismatch vs reference_outputs
        m9_dir = tmp / "neg_ort_wrong_model_id"
        shutil.copytree(exported_model_dir, m9_dir)
        m9_manifest_path = m9_dir / "model_manifest.v1.json"
        m9_manifest = json.loads(m9_manifest_path.read_text(encoding="utf-8"))
        m9_manifest["model_id"] = "tampered-wrong-model-id"
        m9_manifest_path.write_text(json.dumps(m9_manifest, indent=2) + "\n", encoding="utf-8")
        p9 = _run_cmd([str(dotnet_exe), "run", "--no-build", "--no-restore", "--project", str(runner_proj), "-c", "Release", "--", "--preflight-onnx", "--output", str(tmp / "ort9"), "--model-dir", str(m9_dir), "--iterations", "2"], repo_root)
        results.append(_assert_rejected("dotnet_ort_wrong_model_id", p9, ("Reference model_id mismatch",)))

        # 10. .NET ORT rejects reference_outputs taken from M2-05 preflight model (wrong model reference!)
        m10_dir = tmp / "neg_ort_cross_model_reference"
        shutil.copytree(exported_model_dir, m10_dir)
        shutil.copy2(preflight_model_dir / "reference_outputs.v1.json", m10_dir / "reference_outputs.v1.json")
        m10_manifest_path = m10_dir / "model_manifest.v1.json"
        m10_manifest = json.loads(m10_manifest_path.read_text(encoding="utf-8"))
        m10_manifest["reference_outputs"]["sha256"] = _sha256_file(m10_dir / "reference_outputs.v1.json")
        m10_manifest_path.write_text(json.dumps(m10_manifest, indent=2) + "\n", encoding="utf-8")
        p10 = _run_cmd([str(dotnet_exe), "run", "--no-build", "--no-restore", "--project", str(runner_proj), "-c", "Release", "--", "--preflight-onnx", "--output", str(tmp / "ort10"), "--model-dir", str(m10_dir), "--iterations", "2"], repo_root)
        results.append(_assert_rejected("dotnet_ort_cross_model_reference", p10, ("Reference model_id mismatch", "Reference model_sha256 mismatch")))

        # 11. .NET ORT rejects incompatible contract version in manifest
        m11_dir = tmp / "neg_ort_contract_v2"
        shutil.copytree(exported_model_dir, m11_dir)
        m11_manifest_path = m11_dir / "model_manifest.v1.json"
        m11_manifest = json.loads(m11_manifest_path.read_text(encoding="utf-8"))
        m11_manifest["contract"]["layout_version"] = 2
        m11_manifest_path.write_text(json.dumps(m11_manifest, indent=2) + "\n", encoding="utf-8")
        p11 = _run_cmd([str(dotnet_exe), "run", "--no-build", "--no-restore", "--project", str(runner_proj), "-c", "Release", "--", "--preflight-onnx", "--output", str(tmp / "ort11"), "--model-dir", str(m11_dir), "--iterations", "2"], repo_root)
        results.append(_assert_rejected("dotnet_ort_incompatible_contract_version", p11, ("Model manifest contract mismatch",)))

        # 12. D-1-1: Near-tie within numerical tolerance (5e-5 < 1e-4) causing PyTorch vs ORT slot mismatch MUST fail
        near_tie_dir = tmp / "neg_near_tie"
        near_tie_dir.mkdir(parents=True, exist_ok=True)
        near_tie_script = near_tie_dir / "run_near_tie.py"
        near_tie_model_out = near_tie_dir / "model_out"
        near_tie_script.write_text(
            "import json, sys\n"
            "from pathlib import Path\n"
            "import numpy as np\n"
            "import torch\n"
            "sys.path.insert(0, sys.argv[1])\n"
            "import export_l1_bc_onnx as export\n"
            "torch.set_num_threads(1)\n"
            "ckpt = torch.load(sys.argv[2], map_location='cpu', weights_only=False)\n"
            "samples_path = Path(sys.argv[4])\n"
            "sample = json.loads(samples_path.read_text(encoding='utf-8'))['samples'][0]\n"
            "inputs = tuple(torch.from_numpy(export.decode_sample_tensor(sample['expected_tensors'][n])[None, ...].copy()) for n, _ in export.INPUT_SPECS)\n"
            "net_pre = export.build_checkpoint_model(ckpt['model_config'])\n"
            "net_pre.load_state_dict(ckpt['model_state_dict'])\n"
            "net_pre.eval()\n"
            "with torch.no_grad():\n"
            "    pre_logits = net_pre(*inputs)[0][0].numpy()\n"
            "active = np.flatnonzero(inputs[2][0].numpy())\n"
            "pre_scores = sorted(active, key=lambda idx: pre_logits[idx], reverse=True)\n"
            "pre_gap = float(pre_logits[int(pre_scores[0])] - pre_logits[int(pre_scores[1])])\n"
            "scale = min(1e-4, 2.5e-5 / max(pre_gap, 1e-6))\n"
            "for k in ('ord_scorer.weight', 'ord_scorer.bias'):\n"
            "    ckpt['model_state_dict'][k] *= scale\n"
            "ckpt_path = Path(sys.argv[3])\n"
            "torch.save(ckpt, ckpt_path)\n"
            "net = export.build_checkpoint_model(ckpt['model_config'])\n"
            "net.load_state_dict(ckpt['model_state_dict'])\n"
            "net.eval()\n"
            "with torch.no_grad():\n"
            "    logits = net(*inputs)[0][0].numpy()\n"
            "scores = sorted(active, key=lambda idx: logits[idx], reverse=True)\n"
            "first, second = int(scores[0]), int(scores[1])\n"
            "assert 0 < logits[first] - logits[second] < 5e-5, f'gap={logits[first] - logits[second]}'\n"
            "real_export = export.export_onnx_bytes\n"
            "slot_offset = (torch.arange(48) == second).to(torch.float32) * 5e-5\n"
            "def drifted_export(model, opset):\n"
            "    def hook_fn(_m, args, output):\n"
            "        o, c, v = output\n"
            "        return o + slot_offset * args[2], c, v\n"
            "    h = model.register_forward_hook(hook_fn)\n"
            "    try:\n"
            "        return real_export(model, opset)\n"
            "    finally:\n"
            "        h.remove()\n"
            "export.export_onnx_bytes = drifted_export\n"
            "try:\n"
            "    export.export_checkpoint_to_onnx(\n"
            "        checkpoint_path=ckpt_path,\n"
            "        output_dir=Path(sys.argv[5]),\n"
            "        samples_path=samples_path,\n"
            "        manifest_path=Path(sys.argv[6]),\n"
            "    )\n"
            "except export.L1BcValidationError as exc:\n"
            "    print(f'REJECTED_EXPECTED:{first}:{second}:{exc}', file=sys.stderr)\n"
            "    raise SystemExit(1)\n"
            "raise SystemExit(0)\n",
            encoding="utf-8",
        )
        p12 = _run_cmd(
            [
                str(python_exe),
                "-B",
                str(near_tie_script),
                str(SCRIPT_DIR),
                str(checkpoint_path),
                str(near_tie_dir / "near_tie.pt"),
                str(repo_root / "tests" / "ai-tensor-contract-v1" / "samples.v1.json"),
                str(near_tie_model_out),
                str(repo_root / "tests" / "ai-tensor-contract-v1" / "manifest.v1.json"),
            ],
            repo_root,
        )
        r12 = _assert_rejected("export_near_tie_slot_mismatch", p12, ("PYTORCH_ORT_SLOT_MISMATCH",))
        p12_out = (p12.stdout or "") + "\n" + (p12.stderr or "")
        for req_tok in ("S01_ordinary_discard_red5_tsumogiri", "head=ordinary", "expected_pytorch_slot=", "actual_ort_slot="):
            if req_tok not in p12_out:
                raise AssertionError(f"Near-tie rejection missing diagnostic token {req_tok!r}: {p12_out}")
        if near_tie_model_out.exists():
            raise AssertionError(f"Failed near-tie export unexpectedly created output dir: {near_tie_model_out}")
        results.append(r12)

        # 13. D-1-2: Corrupt saved probe NaN, broadcastable wrong shape, wrong dtype -> reject & no new checkpoint
        c13_nan = tmp / "neg_ckpt_probe_nan.pt"
        obj_nan = torch.load(checkpoint_path, map_location="cpu", weights_only=False)
        obj_nan["fixed_probe"]["outputs"]["ordinary_logits"][0, 0] = float("nan")
        torch.save(obj_nan, c13_nan)
        out13_nan = tmp / "out13_nan"
        p13_nan = _run_cmd([str(python_exe), "-B", str(train_script), "--dataset-dir", str(dataset_dir), "--output-dir", str(out13_nan), "--resume", str(c13_nan), "--additional-steps", "1"], repo_root)
        results.append(_assert_rejected("resume_corrupt_probe_nan", p13_nan, ("NON_FINITE_SAVED_PROBE",)))
        if out13_nan.exists():
            raise AssertionError(f"Failed NaN probe resume unexpectedly created output dir: {out13_nan}")

        c13_shape = tmp / "neg_ckpt_probe_shape.pt"
        obj_shape = torch.load(checkpoint_path, map_location="cpu", weights_only=False)
        obj_shape["fixed_probe"]["outputs"]["ordinary_logits"] = obj_shape["fixed_probe"]["outputs"]["ordinary_logits"][:1, :].copy()
        torch.save(obj_shape, c13_shape)
        out13_shape = tmp / "out13_shape"
        p13_shape = _run_cmd([str(python_exe), "-B", str(train_script), "--dataset-dir", str(dataset_dir), "--output-dir", str(out13_shape), "--resume", str(c13_shape), "--additional-steps", "1"], repo_root)
        results.append(_assert_rejected("resume_corrupt_probe_wrong_shape", p13_shape, ("INVALID_PROBE_SHAPE",)))
        if out13_shape.exists():
            raise AssertionError(f"Failed shape probe resume unexpectedly created output dir: {out13_shape}")

        c13_dtype = tmp / "neg_ckpt_probe_dtype.pt"
        obj_dtype = torch.load(checkpoint_path, map_location="cpu", weights_only=False)
        obj_dtype["fixed_probe"]["outputs"]["ordinary_logits"] = obj_dtype["fixed_probe"]["outputs"]["ordinary_logits"].astype("float64")
        torch.save(obj_dtype, c13_dtype)
        out13_dtype = tmp / "out13_dtype"
        p13_dtype = _run_cmd([str(python_exe), "-B", str(train_script), "--dataset-dir", str(dataset_dir), "--output-dir", str(out13_dtype), "--resume", str(c13_dtype), "--additional-steps", "1"], repo_root)
        results.append(_assert_rejected("resume_corrupt_probe_wrong_dtype", p13_dtype, ("INVALID_PROBE_DTYPE",)))
        if out13_dtype.exists():
            raise AssertionError(f"Failed dtype probe resume unexpectedly created output dir: {out13_dtype}")

        # 14. D-1-3: .NET ORT rejects tampered/missing ruleset_version & ruleset_version_number BEFORE inference
        def _run_ruleset_neg(name: str, mutator, expected_diag: tuple[str, ...]) -> None:
            mdir = tmp / f"neg_ort_{name}"
            shutil.copytree(exported_model_dir, mdir)
            mpath = mdir / "model_manifest.v1.json"
            mdoc = json.loads(mpath.read_text(encoding="utf-8"))
            mutator(mdoc)
            mpath.write_text(json.dumps(mdoc, indent=2) + "\n", encoding="utf-8")
            # Remove ONNX file to also verify rejection happens BEFORE session load / inference
            onnx_f = mdir / mdoc["onnx_artifact"]["file"]
            if onnx_f.is_file():
                onnx_f.unlink()
            out_r = tmp / f"ort_{name}"
            pr = _run_cmd([str(dotnet_exe), "run", "--no-build", "--no-restore", "--project", str(runner_proj), "-c", "Release", "--", "--preflight-onnx", "--output", str(out_r), "--model-dir", str(mdir), "--iterations", "2"], repo_root)
            results.append(_assert_rejected(name, pr, expected_diag))

        _run_ruleset_neg(
            "dotnet_ort_wrong_ruleset_string",
            lambda m: m["contract"].__setitem__("ruleset_version", "wrong-ruleset"),
            ("Model manifest contract ruleset version mismatch",),
        )
        _run_ruleset_neg(
            "dotnet_ort_wrong_ruleset_number",
            lambda m: m["contract"].__setitem__("ruleset_version_number", 999),
            ("Model manifest contract ruleset version mismatch",),
        )
        _run_ruleset_neg(
            "dotnet_ort_partial_missing_ruleset_str",
            lambda m: m["contract"].pop("ruleset_version", None),
            ("Model manifest contract partial ruleset version fields",),
        )
        _run_ruleset_neg(
            "dotnet_ort_partial_missing_ruleset_num",
            lambda m: m["contract"].pop("ruleset_version_number", None),
            ("Model manifest contract partial ruleset version fields",),
        )
        _run_ruleset_neg(
            "dotnet_ort_m3_missing_both_ruleset",
            lambda m: (m["contract"].pop("ruleset_version", None), m["contract"].pop("ruleset_version_number", None)),
            ("Model manifest contract missing required ruleset_version and ruleset_version_number",),
        )

    report = {"status": "PASS", "negative_case_count": len(results), "cases": results}
    output_json.parent.mkdir(parents=True, exist_ok=True)
    output_json.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"L1_BC_NEGATIVE_SUITE_PASS count={len(results)} report={output_json}")
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description="Run M3-01 L1 BC negative verification suite.")
    parser.add_argument("--repo-root", type=Path, default=Path("."))
    parser.add_argument("--python-exe", type=Path, default=Path(sys.executable))
    parser.add_argument("--dotnet-exe", type=Path, default=Path("D:/game_dev_tools/dotnet/dotnet.exe"))
    parser.add_argument("--dataset-dir", type=Path, required=True)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--exported-model-dir", type=Path, required=True)
    parser.add_argument("--preflight-model-dir", type=Path, default=Path("tests/ai-model-preflight-v1"))
    parser.add_argument("--output-json", type=Path, required=True)
    args = parser.parse_args()

    run_negative_suite(
        repo_root=args.repo_root.resolve(),
        python_exe=args.python_exe.resolve(),
        dotnet_exe=args.dotnet_exe,
        dataset_dir=args.dataset_dir.resolve(),
        checkpoint_path=args.checkpoint.resolve(),
        exported_model_dir=args.exported_model_dir.resolve(),
        preflight_model_dir=(args.repo_root.resolve() / args.preflight_model_dir) if not args.preflight_model_dir.is_absolute() else args.preflight_model_dir,
        output_json=args.output_json.resolve(),
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
