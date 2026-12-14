"""A portable encrypted snapshot in the existing password-protected vault format."""
from datetime import datetime
import base64
from pathlib import Path
import secrets
from pin_auth import atomic_write


def create(directory, items, connection, *, derive, encrypt):
    """Called only after owner reauthentication. Never persist the recovery password."""
    recovery = base64.b32encode(secrets.token_bytes(20)).decode("ascii")
    recovery = "-".join(recovery[i:i + 4] for i in range(0, len(recovery), 4))
    salt = secrets.token_bytes(16)
    key = derive(recovery, salt)
    header = b"LUMAVAULT\x01" + salt
    encrypted = encrypt(items, connection, header, key)
    directory = Path(directory).resolve()
    backups = directory / "backups"
    backups.mkdir(mode=0o700, exist_ok=True)
    if backups.resolve() != backups:
        raise OSError("备份目录应位于保险库的数据目录内。")
    name = "LumaVault-" + datetime.now().strftime("%Y%m%d-%H%M%S") + "-" + secrets.token_hex(8) + ".luma"
    target = backups / name
    atomic_write(target, encrypted)
    return {"path": str(target), "recoveryCode": recovery}
