# Build with PyInstaller 6.x (Windows x64). Compile DesktopHost.cs first,
# then point LUMA_NATIVE_DIR to the directory containing its runtime files.
import os
from pathlib import Path

source = Path(SPECPATH).resolve()
desktop = source / "desktop"
native = Path(os.environ.get("LUMA_NATIVE_DIR", desktop / "build")).resolve()
resources = [
    "LumaVault.Window.exe",
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.WinForms.dll",
    "WebView2Loader.dll",
    "WebView2-LICENSE.txt",
    "WebView2-NOTICE.txt",
]
datas = [(str(source / "static"), "static")]
datas.append((str(source / "input" / "vector"), "input/vector"))
datas.extend((str(native / file), "desktop") for file in resources)
analysis = Analysis([str(source / "server.py")], pathex=[str(source)], datas=datas)
exe = EXE(
    PYZ(analysis.pure),
    analysis.scripts,
    analysis.binaries,
    analysis.datas,
    name="LumaVault",
    icon=str(desktop / "LumaVault.ico"),
    console=False,
    upx=False,
)
