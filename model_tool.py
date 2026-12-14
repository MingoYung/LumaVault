"""Local stdio MCP tools for using named vault records."""
import errno
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import time


VERSIONS = ("2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05")
CLIENT_ACTION_MESSAGE = "已返回 WeGame。请本人点窗口下方的「QQ扫码登录」，再用手机 QQ 扫码。"
TOOLS = {
    "openai": {
        "name": "openai_generate",
        "description": "通过已授权的 OpenAI 凭据生成一段文本。提示词将发送给 OpenAI，使用此凭据的配额。",
        "inputSchema": {
            "type": "object",
            "properties": {"prompt": {"type": "string", "minLength": 1, "maxLength": 2000}},
            "required": ["prompt"],
            "additionalProperties": False,
        },
    },
    "github": {
        "name": "github_identity",
        "description": "查询这条授权关联的 GitHub 登录名。",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
}

NAME = {"type": "string", "minLength": 1, "maxLength": 120}
OPERATION = {"type": "string", "minLength": 1, "maxLength": 120}
ROUTE = {"type": "object", "properties": {
    "operation": OPERATION, "method": {"enum": ["GET", "POST"]},
    "url": {"type": "string", "description": "固定 HTTPS 地址，轮询可使用一个 {id} 路径段。"},
    "auth": {"enum": ["bearer", "x-api-key", "api-key", "x-goog-api-key", "basic", "vip16888-session"]},
    "exit": {"type": "string", "description": "仅用于 VIP16888 官网维护，绑定一个固定公网 IPv4。"},
    "inputs": {"type": "array", "items": {"type": "string"},
               "description": "允许的顶层请求参数名。轮询需要 id。"},
    "outputs": {"type": "object", "additionalProperties": {"type": "string"},
                "description": "结果别名到服务端 JSON 点路径的映射，如 text 到 choices.0.message.content。异步提交用 job_id。"}
}, "required": ["operation", "method", "url", "auth", "inputs", "outputs"], "additionalProperties": False}


def named_tool(name, description, properties):
    return {"name": name, "description": description, "inputSchema": {
        "type": "object", "properties": properties, "required": list(properties), "additionalProperties": False}}


NAMED_TOOLS = {
    "list_credentials": named_tool("list_credentials", "列出可按名称使用的凭据、用户记录的已开通模型和已允许的操作。", {}),
    "propose_operation": named_tool("propose_operation", "为指定凭据申请一个固定服务操作。根据实际服务商文档填写方法、地址、认证方式、输入字段和返回路径。按这条凭据的使用方式审批，操作可用时可立即调用，待批准时由用户在保险库核对。",
                                    {"name": NAME, "route": ROUTE}),
    "use_credential": named_tool("use_credential", "按凭据名称和操作名调用已确认的服务。arguments 填写该操作允许的服务商 JSON 输入。查询异步任务时使用先前返回的 job_id 作为 id。",
                                 {"name": NAME, "operation": OPERATION, "arguments": {"type": "object"}}),
    "request_fill": named_tool("request_fill", "申请让 Luma Vault 在本机把已保存的凭据填入指定软件或网站。请让用户先打开要填的输入框。桌面核对接收目标并处理确认，结果用 fill_status 查询。无需提供凭据原文。", {
        "name": NAME,
        "field": {"type": "string", "minLength": 1, "maxLength": 80,
                  "description": "如 API Key、账号、密码、账号和密码、Access Key ID、Secret Access Key、Session Token 或自定义字段名。"},
        "destination": {"type": "string", "minLength": 1, "maxLength": 253,
                        "description": "Windows 程序的 .exe 文件名，或网页的精确 HTTPS 来源（域名及非默认端口）。"},
    }),
    "fill_status": named_tool("fill_status", "用 request_fill 返回的回执查看进度。只有 filled 表示本机已完成填写。pending 时请等待用户完成桌面操作，稍后再查。", {
        "request_id": {"type": "string", "pattern": "^[a-f0-9]{32}$"},
    }),
}
NAMED_PATHS = {"list_credentials": "/model/list", "propose_operation": "/model/propose", "use_credential": "/model/use",
               "request_fill": "/model/request-fill", "fill_status": "/model/fill-status"}
FRAME_LIMIT = 6 * 1024 * 1024 + 4096


class RpcError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def tool_result(text, failed=False):
    return {"content": [{"type": "text", "text": text}], "isError": failed}


def connect_named(connection, port, token):
    try:
        connection.connect()
        return
    except ConnectionRefusedError:
        if os.name != "nt":
            raise
    from local_connection import profile
    saved = profile(port)
    if not saved or not secrets.compare_digest(saved[0], token):
        raise ConnectionRefusedError
    directory = saved[1]
    if not (directory / ".desktop-resume.dpapi").is_file():
        raise RpcError(-32002, "保险库尚未记住解锁，或已被手动锁定。请在桌面输入 PIN 并勾选「记住解锁」。")

    program = [sys.executable]
    if not getattr(sys, "frozen", False):
        program += [str(Path(__file__).with_name("server.py"))]
    env = {k: v for k, v in os.environ.items() if k not in {"LUMA_TOKEN", "LUMA_OPERATION"}}
    env["PYINSTALLER_RESET_ENVIRONMENT"] = "1"
    child = subprocess.Popen([*program, "--background", "--port", str(port), "--data-dir", str(directory)],
                             env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                             stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    deadline = time.monotonic() + 30
    # Retry only the TCP handshake, before sending any service operation.
    while True:
        try:
            connection.connect()
            return
        except ConnectionRefusedError:
            if child.poll() == 2:
                raise RpcError(-32002, "本机未能恢复已记住的解锁。请打开 Luma Vault 解锁一次，并检查 AI 连接。") from None
            if child.returncode not in (None, 0) or time.monotonic() >= deadline:
                raise
            time.sleep(0.2)


def named_request(name, port, token, args):
    if not token:
        try:
            from local_connection import load
            token = load(port)
        except (OSError, ValueError, ImportError):
            token = None
    if not token:
        return tool_result("请打开桌面的 Luma Vault，解锁后在「AI 连接」里启用连接。", True)
    connection = http.client.HTTPConnection("127.0.0.1", port, timeout=180)
    try:
        payload = json.dumps(args, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
        connect_named(connection, port, token)
        connection.request("POST", NAMED_PATHS[name], payload,
                           {"Content-Type": "application/json", "Authorization": "Bearer " + token})
        response = connection.getresponse()
        if response.status != 200:
            if name in ("request_fill", "fill_status"):
                errors = {400: "请填写凭据名称、字段名和接收程序的 .exe 文件名或精确 HTTPS 网站来源。查询进度请用代填回执。",
                          403: "AI 连接无效或该操作未获允许。",
                          404: "找不到这次代填请求。" if name == "fill_status" else "找不到该名称的凭据。",
                          409: "凭据或代填目标已变化，请让用户重新核对。",
                          422: "这条凭据没有指定的字段，请核对类型或自定义字段名。",
                          423: "请在桌面解锁保险库。勾选「记住解锁」后可从后台代填。",
                          429: "已有代填请求或申请过于频繁。请先处理桌面上的请求。",
                          503: "桌面代填正在启动或已退出，请稍后重试。"}
                return tool_result(errors.get(response.status, "代填请求未完成。"), True)
            errors = {400: "输入格式或服务地址无效，请核对接口文档与操作定义。",
                      403: "此调用未获允许。请检查 AI 连接、已确认的操作以及任务编号。",
                      404: "找不到该凭据，请刷新名称列表。", 409: "名称有冲突，请检查凭据和操作名称。",
                      413: "输入或保险库超出容量，请减小数据或使用服务可访问的媒体链接。",
                      423: "请先在本机解锁保险库。", 429: "频率或待处理申请已达上限，请稍后再试。",
                      502: "服务调用失败，请检查服务地址、密钥、模型、额度及响应字段映射。"}
            return tool_result(errors.get(response.status, "保险库未完成此操作。"), True)
        limit = 6 * 1024 * 1024
        raw = response.read(limit + 1)
        if len(raw) > limit:
            raise ValueError
        data = json.loads(raw)
        if name in ("request_fill", "fill_status"):
            receipt, state = data["request_id"], data["state"]
            if not re.fullmatch(r"[a-f0-9]{32}", receipt) or (name == "fill_status" and receipt != args["request_id"]):
                raise ValueError
            if state not in ("pending", "filled", "cancelled", "failed", "expired", "unconfirmed", "client_action_required"):
                raise ValueError
            out = {"request_id": receipt, "state": state}
            if state == "client_action_required":
                out["message"] = CLIENT_ACTION_MESSAGE
            if state == "pending":
                remaining = data["expires_in_seconds"]
                if type(remaining) is not int or not 0 <= remaining <= 90:
                    raise ValueError
                out["expires_in_seconds"] = remaining
        elif name == "list_credentials":
            out = [{"name": i["name"], "kind": i["kind"], "description": i.get("description", ""),
                    **({"enabledModels": i["enabledModels"]} if i.get("enabledModels") else {}), "routes": [
                {key: route[key] for key in ROUTE["properties"] if key in route} for route in i["routes"]]}
                   for i in data["credentials"]]
        elif name == "propose_operation":
            state = data["state"]
            if state not in ("approved", "pending"):
                raise ValueError
            return tool_result("操作已可使用。" if state == "approved" else "申请已提交。请在 Luma Vault 的「AI 连接」里核对服务地址和用途，允许后即可继续。")
        else:
            if data["operation"] != args["operation"] or not isinstance(data["result"], dict):
                raise ValueError
            out = data["result"]
            if len(out) > 12 or any(isinstance(v, (list, dict)) for v in out.values()):
                raise ValueError
        result = json.dumps(out, ensure_ascii=False, allow_nan=False)
        if token in result:
            raise ValueError
        return tool_result(result)
    except RpcError as error:
        return tool_result(str(error), True)
    except ConnectionRefusedError:
        return tool_result("后台保险库未能启动。请检查 Luma Vault 的本机连接和端口。", True)
    except (OSError, http.client.HTTPException):
        return tool_result("与保险库的连接中断。请确认 Luma Vault 仍在运行。如果刚提交了任务，请先查看服务商的任务记录。", True)
    except (ValueError, KeyError, RecursionError, TypeError):
        return tool_result("服务返回的内容格式无效。", True)
    finally:
        connection.close()

def invoke(operation, port, token, args):
    connection = http.client.HTTPConnection("127.0.0.1", port, timeout=35)
    try:
        connection.request("POST", "/model/invoke", json.dumps(args).encode("utf-8"),
                           {"Content-Type": "application/json", "Authorization": "Bearer " + token})
        response = connection.getresponse()
        if response.status != 200:
            errors = {
                400: "参数与授权操作不符，请核对所选服务和输入。",
                403: "授权无效，请在保险库检查或重新授权。",
                423: "请先在本机解锁保险库。",
                429: "调用次数已达上限，请稍后重试。",
                502: "服务商未完成请求，请检查凭据、网络和配额。",
            }
            return tool_result(errors.get(response.status, "保险库未完成请求。"), True)
        payload = response.read(131073)
        if len(payload) > 131072:
            raise ValueError
        data = json.loads(payload)
        expected, field = ("openai.generate", "text") if operation == "openai" else ("github.identity", "login")
        if data["operation"] != expected:
            raise ValueError
        value = data["result"][field]
        if not isinstance(value, str) or len(value) > 16384 or token in value:
            raise ValueError
        if operation == "github" and not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,99}", value):
            raise ValueError
        return tool_result(value)
    except (OSError, http.client.HTTPException):
        return tool_result("无法连接保险库，请检查程序和本机端口。", True)
    except (ValueError, KeyError, TypeError, RecursionError):
        return tool_result("返回内容与授权操作不符。", True)
    finally:
        connection.close()


class Adapter:
    def __init__(self, operation, port, token):
        self.operation = operation
        self.port = port
        self.token = token
        self.tools = NAMED_TOOLS if operation == "named" else {TOOLS[operation]["name"]: TOOLS[operation]}
        self.initialized = False

    def handle(self, method, params):
        if not isinstance(params, dict):
            raise RpcError(-32602, "参数应为对象。")
        if method == "ping":
            return {}
        if method == "initialize":
            if self.initialized or not isinstance(params.get("protocolVersion"), str):
                raise RpcError(-32600, "初始化请求无效。")
            version = params["protocolVersion"]
            self.initialized = True
            return {"protocolVersion": version if version in VERSIONS else VERSIONS[0],
                    "capabilities": {"tools": {}},
                    "serverInfo": {"name": "lumavault", "version": "1.0.0"}}
        if not self.initialized:
            raise RpcError(-32002, "请先初始化连接。")
        if method == "tools/list":
            return {"tools": list(self.tools.values())}
        if method == "tools/call":
            name = params.get("name")
            if not isinstance(name, str) or name not in self.tools:
                raise RpcError(-32602, "未配置此工具。")
            args = params.get("arguments", {})
            if not isinstance(args, dict):
                raise RpcError(-32602, "工具参数应为对象。")
            if self.operation == "named":
                if set(args) != set(self.tools[name]["inputSchema"]["required"]):
                    raise RpcError(-32602, "请填写此工具指定的参数。")
                return named_request(name, self.port, self.token, args)
            if self.operation == "github":
                if args:
                    raise RpcError(-32602, "此工具无需参数。")
            else:
                prompt = args.get("prompt")
                if set(args) != {"prompt"} or not isinstance(prompt, str) or not prompt.strip() or len(prompt) > 2000:
                    raise RpcError(-32602, "请提供 1 到 2000 个字符的 prompt。")
            return invoke(self.operation, self.port, self.token, args)
        raise RpcError(-32601, "未知方法。")


def respond(output):
    # Send the complete frame directly. A closed reader must not leave bytes in
    # a Python stdout buffer that interpreter shutdown would try to flush again.
    frame = memoryview((json.dumps(output, ensure_ascii=True, separators=(",", ":")) + "\n").encode("ascii"))
    fd = sys.stdout.fileno()
    while frame:
        sent = os.write(fd, frame)
        if not sent:
            raise BrokenPipeError()
        frame = frame[sent:]


def run(adapter):
    stream = sys.stdin.buffer
    while line := stream.readline(FRAME_LIMIT + 1):
        oversized = len(line) > FRAME_LIMIT
        if oversized:
            while line and not line.endswith(b"\n"):
                line = stream.readline(128 * 1024 + 1)
        request_id = None
        try:
            if oversized:
                raise RpcError(-32600, "消息过长。")
            try:
                message = json.loads(line.decode("utf-8"))
            except (UnicodeError, ValueError, RecursionError):
                raise RpcError(-32700, "JSON 格式无效。") from None
            if not isinstance(message, dict) or message.get("jsonrpc") != "2.0" or not isinstance(message.get("method"), str):
                raise RpcError(-32600, "无效的 JSON-RPC 请求。")
            if "id" not in message:
                continue
            request_id = message["id"]
            if type(request_id) not in (str, int):
                request_id = None
                raise RpcError(-32600, "请求编号无效。")
            result = adapter.handle(message["method"], message.get("params", {}))
            reply = {"result": result}
        except RpcError as error:
            reply = {"error": {"code": error.code, "message": str(error)}}
        except Exception:
            reply = {"error": {"code": -32603, "message": "工具处理失败。"}}
        respond({"jsonrpc": "2.0", "id": request_id, **reply})


def main():
    if sys.stdin is None or sys.stdout is None:
        return 2
    operation = os.environ.get("LUMA_OPERATION", "named")
    token = os.environ.pop("LUMA_TOKEN", "")
    port_text = os.environ.get("LUMA_PORT", "8765")
    valid_named = operation == "named" and (not token or re.fullmatch(r"lvc_[A-Za-z0-9_-]{43}", token))
    valid_legacy = operation in TOOLS and re.fullmatch(r"lv_[A-Za-z0-9_-]{43}", token)
    if (not (valid_named or valid_legacy)
            or not re.fullmatch(r"[0-9]{1,5}", port_text) or not 1 <= int(port_text) <= 65535):
        if sys.stderr is not None:
            try:
                print("Invalid LumaVault configuration. Check LUMA_TOKEN, LUMA_OPERATION and LUMA_PORT.", file=sys.stderr)
            except OSError:
                pass
        return 2
    try:
        run(Adapter(operation, int(port_text), token))
    except (KeyboardInterrupt, BrokenPipeError):
        return 0
    except OSError as error:
        # Windows can expose a detached pipe as EINVAL or an invalid handle.
        # Only transport I/O reaches here. Tool errors already have RPC replies.
        if os.name == "nt" and (error.errno in (errno.EINVAL, errno.EBADF)
                                or getattr(error, "winerror", None) in (6, 109, 232, 233)):
            return 0
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
