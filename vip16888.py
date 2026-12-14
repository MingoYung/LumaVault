"""Use a site-bound password inside the vault and return only port status."""
from datetime import datetime, timedelta, timezone
import http.client
import ipaddress
import json
import re
import threading
from time import monotonic
from urllib.parse import quote


HOST = "my.vip16888.com"
ORIGIN = "https://" + HOST
PANEL = "/usercenter/user/mysinglenode.html"
AUTH = "vip16888-session"
OPERATION = "VIP16888 固定出口端口维护"
INPUTS = ["action", "exit", "port"]
OUTPUTS = {"state": "state", "port": "port", "wait_minutes": "wait_minutes", "reauthenticated": "reauthenticated"}
WAIT_MINUTES = 10
COOLDOWN = 3 * 60 * 60
LIMIT = 1024 * 1024
TOKEN = re.compile(r"[A-Za-z0-9._~-]{20,8192}\Z")
ROW_ID = re.compile(r"[A-Za-z0-9_-]{1,64}\Z")
LOCAL_ZONE = timezone(timedelta(hours=8))


def approved_route(exit_ip):
    if not isinstance(exit_ip, str):
        raise ValueError("invalid fixed exit")
    ip = ipaddress.IPv4Address(exit_ip)
    if str(ip) != exit_ip or not ip.is_global or ip.is_multicast or ip.is_reserved:
        raise ValueError("invalid fixed exit")
    return {"operation": OPERATION, "method": "POST", "url": ORIGIN + PANEL, "auth": AUTH,
            "inputs": INPUTS.copy(), "outputs": OUTPUTS.copy(), "exit": exit_ip}


def valid_args(route, args):
    return (isinstance(args, dict) and set(args) == set(INPUTS)
            and args["action"] in ("inspect", "rotate") and args["exit"] == route["exit"]
            and type(args["port"]) is int and 1 <= args["port"] <= 65535)


class PortalFailure(Exception):
    def __init__(self, state):
        self.state = state
        super().__init__(state)


def envelope(response):
    if not isinstance(response, dict):
        raise PortalFailure("unavailable")
    success = response.get("Success", response.get("success"))
    code = response.get("Code", response.get("code"))
    if success is True and type(code) is int and code == 0:
        return response.get("Data", response.get("data"))
    if code == 401:
        raise PortalFailure("session_expired")
    if code in (1002, 1003, 1004):
        raise PortalFailure("login_rejected")
    if code in (403, 423, 429, 8800):
        raise PortalFailure("portal_blocked")
    raise PortalFailure("unavailable")


def site_time(value):
    if not isinstance(value, str) or not 8 <= len(value) <= 48:
        return None
    try:
        stamp = datetime.fromisoformat(value)
        if stamp.tzinfo is None:
            stamp = stamp.replace(tzinfo=LOCAL_ZONE)
        return stamp.timestamp()
    except (ValueError, OverflowError):
        return None


class Session:
    def __init__(self, connect):
        self._connect = connect
        self._token = None
        self._login_paused_until = 0
        self._lock = threading.Lock()

    def _request(self, method, path, *, body=None, token=None, authorize=None):
        headers = {"Accept": "application/json", "Content-Type": "application/json",
                   "User-Agent": "LumaVault/VIP16888", "Origin": ORIGIN,
                   "Referer": ORIGIN + (PANEL if token else "/signin.html"), "Cache-Control": "no-store"}
        if token:
            headers["Authorization"] = "Bearer " + token
        payload = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode() if body is not None else None
        connection = None
        try:
            connection = self._connect(HOST, timeout=7, deadline=monotonic() + 12)
            if authorize is not None:
                authorize()
            connection.request(method, path, body=payload, headers=headers)
            response = connection.getresponse()
            if response.status == 401:
                raise PortalFailure("session_expired")
            if response.status in (403, 423, 429) or 300 <= response.status < 400:
                raise PortalFailure("portal_blocked")
            if response.status != 200:
                raise PortalFailure("unavailable")
            raw = response.read(LIMIT + 1)
            if len(raw) > LIMIT:
                raise PortalFailure("unavailable")
            return envelope(json.loads(raw))
        except (OSError, http.client.HTTPException, ValueError, UnicodeError, RecursionError):
            raise PortalFailure("unavailable") from None
        finally:
            if connection is not None:
                connection.close()

    def _login(self, account, password, authorize):
        if monotonic() < self._login_paused_until or not account or not password:
            raise PortalFailure("login_rejected")
        authorize()
        try:
            signed = self._request("POST", "/api/user/login", body={"Email": account, "Password": password})
            token = signed.get("Token") if isinstance(signed, dict) else None
            if not isinstance(token, str) or not TOKEN.fullmatch(token):
                raise PortalFailure("portal_blocked")
        except PortalFailure:
            self._login_paused_until = monotonic() + 180
            raise
        self._token = token

    def _find(self, exit_ip, authorize):
        matches = []
        for number in range(1, 6):
            authorize()
            rows = self._request("POST", "/api/mysinglenode/list", token=self._token, body={
                "page": number, "pageSize": 20, "sort": "EndTime DESC",
                "filters": {"groupType": 0, "conditions": [{"field": "IsDeleted", "operator": 9, "value": None}]},
            })
            if not isinstance(rows, list) or len(rows) > 20 or any(not isinstance(row, dict) for row in rows):
                raise PortalFailure("unavailable")
            matches.extend(row for row in rows if row.get("OutboundsAddress") == exit_ip)
            if len(matches) > 1:
                raise PortalFailure("ambiguous")
            if len(rows) < 20:
                if len(matches) != 1:
                    raise PortalFailure("not_found")
                return matches[0]
        raise PortalFailure("ambiguous")

    @staticmethod
    def _status(state, port=0, minutes=0, reauthenticated=False):
        return {"state": state, "port": port, "wait_minutes": minutes, "reauthenticated": reauthenticated}

    def invoke(self, args, account, password, authorize, claim, now):
        with self._lock:
            reauthenticated = False
            try:
                if self._token is None:
                    self._login(account, password, authorize)
                    reauthenticated = True
                try:
                    row = self._find(args["exit"], authorize)
                except PortalFailure as error:
                    if error.state != "session_expired" or reauthenticated:
                        raise
                    self._token = None
                    self._login(account, password, authorize)
                    reauthenticated = True
                    row = self._find(args["exit"], authorize)
                port_raw = row.get("InboundsPort")
                row_id = row.get("Id")
                expiry = site_time(row.get("EndTime"))
                if (type(port_raw) not in (str, int) or not re.fullmatch(r"[0-9]{1,5}", str(port_raw))
                        or not 1 <= int(port_raw) <= 65535 or expiry is None
                        or type(row_id) not in (str, int) or not ROW_ID.fullmatch(str(row_id))):
                    raise PortalFailure("unavailable")
                port = int(port_raw)
                if now() >= expiry:
                    return self._status("expired", port, reauthenticated=reauthenticated)
                if args["action"] == "inspect":
                    return self._status("ready", port, reauthenticated=reauthenticated)
                if port != args["port"]:
                    return self._status("changed", port, reauthenticated=reauthenticated)
                for field in ("LastPortChangeTime", "PortChangedAt"):
                    if row.get(field):
                        changed = site_time(row[field])
                        if changed is None:
                            raise PortalFailure("unavailable")
                        if now() - changed < COOLDOWN:
                            return self._status("cooldown", port, reauthenticated=reauthenticated)
                if not claim():
                    return self._status("cooldown", port, reauthenticated=reauthenticated)
            except PortalFailure as error:
                if error.state == "session_expired":
                    self._token = None
                return self._status(error.state, reauthenticated=reauthenticated)

            # The provider's normal button issues one mutating GET. Once a claim
            # exists, neither transport failure nor an auth failure resends it.
            try:
                self._request("GET", "/api/mysinglenode/randomip/" + quote(str(row_id), safe=""),
                              token=self._token, authorize=authorize)
            except PortalFailure as error:
                if error.state == "session_expired":
                    self._token = None
                return self._status("uncertain", port, reauthenticated=reauthenticated)
            return self._status("accepted", port, WAIT_MINUTES, reauthenticated)
