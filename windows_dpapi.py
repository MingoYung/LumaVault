"""Protect local application material with Windows current-user DPAPI."""
import ctypes
from ctypes import wintypes


class _Blob(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("data", ctypes.c_void_p)]


def transform(value, entropy_bytes, *, protect):
    # Entropy provides domain separation for independent app features.
    source = ctypes.create_string_buffer(value)
    entropy = ctypes.create_string_buffer(entropy_bytes)
    incoming = _Blob(len(value), ctypes.addressof(source))
    salt = _Blob(len(entropy_bytes), ctypes.addressof(entropy))
    result = _Blob()
    crypt = ctypes.WinDLL("crypt32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    api = crypt.CryptProtectData if protect else crypt.CryptUnprotectData
    # The optional description parameter is NULL for both API variants.
    api.argtypes = [ctypes.POINTER(_Blob), ctypes.c_void_p, ctypes.POINTER(_Blob),
                    ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(_Blob)]
    api.restype = wintypes.BOOL
    kernel.LocalFree.argtypes = [ctypes.c_void_p]
    kernel.LocalFree.restype = ctypes.c_void_p
    try:
        # CRYPTPROTECT_UI_FORBIDDEN; machine-wide protection is deliberately omitted.
        if not api(ctypes.byref(incoming), None, ctypes.byref(salt), None, None, 1, ctypes.byref(result)):
            raise OSError("当前 Windows 用户无法解密或保护此保险库材料。")
        return ctypes.string_at(result.data, result.size)
    finally:
        ctypes.memset(ctypes.addressof(source), 0, len(source))
        if result.data:
            ctypes.memset(result.data, 0, result.size)
            kernel.LocalFree(result.data)
