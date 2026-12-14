"""Save the local model connection token with current-user Windows DPAPI."""
from windows_dpapi import transform
import json
import os
from pathlib import Path
import re
import tempfile


def _file(port):
    if type(port) is not int or not 1 <= port <= 65535:
        raise ValueError("无效的本机连接端口。")
    if os.name != "nt" or not os.environ.get("LOCALAPPDATA"):
        raise OSError("本机连接需要 Windows 用户配置目录。")
    return Path(os.environ["LOCALAPPDATA"]) / "LumaVault" / "connections" / f"{port}.dpapi"


def _transform(value, port, *, protect):
    return transform(value, f"LumaVault/model-connection/v1/{port}".encode("ascii"), protect=protect)


_TOKEN = re.compile(rb"lvc_[A-Za-z0-9_-]{43}\Z")


def store(port: int, token: str, directory: Path | None = None) -> None:
    """Only accept a named-operations capability, never a source API credential."""
    path = _file(port)
    if not isinstance(token, str) or not token.isascii() or not _TOKEN.fullmatch(token.encode("ascii")):
        raise ValueError("无效的 AI 连接令牌。")
    payload = token.encode("ascii") if directory is None else json.dumps(
        [token, str(directory.resolve())], ensure_ascii=False).encode("utf-8")
    encrypted = _transform(payload, port, protect=True)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
            temporary = Path(stream.name)
            stream.write(encrypted)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def profile(port: int) -> tuple[str, Path] | None:
    path = _file(port)
    try:
        with path.open("rb") as source:
            encrypted = source.read(65537)
    except FileNotFoundError:
        return None
    if not encrypted or len(encrypted) > 65536:
        raise OSError("本机 AI 连接文件无效，请在保险库里重新连接。")
    payload = _transform(encrypted, port, protect=False)
    if _TOKEN.fullmatch(payload):
        # Previous releases stored only the token and used the default vault.
        return payload.decode("ascii"), path.parent.parent
    try:
        token, directory = json.loads(payload)
        if (not isinstance(token, str) or not _TOKEN.fullmatch(token.encode("ascii"))
                or not isinstance(directory, str) or not Path(directory).is_absolute()):
            raise ValueError
    except (TypeError, ValueError, RecursionError):
        raise OSError("本机 AI 连接令牌无效，请在保险库里重新连接。")
    return token, Path(directory)


def load(port: int) -> str | None:
    saved = profile(port)
    return saved[0] if saved else None


def forget(port: int) -> None:
    _file(port).unlink(missing_ok=True)
