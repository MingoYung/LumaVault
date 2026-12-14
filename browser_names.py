"""Browser processes must be matched by website origin in the desktop broker."""
import os
from pathlib import PureWindowsPath
import re


KNOWN_BROWSERS = frozenset(("chrome msedge firefox brave ego chromium vivaldi opera quark 360se 360chrome "
                            "360chromex qqbrowser iexplore arc browser yandexbrowser zen floorp librewolf "
                            "waterfox pale-moon palemoon basilisk whale maxthon sogouexplorer theworld "
                            "iron centbrowser sidekick thorium supermium avastbrowser avgbrowser duckduckgo").split())


def command_browser(command):
    if not isinstance(command, str):
        return ""
    match = re.match(r'^(?:"([^"]+\.exe)"|([^"]+?\.exe)(?=\s|$))', command.strip(), re.I)
    if not match:
        return ""
    name = PureWindowsPath(match.group(1) or match.group(2)).stem.lower()
    return name if re.fullmatch(r"[a-z0-9][a-z0-9_. -]{0,95}", name) else ""


def browser_names():
    names = set(KNOWN_BROWSERS)
    if os.name == "nt":
        import winreg
        for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
            for view in (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY):
                try:
                    with winreg.OpenKey(hive, r"Software\Clients\StartMenuInternet", 0,
                                        winreg.KEY_READ | view) as clients:
                        for index in range(winreg.QueryInfoKey(clients)[0]):
                            try:
                                child = winreg.EnumKey(clients, index)
                                with winreg.OpenKey(clients, child + r"\shell\open\command", 0,
                                                    winreg.KEY_READ | view) as cmd:
                                    name = command_browser(winreg.QueryValueEx(cmd, None)[0])
                                if name:
                                    names.add(name)
                            except OSError:
                                continue
                except OSError:
                    continue
    return frozenset(names)


BROWSERS = browser_names()
