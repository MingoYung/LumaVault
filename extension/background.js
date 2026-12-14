const host = "com.lumavault.desktop";
chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id || !sender.tab || sender.frameId !== 0 ||
      !["fill", "save"].includes(message?.action)) return false;
  let page;
  try { page = new URL(sender.url); } catch { return false; }
  if (page.protocol !== "https:" &&
      !(page.protocol === "http:" && ["localhost", "127.0.0.1"].includes(page.hostname))) return false;
  // The native host only opens the owner's picker. It cannot return credentials.
  chrome.runtime.sendNativeMessage(host, {action: message.action, site: page.host}, reply => {
    const error = chrome.runtime.lastError;
    respond({ok: !error && reply?.ok === true});
  });
  return true;
});
