"""Change only the Simplified Chinese Weasel profile's Windows language indicator."""
import argparse
from contextlib import ExitStack
import ctypes
import hashlib
import os
from pathlib import Path
import struct
import sys
import tempfile
import winreg


PROFILE = (
    r"SOFTWARE\Microsoft\CTF\TIP\{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}"
    r"\LanguageProfile\0x00000804\{3D02CAB6-2B8E-4781-BA20-1C9267529467}"
)


def validate_resource_dll(data):
    offset = struct.unpack_from("<I", data, 0x3c)[0]
    opt = offset + 24
    optional_size = struct.unpack_from("<H", data, offset+20)[0]
    section = opt + optional_size
    if (data[:2] != b"MZ" or data[offset:offset+4] != b"PE\0\0" or
            struct.unpack_from("<H", data, offset+6)[0] != 1 or
            struct.unpack_from("<H", data, opt)[0] != 0x20b or
            struct.unpack_from("<I", data, opt+16)[0] != 0 or
            data[section:section+8] != b".rsrc\0\0\0" or
            struct.unpack_from("<I", data, section+36)[0] != 0x40000040 or
            any(data[opt+112:opt+128]) or any(data[opt+136:section])):
        raise ValueError("语言栏资源必须仅含只读图标，无入口点或导入表。")


def configure(use_luma):
    original = Path(os.environ["WINDIR"]) / "system32" / "weasel.dll"
    program_files = Path(os.environ.get("ProgramW6432") or os.environ["ProgramFiles"])
    root = program_files / "Rime"
    # Shell image caches are keyed by path and resource index. Keep a new
    # revision at a fresh path so existing clients can finish using the old one.
    source = Path(__file__).resolve().parent / "icons/LumaInput.Icons.dll"
    original_luma = root / "LumaInput" / source.name
    target = original_luma
    if use_luma:
        icon = source.read_bytes()
        validate_resource_dll(icon)
        digest = hashlib.sha256(icon).hexdigest()[:16]
        target = original_luma.with_name("LumaInput.Icons." + digest + ".dll")
    if not root.is_dir() or root.resolve() != root or target.resolve() != target:
        raise RuntimeError("未找到受保护的小狼毫安装目录。")
    selected = target if use_luma else original
    if not original.is_file():
        raise RuntimeError("未找到小狼毫的系统注册组件。")
    views = (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY) if (
        os.environ.get("ProgramW6432") or "64" in os.environ.get("PROCESSOR_ARCHITECTURE", "")
    ) else (0,)
    with ExitStack() as stack:
        records = []
        for view in views:
            try:
                key = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, PROFILE, 0,
                                     view | winreg.KEY_READ | winreg.KEY_SET_VALUE)
            except FileNotFoundError:
                continue
            stack.enter_context(key)
            value, kind = winreg.QueryValueEx(key, "IconFile")
            if kind != winreg.REG_SZ:
                raise RuntimeError("小狼毫使用了其他自定义图标，已保留原设置。")
            existing = Path(value)
            trusted = existing in (original, original_luma, target)
            if not trusted and existing.parent == target.parent and existing.is_file() and existing.resolve() == existing:
                blob = existing.read_bytes()
                prior_digest = hashlib.sha256(blob).hexdigest()[:16]
                trusted = existing.name.lower() == ("LumaInput.Icons." + prior_digest + ".dll").lower()
                if trusted:
                    validate_resource_dll(blob)
            if (not trusted or
                    winreg.QueryValueEx(key, "IconIndex")[0] != 0):
                raise RuntimeError("小狼毫使用了其他自定义图标，已保留原设置。")
            records.append((key, value))
        if not records:
            raise RuntimeError("未找到已安装的小狼毫简体中文输入配置。")
        if use_luma:
            if not target.is_file() or target.read_bytes() != icon:
                target.parent.mkdir(exist_ok=True)
                with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as file:
                    temp = Path(file.name)
                    file.write(icon)
                try:
                    temp.replace(target)
                finally:
                    temp.unlink(missing_ok=True)
        changed = []
        try:
            for key, value in records:
                if Path(value) != selected:
                    winreg.SetValueEx(key, "IconFile", 0, winreg.REG_SZ, str(selected))
                    changed.append((key, value))
        except OSError:
            for key, value in changed:
                winreg.SetValueEx(key, "IconFile", 0, winreg.REG_SZ, value)
            raise
    if changed:
        # Notify the input switcher using the same international-settings message
        # received after a language change. Existing applications keep their focus.
        result = ctypes.c_size_t()
        ctypes.windll.user32.SendMessageTimeoutW(
            0xFFFF, 0x001A, 0, ctypes.c_wchar_p("intl"), 0x0002, 100,
            ctypes.byref(result)
        )
    return selected


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("style", choices=("luma", "weasel"))
    try:
        print(configure(parser.parse_args().style == "luma"))
    except (OSError, RuntimeError, ValueError, struct.error) as error:
        sys.exit(str(error))
