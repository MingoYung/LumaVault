"""Exercise the actual local MCP protocol against an in-process portal fixture."""
import argparse
import base64
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import threading
import time
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import ai_services
import server
import vip16888


EXIT = "93.184.216.34"
OLD_PORT, NEW_PORT = 61367, 64012
PIN = "004239"


class Response:
    status = 200

    def __init__(self, data=None, code=0):
        self.data = {"Success": code == 0, "Code": code, "Data": data, "Message": "untrusted raw portal response"}

    def read(self, limit):
        return json.dumps(self.data).encode()[:limit]


class ProviderFixture:
    def __init__(self, mode):
        self.mode = mode
        self.logins = 0
        self.rotations = 0
        self.lookups = 0
        self.port = OLD_PORT
        self.token = ""
        self.account = "fixture-" + secrets.token_hex(8) + "@example.invalid"
        self.password = "fixture-secret-" + secrets.token_hex(10)
        self.claimed = lambda: False
        self.expiry = (datetime.now(timezone.utc) + timedelta(days=15)).isoformat()
        self.session_tokens = []

    def connect(self, host, **options):
        assert host == vip16888.HOST and 0 < options["timeout"] <= 10
        fixture = self

        class SocketFixture:
            def request(self, method, path, body, headers):
                self.result = None
                assert headers["Origin"] == vip16888.ORIGIN and headers["Cache-Control"] == "no-store"
                if method == "POST" and path == "/api/user/login":
                    assert "Authorization" not in headers
                    assert json.loads(body) == {"Email": fixture.account, "Password": fixture.password}
                    fixture.logins += 1
                    fixture.token = "session-" + secrets.token_hex(32)
                    fixture.session_tokens.append(fixture.token)
                    self.result = Response({"Token": fixture.token})
                    return
                supplied = headers.get("Authorization")
                if method == "POST" and path == "/api/mysinglenode/list":
                    assert b"IsDeleted" in body and b"fixture-secret" not in body
                    if not fixture.token or supplied != "Bearer " + fixture.token:
                        self.result = Response(code=401)
                        return
                    fixture.lookups += 1
                    self.result = Response([{"OutboundsAddress": EXIT, "InboundsPort": fixture.port,
                                             "Id": "owned-test-row", "EndTime": fixture.expiry,
                                             "Private": fixture.password},
                                            {"OutboundsAddress": "9.9.9.9", "InboundsPort": 39001,
                                             "Id": "unrelated-row", "EndTime": fixture.expiry}])
                    if fixture.lookups == 1:
                        fixture.token = ""  # Force an actual server-side expiry before repair.
                    return
                assert method == "GET" and path == "/api/mysinglenode/randomip/owned-test-row"
                assert supplied == "Bearer " + fixture.token and body is None and fixture.claimed()
                assert fixture.rotations == 0, "duplicate mutation"
                fixture.rotations += 1
                fixture.port = NEW_PORT
                if fixture.mode != "ambiguous":
                    self.result = Response()

            def getresponse(self):
                if self.result is None:
                    raise TimeoutError
                return self.result

            def close(self):
                pass

        return SocketFixture()


def check_validation():
    approved = vip16888.approved_route(EXIT)
    for route, kind in (({**approved, "url": "https://example.com/login"}, "password"),
                         ({**approved, "exit": "127.0.0.1"}, "password"),
                         ({**approved, "outputs": {"token": "Token"}}, "password"),
                         (approved, "api")):
        try:
            ai_services.validate_route(route, kind)
        except ai_services.ServiceError:
            continue
        raise AssertionError("unsafe route accepted")
    for args in ({"action": "rotate", "exit": "9.9.9.9", "port": OLD_PORT},
                 {"action": "rotate", "exit": EXIT, "port": True},
                 {"action": "rotate", "exit": EXIT, "port": OLD_PORT, "url": "https://example.com/"}):
        assert not vip16888.valid_args(approved, args)
    print("PASS provider authority is pinned to the original HTTPS host, exact exit and sanitized outputs", flush=True)


def verify_case(parent, mode, driver, executable):
    with tempfile.TemporaryDirectory(prefix=mode + "-", dir=parent) as scoped:
        directory = Path(scoped)
        with patch.dict(os.environ, {"LOCALAPPDATA": str(directory / "local")}, clear=False):
            vault = server.Vault(directory / "vault")
            broker = server.VaultServer(0, vault)
            worker = threading.Thread(target=broker.serve_forever, daemon=True)
            worker.start()
            provider = ProviderFixture(mode)
            session = None
            client = secrets.token_hex(32)

            def owner(op, args=None):
                nonlocal session
                result, cookie = vault.owner(op, args or {}, session, broker.origin, client)
                if cookie is not None:
                    session = cookie
                return result

            def invoke(phase):
                env = {key: value for key, value in os.environ.items()
                       if key not in ("LUMA_OPERATION", "LUMA_TOKEN")}
                env.update(LUMA_PORT=str(broker.server_port), PYTHONDONTWRITEBYTECODE="1",
                           HTTPS_PROXY="http://127.0.0.1:1", HTTP_PROXY="http://127.0.0.1:1")
                model = executable or sys.executable
                params = "--mcp" if executable else '-B "' + str(Path(vip16888.__file__).with_name("model_tool.py")) + '"'
                result = subprocess.run([driver, phase, str(directory / "assistant"), model, params],
                                        env=env, capture_output=True, text=True, encoding="utf-8", timeout=120)
                assert all(value not in result.stdout + result.stderr for value in
                           [provider.account, provider.password, *provider.session_tokens]), "credential in adapter output"
                print(result.stdout, end="", flush=True)
                if result.returncode:
                    raise AssertionError("driver failed in " + phase + " [" + result.stderr.strip()[:250] + "]")

            try:
                (directory / "vault").mkdir()
                owner("init", {"password": PIN, "bootstrap": vault.bootstrap})
                item = owner("save", {"name": "shadowrocket", "kind": "password",
                                      "secret": provider.password, "account": provider.account})["item"]
                owner("connect")
                provider.claimed = lambda: vault.items[item["id"]].get("vip16888Attempts", {}).get(EXIT, 0) > 0
                with patch.object(vault, "_vip16888_connection", side_effect=provider.connect):
                    invoke("denied")
                    invoke("proposal")
                    assert (provider.logins, provider.rotations) == (0, 0), "premature external request"
                    approval = owner("operations")["pending"]
                    assert len(approval) == 1 and approval[0]["route"] == vip16888.approved_route(EXIT)
                    owner("approve", {"id": approval[0]["id"]})
                    invoke(mode)
                    assert (provider.logins, provider.rotations, provider.port) == (2, 1, NEW_PORT)
                    assert provider.claimed()
                    blob = vault.path.read_bytes()
                    assert all(value.encode() not in blob for value in
                               [provider.account, provider.password, *provider.session_tokens])
                    saved_attempt = vault.items[item["id"]]["vip16888Attempts"][EXIT]
                    owner("lock")
                    invoke("denied")
                    owner("unlock", {"password": PIN})
                    owner("connect")
                    invoke("cooldown")
                    assert provider.rotations == 1 and vault.items[item["id"]]["vip16888Attempts"][EXIT] == saved_attempt
                    owner("remove_operation", {"id": item["id"], "operation": vip16888.OPERATION})
                    invoke("denied")
            finally:
                try:
                    owner("disconnect")
                except server.Problem:
                    pass
                broker.shutdown()
                broker.server_close()
                worker.join(2)
        print("PASS " + mode + " leaves no external request, port duplication, or vault secret in client output", flush=True)


def verify_cold_start(parent, executable):
    with tempfile.TemporaryDirectory(prefix="cold-", dir=parent) as scoped:
        directory = Path(scoped)
        profile = directory / "local"
        store = directory / "vault"
        store.mkdir()
        with socket.socket() as port_probe:
            port_probe.bind(("127.0.0.1", 0))
            port = port_probe.getsockname()[1]
        env = {**os.environ, "LOCALAPPDATA": str(profile), "LUMA_PORT": str(port)}
        for key in ("LUMA_OPERATION", "LUMA_TOKEN"):
            env.pop(key, None)
        secret = "fixture-secret-" + secrets.token_hex(20)
        with patch.dict(os.environ, {"LOCALAPPDATA": str(profile)}):
            vault = server.Vault(store, desktop=True)
            cookie = None
            nonce = secrets.token_hex(32)
            origin = f"http://127.0.0.1:{port}"

            def owner(action, body):
                nonlocal cookie
                result, update = vault.owner(action, body, cookie, origin, nonce)
                cookie = update or cookie
                return result

            owner("init", {"bootstrap": vault.bootstrap, "password": PIN, "remember": True})
            owner("save", {"name": "shadowrocket", "kind": "password",
                           "secret": secret, "account": "fixture@example.invalid"})
            token = owner("connect", {})["token"]
            vault.named("/model/propose", "Bearer " + token, {
                "name": "shadowrocket", "route": vip16888.approved_route(EXIT)})
            approval = owner("operations", {})["pending"][0]
            owner("approve", {"id": approval["id"]})
            vault.finish_desktop(False)
        with socket.socket() as probe:
            probe.settimeout(.5)
            assert probe.connect_ex(("127.0.0.1", port)) != 0, "cold test already has a listener"
        frames = [{"id": 1, "method": "initialize", "params": {"protocolVersion": "2024-11-05"}},
                  {"id": 2, "method": "tools/call", "params": {"name": "list_credentials", "arguments": {}}}]
        data = b"".join(json.dumps({"jsonrpc": "2.0", **frame}).encode() + b"\n" for frame in frames)
        try:
            reply = subprocess.run([executable, "--mcp"], input=data, env=env, capture_output=True,
                                   timeout=45, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
            result = json.loads(reply.stdout.splitlines()[-1])["result"]
            assert not result["isError"]
            listed = json.loads(result["content"][0]["text"])
            assert listed[0]["routes"] == [vip16888.approved_route(EXIT)]
            assert not any(value.encode() in reply.stdout for value in (secret, token))
            print("PASS packaged MCP wakes its own approved test vault in the background", flush=True)
        finally:
            # The packaged adapter wakes a standalone process. Select only the
            # binary and unique absolute test data root before stopping it.
            clean = r"""
$scope=[IO.Path]::GetFullPath($env:VAULT_FIXTURE_ROOT)
$image=[IO.Path]::GetFullPath($env:VAULT_FIXTURE_IMAGE)
if((Split-Path -Parent $scope) -ne $env:VAULT_FIXTURE_CASE){exit 2}
$targets=@(Get-CimInstance Win32_Process -Filter "Name='LumaVault.exe'" | Where-Object {
    $_.ExecutablePath -eq $image -and $_.CommandLine.Contains($scope) -and $_.CommandLine.Contains('--background')
})
foreach($task in $targets){
 if($task.ParentProcessId -notin $targets.ProcessId){
  & "$env:WINDIR\System32\taskkill.exe" /PID $task.ProcessId /T /F | Out-Null
 }
}
"""
            encoded = base64.b64encode(clean.encode("utf-16-le")).decode("ascii")
            subprocess.run([str(Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"),
                            "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                           env={**env, "VAULT_FIXTURE_ROOT": str(store), "VAULT_FIXTURE_IMAGE": executable,
                                "VAULT_FIXTURE_CASE": str(directory)}, capture_output=True, timeout=15, check=True,
                           creationflags=subprocess.CREATE_NO_WINDOW)


def main():
    args = argparse.ArgumentParser()
    args.add_argument("--driver", required=True)
    args.add_argument("--root", required=True)
    args.add_argument("--vault-exe")
    options = args.parse_args()
    Path(options.root).mkdir(parents=True, exist_ok=True)
    check_validation()
    for mode in ("flow", "ambiguous"):
        verify_case(options.root, mode, options.driver, options.vault_exe)
    if options.vault_exe and os.name == "nt":
        verify_cold_start(options.root, options.vault_exe)


if __name__ == "__main__":
    main()
