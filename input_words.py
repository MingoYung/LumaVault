"""Local input-method vocabulary and optional review of learned words."""
import hashlib
import json
import os
import re
import secrets
import unicodedata

from pin_auth import atomic_write
from input_prediction import policy_for, settings


CODE = re.compile(r"[a-z0-9][a-z0-9']{0,39}\Z")
CHINESE_WORD = re.compile(r"[\u3400-\u9fff]{2,10}\Z")
MODES = {"off", "review", "auto"}
MAX_WORDS = 500
MAX_EVENTS = 128 * 1024


class InputError(ValueError):
    pass


def bounded_text(value, size):
    if isinstance(value, str):
        value = value.strip()
        if 0 < len(value) <= size and not any(unicodedata.category(c).startswith("C") for c in value):
            return value
    raise InputError("请填写内容并检查长度。")


def word_key(profile, code, text):
    return hashlib.sha256(f"{profile}\t{code}\t{text.casefold()}".encode()).hexdigest()[:24]


class InputWords:
    """The Rime process receives a projection of the active vocabulary only."""
    def __init__(self, directory):
        self.directory = directory
        self.path = directory / "words.json"
        self.events = directory / "words.events"
        self.batch = directory / "words.pending"
        self.cache = directory / "words.tsv"
        self.policy = directory / "prediction.tsv"

    def load(self):
        try:
            with self.path.open("rb") as source:
                return json.load(source)
        except FileNotFoundError:
            return {"profiles": {"daily": "日常", "work": "工作"}, "active": "daily", "mode": "off",
                    "epoch": secrets.token_hex(8), "words": {}, "observed": {}, "dismissed": {},
                    "batch": ""}

    def publish(self, data):
        flags = ("1" if data["mode"] != "off" else "0")
        rows = [f"1\t{data['active']}\t{flags}\t{data['epoch']}"]
        words = (row for row in data["words"].values() if row["profile"] == data["active"])
        for row in sorted(words, key=lambda r: (not r["pinned"], r["code"], r["text"])):
            rows.append(f"{row['code']}\t{row['text']}\t{int(row['pinned'])}")
        atomic_write(self.cache, ("\n".join(rows) + "\n").encode("utf-8"))
        policy = policy_for(data)
        if policy["enabled"]:
            scopes = list(policy["apps"])
            if policy["sites"]:
                scopes.append("@web")
            lines = [policy["epoch"], *scopes, *policy["sites"]]
            atomic_write(self.policy, ("\n".join(lines) + "\n").encode("utf-8"))
        else:
            self.policy.unlink(missing_ok=True)

    def save(self, data, *, publish=True):
        self.directory.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode())
        if publish:
            self.publish(data)

    def state(self, data):
        active = data["active"]
        words = [{"id": key, **row} for key, row in data["words"].items() if row["profile"] == active]
        words.sort(key=lambda row: (not row["pinned"], row["code"], row["text"]))
        policy = policy_for(data)
        return {"profiles": data["profiles"], "active": active, "mode": data["mode"], "words": words,
                "suggestions": self.suggestions(data),
                "prediction": {**{k: policy[k] for k in ("enabled", "apps", "sites")},
                               "organize": policy.get("organize", False)}}

    def suggestions(self, data, *, auto=False):
        result = []
        for key, row in data["observed"].items():
            if (row["profile"] != data["active"] or key in data["words"] or key in data["dismissed"] or
                    row["count"] < 3 or (auto and row["count"] < row.get("reviewedAt", 0) + 3)):
                continue
            result.append({"id": key, **row})
        result.sort(key=lambda row: (not row.get("suggested", False), -row["count"], row["text"]))
        return result[:24]

    def command(self, data, body, private):
        action = body.get("action")
        if action == "view":
            return self.state(data)
        active = data["active"]
        if action in ("save", "remove", "accept", "dismiss", "clear-samples") and body.get("profile") != active:
            raise InputError("当前词库已切换，请重新查看。")
        if action == "profile":
            key = body.get("profile")
            if not isinstance(key, str) or key not in data["profiles"]:
                raise InputError("请选择存在的词库。")
            data["active"] = key
        elif action == "new-profile":
            name = bounded_text(body.get("name"), 20)
            if len(data["profiles"]) >= 12 or name in data["profiles"].values():
                raise InputError("请使用不同的词库名称，最多可建 12 个。")
            data["active"] = secrets.token_hex(5)
            data["profiles"][data["active"]] = name
        elif action == "mode":
            mode = body.get("mode")
            if not isinstance(mode, str) or mode not in MODES:
                raise InputError("请选择有效的学习方式。")
            data["mode"] = mode
            data["epoch"] = secrets.token_hex(8)
        elif action == "prediction":
            try:
                data["prediction"] = settings(body, secrets.token_hex(8))
            except ValueError as error:
                raise InputError(str(error)) from None
        elif action == "save":
            text = bounded_text(body.get("text"), 72)
            code = bounded_text(body.get("code"), 40).lower()
            pinned, previous = body.get("pinned"), body.get("id", "")
            if not CODE.fullmatch(code) or type(pinned) is not bool or not isinstance(previous, str):
                raise InputError("输入码请使用拼音、英文字母或数字。")
            if private(text) or private(code):
                raise InputError("检测到保险库中的隐私信息，请只添加输入词条。")
            key = word_key(active, code, text)
            old = data["words"].get(previous)
            if previous and (not old or old["profile"] != active):
                raise InputError("词条已变化，请重新打开编辑。")
            if len(data["words"]) >= MAX_WORDS and not previous and key not in data["words"]:
                raise InputError("词条已达到 500 条，请清理后再添加。")
            if old and key != previous:
                data["words"].pop(previous)
                self.dismiss(data, previous)
            data["words"][key] = {"profile": active, "text": text, "code": code,
                                  "pinned": pinned, "origin": "manual"}
            data["dismissed"].pop(key, None)
        elif action in ("remove", "accept", "dismiss"):
            key = body.get("id")
            if not isinstance(key, str):
                raise InputError("请选择一条词条。")
            bucket = data["words"] if action == "remove" else data["observed"]
            row = bucket.get(key)
            if not row or row["profile"] != active:
                raise InputError("词条已变化，请重新选择。")
            if action == "accept":
                if private(row["text"]) or private(row["code"]):
                    raise InputError("检测到保险库中的隐私信息，请只添加输入词条。")
                if not self.accept(data, key):
                    raise InputError("词条已达到 500 条，请清理后再添加。")
            else:
                bucket.pop(key)
                self.dismiss(data, key)
        elif action == "clear-samples":
            data["observed"] = {key: row for key, row in data["observed"].items() if row["profile"] != active}
            data["epoch"] = secrets.token_hex(8)
        else:
            raise InputError("未找到这个词库操作。")
        self.save(data)
        return self.state(data)

    @staticmethod
    def dismiss(data, key):
        data["dismissed"][key] = True
        if len(data["dismissed"]) > 600:
            data["dismissed"].pop(next(iter(data["dismissed"])))

    @staticmethod
    def accept(data, key):
        row = data["observed"][key]
        if len(data["words"]) >= MAX_WORDS and key not in data["words"]:
            return False
        data["words"][key] = {name: row[name] for name in ("profile", "text", "code")}
        data["words"][key].update(pinned=False, origin="learned")
        return True

    def ingest(self, private):
        if not self.batch.is_file():
            try:
                os.replace(self.events, self.batch)
            except (FileNotFoundError, PermissionError):
                return
        data = self.load()
        with self.batch.open("rb") as source:
            rows = source.read(MAX_EVENTS + 1)
        digest = hashlib.sha256(rows).hexdigest()
        if data["batch"] != digest and len(rows) <= MAX_EVENTS and data["mode"] != "off":
            for encoded in rows.splitlines():
                parts = encoded.decode("utf-8", errors="replace").split("\t")
                if len(parts) != 5:
                    continue
                epoch, profile, code, text, _ = parts
                if (epoch != data["epoch"] or profile not in data["profiles"] or not CODE.fullmatch(code) or
                        not CHINESE_WORD.fullmatch(text) or private(text) or private(code)):
                    continue
                key = word_key(profile, code, text)
                if key in data["words"] or key in data["dismissed"]:
                    continue
                row = data["observed"].setdefault(key, {"profile": profile, "code": code, "text": text, "count": 0})
                row["count"] = min(999, row["count"] + 1)
            if len(data["observed"]) > 360:
                recent = sorted(data["observed"].items(), key=lambda pair: pair[1]["count"], reverse=True)
                data["observed"] = dict(recent[:360])
            data["batch"] = digest
            self.save(data, publish=False)
        self.batch.unlink(missing_ok=True)

    def finish_review(self, data, presented, accepted, *, auto):
        changed = False
        for index, suggestion in enumerate(presented):
            key = suggestion["id"]
            row = data["observed"].get(key)
            if row is None or key in data["words"] or key in data["dismissed"]:
                continue
            row["reviewedAt"] = suggestion["count"]
            row["suggested"] = index in accepted
            if auto and index in accepted:
                changed |= self.accept(data, key)
        self.save(data, publish=changed)
        return self.state(data)
