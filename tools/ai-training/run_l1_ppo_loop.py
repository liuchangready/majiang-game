"""Resumable L1 no-cheat PPO multi-round closed-loop runner.

Orchestrates per-round:
  1. Real .NET self-play rollout via CheatAiBatchRunner (--export-dataset --ppo-sample-seed)
  2. Strict trajectory/parity verification + PPO update via train_l1_ppo.py
  3. FP32 ONNX + manifest + reference export via export_l1_ppo_onnx.py
  4. Atomic loop_state.json seal per completed round

Supports resuming from the latest sealed round after an external interruption while
verifying sealed round hashes and preserving any partial round artifacts for audit.
"""

from __future__ import annotations

import argparse
import contextlib
import ctypes
import ctypes.wintypes as _wintypes
import datetime as dt
import json
import math
import os
import shutil
import signal
import stat
import subprocess
import sys
import threading
import time
import uuid
import warnings
from pathlib import Path
from typing import Any, Callable, Dict, Iterable, List, Optional, Sequence

import torch

if os.name == "nt":
    import _winapi
    import msvcrt
else:
    import fcntl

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
from export_l1_ppo_onnx import L1PpoExportError, validate_ppo_checkpoint_payload
from hanchan_ppo import HANCHAN_EXPORT_MODE, HANCHAN_OBJECTIVE, ROUND_OBJECTIVE
from export_preflight_onnx import build_checkpoint_model, sha256_bytes, sha256_file
from train_l1_bc import CHECKPOINT_FORMAT_VERSION as BC_CHECKPOINT_FORMAT_VERSION

LOOP_STATE_SCHEMA = "mahjong-l1-ppo-loop-state-v1"
LOCK_FILENAME = ".l1_ppo_loop.lock"
OWNER_FILENAME = ".l1_ppo_loop.owner.json"

_HELD_RUN_DIRS_GUARD = threading.Lock()
_HELD_RUN_DIRS: set[Path] = set()


class PpoLoopError(ValueError):
    def __init__(self, code: str, message: str) -> None:
        self.code = code
        super().__init__(f"{code}: {message}")


def _atomic_write_json(path: Path, doc: Any) -> str:
    payload = (json.dumps(doc, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    tmp = path.with_name(f".{path.name}.tmp-{os.getpid()}")
    tmp.write_bytes(payload)
    os.replace(tmp, path)
    return sha256_bytes(payload)


def _expected_contract_dict() -> Dict[str, Any]:
    return {
        "schema_version": EXPECTED_SCHEMA_VERSION,
        "layout_version": EXPECTED_LAYOUT_VERSION,
        "feature_version": EXPECTED_FEATURE_VERSION,
        "capability_contract_version": EXPECTED_CAPABILITY_VERSION,
        "ruleset_version": EXPECTED_RULESET_VERSION,
        "ruleset_version_number": EXPECTED_RULESET_VERSION_NUMBER,
    }


def _read_lock_owner_hint(run_dir: Path) -> str:
    owner_path = run_dir / OWNER_FILENAME
    try:
        if owner_path.is_file():
            doc = json.loads(owner_path.read_text(encoding="utf-8"))
            return f"pid={doc.get('pid')} acquired_utc={doc.get('acquired_utc')}"
    except Exception:
        pass
    return "owner unknown"


@contextlib.contextmanager
def _acquire_run_dir_lock(run_dir: Path):
    resolved = run_dir.resolve()
    with _HELD_RUN_DIRS_GUARD:
        if resolved in _HELD_RUN_DIRS:
            raise PpoLoopError("RUN_LOCKED_BUSY", f"Run directory {resolved} is already locked in-process ({_read_lock_owner_hint(resolved)}).")
        _HELD_RUN_DIRS.add(resolved)

    fd: Optional[int] = None
    locked = False
    lock_path = resolved / LOCK_FILENAME
    owner_path = resolved / OWNER_FILENAME
    try:
        fd = os.open(str(lock_path), os.O_CREAT | os.O_RDWR, 0o666)
        os.set_inheritable(fd, False)
        if os.name == "nt":
            os.lseek(fd, 0, os.SEEK_SET)
            try:
                msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
            except OSError as exc:
                raise PpoLoopError(
                    "RUN_LOCKED_BUSY",
                    f"Run directory {resolved} is locked by another active writer ({_read_lock_owner_hint(resolved)}).",
                ) from exc
        else:
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except OSError as exc:
                raise PpoLoopError(
                    "RUN_LOCKED_BUSY",
                    f"Run directory {resolved} is locked by another active writer ({_read_lock_owner_hint(resolved)}).",
                ) from exc
        locked = True
        _atomic_write_json(
            owner_path,
            {
                "pid": os.getpid(),
                "acquired_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
            },
        )
        yield
    finally:
        if locked and fd is not None:
            try:
                if owner_path.is_file():
                    owner_path.unlink()
            except OSError:
                pass
            try:
                if os.name == "nt":
                    os.lseek(fd, 0, os.SEEK_SET)
                    msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)
                else:
                    fcntl.flock(fd, fcntl.LOCK_UN)
            except OSError:
                pass
        if fd is not None:
            try:
                os.close(fd)
            except OSError:
                pass
        with _HELD_RUN_DIRS_GUARD:
            _HELD_RUN_DIRS.discard(resolved)


def _is_reparse_point(path: Path) -> bool:
    try:
        st = os.lstat(str(path))
    except FileNotFoundError:
        return False
    if stat.S_ISLNK(st.st_mode):
        return True
    if os.name == "nt":
        reparse_attr = getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)
        return bool(getattr(st, "st_file_attributes", 0) & reparse_attr)
    return False


def _assert_no_reparse_subpath(root: Path, rel_parts: Sequence[str], *, code: str) -> Path:
    cur = root
    if _is_reparse_point(cur):
        raise PpoLoopError(code, f"Refusing reparse/symlink root directory: {cur}")
    for part in rel_parts:
        cur = cur / part
        if _is_reparse_point(cur):
            raise PpoLoopError(code, f"Refusing junction/symlink component inside run directory: {cur}")
    return cur


def _verify_sha256_manifest_file(directory: Path, *, required_relpaths: Iterable[str] = ()) -> Dict[str, str]:
    if _is_reparse_point(directory):
        raise PpoLoopError("SEALED_OWNERSHIP_MISMATCH", f"Refusing reparse/junction directory: {directory}")
    sha_file = directory / "sha256.txt"
    if _is_reparse_point(sha_file) or not sha_file.is_file():
        raise PpoLoopError("SEALED_SHA_MANIFEST_MISSING", f"Missing or invalid sha256.txt in {directory}")
    lines = [ln for ln in sha_file.read_text(encoding="utf-8").splitlines() if ln.strip()]
    if not lines:
        raise PpoLoopError("SEALED_SHA_MANIFEST_EMPTY", f"Empty sha256.txt in {directory}")
    dir_resolved = directory.resolve()
    recorded: Dict[str, str] = {}
    for ln in lines:
        parts = ln.split("  ", 1)
        if len(parts) != 2:
            raise PpoLoopError("SEALED_SHA_MANIFEST_MALFORMED", f"Malformed entry in {sha_file}: {ln!r}")
        expected_sha, rel = parts[0].strip().lower(), parts[1].strip().replace("\\", "/")
        rel_path = Path(rel)
        if rel_path.is_absolute() or ".." in rel_path.parts or rel in recorded:
            raise PpoLoopError("SEALED_SHA_MANIFEST_MALFORMED", f"Unsafe or duplicate entry in {sha_file}: {rel!r}")
        _assert_no_reparse_subpath(directory, rel_path.parts, code="SEALED_OWNERSHIP_MISMATCH")
        target = (directory / rel).resolve()
        if not str(target).startswith(str(dir_resolved) + os.sep) or not target.is_file():
            raise PpoLoopError("SEALED_ARTIFACT_MISSING", f"Missing or out-of-dir file {target} referenced by {sha_file}")
        actual = sha256_file(target).lower()
        if actual != expected_sha:
            raise PpoLoopError("SEALED_ARTIFACT_SHA_MISMATCH", f"SHA mismatch on {target}: expected={expected_sha} actual={actual}")
        recorded[rel] = actual

    for req in required_relpaths:
        norm = req.replace("\\", "/")
        if norm not in recorded:
            raise PpoLoopError(
                "SEALED_SHA_MANIFEST_MISSING_REQUIRED",
                f"Required artifact {norm!r} is omitted from {sha_file}",
            )
    return recorded


if os.name == "nt":
    class _JOBOBJECT_BASIC_LIMIT_INFORMATION(ctypes.Structure):
        _fields_ = [
            ("PerProcessUserTimeLimit", ctypes.c_int64),
            ("PerJobUserTimeLimit", ctypes.c_int64),
            ("LimitFlags", _wintypes.DWORD),
            ("MinimumWorkingSetSize", ctypes.c_size_t),
            ("MaximumWorkingSetSize", ctypes.c_size_t),
            ("ActiveProcessLimit", _wintypes.DWORD),
            ("Affinity", ctypes.c_size_t),
            ("PriorityClass", _wintypes.DWORD),
            ("SchedulingClass", _wintypes.DWORD),
        ]

    class _IO_COUNTERS(ctypes.Structure):
        _fields_ = [
            ("ReadOperationCount", ctypes.c_uint64),
            ("WriteOperationCount", ctypes.c_uint64),
            ("OtherOperationCount", ctypes.c_uint64),
            ("ReadTransferCount", ctypes.c_uint64),
            ("WriteTransferCount", ctypes.c_uint64),
            ("OtherTransferCount", ctypes.c_uint64),
        ]

    class _JOBOBJECT_EXTENDED_LIMIT_INFORMATION(ctypes.Structure):
        _fields_ = [
            ("BasicLimitInformation", _JOBOBJECT_BASIC_LIMIT_INFORMATION),
            ("IoInfo", _IO_COUNTERS),
            ("ProcessMemoryLimit", ctypes.c_size_t),
            ("JobMemoryLimit", ctypes.c_size_t),
            ("PeakProcessMemoryUsed", ctypes.c_size_t),
            ("PeakJobMemoryUsed", ctypes.c_size_t),
        ]

    _k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    _JOB_OBJECT_EXTENDED_LIMIT_INFO = 9
    _JOB_OBJECT_BASIC_PROCESS_ID_LIST = 3
    _JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
    _CREATE_SUSPENDED = 0x00000004
    _CREATE_UNICODE_ENVIRONMENT = 0x00000400
    _EXTENDED_STARTUPINFO_PRESENT = 0x00080000
    _PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002
    _PROC_THREAD_ATTRIBUTE_JOB_LIST = 0x0002000D

    class _STARTUPINFOW(ctypes.Structure):
        _fields_ = [
            ("cb", _wintypes.DWORD),
            ("lpReserved", _wintypes.LPWSTR),
            ("lpDesktop", _wintypes.LPWSTR),
            ("lpTitle", _wintypes.LPWSTR),
            ("dwX", _wintypes.DWORD),
            ("dwY", _wintypes.DWORD),
            ("dwXSize", _wintypes.DWORD),
            ("dwYSize", _wintypes.DWORD),
            ("dwXCountChars", _wintypes.DWORD),
            ("dwYCountChars", _wintypes.DWORD),
            ("dwFillAttribute", _wintypes.DWORD),
            ("dwFlags", _wintypes.DWORD),
            ("wShowWindow", _wintypes.WORD),
            ("cbReserved2", _wintypes.WORD),
            ("lpReserved2", ctypes.POINTER(_wintypes.BYTE)),
            ("hStdInput", _wintypes.HANDLE),
            ("hStdOutput", _wintypes.HANDLE),
            ("hStdError", _wintypes.HANDLE),
        ]

    class _STARTUPINFOEXW(ctypes.Structure):
        _fields_ = [
            ("StartupInfo", _STARTUPINFOW),
            ("lpAttributeList", ctypes.c_void_p),
        ]

    class _PROCESS_INFORMATION(ctypes.Structure):
        _fields_ = [
            ("hProcess", _wintypes.HANDLE),
            ("hThread", _wintypes.HANDLE),
            ("dwProcessId", _wintypes.DWORD),
            ("dwThreadId", _wintypes.DWORD),
        ]

    _k32.InitializeProcThreadAttributeList.argtypes = [ctypes.c_void_p, _wintypes.DWORD, _wintypes.DWORD, ctypes.POINTER(ctypes.c_size_t)]
    _k32.InitializeProcThreadAttributeList.restype = _wintypes.BOOL
    _k32.UpdateProcThreadAttribute.argtypes = [ctypes.c_void_p, _wintypes.DWORD, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p]
    _k32.UpdateProcThreadAttribute.restype = _wintypes.BOOL
    _k32.DeleteProcThreadAttributeList.argtypes = [ctypes.c_void_p]
    _k32.DeleteProcThreadAttributeList.restype = None
    _k32.CreateProcessW.argtypes = [
        _wintypes.LPCWSTR, _wintypes.LPWSTR, ctypes.c_void_p, ctypes.c_void_p,
        _wintypes.BOOL, _wintypes.DWORD, ctypes.c_void_p, _wintypes.LPCWSTR,
        ctypes.POINTER(_STARTUPINFOEXW), ctypes.POINTER(_PROCESS_INFORMATION),
    ]
    _k32.CreateProcessW.restype = _wintypes.BOOL
    _k32.ResumeThread.argtypes = [_wintypes.HANDLE]
    _k32.ResumeThread.restype = _wintypes.DWORD
    _k32.TerminateProcess.argtypes = [_wintypes.HANDLE, _wintypes.UINT]
    _k32.TerminateProcess.restype = _wintypes.BOOL


class _StageProcessGroup:
    def __init__(self) -> None:
        self._job_handle: Optional[int] = None
        self._attached_pids: set[int] = set()
        if os.name == "nt":
            h = _k32.CreateJobObjectW(None, None)
            if not h:
                raise OSError(ctypes.get_last_error(), "CreateJobObjectW failed")
            info = _JOBOBJECT_EXTENDED_LIMIT_INFORMATION()
            info.BasicLimitInformation.LimitFlags = _JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            ok = _k32.SetInformationJobObject(
                h,
                _JOB_OBJECT_EXTENDED_LIMIT_INFO,
                ctypes.byref(info),
                ctypes.sizeof(info),
            )
            if not ok:
                err = ctypes.get_last_error()
                _k32.CloseHandle(h)
                raise OSError(err, "SetInformationJobObject(KILL_ON_JOB_CLOSE) failed")
            self._job_handle = int(h)

    def attach_handle(self, proc_handle: int, pid: int) -> None:
        if os.name == "nt" and self._job_handle is not None:
            if self.is_in_job(int(proc_handle)):
                self._attached_pids.add(int(pid))
                return
            ok = _k32.AssignProcessToJobObject(self._job_handle, int(proc_handle))
            if not ok:
                err = ctypes.get_last_error()
                raise OSError(err, f"AssignProcessToJobObject failed for pid={pid}")
            self._attached_pids.add(int(pid))

    def is_in_job(self, proc_handle: int) -> bool:
        if os.name != "nt" or self._job_handle is None:
            return True
        res = _wintypes.BOOL()
        ok = _k32.IsProcessInJob(int(proc_handle), self._job_handle, ctypes.byref(res))
        return bool(ok and res.value)

    def attach(self, proc: subprocess.Popen[str]) -> None:
        if os.name == "nt" and self._job_handle is not None:
            if int(proc.pid) in self._attached_pids:
                return
            proc_handle = int(getattr(proc, "_handle"))
            if self.is_in_job(proc_handle):
                self._attached_pids.add(int(proc.pid))
                return
            ok = _k32.AssignProcessToJobObject(self._job_handle, proc_handle)
            if not ok:
                err = ctypes.get_last_error()
                raise OSError(err, f"AssignProcessToJobObject failed for pid={proc.pid} (poll={proc.poll()})")
            self._attached_pids.add(int(proc.pid))

    def active_pids(self) -> List[int]:
        if os.name != "nt" or self._job_handle is None:
            return []
        buf = (ctypes.c_byte * 8192)()
        ret_len = _wintypes.DWORD()
        ok = _k32.QueryInformationJobObject(
            self._job_handle,
            _JOB_OBJECT_BASIC_PROCESS_ID_LIST,
            buf,
            ctypes.sizeof(buf),
            ctypes.byref(ret_len),
        )
        if not ok:
            return []
        assigned = ctypes.c_uint32.from_buffer(buf, 0).value
        count = ctypes.c_uint32.from_buffer(buf, 4).value
        pids: List[int] = []
        ptr_size = ctypes.sizeof(ctypes.c_size_t)
        base = 8
        for i in range(min(count, assigned, (len(buf) - base) // ptr_size)):
            pids.append(int(ctypes.c_size_t.from_buffer(buf, base + i * ptr_size).value))
        return pids

    def wait_until_empty(self, proc: subprocess.Popen[str], *, wait_seconds: float, terminate_if_remaining: bool) -> None:
        deadline = time.monotonic() + max(0.0, wait_seconds)
        if os.name == "nt" and self._job_handle is not None:
            while time.monotonic() < deadline:
                if proc.poll() is not None and not self.active_pids():
                    return
                time.sleep(0.05)
            if proc.poll() is not None and not self.active_pids():
                return
            if not terminate_if_remaining:
                return
            _terminate_process_tree(proc, job=self)
        else:
            if terminate_if_remaining:
                _terminate_process_tree(proc, job=self)

    def close(self) -> None:
        if os.name == "nt" and self._job_handle is not None:
            try:
                _k32.CloseHandle(self._job_handle)
            finally:
                self._job_handle = None


class _JobBoundPopen(subprocess.Popen[str]):
    """Launch child suspended on Windows, bind to Job Object and persist start state before instruction #0."""

    def __init__(
        self,
        *args: Any,
        job: Optional[_StageProcessGroup] = None,
        on_before_resume: Optional[Callable[[int], None]] = None,
        **kwargs: Any,
    ) -> None:
        self._bound_job = job
        self._on_before_resume = on_before_resume
        super().__init__(*args, **kwargs)

    if os.name == "nt":
        def _execute_child(
            self,
            args: Any,
            executable: Any,
            preexec_fn: Any,
            close_fds: bool,
            pass_fds: Any,
            cwd: Any,
            env: Any,
            startupinfo: Any,
            creationflags: int,
            shell: bool,
            p2cread: int,
            p2cwrite: int,
            c2pread: int,
            c2pwrite: int,
            errread: int,
            errwrite: int,
            unused_restore_signals: Any,
            unused_gid: Any,
            unused_gids: Any,
            unused_uid: Any,
            unused_umask: Any,
            unused_start_new_session: Any,
            unused_process_group: Any,
        ) -> None:
            if self._bound_job is None or self._bound_job._job_handle is None:
                super()._execute_child(
                    args, executable, preexec_fn, close_fds, pass_fds, cwd, env, startupinfo, creationflags, shell,
                    p2cread, p2cwrite, c2pread, c2pwrite, errread, errwrite,
                    unused_restore_signals, unused_gid, unused_gids, unused_uid, unused_umask,
                    unused_start_new_session, unused_process_group,
                )
                return

            assert not pass_fds, "pass_fds not supported on Windows."
            if isinstance(args, str):
                pass
            elif isinstance(args, bytes):
                if shell:
                    raise TypeError("bytes args is not allowed on Windows")
                args = subprocess.list2cmdline([args])
            elif isinstance(args, os.PathLike):
                if shell:
                    raise TypeError("path-like args is not allowed when shell is true")
                args = subprocess.list2cmdline([args])
            else:
                args = subprocess.list2cmdline(args)

            if executable is not None:
                executable = os.fsdecode(executable)

            if startupinfo is None:
                startupinfo = subprocess.STARTUPINFO()
            else:
                startupinfo = startupinfo.copy()

            use_std_handles = -1 not in (p2cread, c2pwrite, errwrite)
            if use_std_handles:
                startupinfo.dwFlags |= _winapi.STARTF_USESTDHANDLES
                startupinfo.hStdInput = p2cread
                startupinfo.hStdOutput = c2pwrite
                startupinfo.hStdError = errwrite

            attribute_list = startupinfo.lpAttributeList
            have_handle_list = bool(
                attribute_list and "handle_list" in attribute_list and attribute_list["handle_list"]
            )
            handle_list: List[int] = []
            if have_handle_list or (use_std_handles and close_fds):
                if attribute_list is None:
                    attribute_list = startupinfo.lpAttributeList = {}
                handle_list = attribute_list["handle_list"] = list(attribute_list.get("handle_list", []))
                if use_std_handles:
                    handle_list += [int(p2cread), int(c2pwrite), int(errwrite)]
                handle_list[:] = self._filter_handle_list(handle_list)
                if handle_list:
                    if not close_fds:
                        warnings.warn("startupinfo.lpAttributeList['handle_list'] overriding close_fds", RuntimeWarning)
                    close_fds = False

            if shell:
                startupinfo.dwFlags |= _winapi.STARTF_USESHOWWINDOW
                startupinfo.wShowWindow = _winapi.SW_HIDE
                if not executable:
                    comspec = os.environ.get("ComSpec")
                    if not comspec:
                        system_root = os.environ.get("SystemRoot", "")
                        comspec = os.path.join(system_root, "System32", "cmd.exe")
                        if not os.path.isabs(comspec):
                            raise FileNotFoundError("shell not found: neither %ComSpec% nor %SystemRoot% is set")
                    executable = comspec
                else:
                    comspec = executable
                args = '{} /c "{}"'.format(comspec, args)

            if cwd is not None:
                cwd = os.fsdecode(cwd)

            sys.audit("subprocess.Popen", executable, args, cwd, env)
            attr_count = 2 if handle_list else 1
            attr_size = ctypes.c_size_t(0)
            _k32.InitializeProcThreadAttributeList(None, attr_count, 0, ctypes.byref(attr_size))
            if attr_size.value == 0:
                self._close_pipe_fds(p2cread, p2cwrite, c2pread, c2pwrite, errread, errwrite)
                raise OSError(ctypes.get_last_error(), "InitializeProcThreadAttributeList sizing failed")

            attr_buf = (ctypes.c_byte * attr_size.value)()
            if not _k32.InitializeProcThreadAttributeList(attr_buf, attr_count, 0, ctypes.byref(attr_size)):
                err = ctypes.get_last_error()
                self._close_pipe_fds(p2cread, p2cwrite, c2pread, c2pwrite, errread, errwrite)
                raise OSError(err, "InitializeProcThreadAttributeList init failed")

            hp = 0
            ht = 0
            pid = 0
            attr_initialized = True
            try:
                job_arr = (_wintypes.HANDLE * 1)(_wintypes.HANDLE(self._bound_job._job_handle))
                if not _k32.UpdateProcThreadAttribute(
                    attr_buf,
                    0,
                    _PROC_THREAD_ATTRIBUTE_JOB_LIST,
                    ctypes.byref(job_arr),
                    ctypes.sizeof(job_arr),
                    None,
                    None,
                ):
                    raise OSError(ctypes.get_last_error(), "UpdateProcThreadAttribute(JOB_LIST) failed")

                inherit_arr = None
                if attr_count == 2:
                    inherit_arr = (_wintypes.HANDLE * len(handle_list))(*(_wintypes.HANDLE(int(h)) for h in handle_list))
                    if not _k32.UpdateProcThreadAttribute(
                        attr_buf,
                        0,
                        _PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                        ctypes.byref(inherit_arr),
                        ctypes.sizeof(inherit_arr),
                        None,
                        None,
                    ):
                        raise OSError(ctypes.get_last_error(), "UpdateProcThreadAttribute(HANDLE_LIST) failed")

                si_ex = _STARTUPINFOEXW()
                si_ex.StartupInfo.cb = ctypes.sizeof(_STARTUPINFOEXW)
                si_ex.StartupInfo.dwFlags = int(startupinfo.dwFlags)
                si_ex.StartupInfo.wShowWindow = int(startupinfo.wShowWindow)
                if use_std_handles:
                    si_ex.StartupInfo.hStdInput = _wintypes.HANDLE(int(p2cread))
                    si_ex.StartupInfo.hStdOutput = _wintypes.HANDLE(int(c2pwrite))
                    si_ex.StartupInfo.hStdError = _wintypes.HANDLE(int(errwrite))
                si_ex.lpAttributeList = ctypes.addressof(attr_buf)

                env_buf = None
                flags = int(creationflags) | _EXTENDED_STARTUPINFO_PRESENT | _CREATE_SUSPENDED
                if env is not None:
                    env_block = "".join(f"{os.fsdecode(k)}={os.fsdecode(v)}\0" for k, v in env.items()) + "\0"
                    env_buf = ctypes.create_unicode_buffer(env_block)
                    flags |= _CREATE_UNICODE_ENVIRONMENT

                cmd_buf = ctypes.create_unicode_buffer(args)
                pi = _PROCESS_INFORMATION()
                try:
                    ok = _k32.CreateProcessW(
                        executable,
                        cmd_buf,
                        None,
                        None,
                        bool(not close_fds),
                        flags,
                        ctypes.cast(env_buf, ctypes.c_void_p) if env_buf is not None else None,
                        cwd,
                        ctypes.byref(si_ex),
                        ctypes.byref(pi),
                    )
                    if not ok:
                        raise ctypes.WinError(ctypes.get_last_error())
                finally:
                    self._close_pipe_fds(p2cread, p2cwrite, c2pread, c2pwrite, errread, errwrite)

                hp = int(pi.hProcess)
                ht = int(pi.hThread)
                pid = int(pi.dwProcessId)
            finally:
                if attr_initialized:
                    _k32.DeleteProcThreadAttributeList(attr_buf)

            self._child_created = True
            try:
                self._bound_job.attach_handle(int(hp), int(pid))
                if self._on_before_resume is not None:
                    self._on_before_resume(int(pid))
                prev = _k32.ResumeThread(_wintypes.HANDLE(int(ht)))
                if prev == 0xFFFFFFFF:
                    err = ctypes.get_last_error()
                    raise OSError(err, f"ResumeThread failed for pid={pid}")
            except BaseException:
                try:
                    _k32.TerminateProcess(_wintypes.HANDLE(int(hp)), 1)
                except Exception:
                    pass
                try:
                    _winapi.CloseHandle(hp)
                except Exception:
                    pass
                raise
            finally:
                try:
                    _winapi.CloseHandle(ht)
                except Exception:
                    pass

            self._handle = subprocess.Handle(hp)
            self.pid = pid


def _terminate_process_tree(proc: subprocess.Popen[str], *, job: Optional[_StageProcessGroup] = None) -> None:
    if os.name == "nt":
        # Kill process tree while parent PID still exists (if running), AND terminate entire Win32 Job (catches orphaned grandchildren).
        if proc.poll() is None:
            try:
                subprocess.run(
                    ["taskkill", "/PID", str(proc.pid), "/T", "/F"],
                    capture_output=True,
                    text=True,
                    timeout=10,
                    check=False,
                )
            except Exception:
                pass
        if job is not None and job._job_handle is not None:
            deadline = time.monotonic() + 10.0
            while True:
                _k32.TerminateJobObject(job._job_handle, 1)
                if proc.poll() is None:
                    try:
                        proc.kill()
                    except Exception:
                        pass
                try:
                    proc.wait(timeout=0.2)
                except Exception:
                    pass
                if proc.poll() is not None and not job.active_pids():
                    break
                if time.monotonic() >= deadline:
                    remaining = job.active_pids()
                    raise PpoLoopError(
                        "STAGE_PROCESS_TREE_STUCK",
                        f"Timed out waiting for stage process tree to exit (pid={proc.pid}, remaining_pids={remaining}).",
                    )
                time.sleep(0.05)
            return

    if os.name != "nt":
        try:
            os.killpg(proc.pid, signal.SIGKILL)
        except Exception:
            pass
    if proc.poll() is None:
        try:
            proc.kill()
        except Exception:
            pass
    try:
        proc.wait(timeout=5.0)
    except Exception:
        pass


def _run_subprocess_with_heartbeat(
    cmd: List[str],
    *,
    cwd: Path,
    log_path: Path,
    stage_name: str,
    timeout_seconds: float,
    heartbeat_seconds: float,
    env: Optional[Dict[str, str]] = None,
    attempt_meta: Optional[Dict[str, Any]] = None,
) -> int:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    state_path = log_path.with_suffix(".state.json")
    attempt_id = str(uuid.uuid4())
    stage_state: Dict[str, Any] = {
        "schema_version": "l1_ppo_stage_attempt_v1",
        "attempt_id": attempt_id,
        "stage_name": stage_name,
        "coordinator_pid": os.getpid(),
        "child_pid": None,
        "status": "spawning",
        "exit_code": None,
        "log_file": log_path.name,
        "cwd": str(cwd),
        "command": list(cmd),
        "created_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "started_utc": None,
        "finished_utc": None,
        "job_attached": False,
        "input_binding": dict(attempt_meta or {}),
        "error": None,
    }
    _atomic_write_json(state_path, stage_state)

    def _mark_running(child_pid: int) -> None:
        stage_state["child_pid"] = int(child_pid)
        stage_state["status"] = "running"
        stage_state["started_utc"] = dt.datetime.now(dt.timezone.utc).isoformat()
        stage_state["job_attached"] = True
        _atomic_write_json(state_path, stage_state)

    def _mark_terminal(status: str, *, exit_code: Optional[int] = None, error: Optional[str] = None, log_f: Any = None) -> None:
        finished = dt.datetime.now(dt.timezone.utc).isoformat()
        stage_state["status"] = status
        stage_state["exit_code"] = exit_code
        stage_state["finished_utc"] = finished
        stage_state["error"] = error
        _atomic_write_json(state_path, stage_state)
        if log_f is not None:
            try:
                err_suffix = f" error={error}" if error else ""
                log_f.write(
                    f"\nSTAGE_TERMINAL: status={status} exit_code={exit_code} attempt_id={attempt_id} finished_utc={finished}{err_suffix}\n"
                )
                log_f.flush()
            except Exception:
                pass

    t0 = time.perf_counter()
    last_hb = t0
    popen_kwargs: Dict[str, Any] = {
        "cwd": str(cwd),
        "text": True,
        "encoding": "utf-8",
        "errors": "replace",
        "env": env,
        "close_fds": True,
    }
    if os.name == "nt":
        popen_kwargs["creationflags"] = subprocess.CREATE_NEW_PROCESS_GROUP
    else:
        popen_kwargs["start_new_session"] = True

    job = _StageProcessGroup()
    try:
        with log_path.open("w", encoding="utf-8") as log_f:
            log_f.write(f"COMMAND: {' '.join(cmd)}\n")
            log_f.write(f"CWD: {cwd}\n")
            log_f.write(f"ATTEMPT_ID: {attempt_id}\n")
            log_f.write(f"COORDINATOR_PID: {os.getpid()}\n")
            log_f.flush()
            try:
                proc = _JobBoundPopen(
                    cmd,
                    stdout=log_f,
                    stderr=subprocess.STDOUT,
                    job=job,
                    on_before_resume=_mark_running,
                    **popen_kwargs,
                )
                if stage_state["status"] == "spawning":
                    _mark_running(int(proc.pid))
            except (OSError, subprocess.SubprocessError) as exc:
                _mark_terminal("launch_failed", exit_code=None, error=str(exc), log_f=log_f)
                raise

            try:
                job.attach(proc)
                while True:
                    rc = proc.poll()
                    if rc is not None:
                        # Ensure no detached descendant created inside the stage Job keeps writing after stage parent returns.
                        job.wait_until_empty(proc, wait_seconds=2.0, terminate_if_remaining=True)
                        _mark_terminal(
                            "exited_zero" if int(rc) == 0 else "exited_nonzero",
                            exit_code=int(rc),
                            log_f=log_f,
                        )
                        return int(rc)
                    now = time.perf_counter()
                    elapsed = now - t0
                    if timeout_seconds > 0.0 and elapsed > timeout_seconds:
                        _terminate_process_tree(proc, job=job)
                        msg = f"Stage {stage_name} exceeded timeout {timeout_seconds}s (elapsed={elapsed:.1f}s)"
                        _mark_terminal("timed_out", exit_code=proc.poll(), error=msg, log_f=log_f)
                        raise TimeoutError(msg)
                    if heartbeat_seconds > 0.0 and (now - last_hb) >= heartbeat_seconds:
                        last_hb = now
                        print(
                            f"heartbeat stage={stage_name} pid={proc.pid} elapsed_s={elapsed:.1f}",
                            file=sys.stderr,
                            flush=True,
                        )
                    time.sleep(0.1)
            except TimeoutError:
                raise
            except BaseException as exc:
                _terminate_process_tree(proc, job=job)
                _mark_terminal("aborted", exit_code=proc.poll(), error=str(exc), log_f=log_f)
                raise
    finally:
        job.close()


def _verify_initial_bc_and_onnx(cfg: Dict[str, Any]) -> Dict[str, str]:
    required_cfg_keys = (
        "init_bc_checkpoint",
        "init_bc_checkpoint_sha256",
        "init_onnx_dir",
        "init_onnx_sha256",
        "ppo_model_id",
        "base_seed",
        "base_sample_seed",
        "seed_stride",
    )
    for k in required_cfg_keys:
        if k not in cfg:
            raise PpoLoopError("LOOP_CONFIG_INVALID", f"Missing required loop config key: {k!r}")

    bc_ckpt_path = Path(str(cfg["init_bc_checkpoint"])).resolve()
    init_onnx_dir = Path(str(cfg["init_onnx_dir"])).resolve()
    init_manifest_path = init_onnx_dir / "model_manifest.v1.json"
    if not bc_ckpt_path.is_file() or not init_manifest_path.is_file():
        raise PpoLoopError("INIT_INPUT_MISSING", "Initial BC checkpoint or ONNX manifest missing.")

    bc_ckpt_sha = sha256_file(bc_ckpt_path).lower()
    expected_bc_sha = str(cfg["init_bc_checkpoint_sha256"]).lower()
    if bc_ckpt_sha != expected_bc_sha:
        raise PpoLoopError(
            "CHECKPOINT_SHA256_MISMATCH",
            f"BC checkpoint sha={bc_ckpt_sha} != expected={expected_bc_sha}",
        )

    bc_ckpt = torch.load(bc_ckpt_path, map_location="cpu", weights_only=False)
    expected_contract = _expected_contract_dict()
    if not isinstance(bc_ckpt, dict) or bc_ckpt.get("checkpoint_format_version") != BC_CHECKPOINT_FORMAT_VERSION:
        raise PpoLoopError("CHECKPOINT_FORMAT_MISMATCH", "Initial BC checkpoint format mismatch.")
    if bc_ckpt.get("contract") != expected_contract:
        raise PpoLoopError("CHECKPOINT_CONTRACT_MISMATCH", "Initial BC checkpoint contract mismatch.")
    try:
        build_checkpoint_model(bc_ckpt.get("model_config"))
    except ValueError as exc:
        raise PpoLoopError("CHECKPOINT_CONTRACT_MISMATCH", f"Initial BC checkpoint: {exc}") from exc

    manifest_sha = sha256_file(init_manifest_path).lower()
    if cfg.get("init_onnx_manifest_sha256") and manifest_sha != str(cfg["init_onnx_manifest_sha256"]).lower():
        raise PpoLoopError(
            "INIT_MANIFEST_SHA_MISMATCH",
            f"Init ONNX manifest sha={manifest_sha} != expected={cfg['init_onnx_manifest_sha256']}",
        )
    init_manifest = json.loads(init_manifest_path.read_text(encoding="utf-8"))
    if init_manifest.get("schema_version") != "ai-model-manifest-v1":
        raise PpoLoopError("ONNX_MANIFEST_SCHEMA_MISMATCH", "Unexpected initial ONNX manifest schema.")
    manifest_contract = init_manifest.get("contract")
    if not isinstance(manifest_contract, dict) or any(manifest_contract.get(k) != v for k, v in expected_contract.items()):
        raise PpoLoopError("ONNX_CONTRACT_MISMATCH", "Initial ONNX manifest contract mismatch.")

    art = init_manifest.get("onnx_artifact")
    if not isinstance(art, dict) or not isinstance(art.get("file"), str) or Path(art["file"]).name != art["file"]:
        raise PpoLoopError("ONNX_MANIFEST_INVALID", "Initial ONNX manifest lacks valid onnx_artifact.file.")
    init_onnx_path = init_onnx_dir / art["file"]
    if not init_onnx_path.is_file():
        raise PpoLoopError("INIT_INPUT_MISSING", f"Missing initial ONNX file: {init_onnx_path}")
    init_onnx_sha = sha256_file(init_onnx_path).lower()
    expected_init_onnx_sha = str(cfg["init_onnx_sha256"]).lower()
    if init_onnx_sha != expected_init_onnx_sha:
        raise PpoLoopError("ONNX_SHA_MISMATCH", f"Init ONNX sha={init_onnx_sha} != expected={expected_init_onnx_sha}")
    if str(art.get("sha256") or "").lower() != init_onnx_sha:
        raise PpoLoopError("ONNX_SHA_MISMATCH", "Init ONNX manifest onnx_artifact.sha256 disagrees with file.")
    src_ckpt = init_manifest.get("source_checkpoint")
    if not isinstance(src_ckpt, dict) or str(src_ckpt.get("sha256") or "").lower() != bc_ckpt_sha:
        raise PpoLoopError("BC_ONNX_CHECKPOINT_MISMATCH", "Init ONNX manifest does not bind BC checkpoint SHA-256.")
    if str(init_manifest.get("model_id")) != str(bc_ckpt.get("model_id")):
        raise PpoLoopError("MODEL_ID_MISMATCH", "Init ONNX manifest model_id disagrees with BC checkpoint model_id.")

    return {
        "bc_ckpt_sha256": bc_ckpt_sha,
        "bc_model_id": str(bc_ckpt["model_id"]),
        "init_onnx_sha256": init_onnx_sha,
        "init_manifest_sha256": manifest_sha,
        "init_model_id": str(init_manifest["model_id"]),
    }


def _verify_sealed_rounds(run_dir: Path, state: Dict[str, Any], init_info: Dict[str, str]) -> None:
    if state.get("schema_version") != LOOP_STATE_SCHEMA:
        raise PpoLoopError("LOOP_STATE_SCHEMA_MISMATCH", f"Unexpected loop_state schema: {state.get('schema_version')!r}")
    abs_run_dir = Path(os.path.abspath(str(run_dir)))
    if _is_reparse_point(abs_run_dir):
        raise PpoLoopError("LOOP_STATE_OWNERSHIP_MISMATCH", f"Refusing reparse/junction run_dir: {abs_run_dir}")
    resolved_run_dir = abs_run_dir.resolve()
    recorded_run_dir = state.get("run_dir")
    if (
        not isinstance(recorded_run_dir, str)
        or _is_reparse_point(Path(os.path.abspath(recorded_run_dir)))
        or os.path.normcase(os.path.abspath(recorded_run_dir)) != os.path.normcase(str(abs_run_dir))
        or Path(recorded_run_dir).resolve() != resolved_run_dir
    ):
        raise PpoLoopError(
            "LOOP_STATE_OWNERSHIP_MISMATCH",
            f"loop_state.run_dir={recorded_run_dir!r} does not match actual run_dir={abs_run_dir}",
        )

    sealed = state.get("sealed_rounds", [])
    if not isinstance(sealed, list):
        raise PpoLoopError("LOOP_STATE_CORRUPT", "sealed_rounds must be a list.")
    if sealed and int(state.get("latest_sealed_round", -1)) != len(sealed):
        raise PpoLoopError("LOOP_STATE_CORRUPT", "latest_sealed_round does not match len(sealed_rounds).")
    if not sealed and int(state.get("latest_sealed_round", 0)) != 0:
        raise PpoLoopError("LOOP_STATE_CORRUPT", "latest_sealed_round must be 0 when sealed_rounds is empty.")

    cfg = state["config"]
    for idx, entry in enumerate(sealed, start=1):
        if not isinstance(entry, dict) or entry.get("ppo_round") != idx:
            raise PpoLoopError("LOOP_STATE_CORRUPT", f"sealed_rounds[{idx - 1}] round mismatch.")

        round_rel = f"round_{idx:04d}"
        _assert_no_reparse_subpath(abs_run_dir, (round_rel,), code="SEALED_OWNERSHIP_MISMATCH")
        _assert_no_reparse_subpath(abs_run_dir, (round_rel, "rollout-dataset"), code="SEALED_OWNERSHIP_MISMATCH")
        _assert_no_reparse_subpath(abs_run_dir, (round_rel, "train"), code="SEALED_OWNERSHIP_MISMATCH")
        _assert_no_reparse_subpath(abs_run_dir, (round_rel, "exported-onnx"), code="SEALED_OWNERSHIP_MISMATCH")
        _assert_no_reparse_subpath(abs_run_dir, (round_rel, "train", f"checkpoint_ppo_r{idx:04d}.pt"), code="SEALED_OWNERSHIP_MISMATCH")
        _assert_no_reparse_subpath(abs_run_dir, (round_rel, "exported-onnx", "model_manifest.v1.json"), code="SEALED_OWNERSHIP_MISMATCH")

        expected_round_dir = (resolved_run_dir / round_rel).resolve()
        expected_rollout_dir = (expected_round_dir / "rollout-dataset").resolve()
        expected_train_dir = (expected_round_dir / "train").resolve()
        expected_onnx_dir = (expected_round_dir / "exported-onnx").resolve()
        expected_ckpt_path = (expected_train_dir / f"checkpoint_ppo_r{idx:04d}.pt").resolve()
        expected_onnx_manifest_path = (expected_onnx_dir / "model_manifest.v1.json").resolve()

        abs_round_dir = abs_run_dir / round_rel
        abs_rollout_dir = abs_round_dir / "rollout-dataset"
        abs_train_dir = abs_round_dir / "train"
        abs_onnx_dir = abs_round_dir / "exported-onnx"
        abs_ckpt_path = abs_train_dir / f"checkpoint_ppo_r{idx:04d}.pt"
        abs_onnx_manifest_path = abs_onnx_dir / "model_manifest.v1.json"

        raw_rollout = str(entry["rollout_dir"])
        raw_train = str(entry["train_dir"])
        raw_onnx_dir = str(entry["onnx_dir"])
        raw_ckpt = str(entry["checkpoint_path"])
        raw_onnx = str(entry["onnx_path"])
        raw_onnx_manifest = str(entry["onnx_manifest_path"])

        rollout_dir = Path(raw_rollout).resolve()
        train_dir = Path(raw_train).resolve()
        onnx_dir = Path(raw_onnx_dir).resolve()
        ckpt_path = Path(raw_ckpt).resolve()
        onnx_path = Path(raw_onnx).resolve()
        onnx_manifest_path = Path(raw_onnx_manifest).resolve()

        if (
            rollout_dir != expected_rollout_dir
            or train_dir != expected_train_dir
            or onnx_dir != expected_onnx_dir
            or ckpt_path != expected_ckpt_path
            or onnx_manifest_path != expected_onnx_manifest_path
            or onnx_path.parent != onnx_dir
            or _is_reparse_point(Path(os.path.abspath(raw_onnx)))
            or os.path.normcase(os.path.abspath(raw_rollout)) != os.path.normcase(str(abs_rollout_dir))
            or os.path.normcase(os.path.abspath(raw_train)) != os.path.normcase(str(abs_train_dir))
            or os.path.normcase(os.path.abspath(raw_onnx_dir)) != os.path.normcase(str(abs_onnx_dir))
            or os.path.normcase(os.path.abspath(raw_ckpt)) != os.path.normcase(str(abs_ckpt_path))
            or os.path.normcase(os.path.abspath(raw_onnx_manifest)) != os.path.normcase(str(abs_onnx_manifest_path))
            or os.path.normcase(str(Path(os.path.abspath(raw_onnx)).parent)) != os.path.normcase(str(abs_onnx_dir))
        ):
            raise PpoLoopError(
                "SEALED_OWNERSHIP_MISMATCH",
                f"Round {idx} artifact paths must belong strictly inside {expected_round_dir} without reparse/junction redirection.",
            )

        expected_rollout_seed = int(cfg["base_seed"]) + (idx - 1) * int(cfg["seed_stride"])
        expected_sample_seed = int(cfg["base_sample_seed"]) + (idx - 1) * int(cfg["seed_stride"])
        expected_sample_seed_hex = f"0x{expected_sample_seed:016X}"
        if (
            entry.get("rollout_seed") != expected_rollout_seed
            or entry.get("sample_seed") != expected_sample_seed
            or str(entry.get("sample_seed_hex") or "").lower() != expected_sample_seed_hex.lower()
        ):
            raise PpoLoopError("SEALED_SEED_MISMATCH", f"Round {idx} seed metadata disagrees with loop config.")

        # 1. Verify rollout dataset manifest + sidecar + sha256.txt completeness & cross-bindings
        ds_manifest_path = rollout_dir / "dataset_manifest.json"
        sidecar_path = rollout_dir / "ppo_sidecar.json"
        sidecar_sha_path = rollout_dir / "ppo_sidecar.sha256"
        if not ds_manifest_path.is_file() or not sidecar_path.is_file() or not sidecar_sha_path.is_file():
            raise PpoLoopError("SEALED_ARTIFACT_MISSING", f"Round {idx} rollout directory missing required manifest/sidecar files.")

        actual_ds_manifest_sha = sha256_file(ds_manifest_path).lower()
        actual_sidecar_sha = sha256_file(sidecar_path).lower()
        if actual_ds_manifest_sha != str(entry.get("dataset_manifest_sha256") or "").lower():
            raise PpoLoopError("SEALED_DATASET_SHA_MISMATCH", f"Round {idx} dataset manifest SHA mismatch.")
        if actual_sidecar_sha != str(entry.get("sidecar_sha256") or "").lower():
            raise PpoLoopError("SEALED_SIDECAR_SHA_MISMATCH", f"Round {idx} ppo_sidecar.json SHA mismatch.")

        side_sha_lines = [ln.strip() for ln in sidecar_sha_path.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if len(side_sha_lines) != 1 or side_sha_lines[0].split("  ", 1) != [actual_sidecar_sha, "ppo_sidecar.json"]:
            raise PpoLoopError("SEALED_SIDECAR_SHA_MISMATCH", f"Round {idx} ppo_sidecar.sha256 disagrees with ppo_sidecar.json.")

        ds_manifest = json.loads(ds_manifest_path.read_text(encoding="utf-8"))
        matches_per_iter = cfg.get("matches_per_iter", 0)
        expected_objective = HANCHAN_OBJECTIVE if matches_per_iter else ROUND_OBJECTIVE
        if (ds_manifest.get("export_mode") == HANCHAN_EXPORT_MODE) != bool(matches_per_iter):
            raise PpoLoopError("SEALED_ROLLOUT_MODE_MISMATCH", f"Round {idx} rollout unit disagrees with loop config.")
        if ds_manifest.get("policy_metadata", {}).get("ai_cheats_enabled") is not False:
            raise PpoLoopError("SEALED_POLICY_INVALID", f"Round {idx} sealed dataset has ai_cheats_enabled != false.")
        shards = ds_manifest.get("shards")
        if not isinstance(shards, list) or not shards:
            raise PpoLoopError("SEALED_DATASET_INVALID", f"Round {idx} dataset_manifest lacks shards.")
        req_rollout_files = ["dataset_manifest.json", "ppo_sidecar.json", "ppo_sidecar.sha256"]
        for sh in shards:
            req_rollout_files.append(str(sh["npz_path"]))
            req_rollout_files.append(str(sh["records_path"]))
        rollout_hashes = _verify_sha256_manifest_file(rollout_dir, required_relpaths=req_rollout_files)
        for sh in shards:
            npz_rel = str(sh["npz_path"]).replace("\\", "/")
            rec_rel = str(sh["records_path"]).replace("\\", "/")
            if rollout_hashes[npz_rel] != str(sh["sha256"]).lower() or (rollout_dir / npz_rel).stat().st_size != int(sh["byte_size"]):
                raise PpoLoopError("SEALED_DATASET_SHA_MISMATCH", f"Round {idx} shard {npz_rel} disagrees with dataset_manifest.json.")
            if rollout_hashes[rec_rel] != str(sh["records_sha256"]).lower():
                raise PpoLoopError("SEALED_DATASET_SHA_MISMATCH", f"Round {idx} shard records {rec_rel} disagrees with dataset_manifest.json.")

        sidecar_doc = json.loads(sidecar_path.read_text(encoding="utf-8"))
        if matches_per_iter and (
            not isinstance(sidecar_doc.get("hanchan_matches"), list)
            or len(sidecar_doc["hanchan_matches"]) != matches_per_iter
        ):
            raise PpoLoopError("SEALED_ROLLOUT_MODE_MISMATCH", f"Round {idx} half-match count disagrees with loop config.")
        if str(sidecar_doc.get("dataset_manifest_sha256") or "").lower() != actual_ds_manifest_sha:
            raise PpoLoopError("SEALED_SIDECAR_MISMATCH", f"Round {idx} sidecar dataset_manifest_sha256 mismatch.")
        mb = sidecar_doc.get("model_binding", {})
        expected_behavior_model_id = init_info["init_model_id"] if idx == 1 else str(sealed[idx - 2]["model_id"])
        expected_behavior_onnx_sha = init_info["init_onnx_sha256"] if idx == 1 else str(sealed[idx - 2]["onnx_sha256"]).lower()
        expected_behavior_manifest_sha = init_info["init_manifest_sha256"] if idx == 1 else str(sealed[idx - 2]["onnx_manifest_sha256"]).lower()
        if (
            entry.get("behavior_model_id") != expected_behavior_model_id
            or str(entry.get("behavior_onnx_sha256") or "").lower() != expected_behavior_onnx_sha
            or str(mb.get("model_id") or "") != expected_behavior_model_id
            or str(mb.get("onnx_sha256") or "").lower() != expected_behavior_onnx_sha
            or str(mb.get("onnx_manifest_sha256") or "").lower() != expected_behavior_manifest_sha
            or str(mb.get("master_ppo_sample_seed_hex") or "").lower() != expected_sample_seed_hex.lower()
        ):
            raise PpoLoopError("SEALED_BEHAVIOR_BINDING_MISMATCH", f"Round {idx} sidecar behavior/seed binding mismatch.")

        # 2. Verify train directory, ppo_round_summary.json, checkpoint payload & lineage
        train_summary_path = train_dir / "ppo_round_summary.json"
        _verify_sha256_manifest_file(train_dir, required_relpaths=[ckpt_path.name, "ppo_round_summary.json"])
        if sha256_file(ckpt_path).lower() != str(entry.get("checkpoint_sha256") or "").lower():
            raise PpoLoopError("SEALED_CHECKPOINT_SHA_MISMATCH", f"Round {idx} checkpoint SHA mismatch.")
        train_summary = json.loads(train_summary_path.read_text(encoding="utf-8"))
        rb = train_summary.get("rollout_binding", {})
        if (
            train_summary.get("status") != "PASS"
            or train_summary.get("training_objective", ROUND_OBJECTIVE) != expected_objective
            or train_summary.get("ppo_round") != idx
            or train_summary.get("model_id") != entry.get("model_id")
            or str(train_summary.get("checkpoint", {}).get("sha256") or "").lower() != str(entry["checkpoint_sha256"]).lower()
            or str(rb.get("dataset_manifest_sha256") or "").lower() != actual_ds_manifest_sha
            or str(rb.get("sidecar_sha256") or "").lower() != actual_sidecar_sha
            or str(rb.get("master_ppo_sample_seed_hex") or "").lower() != expected_sample_seed_hex.lower()
            or str(rb.get("behavior_onnx_sha256") or "").lower() != expected_behavior_onnx_sha
            or str(train_summary.get("bc_source", {}).get("bc_checkpoint_sha256") or "").lower() != init_info["bc_ckpt_sha256"]
        ):
            raise PpoLoopError("SEALED_TRAIN_SUMMARY_MISMATCH", f"Round {idx} ppo_round_summary.json disagrees with sealed entry.")

        ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
        try:
            validate_ppo_checkpoint_payload(
                ckpt,
                expected_model_id=str(entry["model_id"]),
                expected_checkpoint_sha256=str(entry["checkpoint_sha256"]),
                actual_checkpoint_sha256=str(entry["checkpoint_sha256"]),
            )
        except L1PpoExportError as exc:
            raise PpoLoopError("SEALED_CHECKPOINT_INVALID", f"Round {idx} checkpoint validation failed: {exc}") from exc
        if (
            ckpt["ppo_round"] != idx
            or ckpt.get("training_objective", ROUND_OBJECTIVE) != expected_objective
            or str(ckpt["bc_source"]["bc_checkpoint_sha256"]).lower() != init_info["bc_ckpt_sha256"]
            or str(ckpt["rollout_lineage"][-1]["dataset_manifest_sha256"]).lower() != actual_ds_manifest_sha
            or str(ckpt["rollout_lineage"][-1]["sidecar_sha256"]).lower() != actual_sidecar_sha
        ):
            raise PpoLoopError("SEALED_CHECKPOINT_LINEAGE_MISMATCH", f"Round {idx} checkpoint provenance disagrees with sealed entry.")

        # 3. Verify ONNX directory, manifest, reference_outputs & hashes
        if not onnx_manifest_path.is_file():
            raise PpoLoopError("SEALED_ARTIFACT_MISSING", f"Round {idx} missing {onnx_manifest_path}.")
        if sha256_file(onnx_manifest_path).lower() != str(entry.get("onnx_manifest_sha256") or "").lower():
            raise PpoLoopError("SEALED_MANIFEST_SHA_MISMATCH", f"Round {idx} ONNX manifest SHA mismatch.")
        onnx_manifest = json.loads(onnx_manifest_path.read_text(encoding="utf-8"))
        ref_file = str(onnx_manifest.get("reference_outputs", {}).get("file") or "")
        onnx_file = str(onnx_manifest.get("onnx_artifact", {}).get("file") or "")
        if not ref_file or Path(ref_file).name != ref_file or onnx_file != onnx_path.name:
            raise PpoLoopError("SEALED_MANIFEST_INVALID", f"Round {idx} ONNX manifest file names mismatch.")
        _verify_sha256_manifest_file(onnx_dir, required_relpaths=[onnx_file, ref_file, "model_manifest.v1.json"])
        if sha256_file(onnx_path).lower() != str(entry.get("onnx_sha256") or "").lower():
            raise PpoLoopError("SEALED_ONNX_SHA_MISMATCH", f"Round {idx} ONNX SHA mismatch.")
        ref_path = onnx_dir / ref_file
        if sha256_file(ref_path).lower() != str(onnx_manifest.get("reference_outputs", {}).get("sha256") or "").lower():
            raise PpoLoopError("SEALED_REFERENCE_SHA_MISMATCH", f"Round {idx} reference outputs SHA disagrees with manifest.")
        if (
            onnx_manifest.get("model_id") != entry.get("model_id")
            or str(onnx_manifest.get("onnx_artifact", {}).get("sha256") or "").lower() != str(entry["onnx_sha256"]).lower()
            or str(onnx_manifest.get("source_checkpoint", {}).get("sha256") or "").lower() != str(entry["checkpoint_sha256"]).lower()
            or str(onnx_manifest.get("bc_source", {}).get("bc_checkpoint_sha256") or "").lower() != init_info["bc_ckpt_sha256"]
            or str(onnx_manifest.get("source_checkpoint", {}).get("latest_rollout_dataset_manifest_sha256") or "").lower() != actual_ds_manifest_sha
            or str(onnx_manifest.get("source_checkpoint", {}).get("latest_rollout_sidecar_sha256") or "").lower() != actual_sidecar_sha
        ):
            raise PpoLoopError("SEALED_MANIFEST_BINDING_MISMATCH", f"Round {idx} ONNX manifest disagrees with sealed entry.")

    if sealed:
        last = sealed[-1]
        if (
            Path(str(state.get("latest_checkpoint_path") or "")).resolve() != Path(last["checkpoint_path"]).resolve()
            or str(state.get("latest_checkpoint_sha256") or "").lower() != str(last["checkpoint_sha256"]).lower()
            or Path(str(state.get("latest_onnx_dir") or "")).resolve() != Path(last["onnx_dir"]).resolve()
            or str(state.get("latest_onnx_sha256") or "").lower() != str(last["onnx_sha256"]).lower()
        ):
            raise PpoLoopError("LOOP_STATE_CORRUPT", "Top-level latest_* fields disagree with final sealed round.")


def _summarize_quarantined_attempt(quarantine_root: Path, round_idx: int) -> Dict[str, Any]:
    q_logs = quarantine_root / f"round_{round_idx:04d}" / "logs"
    stages: Dict[str, Any] = {}
    latest_stage = None
    for stage_key, state_name in (
        ("rollout", "01-rollout.state.json"),
        ("train_ppo", "02-train-ppo.state.json"),
        ("export_onnx", "03-export-onnx.state.json"),
    ):
        st_path = q_logs / state_name
        if st_path.is_file() and not _is_reparse_point(st_path):
            try:
                doc = json.loads(st_path.read_text(encoding="utf-8"))
                stages[stage_key] = {
                    "attempt_id": doc.get("attempt_id"),
                    "status": doc.get("status"),
                    "exit_code": doc.get("exit_code"),
                    "coordinator_pid": doc.get("coordinator_pid"),
                    "child_pid": doc.get("child_pid"),
                    "started_utc": doc.get("started_utc"),
                    "finished_utc": doc.get("finished_utc"),
                }
                latest_stage = stage_key
            except Exception:
                stages[stage_key] = {"status": "corrupt_state_json"}
                latest_stage = stage_key
    return {
        "latest_stage": latest_stage,
        "stages": stages,
    }


def _quarantine_unsealed_round(run_dir: Path, round_idx: int) -> Optional[Path]:
    round_dir = run_dir / f"round_{round_idx:04d}"
    if os.path.lexists(str(round_dir)) and _is_reparse_point(round_dir):
        raise PpoLoopError("SEALED_OWNERSHIP_MISMATCH", f"Refusing reparse/junction unsealed round dir: {round_dir}")
    staging_candidates = list(run_dir.glob(f".round_{round_idx:04d}*"))
    if round_dir.exists():
        staging_candidates.extend(list(round_dir.glob("*.staging-*")))
    if not round_dir.exists() and not staging_candidates:
        return None
    attempts_dir = run_dir / "interrupted_attempts"
    attempts_dir.mkdir(parents=True, exist_ok=True)
    if _is_reparse_point(attempts_dir):
        raise PpoLoopError("SEALED_OWNERSHIP_MISMATCH", f"Refusing reparse/junction attempts dir: {attempts_dir}")
    ts = dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%S_%fZ")
    quarantine_root: Optional[Path] = None
    for seq in range(1, 10000):
        candidate = attempts_dir / f"round_{round_idx:04d}_{ts}_{seq:04d}"
        try:
            candidate.mkdir(parents=False, exist_ok=False)
            quarantine_root = candidate
            break
        except FileExistsError:
            continue
    if quarantine_root is None:
        raise PpoLoopError("QUARANTINE_COLLISION", f"Unable to allocate unique quarantine dir for round {round_idx}")
    if round_dir.exists():
        shutil.move(str(round_dir), str(quarantine_root / round_dir.name))
    for st in list(run_dir.glob(f".round_{round_idx:04d}*")):
        shutil.move(str(st), str(quarantine_root / st.name))
    return quarantine_root


def _validate_cfg_timeouts(cfg: Dict[str, Any]) -> None:
    for key in ("stage_timeout_seconds", "heartbeat_seconds"):
        raw = cfg.get(key)
        if isinstance(raw, bool) or not isinstance(raw, (int, float)) or not math.isfinite(float(raw)) or float(raw) < 0.0:
            raise PpoLoopError("INVALID_TIMEOUT", f"Loop config {key} must be finite float >= 0, got {raw!r}")
    rt = cfg.get("round_timeout_seconds", 60)
    if type(rt) is not int or rt < 1:
        raise PpoLoopError("INVALID_TIMEOUT", f"Loop config round_timeout_seconds must be >= 1 int, got {rt!r}")


def run_loop(args: argparse.Namespace) -> int:
    repo_root = args.repo_root.resolve()
    t_all0 = time.perf_counter()
    overall_deadline = (t_all0 + float(args.overall_timeout_seconds)) if args.overall_timeout_seconds > 0.0 else None

    if args.resume_dir is not None:
        if args.run_dir is not None or args.init_bc_checkpoint is not None or args.init_onnx_dir is not None:
            raise PpoLoopError("INVALID_CLI_ARGS", "--resume-dir cannot be combined with --run-dir or --init-* options.")
        run_dir = Path(os.path.abspath(str(args.resume_dir)))
        if _is_reparse_point(run_dir):
            raise PpoLoopError("LOOP_STATE_OWNERSHIP_MISMATCH", f"Refusing reparse/junction resume directory: {run_dir}")
        if not run_dir.is_dir():
            raise PpoLoopError("LOOP_STATE_MISSING", f"Resume directory does not exist: {run_dir}")
        state_path = run_dir / "loop_state.json"

        with _acquire_run_dir_lock(run_dir):
            if not state_path.is_file() or _is_reparse_point(state_path):
                raise PpoLoopError("LOOP_STATE_MISSING", f"Missing loop_state.json in {run_dir}")
            state = json.loads(state_path.read_text(encoding="utf-8"))
            cfg = state["config"]
            _validate_cfg_timeouts(cfg)
            rollout_threads = cfg.get("onnx_intra_op_threads", 1)
            if type(rollout_threads) is not int or rollout_threads < 1:
                raise PpoLoopError("INVALID_ONNX_THREADS", "Saved ONNX inference thread count must be a positive integer.")
            if args.onnx_intra_op_threads is not None and args.onnx_intra_op_threads != rollout_threads:
                raise PpoLoopError("ONNX_THREADS_MISMATCH", "Resume uses the rollout thread count saved in the loop configuration.")
            if args.matches_per_iter is not None and args.matches_per_iter != cfg.get("matches_per_iter", 0):
                raise PpoLoopError("ROLLOUT_MODE_MISMATCH", "Resume uses the rollout unit saved in the loop configuration.")
            if args.rounds_per_iter is not None and args.rounds_per_iter != cfg["rounds_per_iter"]:
                raise PpoLoopError("ROLLOUT_MODE_MISMATCH", "Resume uses the rollout unit saved in the loop configuration.")
            init_info = _verify_initial_bc_and_onnx(cfg)
            _verify_sealed_rounds(run_dir, state, init_info)
            sealed_rounds: List[Dict[str, Any]] = list(state["sealed_rounds"])
            next_round = len(sealed_rounds) + 1
            if next_round > args.target_rounds:
                print(
                    f"L1_PPO_LOOP_ALREADY_COMPLETE sealed_rounds={len(sealed_rounds)} target={args.target_rounds} run_dir={run_dir}",
                    flush=True,
                )
                return 0
            quarantined = _quarantine_unsealed_round(run_dir, next_round)
            if quarantined is not None:
                state.setdefault("interruption_recoveries", []).append(
                    {
                        "status": "RECOVERED_AFTER_INTERRUPTION",
                        "resumed_from_sealed_round": len(sealed_rounds),
                        "target_round_restarted": next_round,
                        "quarantined_partial_dir": str(quarantined),
                        "recovered_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
                        "quarantined_stage_summary": _summarize_quarantined_attempt(quarantined, next_round),
                    }
                )
            state["target_rounds"] = int(args.target_rounds)
            _atomic_write_json(state_path, state)
            return _execute_remaining_rounds(
                args=args,
                repo_root=repo_root,
                run_dir=run_dir,
                state_path=state_path,
                state=state,
                cfg=cfg,
                sealed_rounds=sealed_rounds,
                next_round=next_round,
                overall_deadline=overall_deadline,
            )

    if args.run_dir is None or args.init_bc_checkpoint is None or args.init_onnx_dir is None:
        raise PpoLoopError("INVALID_CLI_ARGS", "Fresh run requires --run-dir, --init-bc-checkpoint, and --init-onnx-dir.")
    run_dir = args.run_dir.resolve()
    if run_dir.exists() and any(run_dir.iterdir()):
        raise PpoLoopError("OUTPUT_DIR_OCCUPIED", f"Refusing to overwrite non-empty --run-dir: {run_dir}")

    bc_ckpt_path = args.init_bc_checkpoint.resolve()
    init_onnx_dir = args.init_onnx_dir.resolve()
    if not bc_ckpt_path.is_file() or not (init_onnx_dir / "model_manifest.v1.json").is_file():
        raise PpoLoopError("INIT_INPUT_MISSING", "Initial BC checkpoint or ONNX directory missing.")
    bc_ckpt_sha = sha256_file(bc_ckpt_path)
    if args.expected_bc_checkpoint_sha256 and bc_ckpt_sha.lower() != args.expected_bc_checkpoint_sha256.lower():
        raise PpoLoopError("CHECKPOINT_SHA256_MISMATCH", f"BC checkpoint sha={bc_ckpt_sha} != expected={args.expected_bc_checkpoint_sha256}")

    init_manifest_path = init_onnx_dir / "model_manifest.v1.json"
    init_manifest = json.loads(init_manifest_path.read_text(encoding="utf-8"))
    init_onnx_path = init_onnx_dir / init_manifest["onnx_artifact"]["file"]
    init_onnx_sha = sha256_file(init_onnx_path)
    if args.expected_init_onnx_sha256 and init_onnx_sha.lower() != args.expected_init_onnx_sha256.lower():
        raise PpoLoopError("ONNX_SHA_MISMATCH", f"Init ONNX sha={init_onnx_sha} != expected={args.expected_init_onnx_sha256}")

    is_hanchan = args.rounds_per_iter is None
    cfg = {
        "python_exe": str(Path(args.python_exe).resolve()),
        "dotnet_exe": str(Path(args.dotnet_exe)),
        "runner_dll": str((repo_root / args.runner_dll).resolve()) if not Path(args.runner_dll).is_absolute() else str(args.runner_dll),
        "pythonpath": args.pythonpath or os.environ.get("PYTHONPATH", ""),
        "ppo_model_id": args.ppo_model_id,
        "init_bc_checkpoint": str(bc_ckpt_path),
        "init_bc_checkpoint_sha256": bc_ckpt_sha,
        "init_onnx_dir": str(init_onnx_dir),
        "init_onnx_sha256": init_onnx_sha,
        "init_onnx_manifest_sha256": sha256_file(init_manifest_path),
        "base_seed": int(args.base_seed),
        "base_sample_seed": int(args.base_sample_seed),
        "seed_stride": int(args.seed_stride),
        "train_seed": int(args.train_seed),
        "rounds_per_iter": args.rounds_per_iter or 0,
        "matches_per_iter": (args.matches_per_iter or 4) if is_hanchan else 0,
        "export_workers": int(args.export_workers),
        "onnx_intra_op_threads": args.onnx_intra_op_threads or 1,
        "seat_profiles": args.seat_profiles,
        "character_ids": args.character_ids,
        "authorized_seats": args.authorized_seats,
        "shard_max_samples": int(args.shard_max_samples),
        "split_ratios": args.split_ratios,
        "splits": args.splits,
        "ppo_epochs": int(args.ppo_epochs),
        "minibatch_size": int(args.minibatch_size),
        "lr": float(args.lr),
        "weight_decay": float(args.weight_decay),
        "clip_eps": float(args.clip_eps),
        "vf_coef": float(args.vf_coef),
        "ent_coef": float(args.ent_coef),
        "gamma": args.gamma if args.gamma is not None else (1.0 if is_hanchan else 0.99),
        "gae_lambda": args.gae_lambda if args.gae_lambda is not None else (1.0 if is_hanchan else 0.95),
        "max_grad_norm": float(args.max_grad_norm),
        "logit_reg_coef": float(args.logit_reg_coef),
        "logit_reg_threshold": float(args.logit_reg_threshold),
        "num_threads": int(args.num_threads),
        "round_timeout_seconds": int(args.round_timeout_seconds),
        "stage_timeout_seconds": float(args.stage_timeout_seconds),
        "heartbeat_seconds": float(args.heartbeat_seconds),
    }
    _verify_initial_bc_and_onnx(cfg)

    run_dir.mkdir(parents=True, exist_ok=True)
    with _acquire_run_dir_lock(run_dir):
        non_lock_items = [p for p in run_dir.iterdir() if p.name not in (LOCK_FILENAME, OWNER_FILENAME)]
        if non_lock_items:
            raise PpoLoopError("OUTPUT_DIR_OCCUPIED", f"Refusing to overwrite non-empty --run-dir: {run_dir}")
        state = {
            "schema_version": LOOP_STATE_SCHEMA,
            "created_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
            "repo_root": str(repo_root),
            "run_dir": str(run_dir),
            "target_rounds": int(args.target_rounds),
            "config": cfg,
            "sealed_rounds": [],
            "interruption_recoveries": [],
        }
        state_path = run_dir / "loop_state.json"
        _atomic_write_json(state_path, state)
        return _execute_remaining_rounds(
            args=args,
            repo_root=repo_root,
            run_dir=run_dir,
            state_path=state_path,
            state=state,
            cfg=cfg,
            sealed_rounds=[],
            next_round=1,
            overall_deadline=overall_deadline,
        )


def _execute_remaining_rounds(
    *,
    args: argparse.Namespace,
    repo_root: Path,
    run_dir: Path,
    state_path: Path,
    state: Dict[str, Any],
    cfg: Dict[str, Any],
    sealed_rounds: List[Dict[str, Any]],
    next_round: int,
    overall_deadline: Optional[float],
) -> int:
    child_env = dict(os.environ)
    if cfg.get("pythonpath"):
        child_env["PYTHONPATH"] = str(cfg["pythonpath"])

    def _remaining_timeout(default_stage: float) -> float:
        if not math.isfinite(default_stage) or default_stage < 0.0:
            raise PpoLoopError("INVALID_TIMEOUT", f"Invalid stage timeout: {default_stage!r}")
        if overall_deadline is None:
            return default_stage
        rem = overall_deadline - time.perf_counter()
        if rem <= 0.0:
            raise TimeoutError("Overall loop timeout exceeded.")
        if default_stage <= 0.0:
            return rem
        return min(default_stage, rem)

    for r_idx in range(next_round, args.target_rounds + 1):
        round_dir = run_dir / f"round_{r_idx:04d}"
        round_dir.mkdir(parents=True, exist_ok=True)
        logs_dir = round_dir / "logs"
        logs_dir.mkdir(parents=True, exist_ok=True)

        if r_idx == 1:
            behavior_onnx_dir = Path(cfg["init_onnx_dir"])
            prev_ckpt_path = Path(cfg["init_bc_checkpoint"])
        else:
            prev_sealed = sealed_rounds[-1]
            behavior_onnx_dir = Path(prev_sealed["onnx_dir"])
            prev_ckpt_path = Path(prev_sealed["checkpoint_path"])

        rollout_seed = int(cfg["base_seed"]) + (r_idx - 1) * int(cfg["seed_stride"])
        sample_seed = int(cfg["base_sample_seed"]) + (r_idx - 1) * int(cfg["seed_stride"])
        sample_seed_hex = f"0x{sample_seed:016X}"

        rollout_dir = round_dir / "rollout-dataset"
        train_dir = round_dir / "train"
        onnx_dir = round_dir / "exported-onnx"

        rollout_timeout_s = _remaining_timeout(float(cfg["stage_timeout_seconds"]))
        # Stage 1: Real .NET rollout sampling
        matches_per_iter = cfg.get("matches_per_iter", 0)
        if matches_per_iter:
            sampling_units = ["--hanchan-matches", str(matches_per_iter)]
        else:
            sampling_units = ["--rounds", str(cfg["rounds_per_iter"]), "--export-workers", str(cfg["export_workers"])]
        rollout_cmd = [
            cfg["dotnet_exe"],
            "exec",
            cfg["runner_dll"],
            "--export-dataset",
            "--output",
            str(rollout_dir),
            *sampling_units,
            "--seed",
            str(rollout_seed),
            "--seat-profiles",
            str(cfg["seat_profiles"]),
            "--character-ids",
            str(cfg["character_ids"]),
            "--disable-ai-cheats",
            "--authorized-seats",
            str(cfg["authorized_seats"]),
            "--shard-max-samples",
            str(cfg["shard_max_samples"]),
            "--split-ratios",
            str(cfg["split_ratios"]),
            "--model-dir",
            str(behavior_onnx_dir),
            "--ppo-sample-seed",
            str(sample_seed),
            "--round-timeout-seconds",
            str(cfg["round_timeout_seconds"]),
            "--overall-timeout-minutes",
            str(max(1, int(math.ceil(rollout_timeout_s / 60.0)))) if rollout_timeout_s > 0.0 else "60",
        ]
        rollout_threads = cfg.get("onnx_intra_op_threads", 1)
        if rollout_threads != 1:
            rollout_cmd.extend(["--onnx-intra-op-threads", str(rollout_threads)])
        rc = _run_subprocess_with_heartbeat(
            rollout_cmd,
            cwd=repo_root,
            log_path=logs_dir / "01-rollout.log",
            stage_name=f"round_{r_idx}:rollout",
            timeout_seconds=rollout_timeout_s,
            heartbeat_seconds=float(cfg["heartbeat_seconds"]),
            env=child_env,
            attempt_meta={
                "run_dir": str(run_dir),
                "round": r_idx,
                "stage": "rollout",
                "behavior_onnx_dir": str(behavior_onnx_dir),
                "rollout_seed": rollout_seed,
                "sample_seed": sample_seed,
                "sample_seed_hex": sample_seed_hex,
                "rounds_per_iter": int(cfg["rounds_per_iter"]),
                "matches_per_iter": matches_per_iter,
            },
        )
        if rc != 0:
            raise PpoLoopError("ROLLOUT_FAILED", f"Round {r_idx} rollout exited with code {rc}; see {logs_dir / '01-rollout.log'}")

        # Stage 2: Strict PPO verification & update
        train_cmd = [
            cfg["python_exe"],
            "-B",
            str(SCRIPT_DIR / "train_l1_ppo.py"),
            "--sampling-onnx-dir",
            str(behavior_onnx_dir),
            "--ppo-dataset",
            str(rollout_dir),
            "--expected-sampling-seed",
            sample_seed_hex,
            "--ppo-model-id",
            str(cfg["ppo_model_id"]),
            "--output-dir",
            str(train_dir),
            "--splits",
            str(cfg["splits"]),
            "--ppo-epochs",
            str(cfg["ppo_epochs"]),
            "--minibatch-size",
            str(cfg["minibatch_size"]),
            "--lr",
            str(cfg["lr"]),
            "--weight-decay",
            str(cfg.get("weight_decay", 0.05)),
            "--clip-eps",
            str(cfg["clip_eps"]),
            "--vf-coef",
            str(cfg["vf_coef"]),
            "--ent-coef",
            str(cfg["ent_coef"]),
            "--gamma",
            str(cfg["gamma"]),
            "--gae-lambda",
            str(cfg["gae_lambda"]),
            "--max-grad-norm",
            str(cfg["max_grad_norm"]),
            "--logit-reg-coef",
            str(cfg.get("logit_reg_coef", 2e-3)),
            "--logit-reg-threshold",
            str(cfg.get("logit_reg_threshold", 20.0)),
            "--num-threads",
            str(cfg["num_threads"]),
            "--timeout-seconds",
            str(_remaining_timeout(float(cfg["stage_timeout_seconds"]))),
            "--heartbeat-seconds",
            str(cfg["heartbeat_seconds"]),
        ]
        if r_idx == 1:
            train_cmd.extend([
                "--init-bc-checkpoint",
                str(prev_ckpt_path),
                "--init-onnx-dir",
                str(behavior_onnx_dir),
                "--expected-bc-checkpoint-sha256",
                str(cfg["init_bc_checkpoint_sha256"]),
                "--seed",
                str(cfg["train_seed"]),
            ])
        else:
            train_cmd.extend(["--resume-checkpoint", str(prev_ckpt_path)])

        rc = _run_subprocess_with_heartbeat(
            train_cmd,
            cwd=repo_root,
            log_path=logs_dir / "02-train-ppo.log",
            stage_name=f"round_{r_idx}:train_ppo",
            timeout_seconds=_remaining_timeout(float(cfg["stage_timeout_seconds"])),
            heartbeat_seconds=float(cfg["heartbeat_seconds"]),
            env=child_env,
            attempt_meta={
                "run_dir": str(run_dir),
                "round": r_idx,
                "stage": "train_ppo",
                "behavior_onnx_dir": str(behavior_onnx_dir),
                "input_checkpoint_path": str(prev_ckpt_path),
                "sample_seed_hex": sample_seed_hex,
            },
        )
        if rc != 0:
            raise PpoLoopError("TRAIN_FAILED", f"Round {r_idx} train_l1_ppo exited with code {rc}; see {logs_dir / '02-train-ppo.log'}")

        train_summary = json.loads((train_dir / "ppo_round_summary.json").read_text(encoding="utf-8"))
        ckpt_path = Path(train_summary["checkpoint"]["path"])
        ckpt_sha = str(train_summary["checkpoint"]["sha256"])
        round_model_id = str(train_summary["model_id"])

        # Stage 3: Export ONNX + reference outputs + manifest
        export_cmd = [
            cfg["python_exe"],
            "-B",
            str(SCRIPT_DIR / "export_l1_ppo_onnx.py"),
            "--checkpoint",
            str(ckpt_path),
            "--output-dir",
            str(onnx_dir),
            "--expected-model-id",
            round_model_id,
            "--expected-checkpoint-sha256",
            ckpt_sha,
            "--purpose",
            "l1_no_cheat_ppo_dev_cpu",
        ]
        rc = _run_subprocess_with_heartbeat(
            export_cmd,
            cwd=repo_root,
            log_path=logs_dir / "03-export-onnx.log",
            stage_name=f"round_{r_idx}:export_onnx",
            timeout_seconds=_remaining_timeout(float(cfg["stage_timeout_seconds"])),
            heartbeat_seconds=float(cfg["heartbeat_seconds"]),
            env=child_env,
            attempt_meta={
                "run_dir": str(run_dir),
                "round": r_idx,
                "stage": "export_onnx",
                "model_id": round_model_id,
                "checkpoint_sha256": ckpt_sha,
            },
        )
        if rc != 0:
            raise PpoLoopError("EXPORT_FAILED", f"Round {r_idx} export_l1_ppo_onnx exited with code {rc}; see {logs_dir / '03-export-onnx.log'}")

        onnx_manifest_path = onnx_dir / "model_manifest.v1.json"
        onnx_manifest = json.loads(onnx_manifest_path.read_text(encoding="utf-8"))
        onnx_path = onnx_dir / onnx_manifest["onnx_artifact"]["file"]

        sealed_entry = {
            "ppo_round": r_idx,
            "model_id": round_model_id,
            "behavior_model_id": train_summary["rollout_binding"]["behavior_model_id"],
            "behavior_onnx_sha256": train_summary["rollout_binding"]["behavior_onnx_sha256"],
            "rollout_seed": rollout_seed,
            "sample_seed": sample_seed,
            "sample_seed_hex": sample_seed_hex,
            "rollout_dir": str(rollout_dir),
            "dataset_manifest_sha256": train_summary["rollout_binding"]["dataset_manifest_sha256"],
            "sidecar_sha256": train_summary["rollout_binding"]["sidecar_sha256"],
            "train_dir": str(train_dir),
            "checkpoint_path": str(ckpt_path),
            "checkpoint_sha256": ckpt_sha,
            "onnx_dir": str(onnx_dir),
            "onnx_path": str(onnx_path),
            "onnx_sha256": sha256_file(onnx_path),
            "onnx_manifest_path": str(onnx_manifest_path),
            "onnx_manifest_sha256": sha256_file(onnx_manifest_path),
            "sealed_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        }
        sealed_rounds.append(sealed_entry)
        state["sealed_rounds"] = sealed_rounds
        state["latest_sealed_round"] = r_idx
        state["latest_checkpoint_path"] = str(ckpt_path)
        state["latest_checkpoint_sha256"] = ckpt_sha
        state["latest_onnx_dir"] = str(onnx_dir)
        state["latest_onnx_sha256"] = sealed_entry["onnx_sha256"]
        _atomic_write_json(state_path, state)
        print(
            f"L1_PPO_LOOP_ROUND_SEALED round={r_idx}/{args.target_rounds} model_id={round_model_id} "
            f"ckpt_sha256={ckpt_sha} onnx_sha256={sealed_entry['onnx_sha256']}",
            flush=True,
        )

    print(
        f"L1_PPO_LOOP_PASS sealed_rounds={len(sealed_rounds)} latest_model={sealed_rounds[-1]['model_id']} "
        f"latest_ckpt={sealed_rounds[-1]['checkpoint_path']} latest_onnx={sealed_rounds[-1]['onnx_path']}",
        flush=True,
    )
    return 0


def main() -> int:
    import math as _math  # noqa: F401
    globals()["math"] = _math
    parser = argparse.ArgumentParser(description="Resumable L1 no-cheat PPO multi-round training loop.")
    parser.add_argument("--repo-root", type=Path, default=Path("."))
    parser.add_argument("--run-dir", type=Path, default=None)
    parser.add_argument("--resume-dir", type=Path, default=None)
    parser.add_argument("--target-rounds", type=int, required=True)
    parser.add_argument("--init-bc-checkpoint", type=Path, default=None)
    parser.add_argument("--init-onnx-dir", type=Path, default=None)
    parser.add_argument("--expected-bc-checkpoint-sha256", type=str, default=None)
    parser.add_argument("--expected-init-onnx-sha256", type=str, default=None)
    parser.add_argument("--ppo-model-id", type=str, default="mahjong-l1-ppo-dev-v1")
    parser.add_argument("--python-exe", type=Path, default=Path(sys.executable))
    parser.add_argument("--dotnet-exe", type=Path, default=Path("D:/game_dev_tools/dotnet/dotnet.exe"))
    parser.add_argument("--runner-dll", type=str, default="dotnet/tools/CheatAiBatchRunner/bin/Release/net8.0/CheatAiBatchRunner.dll")
    parser.add_argument("--pythonpath", type=str, default=None)
    parser.add_argument("--base-seed", type=int, default=202612071000)
    parser.add_argument("--base-sample-seed", type=int, default=202612072000)
    parser.add_argument("--seed-stride", type=int, default=1000)
    parser.add_argument("--train-seed", type=int, default=2026120731)
    rollout_units = parser.add_mutually_exclusive_group()
    rollout_units.add_argument("--matches-per-iter", type=int, help="Complete East-South matches per iteration (fresh default: 4).")
    rollout_units.add_argument("--rounds-per-iter", type=int, help="Use the legacy single-hand score objective.")
    parser.add_argument("--export-workers", type=int, default=4, help="Rollout workers for legacy single-hand sampling.")
    parser.add_argument("--onnx-intra-op-threads", type=int, default=None,
                        help="CPU inference threads per rollout worker (fresh default: 1, resume: saved count).")
    parser.add_argument("--seat-profiles", type=str, default="onnx-cpu,onnx-cpu,onnx-cpu,onnx-cpu")
    parser.add_argument("--character-ids", type=str, default="octopus,octopus,octopus,octopus")
    parser.add_argument("--authorized-seats", type=str, default="all")
    parser.add_argument("--shard-max-samples", type=int, default=4096)
    parser.add_argument("--split-ratios", type=str, default="0.8,0.1,0.1")
    parser.add_argument("--splits", type=str, default="train")
    parser.add_argument("--ppo-epochs", type=int, default=4)
    parser.add_argument("--minibatch-size", type=int, default=256)
    parser.add_argument("--lr", type=float, default=2e-5)
    parser.add_argument("--weight-decay", type=float, default=0.05)
    parser.add_argument("--clip-eps", type=float, default=0.2)
    parser.add_argument("--vf-coef", type=float, default=0.5)
    parser.add_argument("--ent-coef", type=float, default=0.01)
    parser.add_argument("--gamma", type=float, help="Discount (half-match default 1.0, single-hand default 0.99).")
    parser.add_argument("--gae-lambda", type=float, help="GAE lambda (half-match default 1.0, single-hand default 0.95).")
    parser.add_argument("--max-grad-norm", type=float, default=0.5)
    parser.add_argument("--logit-reg-coef", type=float, default=2e-3)
    parser.add_argument("--logit-reg-threshold", type=float, default=20.0)
    parser.add_argument("--num-threads", type=int, default=1)
    parser.add_argument("--round-timeout-seconds", type=int, default=60)
    parser.add_argument("--stage-timeout-seconds", type=float, default=600.0)
    parser.add_argument("--overall-timeout-seconds", type=float, default=1800.0)
    parser.add_argument("--heartbeat-seconds", type=float, default=30.0)
    args = parser.parse_args()

    try:
        if args.target_rounds < 1:
            raise PpoLoopError("INVALID_TARGET_ROUNDS", "--target-rounds must be >= 1.")
        for t_name, t_val in (
            ("--stage-timeout-seconds", args.stage_timeout_seconds),
            ("--overall-timeout-seconds", args.overall_timeout_seconds),
            ("--heartbeat-seconds", args.heartbeat_seconds),
        ):
            if not math.isfinite(float(t_val)) or float(t_val) < 0.0:
                raise PpoLoopError("INVALID_TIMEOUT", f"{t_name} must be finite and >= 0, got {t_val!r}.")
        if args.onnx_intra_op_threads is not None and args.onnx_intra_op_threads < 1:
            raise PpoLoopError("INVALID_ONNX_THREADS", "--onnx-intra-op-threads must be >= 1.")
        if args.round_timeout_seconds < 1:
            raise PpoLoopError("INVALID_TIMEOUT", "--round-timeout-seconds must be >= 1.")
        if any(count is not None and count < 1 for count in (args.rounds_per_iter, args.matches_per_iter)):
            raise PpoLoopError("INVALID_ROLLOUT_COUNT", "Rollout count must be >= 1.")
        if any(x is not None and not 0.0 <= x <= 1.0 for x in (args.gamma, args.gae_lambda)):
            raise PpoLoopError("INVALID_HYPERPARAM", "Gamma and GAE lambda must be within [0, 1].")
        return run_loop(args)
    except (PpoLoopError, TimeoutError) as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
