chrome.runtime.sendNativeMessage("com.lumavault.desktop", {action:"ping"}, result => {
  const error = chrome.runtime.lastError;
  document.getElementById("connection").textContent = !error && result?.ok
    ? "已连接本机 Luma Vault" : "尚未连接，请检查 Luma Vault 安装。";
});
