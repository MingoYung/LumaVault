"""Per-vault Windows PIN protection, retry state and remembered unlock."""
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import tempfile
import time

from cryptography.hazmat.primitives.kdf.scrypt import Scrypt
from windows_dpapi import transform


MAGIC = b"LUMAVAULT\x02"


def atomic_write(path, data):
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(mode="wb", dir=path.parent, delete=False) as output:
            temporary = Path(output.name)
            output.write(data)
            output.flush()
            os.fsync(output.fileno())
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def new_pepper(salt):
    return transform(secrets.token_bytes(32), b"LumaVault/PIN/pepper/v1/" + salt, protect=True)


def key_from_pin(pin, salt, sealed):
    pepper = transform(sealed, b"LumaVault/PIN/pepper/v1/" + salt, protect=False)
    if len(pepper) != 32:
        raise OSError("PIN 保护数据无效。")
    mixed = hmac.digest(pepper, b"LumaVault/PIN/KDF/v1/" + pin.encode("ascii"), "sha256")
    return Scrypt(salt=salt, length=32, n=2**17, r=8, p=1).derive(mixed)


def header(salt, sealed):
    return MAGIC + salt + len(sealed).to_bytes(2, "big") + sealed


def read_limited(path, limit=16384):
    with path.open("rb") as source:
        data = source.read(limit + 1)
    if not data or len(data) > limit:
        raise OSError("本机保护数据异常。")
    return data


class LocalState:
    def __init__(self, directory):
        self.directory = directory
        self.ticket = directory / ".desktop-resume.dpapi"
        self.preference = directory / ".remember-choice"
        # Tickets copied with a backup to another folder cannot unlock that copy.
        where = os.path.normcase(str(directory.resolve())).encode("utf-8")
        self.binding = b"LumaVault/desktop-resume/v1/" + hashlib.sha256(where).digest()

    def issue(self, salt, key):
        atomic_write(self.ticket, transform(key, self.binding + salt, protect=True))

    def read_key(self, salt):
        return transform(read_limited(self.ticket), self.binding + salt, protect=False)

    def forget(self):
        self.ticket.unlink(missing_ok=True)

    def gate_path(self, salt):
        return self.directory / (".retry-" + salt.hex() + ".dpapi")

    def gate(self, salt):
        try:
            sealed = read_limited(self.gate_path(salt))
        except FileNotFoundError:
            return 0, 0
        try:
            failures, deadline = json.loads(transform(sealed, b"LumaVault/PIN/retry/v1/" + salt, protect=False))
            if type(failures) is not int or type(deadline) is not int or failures < 0 or deadline < 0:
                raise ValueError
            return failures, deadline
        except (ValueError, TypeError, RecursionError):
            raise OSError("PIN 重试记录异常。") from None

    def failed(self, salt, failures):
        count = min(1000, failures + 1)
        delay = min(300, 30 * 2**min(4, count - 5)) if count >= 5 else 0
        payload = json.dumps([count, int(time.time()) + delay if delay else 0]).encode()
        atomic_write(self.gate_path(salt), transform(payload, b"LumaVault/PIN/retry/v1/" + salt, protect=True))

    def success(self, salt):
        self.gate_path(salt).unlink(missing_ok=True)
