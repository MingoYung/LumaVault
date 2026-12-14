"""Fetch and normalize a site's public favicon for an owner-approved preview."""
import base64
import binascii
import http.client
import json
from html.parser import HTMLParser
from io import BytesIO
import re
import socket
import struct
from threading import Timer
from time import monotonic
import unicodedata
from xml.etree import ElementTree
from urllib.parse import urlencode, urljoin, urlsplit

from PIL import Image

from ai_services import HOST_LABEL, ServiceError, check, public_connection


ICON_SIDE = 48
SOURCE_SIDE = 512
MAX_ICON_DATA = 16 * 1024
MAX_FETCH_BYTES = 256 * 1024
FORMATS = ("PNG", "ICO", "JPEG", "WEBP")
# A malformed ICO can decode an embedded image before reporting its size.
# Pillow is used only for credential icons in the vault process.
Image.MAX_IMAGE_PIXELS = SOURCE_SIDE ** 2


def normalize_domain(value):
    message = "请输入官网公网域名，例如 example.com。"
    check(isinstance(value, str) and len(value) <= 253, message)
    try:
        domain = value.strip().removesuffix(".").encode("idna").decode("ascii").lower()
    except UnicodeError:
        raise ServiceError(400, message) from None
    labels = domain.split(".")
    check(len(domain) <= 253 and len(labels) >= 2 and all(HOST_LABEL.fullmatch(label) for label in labels)
          and re.fullmatch(r"(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})", labels[-1])
          and labels[-1] not in {"localhost", "local", "internal", "invalid", "home", "lan", "test", "onion"},
          message)
    return domain


def _render_png(raw, formats, required_size=None):
    with Image.open(BytesIO(raw), formats=formats) as image:
        check(1 <= min(image.size) <= max(image.size) <= SOURCE_SIDE and
              (required_size is None or image.size == required_size),
              "图标尺寸无效。")
        # Write only pixels. Re-rendering removes metadata and subsequent frames.
        raster = image.convert("RGBA")
        scale = ICON_SIDE / max(raster.size)
        size = tuple(max(1, round(side * scale)) for side in raster.size)
        raster = raster.resize(size, Image.Resampling.LANCZOS)
        canvas = Image.new("RGBA", (ICON_SIDE, ICON_SIDE))
        canvas.paste(raster, ((ICON_SIDE - raster.width) // 2, (ICON_SIDE - raster.height) // 2))
        buffer = BytesIO()
        canvas.save(buffer, format="PNG")
    return base64.b64encode(buffer.getvalue()).decode("ascii")


def validate_icon_data(value):
    message = "保存的图标格式无效，请重新查找网站图标。"
    check(isinstance(value, str) and 0 < len(value) <= MAX_ICON_DATA, message)
    try:
        raw = base64.b64decode(value, validate=True)
        return _render_png(raw, ("PNG",), (ICON_SIDE, ICON_SIDE))
    except (binascii.Error, OSError, ValueError, OverflowError, SyntaxError, IndexError, struct.error,
            Image.DecompressionBombError, ServiceError):
        raise ServiceError(400, message) from None


def _site_target(site, host, page_path, reference):
    if not isinstance(reference, str) or not reference or not reference.isascii() or len(reference) > 2048 or "\\" in reference or any(
        ord(char) <= 32 or ord(char) >= 127 for char in reference
    ):
        return None
    try:
        url = urlsplit(urljoin(f"https://{host}{page_path}", reference))
        base = site.removeprefix("www.")
        if (url.scheme != "https" or url.hostname not in {base, "www." + base} or url.port not in (None, 443)
                or url.username is not None or url.path.startswith("//")):
            return None
    except ValueError:
        return None
    return url.hostname, (url.path or "/") + ("?" + url.query if url.query else "")


def _note(steps, message):
    if steps is not None and message not in steps and len(steps) < 14:
        steps.append(message)


def _stop_transfer(sock):
    try:
        sock.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass


def _fetch(site, host, path, deadline, steps, *, page_redirects=False):
    visited = set()
    for _ in range(5):
        if (host, path) in visited:
            return None
        visited.add((host, path))
        if monotonic() >= deadline:
            raise TimeoutError
        connection = public_connection(host, timeout=18 if page_redirects else 10, deadline=deadline)
        try:
            remaining = deadline - monotonic()
            if remaining <= 0:
                raise TimeoutError
            # Socket idle timeouts alone still allow a server to drip-feed a reply.
            stop = Timer(remaining, _stop_transfer, (connection.sock,))
            stop.daemon = True
            stop.start()
            try:
                connection.request("GET", path, headers={
                    "Accept": "image/png,image/x-icon,image/webp,image/jpeg,text/html;q=0.7,*/*;q=0.1",
                    "User-Agent": "LumaVault/2", "Connection": "close",
                })
                with connection.getresponse() as response:
                    if response.status in (301, 302, 303, 307, 308):
                        target = _site_target(site, host, path, response.getheader("Location"))
                        if target is None and page_redirects:
                            target = _declared_asset(host, path, response.getheader("Location"))
                        if target is None:
                            _note(steps, "网站指向了另一个站点，已跳过该地址")
                            return None
                        if target[0] != host:
                            _note(steps, f"官网从 {host} 跳转到 {target[0]}")
                        host, path = target
                        continue
                    if response.status != 200:
                        _note(steps, f"{host} 返回 HTTP {response.status}")
                        if response.status in (408, 429) or 500 <= response.status < 600:
                            raise http.client.HTTPException("temporary response")
                        return None
                    content_type = (response.getheader("Content-Type") or "").split(";", 1)[0].lower().strip()
                    if content_type in ("text/html", "application/xhtml+xml"):
                        return response.read(96 * 1024), host, path, content_type
                    if response.length is not None and response.length > MAX_FETCH_BYTES:
                        return None
                    body = response.read(MAX_FETCH_BYTES + 1)
                    if monotonic() >= deadline:
                        raise TimeoutError
                    if len(body) > MAX_FETCH_BYTES or response.length:
                        return None
                    return body, host, path, content_type
            finally:
                stop.cancel()
        finally:
            connection.close()
    return None


class _IconLinks(HTMLParser):
    def __init__(self, *, vectors=False):
        super().__init__()
        self.links = []
        self.identity = []
        self.title = False
        self.vectors = vectors

    def handle_starttag(self, tag, attributes):
        attrs = dict(attributes)
        if tag == "title":
            self.title = True
        if tag == "meta" and (attrs.get("property") or attrs.get("name") or "").lower() in ("og:site_name", "og:title", "application-name"):
            self.identity.append((attrs.get("content") or "")[:240])
        if tag != "link" or len(self.links) >= 24:
            return
        relations = (attrs.get("rel") or "").lower().split()
        if any(rel in relations for rel in ("icon", "apple-touch-icon", "apple-touch-icon-precomposed")) and (self.vectors or attrs.get("type") != "image/svg+xml"):
            self.links.append(attrs.get("href"))

    def handle_endtag(self, tag):
        if tag == "title":
            self.title = False

    def handle_data(self, data):
        if self.title:
            self.identity.append(data[:240])


def public_product_name(value):
    return (isinstance(value, str) and 2 <= len(value.strip()) <= 64
            and re.fullmatch(r"[\w &+·()（）.-]+", value) and not value.isdecimal()
            and not re.search(r"\d{6,}", value))


def _declared_asset(host, path, href):
    # Only references explicitly declared as icons in the verified public page.
    # HTTP redirects for the asset remain scoped to its own host in _fetch.
    if not isinstance(href, str) or not href:
        return None
    try:
        url = urlsplit(urljoin("https://" + host + path, href))
        target = normalize_domain(url.hostname or "")
        return _site_target(target, host, path, href)
    except (ValueError, ServiceError):
        return None


_PRODUCT_PAGES = {
    "im.qq.com": ("/index/", ("腾讯QQ", "QQ", "QQ官网", "QQ官方网站")),
    "mail.qq.com": ("/", ("QQ邮箱", "QQMail")),
    "y.qq.com": ("/", ("QQ音乐", "QQMusic")),
    "apple.com": ("/", ("Apple", "苹果")),
}


def _identity_matches(parser, product, host):
    def compact(value):
        return re.sub(r"[\W_]+", "", unicodedata.normalize("NFKC", value).casefold())
    known = _PRODUCT_PAGES.get(host)
    aliases = [product]
    if known and compact(product) in {compact(label) for label in known[1]}:
        aliases.extend(known[1])
    for text in parser.identity:
        line = unicodedata.normalize("NFKC", text).casefold()
        for alias in aliases:
            if alias.isascii():
                if re.search(r"(?<![a-z0-9])" + re.escape(alias.casefold()) + r"(?![a-z0-9])", line):
                    return True
            elif compact(alias) in compact(line):
                return True
    return False


def _directory_domains(product, deadline):
    """Read explicit official-website statements for an exact public product label."""
    host = "www.wikidata.org"
    def query(**params):
        result = _fetch(host, host, "/w/api.php?" + urlencode({"format": "json", **params}), deadline, None)
        return json.loads(result[0]) if result else {}
    try:
        language = "zh" if re.search(r"[\u3400-\u9fff]", product) else "en"
        hits = query(action="wbsearchentities", search=product, language=language, limit=4).get("search", [])
        for hit in hits:
            if (hit.get("label", "").casefold() != product.casefold()
                    or not re.fullmatch(r"Q\d+", hit.get("id", ""))):
                continue
            claims = query(action="wbgetclaims", entity=hit["id"], property="P856").get("claims", {})
            found = False
            for claim in claims.get("P856", [])[:4]:
                value = claim.get("mainsnak", {}).get("datavalue", {}).get("value", "")
                if isinstance(value, str) and value.startswith("https://"):
                    yield normalize_domain(urlsplit(value).hostname or "")
                    found = True
            if found:
                return
    except (OSError, http.client.HTTPException, ServiceError, ValueError, TypeError, KeyError):
        return


def product_icon(product, domains, *, directory=True, steps):
    """Verify a product page before using its declared asset or its favicon."""
    check(public_product_name(product), "无法识别公开产品名称。")
    deadline = monotonic() + 85
    visited = set()
    interrupted = set()
    listed = []
    if directory:
        _note(steps, "在公开产品目录中核对官网记录")
        listed = list(_directory_domains(product, min(deadline, monotonic() + 14)))[:4]
        if listed:
            _note(steps, "公开目录列出的官网为 " + "、".join(listed))
    def resolve(host):
        if host in visited or monotonic() >= deadline:
            return None
        visited.add(host)
        path = _PRODUCT_PAGES.get(host, ("/", ()))[0]
        _note(steps, f"访问 {host} 核对产品名称")
        page = _fetch(host, host, path, deadline, steps, page_redirects=True)
        if not page or page[3] not in ("text/html", "application/xhtml+xml", ""):
            return None
        raw, final, path, _ = page
        parser = _IconLinks(vectors=True)
        encoding = "gb18030" if re.search(br"charset\s*=\s*[\"']?\s*(?:gbk|gb2312|gb18030)", raw[:4096], re.I) else "utf-8"
        parser.feed(raw.decode(encoding, "replace"))
        if not _identity_matches(parser, product, host):
            _note(steps, f"{host} 的页面标题无法核实为此产品")
            return None
        _note(steps, f"已核对 {final} 的网页标题")
        assets = [a for link in parser.links if (a := _declared_asset(final, path, link))]
        assets.extend(((final, "/favicon.ico"), (final, "/apple-touch-icon.png"), (final, "/favicon.png")))
        for site, resource in list(dict.fromkeys(assets))[:10]:
            try:
                result = _fetch(site, site, resource, deadline, steps)
                image = _icon_pixels(result, vectors=True)
            except (ServiceError, OSError, http.client.HTTPException) as error:
                if not isinstance(error, ServiceError) or error.status >= 500:
                    interrupted.add(host)
                continue
            if image:
                _note(steps, f"已从 {result[1]} 取得图标并生成预览")
                official = host if host.removeprefix("www.") == final.removeprefix("www.") else final
                evidence = "catalog" if host in listed else "product" if host in _PRODUCT_PAGES else "title"
                return {"domain": official, "iconData": image, "assetHost": result[1], "verifiedProduct": product,
                        "siteEvidence": evidence, "steps": steps}
        _note(steps, f"{final} 未提供可预览的图标")
        return None
    def try_sites(sites):
        for host in sites:
            try:
                found = resolve(host)
                if found:
                    return found
            except (ServiceError, OSError, http.client.HTTPException, ValueError, AssertionError) as error:
                if isinstance(error, (OSError, http.client.HTTPException)) or (isinstance(error, ServiceError) and error.status >= 500):
                    interrupted.add(host)
                _note(steps, f"未能读取 {host} 的公开页面")
        return None
    found = try_sites([*listed, *domains])
    if not found and interrupted and monotonic() < deadline:
        _note(steps, "正在重试暂时未响应的网站")
        retry = [host for host in dict.fromkeys([*listed, *domains]) if host in interrupted][:2]
        visited.difference_update(retry)
        found = try_sites(retry)
    if found:
        return found
    if interrupted:
        raise ServiceError(502, "网站暂时未响应，已尝试重新连接。可以只重试图标，或先采用简介。")
    raise ServiceError(404, "这次未能同时核实产品官网和图标。可以重试，或先采用简介。")


def _vector_png(raw):
    """Pass only static geometry and local paint references to the rasterizer."""
    import resvg_py
    if len(raw) > 96 * 1024:
        return None
    markup = raw.decode("utf-8-sig")
    if "<!" in re.sub(r"<!--.*?-->", "", markup, flags=re.S) or "\x00" in markup:
        return None
    document = ElementTree.fromstring(markup)
    ns = "{http://www.w3.org/2000/svg}"
    if document.tag not in ("svg", ns+"svg"):
        return None
    tags = {"svg","g","path","rect","circle","ellipse","line","polyline","polygon","defs","clipPath",
            "linearGradient","radialGradient","stop","title","desc"}
    attributes = {"viewBox","width","height","preserveAspectRatio","d","points","transform","x","y","x1","y1","x2","y2",
                  "cx","cy","rx","ry","r","fx","fy","fill","fill-rule","opacity","fill-opacity","stroke","stroke-width",
                  "stroke-linecap","stroke-linejoin","stroke-opacity","clip-rule","clip-path","gradientUnits",
                  "gradientTransform","offset","stop-color","stop-opacity","id","color"}
    # Rebuild the tree without CSS, links, image elements, external fonts or processing instructions.
    for index, node in enumerate(document.iter()):
        tag = node.tag.removeprefix(ns)
        if index >= 512 or tag not in tags:
            return None
        node.tag = tag
        for attr, value in list(node.attrib.items()):
            if attr not in attributes or "\\" in value or ("url" in value.lower()
                    and not re.fullmatch(r"url\(#[\w.-]+\)", value)):
                del node.attrib[attr]
    document.set("xmlns", ns[1:-1])
    png = resvg_py.svg_to_bytes(svg_string=ElementTree.tostring(document, encoding="unicode"),
                                width=96, height=96, skip_system_fonts=True)
    return _render_png(png, ("PNG",))


def _icon_pixels(result, *, vectors=False):
    if result is None:
        return None
    raw, _, _, content_type = result
    if content_type and not (content_type.startswith("image/") or content_type == "application/octet-stream"):
        return None
    try:
        if vectors and content_type == "image/svg+xml":
            return _vector_png(raw)
        return _render_png(raw, FORMATS)
    except (OSError, ValueError, RuntimeError, ImportError, SyntaxError, OverflowError, IndexError, struct.error,
            Image.DecompressionBombError, ServiceError):
        return None


def find_icon(domain, *, steps=None):
    domain = normalize_domain(domain)
    deadline = monotonic() + 60
    temporary = []

    def fetch(host, path):
        try:
            return _fetch(domain, host, path, deadline, steps)
        except ServiceError as error:
            if error.status != 502:
                raise
            temporary.append((host, path, False))
            _note(steps, f"未能连接到 {host}")
            return None
        except (TimeoutError, OSError, http.client.HTTPException) as exc:
            temporary.append((host, path, isinstance(exc, TimeoutError)))
            _note(steps, f"{host} 响应超时" if isinstance(exc, TimeoutError) else f"未能连接到 {host}")
            return None

    def pixels(result):
        icon = _icon_pixels(result)
        if icon:
            _note(steps, f"已从 {result[1]} 取得图标并生成预览")
        return icon

    _note(steps, f"查询 {domain} 的标准网站图标")
    icon = pixels(fetch(domain, "/favicon.ico"))
    if icon:
        return icon
    _note(steps, "检查官网首页声明的图标")
    homepage = fetch(domain, "/")
    host, targets = domain, []
    if homepage and homepage[3] in ("text/html", "application/xhtml+xml", ""):
        html, host, page_path, _ = homepage
        parser = _IconLinks()
        try:
            parser.feed(html.decode("utf-8", errors="replace"))
        except (ValueError, AssertionError):
            _note(steps, "首页部分内容无法解析，继续检查其他图标地址")
        targets = [target for link in parser.links if (target := _site_target(domain, host, page_path, link))]
    targets = list(dict.fromkeys(targets))[:8] + [(host, "/apple-touch-icon.png"), (host, "/favicon.png")]
    for target in dict.fromkeys(targets):
        if target != (domain, "/favicon.ico") and monotonic() < deadline:
            icon = pixels(fetch(*target))
            if icon:
                return icon
    if host == domain and monotonic() < deadline:
        alias = domain[4:] if domain.startswith("www.") else "www." + domain
        if len(alias) <= 253 and "." in alias:
            _note(steps, f"检查官网的另一地址 {alias}")
            icon = pixels(fetch(alias, "/favicon.ico"))
            if icon:
                return icon
    if temporary and monotonic() < deadline:
        _note(steps, "重试之前未响应的图标地址")
        icon = pixels(fetch(*temporary[0][:2]))
        if icon:
            return icon
    if monotonic() >= deadline or any(timed_out for _, _, timed_out in temporary):
        raise ServiceError(504, "官网响应超时，可以只重试图标。")
    if temporary:
        raise ServiceError(502, "官网连接中断，可以只重试图标。")
    raise ServiceError(404, "已检查官网的常用图标地址和首页，未找到可用的图片。")
