"""Verification CLI and negative test runner for M2-04 dataset export & Python reader."""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import struct
import sys
import tempfile
import time
import zipfile
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from dataset_reader import (
    DatasetValidationError,
    EXPECTED_INPUT_TENSOR_SHAPES,
    _validate_ppo_trajectories_for_shard,
    build_ppo_trajectories,
    load_and_verify_dataset,
)
from npy_io import encode_npy_bytes


def _check_deadline_and_heartbeat(
    stage: str,
    *,
    deadline: Optional[float] = None,
    timeout_seconds: float = 0.0,
    heartbeat_seconds: float = 30.0,
    hb_state: Optional[Dict[str, float]] = None,
    force_heartbeat: bool = False,
) -> None:
    now = time.perf_counter()
    if deadline is not None and now > deadline:
        raise TimeoutError(
            f"verify_m204 exceeded --timeout-seconds={timeout_seconds}s at {stage}."
        )
    if hb_state is not None and heartbeat_seconds > 0.0:
        if force_heartbeat or (now - hb_state["last_hb"] >= heartbeat_seconds):
            hb_state["last_hb"] = now
            print(
                f"heartbeat stage={stage} elapsed_s={now - hb_state['t0']:.1f}",
                file=sys.stderr,
                flush=True,
            )


def verify_contract_samples(
    contract_dir: Path,
    samples_json_path: Path,
    *,
    deadline: Optional[float] = None,
    timeout_seconds: float = 0.0,
    heartbeat_seconds: float = 30.0,
    hb_state: Optional[Dict[str, float]] = None,
) -> Dict[str, Any]:
    _check_deadline_and_heartbeat(
        "contract_start",
        deadline=deadline,
        timeout_seconds=timeout_seconds,
        heartbeat_seconds=heartbeat_seconds,
        hb_state=hb_state,
    )
    ds = load_and_verify_dataset(contract_dir)
    samples_doc = json.loads(samples_json_path.read_text(encoding="utf-8"))
    expected_by_id = {s["sample_id"]: s for s in samples_doc["samples"]}

    if len(ds.shards) != 1:
        raise AssertionError(f"Expected 1 shard in contract dataset, got {len(ds.shards)}")
    shard = ds.shards[0]
    if shard.sample_count != len(expected_by_id):
        raise AssertionError(f"Contract sample count {shard.sample_count} != {len(expected_by_id)}")

    verified_hashes = 0
    verified_valid_samples = 0
    verified_rejected_samples = 0

    for row_idx, rec in enumerate(shard.records):
        _check_deadline_and_heartbeat(
            f"contract_row:{row_idx}",
            deadline=deadline,
            timeout_seconds=timeout_seconds,
            heartbeat_seconds=heartbeat_seconds,
            hb_state=hb_state,
        )
        sid = rec["episode_id"]
        exp_sample = expected_by_id[sid]
        exp_dec = exp_sample["expected_decode_and_fallback"]
        skip_inf = bool(exp_dec.get("skip_model_inference", False))

        if skip_inf:
            verified_rejected_samples += 1
            if shard.arrays["bc_eligible"].data[row_idx] != 0:
                raise AssertionError(f"Incompatible/overflow sample {sid} must NOT be bc_eligible")
            if shard.arrays["is_fallback"].data[row_idx] != 1:
                raise AssertionError(f"Incompatible/overflow sample {sid} must be marked is_fallback=1")
            if sid == "S10B_ordinary_capacity_overflow_49" and not rec.get("is_capacity_overflow"):
                raise AssertionError(f"{sid} missing is_capacity_overflow=true")
            continue

        verified_valid_samples += 1
        if shard.arrays["encoded_inputs_valid"].data[row_idx] != 1:
            raise AssertionError(f"{sid} expected encoded_inputs_valid=1")
        if rec.get("decision_status") == "optional_skip":
            if shard.arrays["authoritative_accepted"].data[row_idx] != 0 or shard.arrays["bc_eligible"].data[row_idx] != 0 or int(shard.arrays["bc_label_index"].data[row_idx]) != -1:
                raise AssertionError(f"{sid} optional_skip without receipt must have auth=0, bc_eligible=0, bc_label=-1")
            if int(shard.arrays["selected_index"].data[row_idx]) != int(exp_dec["selected_index"]):
                raise AssertionError(f"{sid} selected_index mismatch")
        else:
            if shard.arrays["bc_eligible"].data[row_idx] != 1:
                raise AssertionError(f"{sid} expected bc_eligible=1")
            if int(shard.arrays["bc_label_index"].data[row_idx]) != int(exp_dec["selected_index"]):
                raise AssertionError(f"{sid} label mismatch")

        exp_tensors = exp_sample["expected_tensors"]
        for t_name in EXPECTED_INPUT_TENSOR_SHAPES:
            actual_sha = shard.sample_tensor_sha256(t_name, row_idx)
            expected_sha = exp_tensors[t_name]["dense_float32_le_sha256"]
            if actual_sha != expected_sha:
                raise AssertionError(
                    f"CONTRACT_HASH_MISMATCH {sid}/{t_name}: expected={expected_sha} actual={actual_sha}"
                )
            verified_hashes += 1

    return {
        "valid_samples": verified_valid_samples,
        "rejected_or_fallback_samples": verified_rejected_samples,
        "verified_tensor_sha256_count": verified_hashes,
    }


def verify_bc_dataset(
    bc_dir: Path,
    *,
    timeout_seconds: float = 0.0,
    heartbeat_seconds: float = 30.0,
    deadline: Optional[float] = None,
    hb_state: Optional[Dict[str, float]] = None,
) -> Dict[str, Any]:
    """Streaming BC dataset verification: retains at most one shard in memory."""
    split_groups: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    split_episodes: Dict[str, set] = {"train": set(), "val": set(), "test": set()}
    group_rotations: Dict[str, set] = {}
    bc_yielded = 0
    shards_seen = 0
    t0 = time.perf_counter()
    if hb_state is None:
        hb_state = {"t0": t0, "last_hb": t0}
    if deadline is None and float(timeout_seconds) > 0.0:
        deadline = t0 + float(timeout_seconds)

    def _on_shard(shard: Any) -> None:
        nonlocal bc_yielded, shards_seen
        _check_deadline_and_heartbeat(
            f"verify_bc:shard:{shard.shard_id}",
            deadline=deadline,
            timeout_seconds=timeout_seconds,
            heartbeat_seconds=heartbeat_seconds,
            hb_state=hb_state,
        )
        shards_seen += 1
        split = shard.split
        bc_flags = shard.arrays["bc_eligible"].data
        for row_idx, rec in enumerate(shard.records):
            split_groups[split].add(rec["group_id"])
            split_episodes[split].add(rec["episode_id"])
            group_rotations.setdefault(rec["group_id"], set()).add((rec["split"], rec["rotation_index"]))
            if bc_flags[row_idx] == 1:
                bc_yielded += 1
                if not rec["bc_eligible"]:
                    raise AssertionError("bc_eligible array=1 conflicts with record bc_eligible=false")
                if not rec["authoritative_accepted"] or rec.get("receipt_status") not in ("Applied", "Recorded", "Accepted", "Replayed"):
                    raise AssertionError("BC sample lacks authoritative_accepted=True / valid receipt_status")

        if shard.ppo_valid_count != 0:
            raise AssertionError(f"Teacher BC shard {shard.shard_id} has non-zero ppo_valid_count={shard.ppo_valid_count}")
        ppo_transitions = _validate_ppo_trajectories_for_shard(shard.shard_id, shard.sample_count, shard.arrays, shard.records)
        if len(ppo_transitions) != 0:
            raise AssertionError("Teacher BC dataset must produce 0 PPO transitions")

        shard.arrays.clear()
        shard.records.clear()
        _check_deadline_and_heartbeat(
            f"verify_bc shards={shards_seen}",
            deadline=deadline,
            timeout_seconds=timeout_seconds,
            heartbeat_seconds=heartbeat_seconds,
            hb_state=hb_state,
        )

    ds = load_and_verify_dataset(bc_dir, retain_arrays=False, on_shard_verified=_on_shard)
    _check_deadline_and_heartbeat(
        "verify_bc:post_manifest_verify",
        deadline=deadline,
        timeout_seconds=timeout_seconds,
        heartbeat_seconds=heartbeat_seconds,
        hb_state=hb_state,
    )
    manifest = ds.manifest
    counts = manifest["counts"]
    if counts["total_episodes"] <= 0 or counts["total_samples"] <= 0 or counts["bc_eligible_samples"] <= 0:
        raise AssertionError(f"Unexpected empty BC dataset counts: {counts}")
    if counts["ppo_valid_steps"] != 0:
        raise AssertionError(f"Teacher BC dataset must not synthesize PPO valid steps: {counts['ppo_valid_steps']}")

    for a, b in (("train", "val"), ("train", "test"), ("val", "test")):
        if split_groups[a] & split_groups[b]:
            raise AssertionError(f"Group leakage between {a} and {b}")
        if split_episodes[a] & split_episodes[b]:
            raise AssertionError(f"Episode leakage between {a} and {b}")

    if bc_yielded != counts["bc_eligible_samples"]:
        raise AssertionError(f"bc_eligible rows={bc_yielded} != manifest {counts['bc_eligible_samples']}")

    return {
        "episodes": counts["total_episodes"],
        "total_samples": counts["total_samples"],
        "bc_eligible_samples": counts["bc_eligible_samples"],
        "group_count": len(group_rotations),
        "split_counts": manifest["split_spec"]["split_counts"],
    }


def verify_ppo_fixture(
    ppo_dir: Path,
    *,
    deadline: Optional[float] = None,
    timeout_seconds: float = 0.0,
    heartbeat_seconds: float = 30.0,
    hb_state: Optional[Dict[str, float]] = None,
) -> Dict[str, Any]:
    _check_deadline_and_heartbeat(
        "verify_ppo:start",
        deadline=deadline,
        timeout_seconds=timeout_seconds,
        heartbeat_seconds=heartbeat_seconds,
        hb_state=hb_state,
    )
    ds = load_and_verify_dataset(ppo_dir)
    _check_deadline_and_heartbeat(
        "verify_ppo:post_load",
        deadline=deadline,
        timeout_seconds=timeout_seconds,
        heartbeat_seconds=heartbeat_seconds,
        hb_state=hb_state,
    )
    if ds.manifest.get("export_mode") != "synthetic-ppo-fixture":
        raise AssertionError(f"Expected export_mode='synthetic-ppo-fixture', got {ds.manifest.get('export_mode')!r}")

    report = build_ppo_trajectories(ds)
    if len(report.transitions) == 0:
        raise AssertionError("PPO short fixture produced 0 valid transitions")
    if report.truncated_trajectories < 2 or report.truncated_or_excluded_steps < 2:
        raise AssertionError(
            f"Expected >= 2 truncated seat trajectories (fault + missing evidence), got {report}"
        )

    done_count = sum(1 for t in report.transitions if t.done)
    if done_count == 0:
        raise AssertionError("Expected at least one clean terminal PPO trajectory (done=True)")

    for t in report.transitions:
        if t.behavior_log_prob > 0.0:
            raise AssertionError(f"Invalid positive behavior_log_prob={t.behavior_log_prob}")

    return {
        "valid_transitions": len(report.transitions),
        "terminal_trajectories": done_count,
        "truncated_trajectories": report.truncated_trajectories,
        "truncated_or_excluded_steps": report.truncated_or_excluded_steps,
        "truncation_reasons": report.truncation_reasons,
    }


def _expect_rejected_case(
    case_name: str,
    target_dir: Path,
    expected_codes: tuple[str, ...],
    on_tick: Optional[Callable[[str], None]] = None,
) -> str:
    if on_tick is not None:
        on_tick(f"neg:{case_name}:start")
    try:
        load_and_verify_dataset(target_dir)
    except DatasetValidationError as exc:
        if exc.code not in expected_codes:
            raise AssertionError(
                f"Negative test {case_name} rejected with unexpected code {exc.code} (expected one of {expected_codes}): {exc}"
            ) from exc
        if on_tick is not None:
            on_tick(f"neg:{case_name}:done")
        return exc.code
    raise AssertionError(f"Negative test {case_name} was NOT rejected!")


def _expect_rejected(
    case_name: str,
    target_dir: Path,
    expected_codes: tuple[str, ...],
    on_tick: Optional[Callable[[str], None]] = None,
) -> str:
    return _expect_rejected_case(case_name, target_dir, expected_codes, on_tick=on_tick)


def _rewrite_manifest_with_shard_rehash(case_dir: Path, mutator) -> None:
    manifest_path = case_dir / "dataset_manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    mutator(case_dir, manifest)
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    # Remove stale sha256.txt so we test the targeted invariant rather than sha256.txt first.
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


def run_negative_tests(
    source_dataset_dir: Path,
    *,
    on_tick: Optional[Callable[[str], None]] = None,
) -> List[Dict[str, str]]:
    results: List[Dict[str, str]] = []
    if on_tick is not None:
        on_tick("neg_bc:start")

    def _expect_rejected(case_name: str, target_dir: Path, expected_codes: tuple[str, ...]) -> str:
        return _expect_rejected_case(case_name, target_dir, expected_codes, on_tick=on_tick)
    with tempfile.TemporaryDirectory(prefix="m204-neg-") as tmp_root:
        tmp = Path(tmp_root)

        # 1. Corrupt .npz shard (flip 1 byte)
        c1 = tmp / "neg_corrupt_shard"
        shutil.copytree(source_dataset_dir, c1)
        m1 = json.loads((c1 / "dataset_manifest.json").read_text(encoding="utf-8"))
        npz1 = c1 / m1["shards"][0]["npz_path"]
        raw1 = bytearray(npz1.read_bytes())
        raw1[len(raw1) // 2] ^= 0xFF
        npz1.write_bytes(bytes(raw1))
        code1 = _expect_rejected("corrupt_npz_shard", c1, ("FILE_SHA256_MISMATCH", "SHARD_SHA256_MISMATCH", "CORRUPT_SHARD_ARCHIVE"))
        results.append({"case": "corrupt_npz_shard", "rejected_code": code1})

        # 2. Partial write boundary (in_progress write_boundary + leftover .tmp file)
        c2 = tmp / "neg_partial_boundary"
        shutil.copytree(source_dataset_dir, c2)
        (c2 / "shards" / "train-00000.npz.tmp-aborted").write_bytes(b"partial")
        code2 = _expect_rejected("leftover_tmp_file", c2, ("PARTIAL_WRITE_BOUNDARY",))
        results.append({"case": "leftover_tmp_file", "rejected_code": code2})

        c2b = tmp / "neg_in_progress_manifest"
        shutil.copytree(source_dataset_dir, c2b)
        _rewrite_manifest_with_shard_rehash(c2b, lambda _d, m: m.__setitem__("write_boundary", "in_progress"))
        code2b = _expect_rejected("in_progress_manifest", c2b, ("PARTIAL_WRITE_BOUNDARY",))
        results.append({"case": "in_progress_manifest", "rejected_code": code2b})

        # 3. Version mismatch (layout_version = 2)
        c3 = tmp / "neg_version_mismatch"
        shutil.copytree(source_dataset_dir, c3)
        _rewrite_manifest_with_shard_rehash(c3, lambda _d, m: m["contract"].__setitem__("layout_version", 2))
        code3 = _expect_rejected("layout_version_mismatch", c3, ("CONTRACT_VERSION_MISMATCH",))
        results.append({"case": "layout_version_mismatch", "rejected_code": code3})

        # 4. Non-binary mask / masked BC label tampering (re-signed shard to prove deep validator catches it)
        c4 = tmp / "neg_masked_bc_label"
        shutil.copytree(source_dataset_dir, c4)
        def _tamper_mask(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            n = int(sm["sample_count"])
            bad_ord_mask = [0.0] * (n * 48)
            bad_cheat_mask = [0.0] * (n * 65)
            _repack_npz_with_override(npz, "legal_action_mask.npy", encode_npy_bytes("<f4", (n, 48), bad_ord_mask))
            _repack_npz_with_override(npz, "legal_action_features.npy", encode_npy_bytes("<f4", (n, 48, 24), [0.0] * (n * 48 * 24)))
            _repack_npz_with_override(npz, "cheat_option_mask.npy", encode_npy_bytes("<f4", (n, 65), bad_cheat_mask))
            new_sha, new_sz = _repack_npz_with_override(npz, "cheat_option_features.npy", encode_npy_bytes("<f4", (n, 65, 28), [0.0] * (n * 65 * 28)))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
        _rewrite_manifest_with_shard_rehash(c4, _tamper_mask)
        code4 = _expect_rejected("bc_label_pointing_to_masked_slot", c4, ("BC_LABEL_MASKED_SLOT",))
        results.append({"case": "bc_label_pointing_to_masked_slot", "rejected_code": code4})

        # 5. Fabricated PPO step without behavior_log_prob (re-signed shard)
        c5 = tmp / "neg_missing_ppo_evidence"
        shutil.copytree(source_dataset_dir, c5)
        def _tamper_ppo(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            n = int(sm["sample_count"])
            ppo_flags = [1] + [0] * (n - 1)
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_valid_step.npy", encode_npy_bytes("|u1", (n,), ppo_flags))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            sm["ppo_valid_count"] = 1
            m["counts"]["ppo_valid_steps"] = 1
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[0]["ppo_valid_step"] = True
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(c5, _tamper_ppo)
        code5 = _expect_rejected("fabricated_ppo_step", c5, ("INVALID_PPO_STEP_SOURCE", "MISSING_PPO_EVIDENCE"))
        results.append({"case": "fabricated_ppo_step", "rejected_code": code5})

        # 6. Cross-split group leakage (duplicate shard into another split keeping same group_id)
        c6 = tmp / "neg_cross_split_leakage"
        shutil.copytree(source_dataset_dir, c6)
        def _leak_group(d: Path, m: Dict[str, Any]) -> None:
            sm0 = dict(m["shards"][0])
            other_split = "val" if sm0["split"] != "val" else "test"
            dup_npz_rel = f"shards/{other_split}-leak.npz"
            dup_rec_rel = f"shards/{other_split}-leak.records.jsonl"
            shutil.copy2(d / sm0["npz_path"], d / dup_npz_rel)
            rec_lines = (d / sm0["records_path"]).read_text(encoding="utf-8").splitlines()
            updated_recs = []
            for ln in rec_lines:
                if not ln.strip():
                    continue
                obj = json.loads(ln)
                obj["split"] = other_split
                updated_recs.append(json.dumps(obj))
            (d / dup_rec_rel).write_text("\n".join(updated_recs) + "\n", encoding="utf-8")
            sm_dup = dict(sm0)
            sm_dup["shard_id"] = f"{other_split}-leak"
            sm_dup["split"] = other_split
            sm_dup["npz_path"] = dup_npz_rel
            sm_dup["records_path"] = dup_rec_rel
            sm_dup["records_sha256"] = hashlib.sha256((d / dup_rec_rel).read_bytes()).hexdigest()
            m["shards"].append(sm_dup)
            m["counts"]["total_samples"] += int(sm_dup["sample_count"])
            m["counts"]["bc_eligible_samples"] += int(sm_dup["bc_eligible_count"])
            m["counts"]["ppo_valid_steps"] += int(sm_dup["ppo_valid_count"])
        _rewrite_manifest_with_shard_rehash(c6, _leak_group)
        code6 = _expect_rejected("cross_split_group_leakage", c6, ("CROSS_SPLIT_GROUP_LEAKAGE", "SPLIT_ASSIGNMENT_MISMATCH"))
        results.append({"case": "cross_split_group_leakage", "rejected_code": code6})

        # 7. Unsupported ruleset version (v999)
        c7 = tmp / "neg_ruleset_999"
        shutil.copytree(source_dataset_dir, c7)
        def _bad_ruleset(_d: Path, m: Dict[str, Any]) -> None:
            m["contract"]["ruleset_version"] = "v5-riichi-ruleset-999"
            m["contract"]["ruleset_version_number"] = 999
        _rewrite_manifest_with_shard_rehash(c7, _bad_ruleset)
        code7 = _expect_rejected("unsupported_ruleset_v999", c7, ("RULESET_VERSION_MISMATCH",))
        results.append({"case": "unsupported_ruleset_v999", "rejected_code": code7})

        # 8. Uncommitted .staging- root boundary
        c8 = tmp / "neg.staging-uncommitted"
        shutil.copytree(source_dataset_dir, c8)
        code8 = _expect_rejected("staging_root_boundary", c8, ("PARTIAL_WRITE_BOUNDARY",))
        results.append({"case": "staging_root_boundary", "rejected_code": code8})

        # 9. Cross-shard duplicate request replay (same split, same request_id)
        c9 = tmp / "neg_cross_shard_dup_request"
        shutil.copytree(source_dataset_dir, c9)
        def _dup_req(d: Path, m: Dict[str, Any]) -> None:
            sm0 = dict(m["shards"][0])
            same_split = sm0["split"]
            dup_npz_rel = f"shards/{same_split}-dup.npz"
            dup_rec_rel = f"shards/{same_split}-dup.records.jsonl"
            shutil.copy2(d / sm0["npz_path"], d / dup_npz_rel)
            recs = [json.loads(ln) for ln in (d / sm0["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            for obj in recs:
                obj["episode_id"] = str(obj["episode_id"]) + "-dup"
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / dup_rec_rel).write_bytes(rec_bytes)
            sm_dup = dict(sm0)
            sm_dup["shard_id"] = f"{same_split}-dup"
            sm_dup["npz_path"] = dup_npz_rel
            sm_dup["records_path"] = dup_rec_rel
            sm_dup["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
            sm_dup["episode_ids"] = [str(eid) + "-dup" for eid in sm0.get("episode_ids", [])]
            m["shards"].append(sm_dup)
            m["counts"]["total_samples"] += int(sm_dup["sample_count"])
            m["counts"]["bc_eligible_samples"] += int(sm_dup["bc_eligible_count"])
            m["counts"]["ppo_valid_steps"] += int(sm_dup["ppo_valid_count"])
        _rewrite_manifest_with_shard_rehash(c9, _dup_req)
        code9 = _expect_rejected("cross_shard_duplicate_request", c9, ("DUPLICATE_REQUEST_REPLAY",))
        results.append({"case": "cross_shard_duplicate_request", "rejected_code": code9})

        # 10. Inner shard commit ruleset_version mismatch & missing (D-2-03)
        c10 = tmp / "neg_shard_ruleset_mismatch"
        shutil.copytree(source_dataset_dir, c10)
        def _shard_bad_rs(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                entries = {info.filename: zin.read(info.filename) for info in zin.infolist()}
            commit = json.loads(entries["_shard_commit.json"].decode("utf-8"))
            commit["ruleset_version"] = "v5-riichi-ruleset-999"
            entries["_shard_commit.json"] = json.dumps(commit).encode("utf-8")
            with zipfile.ZipFile(npz, "w", compression=zipfile.ZIP_DEFLATED) as zout:
                for k, v in entries.items():
                    zout.writestr(k, v)
            raw = npz.read_bytes()
            sm["sha256"] = hashlib.sha256(raw).hexdigest()
            sm["byte_size"] = len(raw)
        _rewrite_manifest_with_shard_rehash(c10, _shard_bad_rs)
        code10 = _expect_rejected("shard_ruleset_mismatch", c10, ("SHARD_RULESET_VERSION_MISMATCH",))
        results.append({"case": "shard_ruleset_mismatch", "rejected_code": code10})

        c10b = tmp / "neg_shard_ruleset_missing"
        shutil.copytree(source_dataset_dir, c10b)
        def _shard_missing_rs(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                entries = {info.filename: zin.read(info.filename) for info in zin.infolist()}
            commit = json.loads(entries["_shard_commit.json"].decode("utf-8"))
            commit.pop("ruleset_version", None)
            entries["_shard_commit.json"] = json.dumps(commit).encode("utf-8")
            with zipfile.ZipFile(npz, "w", compression=zipfile.ZIP_DEFLATED) as zout:
                for k, v in entries.items():
                    zout.writestr(k, v)
            raw = npz.read_bytes()
            sm["sha256"] = hashlib.sha256(raw).hexdigest()
            sm["byte_size"] = len(raw)
        _rewrite_manifest_with_shard_rehash(c10b, _shard_missing_rs)
        code10b = _expect_rejected("shard_ruleset_missing", c10b, ("SHARD_RULESET_VERSION_MISMATCH",))
        results.append({"case": "shard_ruleset_missing", "rejected_code": code10b})

        # 11. Malformed / lowercase hex base_seed_hex & alias collision (D-2-01)
        c11 = tmp / "neg_base_seed_malformed_hex"
        shutil.copytree(source_dataset_dir, c11)
        def _bad_hex(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            lower_seed = "0x" + recs[0]["base_seed_hex"][2:].lower()
            for r in recs:
                r["base_seed_hex"] = lower_seed
                r["group_id"] = "base-" + lower_seed
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(c11, _bad_hex)
        code11 = _expect_rejected("base_seed_malformed_hex", c11, ("INVALID_BASE_SEED_HEX",))
        results.append({"case": "base_seed_malformed_hex", "rejected_code": code11})

        # 12. Manifest metadata conflicts: cleared group_assignments / bad counts / bad shard episode_ids / bad versions (D-2-01/D-2-02)
        c12 = tmp / "neg_manifest_metadata_conflicts"
        shutil.copytree(source_dataset_dir, c12)
        def _bad_manifest(_d: Path, m: Dict[str, Any]) -> None:
            m["split_spec"]["group_assignments"].clear()
            m["shards"][0]["episode_ids"] = ["never-ran"]
            m["policy_metadata"]["teacher_or_model_versions"] = ["bogus-version"]
        _rewrite_manifest_with_shard_rehash(c12, _bad_manifest)
        code12 = _expect_rejected("manifest_metadata_conflicts", c12, ("SPLIT_ASSIGNMENT_MISMATCH", "SHARD_EPISODE_LIST_MISMATCH", "MANIFEST_GROUP_ASSIGNMENTS_MISMATCH", "POLICY_VERSION_MISMATCH"))
        results.append({"case": "manifest_metadata_conflicts", "rejected_code": code12})

        # 13. Incorrect JSON types & non-finite record float (D-2-02)
        c13 = tmp / "neg_incorrect_json_types"
        shutil.copytree(source_dataset_dir, c13)
        def _bad_types(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[0]["bc_eligible"] = "false"
            recs[0]["selected_index"] = recs[0]["selected_index"] + 0.5
            recs[0]["teacher_or_model_version"] = None
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(c13, _bad_types)
        code13 = _expect_rejected("incorrect_json_types", c13, ("INVALID_RECORD_TYPE", "EMPTY_REQUIRED_STRING"))
        results.append({"case": "incorrect_json_types", "rejected_code": code13})

        # 14. Benign user folder containing ".tmp-" suffix like "dataset.tmp-results" MUST succeed consistently (D-2-03)
        c14 = tmp / "dataset.tmp-results"
        shutil.copytree(source_dataset_dir, c14)
        load_and_verify_dataset(c14)
        results.append({"case": "benign_tmp_results_dir_accepted", "rejected_code": "ACCEPTED_AS_EXPECTED"})

    return results


def run_ppo_negative_tests(
    ppo_dir: Path,
    *,
    on_tick: Optional[Callable[[str], None]] = None,
) -> List[Dict[str, str]]:
    from npy_io import parse_npy_bytes

    results: List[Dict[str, str]] = []
    if on_tick is not None:
        on_tick("neg_ppo:start")

    def _expect_rejected(case_name: str, target_dir: Path, expected_codes: tuple[str, ...]) -> str:
        return _expect_rejected_case(case_name, target_dir, expected_codes, on_tick=on_tick)
    with tempfile.TemporaryDirectory(prefix="m204-pponeg-") as tmp_root:
        tmp = Path(tmp_root)

        def _write_records(d: Path, sm: Dict[str, Any], recs: List[Dict[str, Any]]) -> None:
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()

        ds_ppo = load_and_verify_dataset(ppo_dir)
        sh_ppo = ds_ppo.shards[0]
        valid_row = next(i for i in range(sh_ppo.sample_count) if sh_ppo.arrays["ppo_valid_step"].data[i] == 1 and sh_ppo.arrays["ppo_done"].data[i] == 0)
        done_row = next(i for i in range(sh_ppo.sample_count) if sh_ppo.arrays["ppo_done"].data[i] == 1)
        # Prefer natural soft_timeout fault if present, else use any deterministic fallback fault row.
        soft_candidates = [
            i for i in range(sh_ppo.sample_count)
            if sh_ppo.arrays["is_soft_timeout"].data[i] == 1 and sh_ppo.arrays["ppo_has_value_estimate"].data[i] == 0
        ]
        fault_row = (
            soft_candidates[0]
            if soft_candidates
            else next(
                i for i in range(sh_ppo.sample_count)
                if sh_ppo.arrays["is_fallback"].data[i] == 1 and sh_ppo.arrays["ppo_has_value_estimate"].data[i] == 0
            )
        )

        # 1. Out-of-bounds ppo_next_obs_index
        p1 = tmp / "neg_ppo_oob_next"
        shutil.copytree(ppo_dir, p1)
        def _tamper_oob(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                nxt = list(parse_npy_bytes(zin.read("ppo_next_obs_index.npy"), "nxt").data)
            nxt[valid_row] = 99999
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_next_obs_index.npy", encode_npy_bytes("<i4", (len(nxt),), nxt))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["ppo_next_obs_index"] = 99999
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(p1, _tamper_oob)
        c1 = _expect_rejected("ppo_oob_next", p1, ("INVALID_PPO_TRANSITION",))
        results.append({"case": "ppo_oob_next", "rejected_code": c1})

        # 2. ppo_done=1 without terminal settlement
        p2 = tmp / "neg_ppo_missing_settlement"
        shutil.copytree(ppo_dir, p2)
        def _tamper_done(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                term_arr = list(parse_npy_bytes(zin.read("has_terminal_settlement.npy"), "term").data)
                score_arr = list(parse_npy_bytes(zin.read("round_terminal_score.npy"), "score").data)
                delta_arr = list(parse_npy_bytes(zin.read("round_score_delta_norm.npy"), "dn").data)
            term_arr[done_row] = 0
            score_arr[done_row] = 0.0
            delta_arr[done_row] = 0.0
            _repack_npz_with_override(npz, "has_terminal_settlement.npy", encode_npy_bytes("|u1", (len(term_arr),), term_arr))
            _repack_npz_with_override(npz, "round_terminal_score.npy", encode_npy_bytes("<f4", (len(score_arr),), score_arr))
            new_sha, new_sz = _repack_npz_with_override(npz, "round_score_delta_norm.npy", encode_npy_bytes("<f4", (len(delta_arr),), delta_arr))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[done_row]["terminal"] = False
            recs[done_row]["seat_final_score"] = 0.0
            recs[done_row]["seat_score_delta_norm"] = 0.0
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(p2, _tamper_done)
        c2 = _expect_rejected("ppo_missing_done_settlement", p2, ("UNSETTLED_TERMINAL_MISMATCH", "EPISODE_SETTLEMENT_CONFLICT"))
        results.append({"case": "ppo_missing_done_settlement", "rejected_code": c2})

        # 3. Post-fault row still marked ppo_valid_step=1
        p3 = tmp / "neg_ppo_post_fault_valid"
        shutil.copytree(ppo_dir, p3)
        def _tamper_post_fault(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                pv = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
            pv[fault_row] = 1
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_valid_step.npy", encode_npy_bytes("|u1", (len(pv),), pv))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            sm["ppo_valid_count"] = int(sm["ppo_valid_count"]) + 1
            m["counts"]["ppo_valid_steps"] = int(m["counts"]["ppo_valid_steps"]) + 1
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[fault_row]["ppo_valid_step"] = True
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(p3, _tamper_post_fault)
        c3 = _expect_rejected("ppo_post_fault_valid", p3, ("FAULT_STEP_ELIGIBLE", "INVALID_FALLBACK_POLICY_ROW", "INVALID_PPO_STEP_SOURCE", "UNTRUNCATED_FAULT_STEP"))
        results.append({"case": "ppo_post_fault_valid", "rejected_code": c3})

        # 4. Self-loop + fabricated bootstrap=123 / reward=44
        p4 = tmp / "neg_ppo_self_loop_fabricated"
        shutil.copytree(ppo_dir, p4)
        def _tamper_self_loop(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                nxt = list(parse_npy_bytes(zin.read("ppo_next_obs_index.npy"), "nxt").data)
                boot = list(parse_npy_bytes(zin.read("ppo_bootstrap_value.npy"), "boot").data)
                rew = list(parse_npy_bytes(zin.read("ppo_reward.npy"), "rew").data)
            nxt[valid_row] = valid_row
            boot[valid_row] = 123.0
            rew[valid_row] = 44.0
            _repack_npz_with_override(npz, "ppo_next_obs_index.npy", encode_npy_bytes("<i4", (len(nxt),), nxt))
            _repack_npz_with_override(npz, "ppo_bootstrap_value.npy", encode_npy_bytes("<f4", (len(boot),), boot))
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_reward.npy", encode_npy_bytes("<f4", (len(rew),), rew))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[valid_row]["ppo_next_obs_index"] = valid_row
            recs[valid_row]["ppo_bootstrap_value"] = 123.0
            recs[valid_row]["ppo_reward"] = 44.0
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(p4, _tamper_self_loop)
        c4 = _expect_rejected("ppo_self_loop_fabricated_bootstrap", p4, ("INVALID_PPO_REWARD", "INVALID_PPO_TRANSITION", "INVALID_PPO_BOOTSTRAP"))
        results.append({"case": "ppo_self_loop_fabricated_bootstrap", "rejected_code": c4})

        # 5. Terminal reward conflicts with authoritative final_scores[seat] (D-2-02)
        p5 = tmp / "neg_terminal_reward_conflicts"
        shutil.copytree(ppo_dir, p5)
        def _tamper_term_rew(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                ts = list(parse_npy_bytes(zin.read("round_terminal_score.npy"), "ts").data)
                dn = list(parse_npy_bytes(zin.read("round_score_delta_norm.npy"), "dn").data)
                rw = list(parse_npy_bytes(zin.read("ppo_reward.npy"), "rw").data)
            ts[done_row] = 75000.0
            dn[done_row] = 1.0
            rw[done_row] = 1.0
            _repack_npz_with_override(npz, "round_terminal_score.npy", encode_npy_bytes("<f4", (len(ts),), ts))
            _repack_npz_with_override(npz, "round_score_delta_norm.npy", encode_npy_bytes("<f4", (len(dn),), dn))
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_reward.npy", encode_npy_bytes("<f4", (len(rw),), rw))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[done_row]["seat_final_score"] = 75000.0
            recs[done_row]["seat_score_delta_norm"] = 1.0
            recs[done_row]["ppo_reward"] = 1.0
            rec_bytes = ("\n".join(json.dumps(r) for r in recs) + "\n").encode("utf-8")
            (d / sm["records_path"]).write_bytes(rec_bytes)
            sm["records_sha256"] = hashlib.sha256(rec_bytes).hexdigest()
        _rewrite_manifest_with_shard_rehash(p5, _tamper_term_rew)
        c5 = _expect_rejected("terminal_reward_conflicts_with_settlement", p5, ("SETTLEMENT_SCORE_MISMATCH",))
        results.append({"case": "terminal_reward_conflicts_with_settlement", "rejected_code": c5})

        # 6. Multi-fault coexistence: deterministically construct soft_timeout + fallback + rejected
        #    on fault_row (same seat truncation boundary) and verify readable zero-eligibility diagnostics (D-2-04 / D-3-01).
        p6 = tmp / "pos_soft_timeout_fallback_rejected_diagnostic"
        shutil.copytree(ppo_dir, p6)
        diag_row = fault_row
        def _soft_rej_valid_diag(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                aa = list(parse_npy_bytes(zin.read("authoritative_accepted.npy"), "aa").data)
                rj = list(parse_npy_bytes(zin.read("is_rejected.npy"), "rj").data)
                fb = list(parse_npy_bytes(zin.read("is_fallback.npy"), "fb").data)
                st = list(parse_npy_bytes(zin.read("is_soft_timeout.npy"), "st").data)
                dc = list(parse_npy_bytes(zin.read("decision_status_code.npy"), "dc").data)
                hlp = list(parse_npy_bytes(zin.read("ppo_has_behavior_log_prob.npy"), "hlp").data)
                lp = list(parse_npy_bytes(zin.read("ppo_behavior_log_prob.npy"), "lp").data)
                hv = list(parse_npy_bytes(zin.read("ppo_has_value_estimate.npy"), "hv").data)
                ve = list(parse_npy_bytes(zin.read("ppo_value_estimate.npy"), "ve").data)
            if st[diag_row] == 0:
                m["counts"]["soft_timeout_samples"] = int(m["counts"].get("soft_timeout_samples", 0)) + 1
            if rj[diag_row] == 0:
                m["counts"]["rejected_samples"] = int(m["counts"].get("rejected_samples", 0)) + 1
            aa[diag_row] = 0
            rj[diag_row] = 1
            fb[diag_row] = 1
            st[diag_row] = 1
            dc[diag_row] = 4  # soft_timeout priority
            hlp[diag_row] = 0
            lp[diag_row] = 0.0
            hv[diag_row] = 0
            ve[diag_row] = 0.0
            _repack_npz_with_override(npz, "authoritative_accepted.npy", encode_npy_bytes("|u1", (len(aa),), aa))
            _repack_npz_with_override(npz, "is_rejected.npy", encode_npy_bytes("|u1", (len(rj),), rj))
            _repack_npz_with_override(npz, "is_fallback.npy", encode_npy_bytes("|u1", (len(fb),), fb))
            _repack_npz_with_override(npz, "is_soft_timeout.npy", encode_npy_bytes("|u1", (len(st),), st))
            _repack_npz_with_override(npz, "decision_status_code.npy", encode_npy_bytes("<i4", (len(dc),), dc))
            _repack_npz_with_override(npz, "ppo_has_behavior_log_prob.npy", encode_npy_bytes("|u1", (len(hlp),), hlp))
            _repack_npz_with_override(npz, "ppo_behavior_log_prob.npy", encode_npy_bytes("<f4", (len(lp),), lp))
            _repack_npz_with_override(npz, "ppo_has_value_estimate.npy", encode_npy_bytes("|u1", (len(hv),), hv))
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_value_estimate.npy", encode_npy_bytes("<f4", (len(ve),), ve))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[diag_row]["policy_kind"] = "fallback"
            recs[diag_row]["decision_status"] = "soft_timeout"
            recs[diag_row]["authoritative_accepted"] = False
            recs[diag_row]["receipt_status"] = "Rejected"
            recs[diag_row]["is_fallback"] = True
            recs[diag_row]["is_soft_timeout"] = True
            recs[diag_row]["is_rejected"] = True
            recs[diag_row]["ppo_has_behavior_log_prob"] = False
            recs[diag_row]["ppo_behavior_log_prob"] = None
            recs[diag_row]["ppo_has_value_estimate"] = False
            recs[diag_row]["ppo_value_estimate"] = None
            _write_records(d, sm, recs)
        _rewrite_manifest_with_shard_rehash(p6, _soft_rej_valid_diag)
        ds_p6 = load_and_verify_dataset(p6)
        r_p6 = ds_p6.shards[0].records[diag_row]
        if not (r_p6["is_soft_timeout"] and r_p6["is_fallback"] and r_p6["is_rejected"] and not r_p6["bc_eligible"] and not r_p6["ppo_valid_step"]):
            raise AssertionError("Multi-fault soft_timeout+rejected row lost flags or gained eligibility")
        ppo_p6_report = build_ppo_trajectories(ds_p6)
        target_ep_seat_key = f"{r_p6['episode_id']}:s{r_p6['seat']}"
        if target_ep_seat_key not in ppo_p6_report.truncation_reasons:
            raise AssertionError(f"Expected truncation entry for {target_ep_seat_key} in {ppo_p6_report.truncation_reasons}")
        results.append({"case": "soft_fallback_authoritatively_rejected_diagnostic_accepted", "rejected_code": "ACCEPTED_DIAGNOSTIC_ZERO_ELIG"})

        # 7. Negative: multi-fault (soft_timeout + rejected) marked eligible -> REJECTED (D-2-04 / D-3-01)
        p7 = tmp / "neg_fault_combo_marked_eligible"
        shutil.copytree(p6, p7)
        def _tamper_eligible_combo(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                pv = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
            pv[diag_row] = 1
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_valid_step.npy", encode_npy_bytes("|u1", (len(pv),), pv))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            sm["ppo_valid_count"] = int(sm["ppo_valid_count"]) + 1
            m["counts"]["ppo_valid_steps"] = int(m["counts"]["ppo_valid_steps"]) + 1
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[diag_row]["ppo_valid_step"] = True
            _write_records(d, sm, recs)
        _rewrite_manifest_with_shard_rehash(p7, _tamper_eligible_combo)
        c7 = _expect_rejected("fault_combo_marked_eligible", p7, ("FAULT_STEP_ELIGIBLE",))
        results.append({"case": "fault_combo_marked_eligible", "rejected_code": c7})

        # 8. Capacity overflow + fallback + rejected diagnostic row -> readable with zero eligibility,
        #    and negative if marked eligible (D-2-04).
        p8 = tmp / "pos_capacity_overflow_rejected_diagnostic"
        shutil.copytree(ppo_dir, p8)
        def _cap_ovf_rej(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                aa = list(parse_npy_bytes(zin.read("authoritative_accepted.npy"), "aa").data)
                rj = list(parse_npy_bytes(zin.read("is_rejected.npy"), "rj").data)
                fb = list(parse_npy_bytes(zin.read("is_fallback.npy"), "fb").data)
                st = list(parse_npy_bytes(zin.read("is_soft_timeout.npy"), "st").data)
                dc = list(parse_npy_bytes(zin.read("decision_status_code.npy"), "dc").data)
            if rj[diag_row] == 0:
                m["counts"]["rejected_samples"] = int(m["counts"].get("rejected_samples", 0)) + 1
            if st[diag_row] == 1:
                m["counts"]["soft_timeout_samples"] = max(0, int(m["counts"].get("soft_timeout_samples", 0)) - 1)
            aa[diag_row] = 0
            rj[diag_row] = 1
            fb[diag_row] = 1
            st[diag_row] = 0
            dc[diag_row] = 7  # capacity_overflow_fallback
            _repack_npz_with_override(npz, "authoritative_accepted.npy", encode_npy_bytes("|u1", (len(aa),), aa))
            _repack_npz_with_override(npz, "is_rejected.npy", encode_npy_bytes("|u1", (len(rj),), rj))
            _repack_npz_with_override(npz, "is_fallback.npy", encode_npy_bytes("|u1", (len(fb),), fb))
            _repack_npz_with_override(npz, "is_soft_timeout.npy", encode_npy_bytes("|u1", (len(st),), st))
            new_sha, new_sz = _repack_npz_with_override(npz, "decision_status_code.npy", encode_npy_bytes("<i4", (len(dc),), dc))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[diag_row]["policy_kind"] = "fallback"
            recs[diag_row]["decision_status"] = "capacity_overflow_fallback"
            recs[diag_row]["authoritative_accepted"] = False
            recs[diag_row]["receipt_status"] = "Rejected"
            recs[diag_row]["is_fallback"] = True
            recs[diag_row]["is_soft_timeout"] = False
            recs[diag_row]["is_capacity_overflow"] = True
            recs[diag_row]["is_rejected"] = True
            _write_records(d, sm, recs)
        _rewrite_manifest_with_shard_rehash(p8, _cap_ovf_rej)
        ds_p8 = load_and_verify_dataset(p8)
        r_p8 = ds_p8.shards[0].records[diag_row]
        if not (r_p8["is_capacity_overflow"] and r_p8["is_fallback"] and r_p8["is_rejected"] and not r_p8["bc_eligible"] and not r_p8["ppo_valid_step"]):
            raise AssertionError("Multi-fault capacity_overflow+rejected row lost flags or gained eligibility")
        results.append({"case": "capacity_overflow_rejected_diagnostic_accepted", "rejected_code": "ACCEPTED_DIAGNOSTIC_ZERO_ELIG"})

        p9 = tmp / "neg_capacity_overflow_marked_eligible"
        shutil.copytree(p8, p9)
        def _tamper_cap_elig(d: Path, m: Dict[str, Any]) -> None:
            sm = m["shards"][0]
            npz = d / sm["npz_path"]
            with zipfile.ZipFile(npz, "r") as zin:
                pv = list(parse_npy_bytes(zin.read("ppo_valid_step.npy"), "pv").data)
            pv[diag_row] = 1
            new_sha, new_sz = _repack_npz_with_override(npz, "ppo_valid_step.npy", encode_npy_bytes("|u1", (len(pv),), pv))
            sm["sha256"] = new_sha
            sm["byte_size"] = new_sz
            sm["ppo_valid_count"] = int(sm["ppo_valid_count"]) + 1
            m["counts"]["ppo_valid_steps"] = int(m["counts"]["ppo_valid_steps"]) + 1
            recs = [json.loads(ln) for ln in (d / sm["records_path"]).read_text(encoding="utf-8").splitlines() if ln.strip()]
            recs[diag_row]["ppo_valid_step"] = True
            _write_records(d, sm, recs)
        _rewrite_manifest_with_shard_rehash(p9, _tamper_cap_elig)
        c9 = _expect_rejected("capacity_overflow_combo_marked_eligible", p9, ("FAULT_STEP_ELIGIBLE",))
        results.append({"case": "capacity_overflow_combo_marked_eligible", "rejected_code": c9})

    return results


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify M2-04 dataset shards, hashes, BC, PPO, and negative rejections.")
    parser.add_argument("--contract-dataset", type=Path, default=None)
    parser.add_argument("--samples-json", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--bc-dataset", type=Path, default=None)
    parser.add_argument("--ppo-fixture-dataset", type=Path, default=None)
    parser.add_argument("--run-negative-tests", action="store_true")
    parser.add_argument("--negative-source-dataset", type=Path, default=None)
    parser.add_argument("--timeout-seconds", type=float, default=0.0)
    parser.add_argument("--heartbeat-seconds", type=float, default=30.0)
    args = parser.parse_args()

    if args.timeout_seconds < 0.0:
        print("ERROR: --timeout-seconds must be >= 0.", file=sys.stderr)
        return 1
    if args.heartbeat_seconds <= 0.0:
        print("ERROR: --heartbeat-seconds must be > 0.", file=sys.stderr)
        return 1

    t0 = time.perf_counter()
    deadline = (t0 + float(args.timeout_seconds)) if float(args.timeout_seconds) > 0.0 else None
    hb_state: Dict[str, float] = {"t0": t0, "last_hb": t0}
    summary: Dict[str, Any] = {"status": "PASS"}

    def _tick(stage: str) -> None:
        _check_deadline_and_heartbeat(
            stage,
            deadline=deadline,
            timeout_seconds=args.timeout_seconds,
            heartbeat_seconds=args.heartbeat_seconds,
            hb_state=hb_state,
        )

    try:
        if args.contract_dataset is not None:
            summary["contract_verification"] = verify_contract_samples(
                args.contract_dataset,
                args.samples_json,
                deadline=deadline,
                timeout_seconds=args.timeout_seconds,
                heartbeat_seconds=args.heartbeat_seconds,
                hb_state=hb_state,
            )

        if args.bc_dataset is not None:
            summary["bc_verification"] = verify_bc_dataset(
                args.bc_dataset,
                timeout_seconds=args.timeout_seconds,
                heartbeat_seconds=args.heartbeat_seconds,
                deadline=deadline,
                hb_state=hb_state,
            )

        if args.ppo_fixture_dataset is not None:
            summary["ppo_fixture_verification"] = verify_ppo_fixture(
                args.ppo_fixture_dataset,
                deadline=deadline,
                timeout_seconds=args.timeout_seconds,
                heartbeat_seconds=args.heartbeat_seconds,
                hb_state=hb_state,
            )

        if args.run_negative_tests:
            neg_src = args.negative_source_dataset or args.bc_dataset or args.contract_dataset
            if neg_src is None:
                raise SystemExit("--run-negative-tests requires --negative-source-dataset or --bc-dataset/--contract-dataset")
            neg_results = run_negative_tests(neg_src, on_tick=_tick)
            if args.ppo_fixture_dataset is not None:
                neg_results.extend(run_ppo_negative_tests(args.ppo_fixture_dataset, on_tick=_tick))
            summary["negative_rejections"] = neg_results

        _tick("pre_stdout_emit")
    except TimeoutError as exc:
        print(f"ERROR: TIMEOUT: {exc}", file=sys.stderr)
        return 1

    print(json.dumps(summary, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
