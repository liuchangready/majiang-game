"""Reproducible fixed-random-weight FP32 ONNX preflight model exporter for M2-05.

Exports a representative small FP32 network covering:
  - 34-tile-type suit-isolated 1D-Conv stem & ResNet blocks (Man 0..8, Sou 9..17, Pin 18..26, Honors 27..33)
  - L3 FiLM conditioning from character_style [B, 5]
  - Lightweight Multi-Head Self-Attention across the 34 tile types
  - L2 Cheat residual adapter from cheat_context [B, 20]
  - Head 1: Ordinary candidate scoring (legal_action_features [B, 48, 24] + float32 legal_action_mask [B, 48])
  - Head 2: Cheat candidate Pointer / Cross-Attention (cheat_option_features [B, 65, 28] + float32 cheat_option_mask [B, 65])
  - Head 3: Training value head (value [B, 1])

RANDOM WEIGHTS ONLY — FOR PIPELINE & EDGE-DEVICE PREFLIGHT VERIFICATION.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import struct
import sys
import tempfile
from collections import Counter
from pathlib import Path
from typing import Any, Dict, List, Tuple

import numpy as np
import onnx
import onnxruntime as ort
import torch
import torch.nn as nn
import torch.nn.functional as F

MASKED_LOGIT_VALUE = -1000.0
DEFAULT_SEED = 20261201
DEFAULT_OPSET = 17
ABS_TOLERANCE = 1e-4
REL_TOLERANCE = 1e-4

INPUT_SPECS: List[Tuple[str, Tuple[int, ...]]] = [
    ("board_features", (76, 34)),
    ("legal_action_features", (48, 24)),
    ("legal_action_mask", (48,)),
    ("cheat_context", (20,)),
    ("character_style", (5,)),
    ("cheat_option_features", (65, 28)),
    ("cheat_option_mask", (65,)),
]

OUTPUT_SPECS: List[Tuple[str, Tuple[int, ...]]] = [
    ("ordinary_logits", (48,)),
    ("cheat_logits", (65,)),
    ("value", (1,)),
]


class SuitIsolatedConv1d(nn.Module):
    """Suit-isolated 1D convolution over the 34-tile-type axis (no cross-suit bleeding)."""

    def __init__(self, in_channels: int, out_channels: int) -> None:
        super().__init__()
        self.man_conv = nn.Conv1d(in_channels, out_channels, kernel_size=3, padding=1)
        self.sou_conv = nn.Conv1d(in_channels, out_channels, kernel_size=3, padding=1)
        self.pin_conv = nn.Conv1d(in_channels, out_channels, kernel_size=3, padding=1)
        self.honor_conv = nn.Conv1d(in_channels, out_channels, kernel_size=1, padding=0)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        # Strict TileId.TypeIndex partition: Man [0:9], Sou [9:18], Pin [18:27], Wind+Dragon [27:34]
        man = self.man_conv(x[:, :, 0:9])
        sou = self.sou_conv(x[:, :, 9:18])
        pin = self.pin_conv(x[:, :, 18:27])
        honor = self.honor_conv(x[:, :, 27:34])
        return torch.cat([man, sou, pin, honor], dim=2)


class SuitIsolatedResBlock(nn.Module):
    """1D-ResNet block with suit-isolated convolutions and FiLM style conditioning."""

    def __init__(self, channels: int, style_dim: int) -> None:
        super().__init__()
        self.conv1 = SuitIsolatedConv1d(channels, channels)
        self.conv2 = SuitIsolatedConv1d(channels, channels)
        self.film = nn.Linear(style_dim, channels * 2)
        self.channels = channels

    def forward(self, x: torch.Tensor, style: torch.Tensor) -> torch.Tensor:
        h = F.relu(self.conv1(x))
        h = self.conv2(h)
        film_params = self.film(style)
        gamma = film_params[:, 0 : self.channels].unsqueeze(-1)
        beta = film_params[:, self.channels : self.channels * 2].unsqueeze(-1)
        h = h * (1.0 + 0.1 * gamma) + 0.1 * beta
        return F.relu(x + h)


class LightweightSelfAttentionBlock(nn.Module):
    """Explicit ONNX/Sentis-friendly Multi-Head Self-Attention + FFN over 34 tile tokens."""

    def __init__(self, d_model: int, num_heads: int, ffn_dim: int) -> None:
        super().__init__()
        if d_model % num_heads != 0:
            raise ValueError("d_model must be divisible by num_heads")
        self.d_model = d_model
        self.num_heads = num_heads
        self.d_head = d_model // num_heads
        self.scale = 1.0 / math.sqrt(float(self.d_head))

        self.q_proj = nn.Linear(d_model, d_model)
        self.k_proj = nn.Linear(d_model, d_model)
        self.v_proj = nn.Linear(d_model, d_model)
        self.out_proj = nn.Linear(d_model, d_model)
        self.norm1 = nn.LayerNorm(d_model)
        self.ffn1 = nn.Linear(d_model, ffn_dim)
        self.ffn2 = nn.Linear(ffn_dim, d_model)
        self.norm2 = nn.LayerNorm(d_model)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        # x: [B, 34, D]
        q = self.q_proj(x).reshape(-1, 34, self.num_heads, self.d_head).transpose(1, 2)
        k = self.k_proj(x).reshape(-1, 34, self.num_heads, self.d_head).transpose(1, 2)
        v = self.v_proj(x).reshape(-1, 34, self.num_heads, self.d_head).transpose(1, 2)

        scores = torch.matmul(q, k.transpose(2, 3)) * self.scale
        attn = F.softmax(scores, dim=-1)
        ctx = torch.matmul(attn, v)
        ctx = ctx.transpose(1, 2).reshape(-1, 34, self.d_model)
        x = self.norm1(x + self.out_proj(ctx))
        ffn_out = self.ffn2(F.relu(self.ffn1(x)))
        return self.norm2(x + ffn_out)


class MahjongV5Policy(nn.Module):
    """V5 candidate policies and PPO value with a replaceable board encoder."""

    def __init__(self, *, center_ordinary_logits: bool = False) -> None:
        super().__init__()
        self.center_ordinary_logits = center_ordinary_logits

    def _init_policy_heads(self, d_state: int) -> None:
        # L2 Cheat Residual Adapter
        self.cheat_adapter_in = nn.Linear(d_state + 20, 64)
        self.cheat_adapter_out = nn.Linear(64, d_state)

        # Head 1: Ordinary Candidate Scoring
        self.ord_act_proj = nn.Linear(24, 64)
        self.ord_ctx_proj = nn.Linear(d_state, 64)
        self.ord_scorer = nn.Linear(64, 1)

        # Head 2: Cheat Pointer / Cross-Attention
        self.cheat_q_proj = nn.Linear(d_state, 64)
        self.cheat_k_proj = nn.Linear(28, 64)
        self.cheat_pair_bias = nn.Linear(64, 1)

        # Head 3: Value
        self.value_head = nn.Linear(d_state, 1)

    def encode_board(self, board: torch.Tensor, style: torch.Tensor) -> torch.Tensor:
        raise NotImplementedError

    def forward(
        self,
        board_features: torch.Tensor,
        legal_action_features: torch.Tensor,
        legal_action_mask: torch.Tensor,
        cheat_context: torch.Tensor,
        character_style: torch.Tensor,
        cheat_option_features: torch.Tensor,
        cheat_option_mask: torch.Tensor,
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        h_board = self.encode_board(board_features, character_style)

        # 3. Cheat context residual adapter
        cheat_in = torch.cat([h_board, cheat_context], dim=-1)
        h_state = h_board + self.cheat_adapter_out(F.relu(self.cheat_adapter_in(cheat_in)))

        # 4. Head 1: Ordinary candidate scoring
        ord_act = F.relu(self.ord_act_proj(legal_action_features))
        ord_ctx = self.ord_ctx_proj(h_state).unsqueeze(1)
        ord_hidden = F.relu(ord_act + ord_ctx)
        if self.center_ordinary_logits:
            # Subtract one shared anchor before the projection to avoid rounding large common scores.
            ord_hidden = ord_hidden - ord_hidden[:, :1, :]
        raw_ord = self.ord_scorer(ord_hidden).squeeze(-1)
        ordinary_logits = raw_ord * legal_action_mask + (1.0 - legal_action_mask) * MASKED_LOGIT_VALUE

        # 5. Head 2: Cheat pointer / cross-attention
        q = self.cheat_q_proj(h_state).unsqueeze(1)  # [B, 1, 64]
        k = self.cheat_k_proj(cheat_option_features)  # [B, 65, 64]
        attn_logits = torch.matmul(q, k.transpose(1, 2)).squeeze(1) * 0.125
        pair_logits = self.cheat_pair_bias(F.relu(k + q)).squeeze(-1)
        raw_cheat = attn_logits + pair_logits
        cheat_logits = raw_cheat * cheat_option_mask + (1.0 - cheat_option_mask) * MASKED_LOGIT_VALUE

        # 6. Head 3: Value
        value = self.value_head(h_state)
        return ordinary_logits, cheat_logits, value



class MahjongPreflightSmallNet(MahjongV5Policy):
    """Original small model used by M2-05 and historical L1 checkpoints."""

    def __init__(
        self,
        channels: int = 64,
        d_state: int = 128,
        num_res_blocks: int = 2,
        num_attn_blocks: int = 2,
        *,
        center_ordinary_logits: bool = False,
    ) -> None:
        super().__init__(center_ordinary_logits=center_ordinary_logits)
        self.channels = channels
        self.d_state = d_state
        self.num_res_blocks = num_res_blocks
        self.num_attn_blocks = num_attn_blocks
        self.attn_heads = 2
        self.stem = SuitIsolatedConv1d(76, channels)
        self.res_blocks = nn.ModuleList(
            [SuitIsolatedResBlock(channels, 5) for _ in range(num_res_blocks)]
        )
        self.pos_embed = nn.Parameter(torch.randn(1, 34, channels) * 0.05)
        self.attn_blocks = nn.ModuleList(
            [LightweightSelfAttentionBlock(channels, num_heads=2, ffn_dim=channels * 2) for _ in range(num_attn_blocks)]
        )
        self.board_pool_proj = nn.Linear(channels, d_state)
        self._init_policy_heads(d_state)

    def encode_board(self, board_features: torch.Tensor, character_style: torch.Tensor) -> torch.Tensor:
        # 1. Suit-isolated stem + 1D-ResNet + FiLM
        x = F.relu(self.stem(board_features))
        for block in self.res_blocks:
            x = block(x, character_style)

        # 2. 34-tile-type Self-Attention
        tokens = x.transpose(1, 2) + self.pos_embed
        for attn in self.attn_blocks:
            tokens = attn(tokens)
        pooled = tokens.mean(dim=1)
        return F.relu(self.board_pool_proj(pooled))


class SharedSuitStem(nn.Module):
    """One shared convolution kernel with the V5 suit boundaries at its input."""

    def __init__(self, channels: int) -> None:
        super().__init__()
        self.conv = nn.Conv1d(76, channels, 3, padding=1, bias=False)

    def forward(self, board: torch.Tensor) -> torch.Tensor:
        # A one-tile zero separator prevents the radius-one stem from seeing another suit.
        separator = torch.zeros_like(board[:, :, :1])
        separated = torch.cat((
            board[:, :, :9], separator,
            board[:, :, 9:18], separator,
            board[:, :, 18:27], separator,
            board[:, :, 27:],
        ), dim=-1)
        encoded = self.conv(separated)
        return torch.cat((
            encoded[:, :, :9], encoded[:, :, 10:19],
            encoded[:, :, 20:29], encoded[:, :, 30:],
        ), dim=-1)


class MortalChannelAttentionBlock(nn.Module):
    """Pre-activation 1D residual block gated by mean and max tile features."""

    def __init__(self, channels: int) -> None:
        super().__init__()
        self.norm1 = nn.BatchNorm1d(channels, eps=1e-3, momentum=0.01)
        self.conv1 = nn.Conv1d(channels, channels, 3, padding=1, bias=False)
        self.norm2 = nn.BatchNorm1d(channels, eps=1e-3, momentum=0.01)
        self.conv2 = nn.Conv1d(channels, channels, 3, padding=1, bias=False)
        self.channel_gate = nn.Sequential(
            nn.Linear(channels, channels // 16),
            nn.Mish(),
            nn.Linear(channels // 16, channels),
        )
        nn.init.zeros_(self.channel_gate[0].bias)
        nn.init.zeros_(self.channel_gate[2].bias)

    def forward(self, features: torch.Tensor) -> torch.Tensor:
        residual = self.conv1(F.mish(self.norm1(features)))
        residual = self.conv2(F.mish(self.norm2(residual)))
        mean_gate = self.channel_gate(residual.mean(dim=-1))
        max_gate = self.channel_gate(residual.amax(dim=-1))
        gate = torch.sigmoid(mean_gate + max_gate).unsqueeze(-1)
        return features + residual * gate


class MortalS42V5Net(MahjongV5Policy):
    """Mortal v4 residual board encoder at S42 width/depth, adapted to V5 tensors."""

    channels = 192
    num_res_blocks = 40
    d_state = 1024
    readout_channels = 32
    num_attn_blocks = 0
    attn_heads = 0

    def __init__(self, *, center_ordinary_logits: bool = False) -> None:
        super().__init__(center_ordinary_logits=center_ordinary_logits)
        self.stem = SharedSuitStem(self.channels)
        self.res_blocks = nn.Sequential(*(MortalChannelAttentionBlock(self.channels) for _ in range(self.num_res_blocks)))
        self.readout_norm = nn.BatchNorm1d(self.channels, eps=1e-3, momentum=0.01)
        self.readout_conv = nn.Conv1d(self.channels, self.readout_channels, 3, padding=1)
        self.state_proj = nn.Linear(self.readout_channels * 34, self.d_state)
        self.style_proj = nn.Linear(5, self.d_state, bias=False)
        self._init_policy_heads(self.d_state)

    def encode_board(self, board_features: torch.Tensor, character_style: torch.Tensor) -> torch.Tensor:
        features = self.res_blocks(self.stem(board_features))
        features = F.mish(self.readout_conv(F.mish(self.readout_norm(features))))
        return F.mish(self.state_proj(features.flatten(start_dim=1)) + self.style_proj(character_style))


LEGACY_ARCHITECTURE = "MahjongPreflightSmallNet"
MORTAL_S42_ARCHITECTURE = "MortalS42V5Net"


def build_policy_model(architecture: str, *, center_ordinary_logits: bool = False) -> MahjongV5Policy:
    if architecture == LEGACY_ARCHITECTURE:
        return MahjongPreflightSmallNet(center_ordinary_logits=center_ordinary_logits)
    if architecture == MORTAL_S42_ARCHITECTURE:
        return MortalS42V5Net(center_ordinary_logits=center_ordinary_logits)
    raise ValueError(f"Unsupported L1 architecture: {architecture!r}")


def model_config_dict(model: MahjongV5Policy) -> Dict[str, Any]:
    return {
        "arch": type(model).__name__,
        "channels": model.channels,
        "d_state": model.d_state,
        "num_res_blocks": model.num_res_blocks,
        "num_attn_blocks": model.num_attn_blocks,
        "attn_heads": model.attn_heads,
        "masked_logit_value": MASKED_LOGIT_VALUE,
        "parameter_count": sum(p.numel() for p in model.parameters()),
    }


def build_checkpoint_model(config: Any, *, center_ordinary_logits: bool = False) -> MahjongV5Policy:
    if not isinstance(config, dict):
        raise ValueError("Checkpoint model_config must be a dictionary.")
    model = build_policy_model(config.get("arch"), center_ordinary_logits=center_ordinary_logits)
    expected = model_config_dict(model)
    if config != expected:
        raise ValueError(f"Checkpoint model_config={config!r} != {expected!r}")
    return model


def trained_architecture_manifest(model: MahjongV5Policy) -> Dict[str, Any]:
    config = model_config_dict(model)
    manifest = {
        "parameter_count": config["parameter_count"],
        "suit_partition_type_index": {
            "man": [0, 9],
            "sou": [9, 18],
            "pin": [18, 27],
            "honor": [27, 34],
        },
        "stem_channels": config["channels"],
        "res_blocks": config["num_res_blocks"],
        "attn_blocks": config["num_attn_blocks"],
        "attn_heads": config["attn_heads"],
        "state_dim": config["d_state"],
        "masked_logit_value": MASKED_LOGIT_VALUE,
    }
    if isinstance(model, MortalS42V5Net):
        manifest.update(arch=config["arch"], channel_attention_blocks=model.num_res_blocks)
    return manifest


def begin_ppo_updates(model: MahjongV5Policy) -> None:
    model.train()
    # Keep behavior-policy normalization independent of each shuffled PPO minibatch.
    for layer in model.modules():
        if isinstance(layer, nn.BatchNorm1d):
            layer.eval()


def batched_policy_forward(
    model: MahjongV5Policy,
    inputs: Tuple[torch.Tensor, ...],
    batch_size: int = 128,
) -> Tuple[torch.Tensor, torch.Tensor]:
    """Bound pre-update activation memory for large rollouts."""
    policies, values = [], []
    for start in range(0, inputs[0].shape[0], batch_size):
        policy, _, value = model(*(tensor[start : start + batch_size] for tensor in inputs))
        policies.append(policy)
        values.append(value)
    return torch.cat(policies), torch.cat(values)


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    return sha256_bytes(path.read_bytes())


def canonicalize_f32(arr: np.ndarray) -> np.ndarray:
    out = np.array(arr, dtype="<f4", copy=True, order="C")
    out[out == 0.0] = np.float32(0.0)
    return out


def decode_sample_tensor(entry: Dict[str, Any]) -> np.ndarray:
    shape = tuple(int(d) for d in entry["shape"])
    encoding = entry["encoding"]
    if encoding == "dense_1d":
        arr = np.array(entry["values"], dtype="<f4").reshape(shape)
    elif encoding == "sparse_nonzero_2d":
        arr = np.zeros(shape, dtype="<f4")
        for r, c, v in entry["non_zero_entries"]:
            arr[int(r), int(c)] = np.float32(v)
    else:
        raise ValueError(f"Unsupported tensor encoding: {encoding}")
    arr = canonicalize_f32(arr)
    actual_sha = sha256_bytes(arr.tobytes(order="C"))
    expected_sha = entry["dense_float32_le_sha256"]
    if actual_sha != expected_sha:
        raise AssertionError(f"Tensor SHA-256 mismatch: expected={expected_sha} actual={actual_sha}")
    return arr


def build_seeded_model(seed: int) -> MahjongPreflightSmallNet:
    torch.manual_seed(seed)
    np.random.seed(seed)
    model = MahjongPreflightSmallNet()
    model.eval()
    return model


def export_onnx_bytes(model: MahjongV5Policy, opset: int) -> bytes:
    dummy_inputs = tuple(
        torch.zeros((1,) + shape, dtype=torch.float32) for _, shape in INPUT_SPECS
    )
    input_names = [name for name, _ in INPUT_SPECS]
    output_names = [name for name, _ in OUTPUT_SPECS]
    dynamic_axes: Dict[str, Dict[int, str]] = {}
    for name, _ in INPUT_SPECS:
        dynamic_axes[name] = {0: "B"}
    for name, _ in OUTPUT_SPECS:
        dynamic_axes[name] = {0: "B"}

    with tempfile.TemporaryDirectory() as tmpdir:
        tmp_path = Path(tmpdir) / "preflight.onnx"
        with torch.no_grad():
            torch.onnx.export(
                model,
                dummy_inputs,
                str(tmp_path),
                export_params=True,
                opset_version=opset,
                do_constant_folding=True,
                input_names=input_names,
                output_names=output_names,
                dynamic_axes=dynamic_axes,
                dynamo=False,
            )
        loaded = onnx.load(str(tmp_path), load_external_data=True)
        onnx.checker.check_model(loaded)
        # Re-serialize cleanly as a single embedded-initializer protobuf
        single_path = Path(tmpdir) / "preflight_single.onnx"
        onnx.save_model(loaded, str(single_path), save_as_external_data=False)
        return single_path.read_bytes()


def verify_suit_isolation(model: MahjongV5Policy) -> float:
    """Verify Man [0:9] input perturbation produces strictly zero diff on Sou/Pin/Honor stem channels."""
    base = torch.zeros((1, 76, 34), dtype=torch.float32)
    pert = base.clone()
    pert[:, :, 0:9] = 1.0
    with torch.no_grad():
        s0 = model.stem(base)
        s1 = model.stem(pert)
        non_man_diff = float((s1[:, :, 9:] - s0[:, :, 9:]).abs().max().item())
    if non_man_diff != 0.0:
        raise AssertionError(f"Suit isolation failed: non-Man stem diff = {non_man_diff}")
    return non_man_diff


def decode_masked_argmax(logits: np.ndarray, mask: np.ndarray) -> Tuple[int | None, str]:
    assert logits.shape == mask.shape and logits.ndim == 1
    if not np.all(np.isfinite(logits)):
        return None, "NON_FINITE_MODEL_OUTPUT"
    valid = mask == 1.0
    if not np.any(valid):
        return None, "NO_VALID_MASK_SLOT"
    best_idx = -1
    best_val = -float("inf")
    for i in range(logits.shape[0]):
        if mask[i] == 1.0 and (best_idx < 0 or float(logits[i]) > best_val):
            best_idx = i
            best_val = float(logits[i])
    return best_idx, ""


def run_export_and_verify(
    output_dir: Path,
    samples_path: Path,
    manifest_path: Path,
    seed: int,
    opset: int,
) -> None:
    contract_manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    samples_doc = json.loads(samples_path.read_text(encoding="utf-8"))

    model_a = build_seeded_model(seed)
    non_man_diff = verify_suit_isolation(model_a)
    onnx_bytes_a = export_onnx_bytes(model_a, opset)

    model_b = build_seeded_model(seed)
    onnx_bytes_b = export_onnx_bytes(model_b, opset)
    if sha256_bytes(onnx_bytes_a) != sha256_bytes(onnx_bytes_b):
        raise AssertionError("Non-reproducible ONNX export detected between two seeded runs!")

    output_dir.mkdir(parents=True, exist_ok=True)
    onnx_path = output_dir / "mahjong_preflight_v1.onnx"
    onnx_path.write_bytes(onnx_bytes_a)

    onnx_model = onnx.load_from_string(onnx_bytes_a)
    op_counts = Counter(node.op_type for node in onnx_model.graph.node)
    param_count = sum(int(p.numel()) for p in model_a.parameters())

    sess_opts = ort.SessionOptions()
    sess_opts.intra_op_num_threads = 1
    sess_opts.inter_op_num_threads = 1
    ort_sess = ort.InferenceSession(onnx_bytes_a, sess_options=sess_opts, providers=["CPUExecutionProvider"])

    sample_results: List[Dict[str, Any]] = []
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
            pt_ord, pt_cheat, pt_val = model_a(*batched_torch)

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
            diff = float(np.max(np.abs(pt_outs[out_name] - ort_outs[out_name])))
            max_diff_per_output[out_name] = diff
            global_max_diff = max(global_max_diff, diff)
            if diff > ABS_TOLERANCE:
                raise AssertionError(f"PyTorch vs ORT diff exceeded tolerance on {sid}/{out_name}: {diff}")
            if not np.all(np.isfinite(ort_outs[out_name])):
                raise AssertionError(f"Non-finite output on {sid}/{out_name}")

        ord_mask = tensors["legal_action_mask"]
        cheat_mask = tensors["cheat_option_mask"]
        ord_idx, ord_reason = decode_masked_argmax(ort_outs["ordinary_logits"], ord_mask)
        cheat_idx, cheat_reason = decode_masked_argmax(ort_outs["cheat_logits"], cheat_mask)

        # Verify masked slots strictly equal MASKED_LOGIT_VALUE
        for m_val, out_arr, m_name in (
            (ord_mask, ort_outs["ordinary_logits"], "ordinary"),
            (cheat_mask, ort_outs["cheat_logits"], "cheat"),
        ):
            masked_positions = m_val == 0.0
            if np.any(masked_positions):
                masked_max_err = float(np.max(np.abs(out_arr[masked_positions] - MASKED_LOGIT_VALUE)))
                if masked_max_err > ABS_TOLERANCE:
                    raise AssertionError(f"Masked logit drift on {sid}/{m_name}: {masked_max_err}")

        # Verify original candidate mapping
        selected_original_action = None
        selected_original_option_id = None
        if not skip_inf:
            head = exp_dec["head"]
            if head == "ordinary":
                if ord_idx is None or cheat_idx is not None or cheat_reason != "NO_VALID_MASK_SLOT":
                    raise AssertionError(f"Unexpected head selection for ordinary sample {sid}: ord={ord_idx}, cheat={cheat_idx}/{cheat_reason}")
                legal_actions = sample["visible_input"]["LegalActions"]
                selected_original_action = legal_actions[ord_idx]
            elif head == "cheat":
                if cheat_idx is None or ord_idx is not None or ord_reason != "NO_VALID_MASK_SLOT":
                    raise AssertionError(f"Unexpected head selection for cheat sample {sid}: cheat={cheat_idx}, ord={ord_idx}/{ord_reason}")
                if cheat_idx == 0:
                    selected_original_option_id = None  # optional skip
                else:
                    cheat_opts = sample["visible_input"]["CheatOptions"]
                    selected_original_option_id = cheat_opts[cheat_idx - 1]["OptionId"]
        else:
            # S10B / S11 must have no active slots on either head in frozen contract tensors
            if ord_idx is not None or cheat_idx is not None:
                raise AssertionError(f"Skip-inference sample {sid} unexpectedly had valid mask slots!")

        sample_results.append(
            {
                "sample_id": sid,
                "skip_model_inference": skip_inf,
                "expected_head": exp_dec.get("head"),
                "input_sha256": input_sha256,
                "ordinary_active_count": int(np.sum(ord_mask == 1.0)),
                "cheat_active_count": int(np.sum(cheat_mask == 1.0)),
                "ordinary_selected_slot": ord_idx,
                "ordinary_decode_reason": ord_reason,
                "cheat_selected_slot": cheat_idx,
                "cheat_decode_reason": cheat_reason,
                "selected_original_action": selected_original_action,
                "selected_original_option_id": selected_original_option_id,
                "max_abs_diff_pytorch_vs_ort": max_diff_per_output,
                "outputs": {
                    name: {
                        "shape": [int(x) for x in ort_outs[name].shape],
                        "dtype": "float32",
                        "dense_float32_le_sha256": sha256_bytes(ort_outs[name].tobytes(order="C")),
                        "values": [float(v) for v in ort_outs[name].tolist()],
                    }
                    for name, _ in OUTPUT_SPECS
                },
            }
        )

    # Check PAIR-01 hidden-state invariance across outputs as well
    by_id = {r["sample_id"]: r for r in sample_results}
    s9a = by_id["S09A_hidden_state_invariance_world_a"]
    s9b = by_id["S09B_hidden_state_invariance_world_b"]
    for out_name, _ in OUTPUT_SPECS:
        if s9a["outputs"][out_name]["dense_float32_le_sha256"] != s9b["outputs"][out_name]["dense_float32_le_sha256"]:
            raise AssertionError(f"PAIR-01 output invariance mismatch on {out_name}")

    ref_doc = {
        "schema_version": "ai-model-preflight-reference-v1",
        "model_id": "mahjong-preflight-small-fp32-v1",
        "model_sha256": sha256_bytes(onnx_bytes_a),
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
    ref_path = output_dir / "reference_outputs.v1.json"
    ref_bytes = (json.dumps(ref_doc, indent=2) + "\n").encode("utf-8")
    ref_path.write_bytes(ref_bytes)

    manifest_doc = {
        "schema_version": "ai-model-manifest-v1",
        "model_id": "mahjong-preflight-small-fp32-v1",
        "purpose": "preflight_random_weights_only",
        "disclaimer": "Fixed random weights for M2-05 ONNX Runtime / Unity Sentis end-to-end preflight only; does not represent trained gameplay strength or G2 acceptance.",
        "contract": {
            "schema_version": contract_manifest["schema_version"],
            "layout_version": contract_manifest["layout_version"],
            "feature_version": contract_manifest["feature_version"],
            "capability_contract_version": contract_manifest["capability_contract_version"],
            "contract_manifest_sha256": sha256_file(manifest_path),
            "samples_sha256": sha256_file(samples_path),
        },
        "reproducibility": {
            "seed": seed,
            "deterministic_double_export_verified": True,
            "exporter_script": "tools/ai-training/export_preflight_onnx.py",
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
            "file": "mahjong_preflight_v1.onnx",
            "size_bytes": len(onnx_bytes_a),
            "sha256": sha256_bytes(onnx_bytes_a),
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
            "file": "reference_outputs.v1.json",
            "size_bytes": len(ref_bytes),
            "sha256": sha256_bytes(ref_bytes),
            "abs_tol": ABS_TOLERANCE,
            "rel_tol": REL_TOLERANCE,
            "global_max_abs_diff_pytorch_vs_ort": global_max_diff,
        },
    }
    manifest_out_path = output_dir / "model_manifest.v1.json"
    manifest_out_path.write_text(json.dumps(manifest_doc, indent=2) + "\n", encoding="utf-8")

    print(
        f"M205_EXPORT_OK model={onnx_path} bytes={len(onnx_bytes_a)} "
        f"sha256={sha256_bytes(onnx_bytes_a)} params={param_count} "
        f"ops={len(op_counts)} max_pt_ort_diff={global_max_diff:.3e}"
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Export and verify M2-05 preflight FP32 ONNX model.")
    parser.add_argument("--output-dir", type=Path, default=Path("tests/ai-model-preflight-v1"))
    parser.add_argument("--samples-path", type=Path, default=Path("tests/ai-tensor-contract-v1/samples.v1.json"))
    parser.add_argument("--manifest-path", type=Path, default=Path("tests/ai-tensor-contract-v1/manifest.v1.json"))
    parser.add_argument("--seed", type=int, default=DEFAULT_SEED)
    parser.add_argument("--opset", type=int, default=DEFAULT_OPSET)
    args = parser.parse_args()

    run_export_and_verify(
        output_dir=args.output_dir,
        samples_path=args.samples_path,
        manifest_path=args.manifest_path,
        seed=args.seed,
        opset=args.opset,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
