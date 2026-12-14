"""Execute an owner-approved HTTPS/JSON operation at its saved destination."""
import base64
import http.client
import ipaddress
import json
import re
import socket
import ssl
from time import monotonic
import unicodedata
from urllib.parse import quote, urlsplit
import vip16888


class ServiceError(Exception):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status


def check(ok, message, status=400):
    if not ok:
        raise ServiceError(status, message)


FIELD = re.compile(r"[A-Za-z_][A-Za-z0-9_-]{0,63}\Z")
SEGMENT = re.compile(r"[A-Za-z0-9._~:@-]+\Z")
JOB_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_-]{0,159}\Z")
HOST_LABEL = re.compile(r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\Z")
AUTH_HEADERS = {"bearer": "Authorization", "basic": "Authorization", "x-api-key": "x-api-key",
                "api-key": "api-key", "x-goog-api-key": "x-goog-api-key"}
BODY_LIMIT = 6 * 1024 * 1024
REPLY_LIMIT = 1024 * 1024


def _destination(url):
    check(isinstance(url, str) and 10 <= len(url) <= 2048 and url.isascii() and
          all(32 < ord(c) < 127 for c in url) and "\\" not in url,
          "请指定完整的 HTTPS 接口地址。")
    try:
        parsed = urlsplit(url)
        host, port = parsed.hostname, parsed.port
    except ValueError:
        raise ServiceError(400, "接口地址格式无效。") from None
    check(parsed.scheme == "https" and host and port in (None, 443) and parsed.username is None
          and parsed.password is None and not parsed.fragment, "接口必须使用 HTTPS 公网域名和标准端口。")
    labels = host.split(".")
    check(len(host) <= 253 and len(labels) >= 2 and all(HOST_LABEL.fullmatch(p) for p in labels)
          and re.fullmatch(r"[a-z]{2,63}", labels[-1])
          and labels[-1] not in {"localhost", "local", "internal", "invalid", "home", "lan", "test"},
          "请使用服务商的公网 API 域名。")
    pieces = parsed.path.split("/")[1:]
    check(pieces and all(p == "{id}" or (SEGMENT.fullmatch(p) and p not in (".", "..")) for p in pieces)
          and pieces.count("{id}") <= 1, "使用固定接口路径，需要查询任务时可用单个 {id} 路径段。")
    if parsed.query:
        # Fixed API version selectors are part of the approved URL. Authentication
        # always travels in a header and task inputs never change this query.
        check(all(re.fullmatch(r"(?:api-version|version)=[A-Za-z0-9._-]{1,64}", pair) for pair in parsed.query.split("&")),
              "地址中的查询参数仅支持固定的 API 版本。")
    return parsed


def validate_route(route, kind):
    if isinstance(route, dict) and route.get("auth") == vip16888.AUTH:
        try:
            expected = vip16888.approved_route(route.get("exit"))
        except ValueError:
            raise ServiceError(400, "请指定此操作唯一允许维护的公网固定出口 IPv4。") from None
        check(kind == "password" and route == expected,
              "VIP16888 官网授权必须使用固定站点、操作和出口。")
        return expected
    check(isinstance(route, dict) and set(route) == {"operation", "method", "url", "auth", "inputs", "outputs"},
          "操作需要名称、方法、接口地址、认证方式和输入输出字段。")
    operation = route["operation"]
    check(isinstance(operation, str) and 1 <= len(operation) <= 64 and operation == operation.strip()
          and all(unicodedata.category(c)[0] not in ("C", "Z") or c == " " for c in operation), "操作名称无效。")
    parsed = _destination(route["url"])
    method, auth, inputs, outputs = route["method"], route["auth"], route["inputs"], route["outputs"]
    check(method in ("POST", "GET"), "支持 GET 和 POST 接口。")
    check(isinstance(auth, str) and auth in AUTH_HEADERS and (auth == "basic") == (kind == "password"),
          "密码使用 HTTP Basic，API Key 使用服务商指定的认证头。")
    check(isinstance(inputs, list) and len(inputs) <= 25 and all(isinstance(k, str) and FIELD.fullmatch(k) for k in inputs)
          and len(set(inputs)) == len(inputs), "请列出允许传给服务的 JSON 顶层字段。")
    if "{id}" in parsed.path:
        check("id" in inputs, "任务查询操作需要 id 字段。")
    if method == "GET":
        check(set(inputs) == ({"id"} if "{id}" in parsed.path else set()), "GET 仅支持路径中指定的任务编号。")
    check(isinstance(outputs, dict) and 1 <= len(outputs) <= 12, "请指定 1 至 12 个要返回的结果字段。")
    for alias, path in outputs.items():
        check(isinstance(alias, str) and FIELD.fullmatch(alias) and isinstance(path, str) and 1 <= len(path) <= 240,
              "结果字段格式无效。")
        hops = path.split(".")
        check(len(hops) <= 15 and all(FIELD.fullmatch(hop) or re.fullmatch("[0-9]{1,4}", hop) for hop in hops),
              "请用字段路径指定明确的返回值，例如 choices.0.message.content。")
    return {"operation": operation, "method": method, "url": parsed.geturl(), "auth": auth,
            "inputs": list(inputs), "outputs": dict(outputs)}


def validate_args(route, arguments):
    if route["auth"] == vip16888.AUTH:
        check(vip16888.valid_args(route, arguments), "仅允许核对或维护已授权的固定出口端口。")
        return
    check(isinstance(arguments, dict) and set(arguments).issubset(route["inputs"]),
          "调用参数超出这项操作已确认的字段范围。")
    if "{id}" in route["url"]:
        check(isinstance(arguments.get("id"), str) and JOB_ID.fullmatch(arguments["id"]), "任务编号无效。")
    try:
        encoded = json.dumps(arguments, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
    except (ValueError, TypeError, UnicodeError, RecursionError):
        raise ServiceError(400, "输入必须是有效 JSON。") from None
    check(len(encoded) <= BODY_LIMIT, "请求过大，请缩小图片或使用服务商可访问的图片链接。", 413)


def public_connection(host, *, timeout=120, deadline=None):
    # Connect to the address we just checked; TLS still verifies the original
    # hostname. A later DNS change cannot redirect this request to a local app.
    addrs = socket.getaddrinfo(host, 443, type=socket.SOCK_STREAM)
    addresses = [ipaddress.ip_address(entry[4][0]) for entry in addrs]
    check(addresses and all(a.is_global and not a.is_multicast and not a.is_reserved
          and not (a.version == 6 and (a.sixtofour or a.teredo or a.packed[0] & 0xe0 != 0x20))
          for a in addresses),
          "该域名没有解析到允许使用的公网服务地址。", 403)
    context = ssl.create_default_context()
    connection = http.client.HTTPSConnection(host, timeout=timeout, context=context)
    for family, stype, protocol, _, endpoint in addrs:
        remaining = (deadline - monotonic()) if deadline is not None else timeout
        if remaining <= 0:
            raise TimeoutError
        sock = socket.socket(family, stype, protocol)
        try:
            sock.settimeout(min(10, timeout, remaining))
            sock.connect(endpoint)
            connection.sock = context.wrap_socket(sock, server_hostname=host)
            connection.sock.settimeout(timeout)
            return connection
        except ssl.SSLError:
            sock.close()
            raise
        except OSError:
            sock.close()
    raise ServiceError(502, "连接服务商失败，请检查域名和网络。")


def _field(payload, path):
    for hop in path.split("."):
        if isinstance(payload, dict):
            payload = payload.get(hop)
        elif isinstance(payload, list) and hop.isdigit() and int(hop) < len(payload):
            payload = payload[int(hop)]
        else:
            return None
    return payload


def invoke_route(route, secret, account, arguments):
    auth = route["auth"]
    check(auth != vip16888.AUTH, "官网维护必须由已授权的保险库会话执行。", 403)
    validate_route(route, "password" if auth == "basic" else "api")
    validate_args(route, arguments)
    parsed = _destination(route["url"])
    params = arguments.copy()
    path = parsed.path
    if "{id}" in path:
        path = path.replace("{id}", params.pop("id"))
    if parsed.query:
        path += "?" + parsed.query
    if auth == "basic":
        check(account and ":" not in account, "使用 Basic 认证需要有效的账号。")
        value = "Basic " + base64.b64encode((account + ":" + secret).encode("utf-8")).decode("ascii")
    else:
        check(bool(re.fullmatch(r"[!-~]+", secret)), "API Key 不能包含空白或非 ASCII 字符。")
        value = "Bearer " + secret if auth == "bearer" else secret
    headers = {AUTH_HEADERS[auth]: value, "Accept": "application/json", "User-Agent": "LumaVault/2"}
    payload = None
    if route["method"] == "POST":
        headers["Content-Type"] = "application/json"
        payload = json.dumps(params, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    conn = None
    try:
        conn = public_connection(parsed.hostname)
        conn.request(route["method"], path, body=payload, headers=headers)
        response = conn.getresponse()
        check(200 <= response.status < 300, "服务商返回 HTTP %d，请检查模型、余额、凭据或参数。" % response.status, 502)
        data = response.read(REPLY_LIMIT + 1)
        check(len(data) <= REPLY_LIMIT, "返回内容超过 1 MiB。媒体接口请请求 URL 格式的结果。", 502)
        body = json.loads(data)
        result = {}
        protected = {secret, value, quote(secret, safe=""), base64.b64encode(secret.encode()).decode("ascii")}
        if auth == "basic":
            protected.add(value.split(" ", 1)[1])
        for alias, projection in route["outputs"].items():
            scalar = _field(body, projection)
            if scalar is None:
                continue
            check(type(scalar) in (str, bool, int, float), "选定的输出字段不是单个值，请调整返回字段路径。", 502)
            text = str(scalar)
            check(len(text) <= 48000 and not any(k and k in text for k in protected), "返回内容未通过长度或凭据保护检查。", 502)
            result[alias] = scalar
        check(result, "服务商已响应，但没有匹配的返回字段。请核对操作配置，避免重复提交计费任务。", 502)
        return result
    except (ValueError, UnicodeError, RecursionError, OSError, http.client.HTTPException):
        raise ServiceError(502, "未取得有效的 JSON 结果。计费请求可能已经提交，请先查询状态。") from None
    finally:
        if conn is not None:
            conn.close()
