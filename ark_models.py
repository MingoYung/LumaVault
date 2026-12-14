"""Read the model versions visible to a domestic Volcano Ark inference key."""
import http.client
import json
import re

from ai_services import ServiceError, check


HOST = "ark.cn-beijing.volces.com"
PATH = "/api/v3/models"
MAX_BYTES = 16 * 1024 * 1024
DOMAINS = {"LLM", "VLM", "ImageGeneration", "VideoGeneration", "3DGeneration", "Audio", "Embedding"}


def visible_models(secret):
    check(isinstance(secret, str) and re.fullmatch(r"[!-~]{1,8192}", secret),
          "请填写火山方舟官方 API Key，检查密钥中是否有空格或换行。")
    # HTTPSConnection never follows redirects. Only this host receives the key.
    connection = http.client.HTTPSConnection(HOST, timeout=30)
    try:
        connection.request("GET", PATH, headers={"Authorization": "Bearer " + secret,
                                                 "Accept": "application/json", "User-Agent": "LumaVault/1"})
        response = connection.getresponse()
        if response.status in (401, 403):
            raise ServiceError(502, "方舟未接受这把密钥。请确认它由火山方舟签发，且允许查询模型。")
        if response.status == 429:
            raise ServiceError(429, "方舟的查询过于频繁，请稍后再试。")
        check(response.status == 200, "方舟未能返回模型列表，请稍后重试。", 502)
        raw = response.read(MAX_BYTES + 1)
        check(len(raw) <= MAX_BYTES, "方舟返回的列表过大，本次未导入。", 502)
        check(not response.length, "方舟的模型列表下载中断，请重新查询。", 502)
        payload = json.loads(raw)
        check(isinstance(payload, dict) and isinstance(payload.get("data"), list)
              and not payload.get("has_more"), "方舟返回的模型列表不完整，请重新查询。", 502)
        models = {}
        for entry in payload["data"]:
            model_id = entry.get("id") if isinstance(entry, dict) else None
            check(isinstance(model_id, str) and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.:/-]*", model_id)
                  and secret not in model_id, "方舟返回了无效的模型 ID，本次未导入。", 502)
            model = models.setdefault(model_id, {"id": model_id})
            domain = entry.get("domain")
            if isinstance(domain, str) and domain in DOMAINS and secret not in domain:
                model["domain"] = domain
        return [models[model_id] for model_id in sorted(models)]
    except TimeoutError:
        raise ServiceError(504, "等待方舟的完整模型列表超时，请重新查询。") from None
    except (OSError, http.client.HTTPException, ValueError, RecursionError):
        raise ServiceError(502, "未能读取方舟的完整模型列表，请检查网络后重试。") from None
    finally:
        connection.close()
