"""Add the Luma schema to a Weasel user directory using an official Wanxiang archive."""
import argparse
from pathlib import Path, PurePosixPath
import json
import os
import re
import shutil
import stat
import tempfile
from zipfile import ZipFile


SOURCE = Path(__file__).resolve().parent


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists() and path.read_bytes() == data:
        return
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as output:
        temp = Path(output.name)
        output.write(data)
    try:
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def render_schema(folder, input_dir):
    schema = (SOURCE / "luma_wanxiang.schema.yaml").read_text(encoding="utf-8")
    schema = schema.replace("__LUMA_INPUT_DIR__", json.dumps(input_dir.resolve().as_posix(), ensure_ascii=False))
    if "__LUMA_SELECTOR_INDEX__" in schema:
        base = (folder / "wanxiang.schema.yaml").read_text(encoding="utf-8-sig")
        block = re.search(r"(?m)^  processors:[^\n]*\n((?:    -[^\n]*\n)+)", base)
        processors = [line.split("#")[0].strip()[2:].strip().strip("'\x22")
                      for line in block.group(1).splitlines()] if block else []
        if "selector" in processors:
            schema = schema.replace("__LUMA_SELECTOR_INDEX__", str(processors.index("selector")))
        else:
            # A different upstream processor list may handle selection itself.
            # Keep that engine functional and skip decorating its row changes.
            schema = "\n".join(line for line in schema.split("\n") if "__LUMA_SELECTOR_INDEX__" not in line)
    return schema


def install(folder, input_dir, archive, grammar=None):
    folder = folder.resolve()
    with ZipFile(archive) as release:
        if "wanxiang.schema.yaml" not in release.namelist():
            raise ValueError("需要万象拼音标准版发行压缩包。")
        chosen = []
        for item in release.infolist():
            name = PurePosixPath(item.filename)
            if (item.is_dir() or name.parts[0] in ("custom", "preview") or
                    name.suffix not in (".yaml", ".lua", ".txt", ".bin", ".ocd2", ".json")):
                continue
            if (name.is_absolute() or ".." in name.parts or "\\" in item.filename or
                    ":" in item.filename or stat.S_ISLNK(item.external_attr >> 16)):
                raise ValueError("词库压缩包包含异常路径。")
            destination = folder.joinpath(*name.parts)
            if not destination.resolve().is_relative_to(folder) or destination.is_symlink():
                raise ValueError("词库目标路径超出用户目录。")
            chosen.append((item, destination))
        # Standard Weasel creates a blank customization file on first install.
        custom = folder / "default.custom.yaml"
        default = custom.read_text(encoding="utf-8-sig") if custom.is_file() else ""
        if not default.strip():
            patch = 'patch:\n  "schema_list/@before 0": {schema: luma_wanxiang}\n'
        elif "luma_wanxiang" in default:
            patch = default
        else:
            patch, count = re.subn(r"(?m)^patch:[ \t]*$", 'patch:\n  "schema_list/@before 0": {schema: luma_wanxiang}', default, count=1)
            if count != 1:
                raise ValueError("现有小狼毫配置使用自定义格式，请把 Luma 添加到方案列表后再继续。")
        for item, destination in chosen:
            if destination.exists() and destination.name in ("custom_phrase.txt", "custom_phrase.dict.yaml"):
                continue
            write(destination, release.read(item))
    if grammar:
        model = folder / "wanxiang-lts-zh-hans.gram"
        if not model.resolve().is_relative_to(folder) or model.is_symlink():
            raise ValueError("语法模型路径超出小狼毫用户目录。")
        if not model.is_file() or model.stat().st_size != grammar.stat().st_size:
            with tempfile.NamedTemporaryFile(dir=folder, delete=False) as output, grammar.open("rb") as source:
                temp = Path(output.name)
                shutil.copyfileobj(source, output, 1024 * 1024)
            try:
                temp.replace(model)
            finally:
                temp.unlink(missing_ok=True)
    schema = render_schema(folder, input_dir)
    for name in ("luma-zh.ico", "luma-en.ico"):
        destination = folder / "icons" / name
        if not destination.resolve().is_relative_to(folder) or destination.is_symlink():
            raise ValueError("状态图标路径超出小狼毫用户目录。")
        write(destination, (SOURCE / "icons" / name).read_bytes())
    write(folder / "luma_wanxiang.schema.yaml", schema.encode())
    write(folder / "lua" / "luma_input.lua", (SOURCE / "luma_input.lua").read_bytes())
    write(folder / "lua" / "luma_prediction.lua", (SOURCE / "luma_prediction.lua").read_bytes())
    write(custom, patch.encode())
    print("已写入「万象拼音 · Luma」方案。")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--profile", type=Path, default=Path(os.environ["APPDATA"]) / "Rime")
    parser.add_argument("--input-dir", type=Path, default=Path(os.environ["LOCALAPPDATA"]) / "LumaVault" / "input")
    parser.add_argument("--wanxiang", type=Path, required=True)
    parser.add_argument("--grammar", type=Path)
    args = parser.parse_args()
    install(args.profile, args.input_dir, args.wanxiang, args.grammar)
