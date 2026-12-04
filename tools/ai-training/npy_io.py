"""Zero-dependency pure-Python .npy / .npz reader (with optional NumPy/PyTorch adapters)."""

from __future__ import annotations

import ast
import hashlib
import io
import math
import struct
import zipfile
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple, Union


NPY_MAGIC = b"\x93NUMPY"

_DTYPE_SPECS = {
    "<f4": ("f", 4),
    "<i4": ("i", 4),
    "<i8": ("q", 8),
    "|u1": ("B", 1),
    "u1": ("B", 1),
    "<u1": ("B", 1),
}


class NpyFormatError(ValueError):
    """Raised when an .npy or .npz file is malformed, truncated, or unsupported."""


@dataclass
class NpyArray:
    """In-memory C-contiguous array parsed from .npy without requiring NumPy."""

    descr: str
    shape: Tuple[int, ...]
    raw_bytes: bytes
    _data_cache: Optional[Union[List[float], List[int]]] = None

    def __init__(
        self,
        descr: str,
        shape: Tuple[int, ...],
        data: Optional[Union[List[float], List[int]]] = None,
        raw_bytes: bytes = b"",
    ) -> None:
        self.descr = descr
        self.shape = shape
        self.raw_bytes = raw_bytes
        self._data_cache = data

    @property
    def data(self) -> Union[List[float], List[int]]:
        """Lazily unpacks Python scalar list only when explicitly accessed."""
        if self._data_cache is None:
            fmt_char, _ = _DTYPE_SPECS[self.descr]
            total_elems = self.size
            if total_elems == 0:
                self._data_cache = []
            elif self.descr in ("|u1", "u1", "<u1"):
                self._data_cache = list(self.raw_bytes)
            else:
                self._data_cache = list(struct.unpack(f"<{total_elems}{fmt_char}", self.raw_bytes))
        return self._data_cache

    @property
    def ndim(self) -> int:
        return len(self.shape)

    @property
    def size(self) -> int:
        total = 1
        for d in self.shape:
            total *= d
        return total

    def row_slice_bytes(self, row_index: int) -> bytes:
        if self.ndim < 1 or row_index < 0 or row_index >= self.shape[0]:
            raise IndexError(f"Row index {row_index} out of range for shape {self.shape}")
        row_elems = 1
        for d in self.shape[1:]:
            row_elems *= d
        elem_size = _DTYPE_SPECS[self.descr][1]
        start = row_index * row_elems * elem_size
        end = start + row_elems * elem_size
        return self.raw_bytes[start:end]

    def row_values(self, row_index: int) -> List[Union[float, int]]:
        if self.ndim < 1 or row_index < 0 or row_index >= self.shape[0]:
            raise IndexError(f"Row index {row_index} out of range for shape {self.shape}")
        row_elems = 1
        for d in self.shape[1:]:
            row_elems *= d
        if self._data_cache is not None:
            if self.ndim == 1:
                return [self._data_cache[row_index]]
            start = row_index * row_elems
            return self._data_cache[start : start + row_elems]
        fmt_char, elem_size = _DTYPE_SPECS[self.descr]
        start_b = row_index * row_elems * elem_size
        end_b = start_b + row_elems * elem_size
        if row_elems == 0:
            return []
        if self.descr in ("|u1", "u1", "<u1"):
            return list(self.raw_bytes[start_b:end_b])
        return list(struct.unpack(f"<{row_elems}{fmt_char}", self.raw_bytes[start_b:end_b]))

    def to_numpy(self) -> Any:
        import numpy as np  # type: ignore

        return np.frombuffer(self.raw_bytes, dtype=np.dtype(self.descr)).reshape(self.shape).copy()

    def to_torch(self) -> Any:
        import torch  # type: ignore

        return torch.from_numpy(self.to_numpy())


def parse_npy_bytes(blob: bytes, entry_name: str = "<memory>") -> NpyArray:
    if len(blob) < 10 or blob[:6] != NPY_MAGIC:
        raise NpyFormatError(f"CORRUPT_NPY_MAGIC: {entry_name}")

    major, minor = blob[6], blob[7]
    if (major, minor) == (1, 0):
        header_len = struct.unpack("<H", blob[8:10])[0]
        header_start = 10
    elif (major, minor) in ((2, 0), (3, 0)):
        if len(blob) < 12:
            raise NpyFormatError(f"TRUNCATED_NPY_HEADER: {entry_name}")
        header_len = struct.unpack("<I", blob[8:12])[0]
        header_start = 12
    else:
        raise NpyFormatError(f"UNSUPPORTED_NPY_VERSION: {entry_name} v{major}.{minor}")

    header_end = header_start + header_len
    if len(blob) < header_end:
        raise NpyFormatError(f"TRUNCATED_NPY_HEADER: {entry_name}")

    header_text = blob[header_start:header_end].decode("latin1").strip()
    try:
        header_dict = ast.literal_eval(header_text)
    except Exception as exc:
        raise NpyFormatError(f"MALFORMED_NPY_HEADER: {entry_name}: {exc}") from exc

    if not isinstance(header_dict, dict):
        raise NpyFormatError(f"MALFORMED_NPY_HEADER_TYPE: {entry_name}")

    descr = header_dict.get("descr")
    fortran_order = header_dict.get("fortran_order")
    shape = header_dict.get("shape")
    if descr not in _DTYPE_SPECS:
        raise NpyFormatError(f"UNSUPPORTED_NPY_DTYPE: {entry_name} descr={descr!r}")
    if fortran_order is not False:
        raise NpyFormatError(f"NON_C_CONTIGUOUS_NPY: {entry_name} fortran_order={fortran_order!r}")
    if not isinstance(shape, tuple) or any(not isinstance(d, int) or d < 0 for d in shape):
        raise NpyFormatError(f"INVALID_NPY_SHAPE: {entry_name} shape={shape!r}")

    fmt_char, elem_size = _DTYPE_SPECS[descr]
    total_elems = 1
    for d in shape:
        total_elems *= d
    expected_payload_bytes = total_elems * elem_size
    payload = blob[header_end:]
    if len(payload) != expected_payload_bytes:
        raise NpyFormatError(
            f"NPY_PAYLOAD_SIZE_MISMATCH: {entry_name} expected={expected_payload_bytes} actual={len(payload)}"
        )

    return NpyArray(descr=descr, shape=shape, data=None, raw_bytes=payload)


def read_npz_with_hashes(path: Union[str, Path]) -> Tuple[Dict[str, bytes], Dict[str, str]]:
    """Reads all raw ZIP entry bytes and their uncompressed SHA-256 digests."""
    npz_path = Path(path)
    entries: Dict[str, bytes] = {}
    hashes: Dict[str, str] = {}
    try:
        with zipfile.ZipFile(npz_path, "r") as zf:
            bad_member = zf.testzip()
            if bad_member is not None:
                raise NpyFormatError(f"CORRUPT_ZIP_CRC: {npz_path} member={bad_member}")
            for info in zf.infolist():
                raw = zf.read(info.filename)
                entries[info.filename] = raw
                hashes[info.filename] = hashlib.sha256(raw).hexdigest()
    except zipfile.BadZipFile as exc:
        raise NpyFormatError(f"CORRUPT_SHARD_ARCHIVE: {npz_path}: {exc}") from exc
    except OSError as exc:
        raise NpyFormatError(f"IO_ERROR_READING_SHARD: {npz_path}: {exc}") from exc
    return entries, hashes


def encode_npy_bytes(descr: str, shape: Sequence[int], values: Sequence[Union[float, int]]) -> bytes:
    """Serializes an array into .npy v1.0 bytes (used in tests and negative fixtures)."""
    if descr not in _DTYPE_SPECS:
        raise ValueError(f"Unsupported descr: {descr}")
    fmt_char, _ = _DTYPE_SPECS[descr]
    shape_tuple = tuple(int(d) for d in shape)
    shape_str = f"({shape_tuple[0]},)" if len(shape_tuple) == 1 else repr(shape_tuple)
    dict_str = f"{{'descr': '{descr}', 'fortran_order': False, 'shape': {shape_str}, }}"
    unpadded = len(NPY_MAGIC) + 2 + 2 + len(dict_str) + 1
    pad = (64 - (unpadded % 64)) % 64
    header_bytes = (dict_str + (" " * pad) + "\n").encode("latin1")
    header = NPY_MAGIC + b"\x01\x00" + struct.pack("<H", len(header_bytes)) + header_bytes
    if fmt_char == "f":
        norm_vals = [0.0 if (v == 0.0 and math.isfinite(v)) else float(v) for v in values]
        payload = struct.pack(f"<{len(norm_vals)}f", *norm_vals)
    elif fmt_char == "B":
        payload = bytes(int(v) for v in values)
    else:
        payload = struct.pack(f"<{len(values)}{fmt_char}", *(int(v) for v in values))
    return header + payload
