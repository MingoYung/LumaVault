(() => {
  if (window !== window.top) return;
  const host = document.createElement("div");
  const shadow = host.attachShadow({mode: "closed"});
  const css = document.createElement("style");
  css.textContent = `
    :host { position:fixed!important; right:auto!important; bottom:auto!important; padding:0!important; margin:0!important; width:30px!important; height:28px!important; z-index:2147483646!important; direction:ltr!important; }
    button { display:grid;place-items:center;box-sizing:border-box;width:30px;height:28px;padding:0;cursor:pointer;border:1px solid #d2c5e6;border-radius:8px;background:#f6f2fc;color:#67479d;box-shadow:0 2px 6px #24103918 }
    button:hover,button:focus-visible {background:#e9e0f7;outline:2px solid #7855aa;outline-offset:1px}
    svg {width:17px;height:17px;stroke:currentColor;stroke-width:1.65;fill:none;stroke-linejoin:round}
    [role=status] {display:block;position:absolute;right:0;top:calc(100% + 5px);width:max-content;max-width:220px;padding:7px 10px;border-radius:8px;background:#332940;color:white;font:13px/1.5 "Microsoft YaHei UI",sans-serif;box-shadow:0 3px 12px #27193b26}
    [role=status]:empty {display:none}
    @media(prefers-reduced-motion:no-preference){button{transition:background-color 120ms ease}}
    @media(forced-colors:active){button{border-color:ButtonText}}
  `;
  const button = document.createElement("button");
  button.type = "button";
  button.title = "使用 Luma Vault 填写或保存";
  button.setAttribute("aria-label", button.title);
  button.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m12 3 8 4.5v9L12 21l-8-4.5v-9L12 3Zm8 4.5-8 4.6-8-4.6M12 12v9"/></svg>';
  const status = document.createElement("span");
  status.setAttribute("role", "status");
  shadow.append(css, button, status);
  let field = null, frame = 0, timer = 0;
  const resize = new ResizeObserver(() => schedule());
  function eligible(el) {
    if (!(el instanceof HTMLInputElement) || el.disabled || el.readOnly ||
        !["text", "email", "password", "tel", "url"].includes(el.type)) return false;
    const attributes = [el.autocomplete, el.type, el.name, el.id, el.placeholder, el.getAttribute("aria-label")].join(" ");
    if (/one-time-code|验证码|captcha|search|搜索/i.test(attributes)) return false;
    return el.type === "password" || /user|account|login|email|phone|password|secret|token|api.?key|access.?key|账号|帐号|账户|邮箱|密码|密钥|手机/i.test(attributes)
      || Boolean(el.form?.querySelector('input[type=password]'));
  }
  function hide() {
    resize.disconnect();
    host.remove();
    field = null;
    status.textContent = "";
  }
  function locate() {
    frame = 0;
    if (!field?.isConnected || !eligible(field)) { hide(); return; }
    const r = field.getBoundingClientRect();
    if (r.width < 54 || r.height < 18 || r.bottom < 0 || r.top > innerHeight ||
        r.right < 0 || r.left > innerWidth) { host.remove(); return; }
    if (!host.isConnected) document.documentElement.append(host);
    host.style.setProperty("left", Math.max(1,Math.min(r.right-34,innerWidth-32))+"px","important");
    host.style.setProperty("top", Math.max(1,Math.min(r.top+(r.height-28)/2,innerHeight-29))+"px","important");
  }
  function schedule() { if (field && !frame) frame = requestAnimationFrame(locate); }
  function activate(el) {
    if (field === el) return;
    if (!eligible(el)) { hide(); return; }
    resize.disconnect(); field = el; resize.observe(el); status.textContent=""; locate();
  }
  document.addEventListener("focusin", event => {
    if (event.target !== host) activate(event.composedPath()[0]);
  }, true);
  document.addEventListener("pointerdown", event => {
    if (field && event.target !== host && event.target !== field) hide();
  }, true);
  document.addEventListener("scroll", schedule, {capture:true, passive:true});
  window.addEventListener("resize", schedule);
  window.addEventListener("pagehide", hide);
  button.addEventListener("pointerdown", e => e.preventDefault());
  button.addEventListener("click", e => {
    if (!e.isTrusted || !document.hasFocus() || !field?.isConnected || !eligible(field)) return;
    field.focus({preventScroll:true});
    if (document.activeElement !== field) return;
    status.textContent="正在打开 Luma…";
    chrome.runtime.sendMessage({action:"fill"}, response => {
      const error=chrome.runtime.lastError;
      status.textContent=error || !response?.ok ? "请从桌面打开 Luma Vault，再试一次。" : "";
      clearTimeout(timer);
      timer=setTimeout(()=>{status.textContent="";},6500);
    });
  });
  activate(document.activeElement);
})();
