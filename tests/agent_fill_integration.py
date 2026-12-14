"""Real stdio -> HTTP -> inherited desktop pipe. Only generated test secrets."""
import base64
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
from queue import Queue
import re
import secrets
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Event, Thread
from types import SimpleNamespace
import unittest
from unittest.mock import patch

PROJECT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(PROJECT))
import server
from browser_names import BROWSERS, KNOWN_BROWSERS, command_browser


class AgentFillIntegration(unittest.TestCase):
    def setUp(self):
        self.temp = self.enterContext(TemporaryDirectory())
        self.enterContext(patch.dict(os.environ, {"LOCALAPPDATA": self.temp}))
        vault = self.vault = server.Vault(Path(self.temp), desktop=True)
        self.pin = "054619"
        self.owner = vault.open({"password": self.pin, "bootstrap": vault.bootstrap}, True, server.digest("7" * 64))
        self.secret = secrets.token_hex(30)
        self.item = vault.save({"kind": "api", "name": "压测服务", "secret": self.secret})
        vault.items[self.item["id"]] = self.item
        token = self.token = "lvc_" + secrets.token_urlsafe(32)
        vault.connection = server.digest(token)
        self.http = self.enterContext(server.VaultServer(0, vault))
        self.stopped = Event()
        out_r, out_w = os.pipe()
        in_r, in_w = os.pipe()
        def stream(fd, mode):
            return self.enterContext(os.fdopen(fd, mode, buffering=0))
        child = SimpleNamespace(stdin=stream(out_w, "wb"), stdout=stream(in_r, "rb"))
        self.host_out = child.stdin
        read = stream(out_r, "rb")
        self.write = stream(in_w, "wb")
        self.events = Queue()
        def drain(stream, sink):
            for line in stream:
                sink.put(line.rstrip())
        Thread(target=drain, args=(read, self.events), daemon=True).start()
        self.desktop = Thread(target=server.desktop_commands, args=(vault, child, self.stopped), daemon=True)
        self.desktop.start()
        Thread(target=self.http.serve_forever, kwargs={"poll_interval": .03}, daemon=True).start()
        command = ([os.environ["TEST_LUMA_EXE"], "--mcp"] if "TEST_LUMA_EXE" in os.environ
                   else [sys.executable, str(PROJECT / "model_tool.py")])
        self.client = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                       env={**os.environ, "LUMA_OPERATION": "named", "LUMA_TOKEN": token,
                                            "LUMA_PORT": str(self.http.server_port)}, creationflags=subprocess.CREATE_NO_WINDOW)
        self.counter = 0
        self.client_responses = Queue()
        Thread(target=drain, args=(self.client.stdout, self.client_responses), daemon=True).start()
        self.addCleanup(self.close_services)
        self.rpc("initialize", {"protocolVersion": "2025-11-25"})
        names = {t["name"] for t in self.rpc("tools/list", {})["tools"]}
        if os.environ.get("TEST_LUMA_OLD_ADAPTER") == "1":
            self.assertEqual(names, {"list_credentials", "propose_operation", "use_credential"})
        else:
            self.assertIn("request_fill", names)
        self.write.write(b"menu-state\n")
        self.assertIn(self.events.get(timeout=5), (b"menu-on", b"menu-off"))

    def close_services(self):
        self.stopped.set()
        self.write.write(b"closed\n")
        self.desktop.join(3)
        self.host_out.close()
        self.http.shutdown()
        self.client.stdin.close()
        self.client.wait(timeout=12)
        self.assertEqual(self.client.stderr.read(), b"")
        self.client.stderr.close()
        self.client.stdout.close()

    def rpc(self, method, params):
        self.counter += 1
        packet = {"jsonrpc": "2.0", "id": self.counter, "method": method, "params": params}
        self.client.stdin.write(json.dumps(packet).encode() + b"\n")
        self.client.stdin.flush()
        wire = self.client_responses.get(timeout=20)
        self.assertNotIn(self.secret.encode(), wire)
        return json.loads(wire)["result"]

    def call(self, name, args, error=False):
        raw = self.rpc("tools/call", {"name": name, "arguments": args})
        self.assertEqual(raw["isError"], error)
        return None if error else json.loads(raw["content"][0]["text"])

    def request(self, field="API Key", target="fixture.exe", name="压测服务", error=False):
        return self.call("request_fill", {"name": name, "field": field, "destination": target}, error)

    def notice(self, automatic=False):
        tag, packet = self.events.get(timeout=5).split(b" ", 1)
        self.assertEqual(tag, b"fill-request")
        plain = base64.b64decode(packet)
        self.assertNotIn(self.secret.encode(), plain)
        data = json.loads(plain)
        expected = {"name", "ticket", "label", "destination", "expiresIn", "binding"}
        if automatic:
            expected.add("automatic")
            if not data["destination"].startswith("https://"):
                expected.add("knownTargets")
            self.assertIs(data.get("automatic"), True)
        self.assertEqual(set(data), expected)
        return data

    def host(self, action, ticket=None, **body):
        if ticket is not None:
            body["ticket"] = ticket
        packet = json.dumps({"action": action, **body}).encode()
        self.write.write(b"quick " + base64.b64encode(packet) + b"\n")
        tag, packet = self.events.get(timeout=5).split(b" ", 1)
        self.assertEqual(tag, b"quick")
        return json.loads(base64.b64decode(packet))

    def finish(self, ticket, state):
        payload = json.dumps({"action": "agent-fill-finish", "ticket": ticket, "state": state}).encode()
        self.write.write(b"agent-finish " + base64.b64encode(payload) + b"\nmenu-state\n")
        self.assertIn(self.events.get(timeout=5), (b"menu-on", b"menu-off"))

    def test_one_shot_complete(self):
        result = self.request(target="Fixture.exe")
        receipt = result["request_id"]
        self.assertEqual(result["state"], "pending")
        notice = self.notice()
        ticket = notice["ticket"]
        self.assertNotEqual(receipt, ticket)
        self.assertEqual(self.request()["request_id"], receipt)
        self.request(target="other.exe", error=True)
        for invalid, target in ((receipt, "fixture.exe"), (ticket, "other.exe")):
            self.assertIn("error", self.host("agent-fill-take", invalid, destination=target))
        self.assertIn("error", self.host("agent-fill-finish", ticket, state="filled"))
        self.assertEqual(self.host("agent-fill-take", ticket, destination="fixture.exe"), {"value": self.secret})
        self.assertIn("error", self.host("agent-fill-take", ticket, destination="fixture.exe"))
        self.finish(ticket, "filled")
        self.assertEqual(self.call("fill_status", {"request_id": receipt}), {"state": "filled", "request_id": receipt})
        self.assertIn("error", self.host("agent-fill-take", ticket, destination="fixture.exe"))

    def test_reject_cancel_expire_revoke(self):
        for target in ("file:///temp", "https://a.example/path", "https://a.example@b.example", "chrome.exe",
                       "powershell.exe", "C:\\temp\\app.exe", "https://app.example:65536"):
            self.request(target=target, error=True)
        self.request(field="密码", error=True)
        self.request(name="不存在", error=True)
        request = self.request(target="HTTPS://APP.EXAMPLE:443/")
        notice = self.notice()
        self.assertEqual(notice["destination"], "https://app.example")
        self.finish(notice["ticket"], "cancelled")
        self.assertEqual(self.call("fill_status", {"request_id": request["request_id"]})["state"], "cancelled")
        request = self.request()
        notice = self.notice()
        with self.vault.mutex:
            self.vault.fill_requests.active.deadline = 0
        self.assertEqual(self.call("fill_status", {"request_id": request["request_id"]})["state"], "expired")
        self.assertEqual(self.events.get(timeout=5), b"fill-withdraw " + notice["ticket"].encode())
        self.assertIn("error", self.host("agent-fill-take", notice["ticket"], destination="fixture.exe"))
        self.request()
        ticket = self.notice()["ticket"]
        self.vault.owner("disconnect", {}, self.owner, self.http.origin, "7" * 64)
        self.assertEqual(self.events.get(timeout=5), b"fill-withdraw " + ticket.encode())
        self.assertIn("error", self.host("agent-fill-take", ticket, destination="fixture.exe"))
        self.request(error=True)

    def test_cached_adapter_and_revocation(self):
        def old_tool(op, name, args, *, error=False):
            return self.call("use_credential", {"operation": "luma.desktop." + op, "name": name, "arguments": args}, error)
        request = old_tool("request_fill", "压测服务", {"destination": "fixture.exe", "field": "API Key"})
        ticket = self.notice()["ticket"]
        other = self.vault.save({"name": "其他服务", "kind": "api", "secret": self.secret})
        self.vault.items[other["id"]] = other
        receipt = {"request_id": request["request_id"]}
        old_tool("fill_status", "其他服务", receipt, error=True)
        self.assertEqual(old_tool("fill_status", "压测服务", receipt)["state"], "pending")
        self.vault.owner("save", {"id": self.item["id"], "kind": "api", "name": "压测服务", "secret": "rotated-fixture"},
                         self.owner, self.http.origin, "7" * 64)
        self.assertEqual(self.events.get(timeout=5), b"fill-withdraw " + ticket.encode())
        self.assertIn("error", self.host("agent-fill-take", ticket, destination="fixture.exe"))
        self.assertEqual(old_tool("fill_status", "压测服务", receipt)["state"], "cancelled")

    def test_custom_field_and_pair(self):
        for kind, data, label in (("custom", {"fields": [{"label": "Project Secret", "value": self.secret}]}, "Project Secret"),
                                  ("password", {"account": "测试账号", "secret": self.secret}, "账号和密码"),
                                  ("access_key", {"account": "sample", "secret": self.secret}, "Secret Access Key")):
            name = "样例" + kind
            with self.vault.mutex:
                entry = self.vault.save({"kind": kind, "name": name, **data})
                self.vault.items[entry["id"]] = entry
            self.request(field=label, name=name)
            ticket = self.notice()["ticket"]
            raw = self.host("agent-fill-take", ticket, destination="fixture.exe")
            self.assertEqual(raw["value"], self.secret)
            self.assertEqual(raw.get("account"), "测试账号" if kind == "password" else None)
            self.host("agent-fill-finish", ticket, state="filled")

    def test_concurrent_grants_and_receipts(self):
        auth = "Bearer " + self.token
        args = {"name": "压测服务", "field": "API Key", "destination": "fixture.exe"}
        with ThreadPoolExecutor(max_workers=12) as pool:
            requests = list(pool.map(lambda _: self.vault.named("/model/request-fill", auth, args), range(240)))
            ids = {request["request_id"] for request in requests}
            self.assertEqual(len(ids), 1)
            ticket = self.notice()["ticket"]
            def redeem(_):
                packet = base64.b64encode(json.dumps({"action": "agent-fill-take", "ticket": ticket,
                                                       "destination": "fixture.exe"}).encode())
                result = server.quick_wire_reply(self.vault, b"quick " + packet)
                return "value" in json.loads(base64.b64decode(result[6:]))
            self.assertEqual(sum(pool.map(redeem, range(240))), 1)
            self.finish(ticket, "filled")
            receipt = {"request_id": ids.pop()}
            results = pool.map(lambda _: self.vault.named("/model/fill-status", auth, receipt), range(240))
            self.assertTrue(all(result["state"] == "filled" for result in results))

    def test_approved_route_still_executes(self):
        op = "luma.desktop.request_fill"
        route = {"operation": op, "method": "GET", "url": "https://api.example.com/v1",
                 "auth": "bearer", "inputs": [], "outputs": {"id": "id"}}
        self.call("propose_operation", {"name": "压测服务", "route": route}, error=True)
        self.item["routes"] = [route]
        with patch.object(server.ai_services, "invoke_route", return_value={"id": "existing-route"}) as provider:
            result = self.call("use_credential", {"name": "压测服务", "operation": op, "arguments": {}})
        self.assertEqual(result, {"id": "existing-route"})
        provider.assert_called_once()

    def approval(self, action, body=None):
        return self.vault.owner(action, body or {}, self.owner, self.http.origin, "7" * 64)[0]

    def policy(self, mode, *targets):
        return self.approval("set_approval", {"id": self.item["id"], "mode": mode, "targets": list(targets)})["item"]

    def propose(self, operation, host="api.example.com", path="/v1/models"):
        route = {"operation": operation, "method": "GET", "url": f"https://{host}{path}",
                 "auth": "bearer", "inputs": [], "outputs": {"id": "id"}}
        return self.vault.named("/model/propose", "Bearer " + self.token,
                                {"name": self.item["name"], "route": route})["state"]

    def test_approval_scope_and_revocation(self):
        self.assertEqual(self.approval("list")["items"][0]["approval"]["mode"], "request")
        self.assertEqual(self.propose("owner check"), "pending")
        pending = self.approval("operations")["pending"][0]
        self.approval("approve", {"id": pending["id"]})
        policy = self.policy("full", "https://API.EXAMPLE.COM:443/")
        self.assertEqual(policy["approval"], {"mode": "full", "targets": ["https://api.example.com"]})
        self.assertEqual(self.propose("read models"), "approved")
        self.assertEqual(self.propose("other origin", "other.api.example.com"), "pending")
        with patch.object(server.ai_services, "invoke_route", return_value={"id": "mock-result"}):
            self.assertEqual(self.call("use_credential", {"name": self.item["name"], "operation": "read models",
                                                         "arguments": {}}), {"id": "mock-result"})
        restored = server.Vault(self.vault.path.parent, desktop=True)
        restored.open({"password": self.pin}, False, server.digest("6" * 64))
        self.assertEqual(restored.items[self.item["id"]]["approval"], policy["approval"])
        self.assertEqual([r["operation"] for r in self.policy("request")["routes"]], ["owner check"])
        self.assertEqual(self.propose("read models"), "pending")

    def test_smart_sanitizes_evidence_and_falls_back(self):
        self.policy("smart", "https://api.example.com")
        self.assertEqual(self.propose("without classifier"), "pending")
        classifier = self.approval("save", {"kind": "api", "name": "审批模型", "secret": "mock-model-key"})["item"]
        self.approval("organizer_select", {"id": classifier["id"]})
        with patch.object(server.organizer, "_cloud_json", return_value={"decision": "allow"}) as model:
            self.assertEqual(self.propose("friendlier name"), "approved")
            self.assertEqual(self.propose("off scope", "api.example.org"), "pending")
            model.assert_called_once()
            args = model.call_args.args
            self.assertEqual(args[2], "mock-model-key")
            self.assertNotIn(self.secret, repr(args))
            self.assertNotIn(self.item["name"], args[1])
            self.assertNotIn("friendlier name", args[1])
            self.assertEqual(json.loads(args[1])["path"], "/v1/models")
        with patch.object(server.organizer, "_cloud_json", return_value={"decision": "uncertain"}):
            self.assertEqual(self.propose("unclear", path="/v1/admin"), "pending")
        with patch.object(server.organizer, "_cloud_json", side_effect=TimeoutError):
            self.assertEqual(self.propose("timeout"), "pending")

    def test_smart_cannot_approve_after_policy_change(self):
        self.policy("smart", "https://api.example.com")
        classifier = self.approval("save", {"kind": "api", "name": "审批模型", "secret": "mock-model-key"})["item"]
        self.approval("organizer_select", {"id": classifier["id"]})
        ready, proceed = Event(), Event()
        def decide(*args, **kwargs):
            ready.set()
            self.assertTrue(proceed.wait(5))
            return {"decision": "allow"}
        with patch.object(server.organizer, "_cloud_json", side_effect=decide), ThreadPoolExecutor() as pool:
            response = pool.submit(self.propose, "concurrent request")
            self.assertTrue(ready.wait(5))
            try:
                self.policy("request")
            finally:
                proceed.set()
            with self.assertRaises(server.Problem) as error:
                response.result(timeout=5)
            self.assertEqual(error.exception.status, 409)
        self.assertEqual(self.propose("concurrent request"), "pending")

    def test_scoped_automatic_fill_still_uses_private_ticket(self):
        self.policy("full", "https://api.example.com")
        request = self.request(target="https://api.example.com")
        packet = self.notice(automatic=True)
        self.assertEqual(packet["destination"], "https://api.example.com")
        self.assertNotIn("ticket", request)
        self.policy("request")
        self.assertEqual(self.events.get(timeout=5), b"fill-withdraw " + packet["ticket"].encode())
        self.assertIn("error", self.host("agent-fill-take", packet["ticket"], destination="https://api.example.com"))

    def quick_choice(self, item_id):
        menu = self.host("fill-menu")
        self.assertNotIn(self.secret, json.dumps(menu))
        return menu["ticket"], next(row for row in menu["items"] if row["id"] == item_id)

    def quick_field(self, item_id, label, target):
        ticket, choice = self.quick_choice(item_id)
        return self.host("fill-one", ticket, id=item_id, revision=choice["revision"],
                         label=label, rememberField=target)

    def test_field_memory_requires_confirmation_and_persists_only_selected_label(self):
        target = "web:" + server.digest("https://app.example")
        item = self.approval("save", {"kind": "access_key", "name": "临时云密钥", "account": "fixture-id",
                                      "secret": self.secret, "sessionToken": secrets.token_hex(16)})["item"]
        item_id = item["id"]
        result = self.quick_field(item_id, "Secret Access Key", target)
        self.assertEqual(result["value"], self.secret)
        self.assertEqual(self.vault.items[item_id].get("fieldTargets", []), [])
        self.assertEqual(self.host("remember-login", receipt=result["receipt"]), {})
        self.assertIn("error", self.host("remember-login", receipt=result["receipt"]))

        _, choice = self.quick_choice(item_id)
        self.assertIn("Session Token", choice["labels"])
        expected = [target + "|Secret Access Key"]
        self.assertEqual(choice["fieldTargets"], expected)
        self.assertEqual(choice["targets"], [])
        restored = server.Vault(self.vault.path.parent, desktop=True)
        restored.open({"password": self.pin}, False, server.digest("6" * 64))
        self.assertEqual(restored.items[item_id]["fieldTargets"], expected)

    def test_new_menu_discards_unconfirmed_field_receipt(self):
        item_id = self.item["id"]
        result = self.quick_field(item_id, "API Key", "app:" + server.digest("fixture"))
        _, choice = self.quick_choice(item_id)
        self.assertEqual(choice["fieldTargets"], [])
        self.assertIn("error", self.host("remember-login", receipt=result["receipt"]))
        _, choice = self.quick_choice(item_id)
        self.assertEqual(choice["fieldTargets"], [])

    def test_rotation_clears_field_memory_and_invalidates_pending_receipt(self):
        item_id = self.item["id"]
        target = "app:" + server.digest("fixture")
        first = self.quick_field(item_id, "API Key", target)
        self.assertEqual(self.host("remember-login", receipt=first["receipt"]), {})
        _, choice = self.quick_choice(item_id)
        self.assertEqual(choice["fieldTargets"], [target + "|API Key"])
        pending = self.quick_field(item_id, "API Key", "web:" + server.digest("https://app.example"))
        self.approval("save", {"id": item_id, "name": self.item["name"], "kind": "api",
                               "secret": secrets.token_hex(30)})
        self.assertIn("error", self.host("remember-login", receipt=pending["receipt"]))
        _, choice = self.quick_choice(item_id)
        self.assertEqual(choice["fieldTargets"], [])

    def test_field_memory_does_not_grant_mcp_approval(self):
        origin = "https://api.example.com"
        target = "web:" + server.digest(origin)
        before = self.call("list_credentials", {})
        self.assertIn(self.item["name"], [entry["name"] for entry in before])
        result = self.quick_field(self.item["id"], "API Key", target)
        self.assertEqual(self.host("remember-login", receipt=result["receipt"]), {})
        _, choice = self.quick_choice(self.item["id"])
        self.assertEqual(choice["fieldTargets"], [target + "|API Key"])
        self.assertEqual(choice["origins"], [])
        self.assertEqual(self.call("list_credentials", {}), before)
        self.assertEqual(self.propose("list models"), "pending")
        request = self.request(target=origin)
        self.assertEqual(request["state"], "pending")
        self.assertNotIn("ticket", request)
        notice = self.notice(automatic=False)
        self.assertEqual(notice["destination"], origin)
        self.finish(notice["ticket"], "cancelled")

    def test_manual_paste_result(self):
        request = self.request()
        notice = self.notice()
        ticket = notice["ticket"]
        receipt = {"request_id": request["request_id"]}
        self.assertIn("error", self.host("agent-fill-finish", ticket, state="unconfirmed"))
        self.assertEqual(self.call("fill_status", receipt)["state"], "pending")
        self.host("agent-fill-take", ticket, destination="fixture.exe")
        self.finish(ticket, "unconfirmed")
        self.assertEqual(self.call("fill_status", receipt)["state"], "unconfirmed")
        self.assertIn("error", self.host("agent-fill-take", ticket, destination="fixture.exe"))

    def add_login_fixture(self):
        item = self.vault.save({"kind": "password", "name": "游戏测试账号", "account": "fixture-user",
                                "secret": self.secret})
        self.vault.items[item["id"]] = item
        return item["name"]

    def test_client_action_required_receipt_and_old_adapter(self):
        name = self.add_login_fixture()
        for destination, label in (("wegame.exe", "账号和密码"), ("wegameclient.exe", "密码"), ("tgp_daemon.exe", "密码")):
            request = self.call("use_credential", {"name": name, "operation": "luma.desktop.request_fill",
                                "arguments": {"field": label, "destination": destination}})
            notice = self.notice()
            receipt = {"request_id": request["request_id"]}
            self.assertIn("error", self.host("agent-fill-finish", notice["ticket"], state="client_action_required"))
            self.finish(notice["ticket"], "client_action_required")
            old = self.call("use_credential", {"name": name, "operation": "luma.desktop.fill_status",
                                                "arguments": receipt})
            self.assertEqual(set(old), {"state", "request_id", "message"})
            self.assertEqual(old["state"], "client_action_required")
            self.assertEqual(old["message"], "已返回 WeGame。请本人点窗口下方的「QQ扫码登录」，再用手机 QQ 扫码。")
            if os.environ.get("TEST_LUMA_OLD_ADAPTER") != "1":
                self.assertEqual(old, self.call("fill_status", receipt))
            self.assertIn("error", self.host("agent-fill-take", notice["ticket"], destination=destination))

    def test_client_action_required_denied_outside_scope(self):
        name = self.add_login_fixture()
        custom = self.vault.save({"kind": "custom", "name": "游戏字段", "fields": [{"label": "密码", "value": self.secret}]})
        self.vault.items[custom["id"]] = custom
        for entry, destination, field, taken in (
                (name, "steam.exe", "密码", False), (name, "https://app.example.com", "密码", False),
                (name, "wegame.exe", "账号", False), (custom["name"], "wegame.exe", "密码", False),
                (name, "wegame.exe", "密码", True)):
            request = self.request(name=entry, field=field, target=destination)
            ticket = self.notice()["ticket"]
            if taken:
                self.host("agent-fill-take", ticket, destination=destination)
            self.finish(ticket, "client_action_required")
            self.assertEqual(self.call("fill_status", {"request_id": request["request_id"]})["state"], "pending")
            self.finish(ticket, "failed" if taken else "cancelled")

    def test_browser_scope_parity(self):
        native = (PROJECT / "desktop/QuickTarget.cs").read_text(encoding="utf-8-sig")
        names = re.search(r'KnownBrowserNames = "([^"]+)"', native).group(1).split()
        self.assertEqual(set(names), KNOWN_BROWSERS)
        for browser in BROWSERS:
            self.assertEqual(server.agent_fill.canonical_destination(browser + ".exe"), "")
        self.assertEqual(command_browser(r'"C:\Program Files\Fixture Browser\Client.exe" --open %1'), "client")
        self.assertEqual(command_browser(r'C:\Apps\TestBrowser.exe --open'), "testbrowser")
        self.assertEqual(command_browser(r'"C:\Apps\file.html"'), "")
        with patch("agent_fill.browser_names", return_value={"newbrowser"}):
            self.request(target="newbrowser.exe", error=True)


if __name__ == "__main__":
    unittest.main()
