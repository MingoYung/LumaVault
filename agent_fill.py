"""Ephemeral request state for the model-to-desktop fill handoff.

All methods run under the vault mutex. Only the native child receives the
redemption ticket. A public receipt can be used only to check progress.
"""
import base64
import hashlib
import json
import re
import secrets
import time
from dataclasses import dataclass
from urllib.parse import urlsplit

from browser_names import BROWSERS, browser_names
from input_prediction import EXCLUDED


TTL = 90
SHELLS = {"cmd", "powershell", "powershell_ise", "pwsh", "wt", "windowsterminal",
          "conhost", "bash", "wsl", "cscript", "wscript", "python", "pythonw", "node"}


def canonical_destination(value):
    if not isinstance(value, str) or not 1 <= len(value) <= 253 or not value.isascii():
        return ""
    value = value.lower()
    if re.fullmatch(r"[a-z0-9][a-z0-9_. -]{0,95}\.exe", value):
        name = value[:-4]
        # A browser may be installed while this desktop session is already running.
        return "" if name in BROWSERS | EXCLUDED | SHELLS or name in browser_names() else value
    if not re.fullmatch(r"https://[a-z0-9.-]+(?::[0-9]{1,5})?/?", value):
        return ""
    parsed = urlsplit(value)
    if not all(re.fullmatch(r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?", part)
               for part in parsed.hostname.split(".")):
        return ""
    try:
        port = parsed.port
    except ValueError:
        return ""
    if port == 0:
        return ""
    return "https://" + parsed.hostname + (f":{port}" if port not in (None, 443) else "")


@dataclass
class Pending:
    receipt: str
    ticket: str
    entry_id: str
    revision: str
    label: str
    destination: str
    deadline: float
    taken: bool = False


class FillRequests:
    def __init__(self):
        self.send = None
        self.active = None
        self.reset()

    def reset(self):
        if self.active:
            self.finish("cancelled", withdraw=True)
        self.active = None
        self.history = {}
        self.issued = []

    def finish(self, state, *, withdraw=False):
        request = self.active
        self.active = None
        self.history[request.receipt] = (state, time.monotonic(), request.entry_id)
        if withdraw and self.send:
            try:
                self.send(b"fill-withdraw " + request.ticket.encode("ascii"))
            except (OSError, ValueError):
                pass

    def expire(self):
        now = time.monotonic()
        if self.active and now >= self.active.deadline:
            self.finish("unconfirmed" if self.active.taken else "expired", withdraw=True)
        self.history = {key: result for key, result in self.history.items() if now - result[1] < 300}
        self.issued = [timestamp for timestamp in self.issued if now - timestamp < 60]

    def status(self, receipt, entry_id=None):
        self.expire()
        if self.active and self.active.receipt == receipt and entry_id in (None, self.active.entry_id):
            return {"state": "pending", "request_id": receipt,
                    "expires_in_seconds": max(0, int(self.active.deadline - time.monotonic()))}
        final = self.history.get(receipt)
        return {"state": final[0], "request_id": receipt} if final and entry_id in (None, final[2]) else None

    def start(self, entry, label, destination, salt, require, *, automatic=False):
        self.expire()
        require(self.send is not None, 503, "桌面代填服务尚未就绪。")
        if self.active:
            current = self.active
            require((current.entry_id, current.revision, current.label, current.destination) ==
                    (entry["id"], entry["updatedAt"], label, destination), 429, "已有代填请求等待处理。")
            return self.status(current.receipt)
        require(len(self.issued) < 5, 429, "请稍后再申请代填。")
        now = time.monotonic()
        request = Pending(secrets.token_hex(16), secrets.token_hex(32), entry["id"], entry["updatedAt"],
                          label, destination, now + TTL)
        self.active = request
        self.issued.append(now)
        binding = json.dumps([salt.hex(), request.entry_id, request.revision, label],
                             ensure_ascii=False, separators=(",", ":")).encode()
        payload = {"ticket": request.ticket, "name": entry["name"], "label": label,
                   "destination": destination, "binding": hashlib.sha256(binding).hexdigest(), "expiresIn": TTL}
        if automatic:
            payload["automatic"] = True
            if not destination.startswith("https://"):
                payload["knownTargets"] = [target for target in entry.get("loginTargets", [])
                                           if target.startswith("app:")]
        packet = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode()
        try:
            self.send(b"fill-request " + base64.b64encode(packet))
        except (OSError, ValueError):
            self.finish("failed")
            require(False, 503, "桌面代填服务未连接。")
        return self.status(request.receipt)

    def host_request(self, ticket, require):
        self.expire()
        request = self.active
        require(request and isinstance(ticket, str) and re.fullmatch(r"[a-f0-9]{64}", ticket)
                and secrets.compare_digest(request.ticket, ticket), 403, "代填请求已失效。")
        return request
