(() => {
  "use strict";
  if (navigator.userAgent.includes("LumaVaultDesktop/1")) document.documentElement.classList.add("desktop-window");
  window.uiData = {items:[], status:"loading", connected:false, pending:[], approved:[]};
  const titles = {vault:"我的保险库",stars:"星标收藏",ai:"AI 连接",input:"输入词库"};
  const intros = {vault:"保存密钥、账号密码和自定义凭据，按名称查找。",stars:"快速找到你经常使用的凭据。",ai:"把保险库接入 Codex 或其他 AI 工具，在聊天里说出凭据名称和要做的事。",input:"为日常、工作或项目保存常用词，在小狼毫里直接选用。"};
  const state = {page:"vault",kind:"all",sort:"recent",query:""};
  const $ = id => document.getElementById(id);
  const escape = value => String(value ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
  const typeIcon = kind => kind === "password" ? "user" : kind === "custom" ? "layers" : "key";
  const privateKind = window.VaultActions.privateKind;
  function service(item) {
    const badge = window.Organizer?.badge?.(item.brand,item.name,item.iconData);
    if (badge) return badge;
    const brand = !item.brand && ["openai","github"].includes(item.provider) ? item.provider : "";
    const logo = brand ? '<img alt="" src="/art/'+brand+'.svg">' : icon(typeIcon(item.kind),20);
    return '<span class="service '+brand+'">'+logo+'</span>';
  }
  function row(item) {
    const isKey = item.kind === "api";
    const mode = item.approval?.mode || "request";
    const access = window.VaultActions.approvalModes[mode];
    const note = [item.aiDescription, isKey && item.enabledModels?.join("、")].filter(Boolean).join(" · ")
      || (item.kind === "password" && item.account) || item.notes || (isKey ? "API 访问凭据" : item.kind === "password" ? "账户凭据" : "");
    const date = /^\d{4}-\d{2}-\d{2}/.test(item.updatedAt) ? new Intl.DateTimeFormat("sv-SE",{year:"numeric",month:"2-digit",day:"2-digit"}).format(new Date(item.updatedAt)) : "—";
    const detail = note ? '<small title="'+escape(note)+'">'+escape(note)+'</small>' : "";
    return '<div class="entry row-grid" data-id="'+escape(item.id)+'"><button class="entry-open" aria-label="查看 '+escape(item.name)+'">'+service(item)+'<span class="name-cell"><strong>'+escape(item.name)+'</strong>'+detail+'</span></button>'+
      '<span class="kind-tag '+(item.kind==="password"?"password":"")+'">'+icon(typeIcon(item.kind),13)+window.VaultActions.credentialTypes[item.kind]+'</span>'+
      '<button class="access-tag access-control '+mode+'" aria-label="设置 '+escape(item.name)+' 的使用方式，当前'+access+'" aria-haspopup="dialog">'+
      icon(mode==="smart"?"bot":mode==="full"?"link":"lock",13)+access+icon("chevron",11)+'</button>'+
      '<time class="date" datetime="'+escape(item.updatedAt)+'">'+escape(date)+'</time><div class="row-tools"><button class="star-btn '+(item.favorite?"on":"")+'" aria-pressed="'+Boolean(item.favorite)+'" aria-label="'+(item.favorite?"取消收藏 ":"收藏 ")+escape(item.name)+'">'+icon("star",16)+'</button>'+icon("chevron",13)+'</div></div>';
  }
  function emptyPanel(title, description, action, caption, glyph) {
    return '<div class="empty"><span class="emptyicon">'+icon(glyph,23)+'</span><h3>'+title+'</h3><p>'+description+'</p>'+(action?'<button class="primary" data-empty="'+action+'">'+caption+'</button>':'')+'</div>';
  }
  function render() {
    const {items,status} = window.uiData;
    const locked = ["loading","locked","offline"].includes(status);
    const subset = items.filter(item=>state.page !== "stars" || item.favorite);
    const query = state.query.trim().toLocaleLowerCase();
    const visible = subset.filter(item => (state.kind === "all" || item.kind === state.kind || (state.kind === "other" && privateKind(item.kind)))
      && item.name.toLocaleLowerCase().includes(query));
    visible.sort((a,b)=>state.sort === "recent" ? b.updatedAt.localeCompare(a.updatedAt) : a.name.localeCompare(b.name,"zh-CN"));
    for (const el of document.querySelectorAll("[data-page]")) {
      const active = el.dataset.page === state.page;
      el.setAttribute("aria-label",titles[el.dataset.page]);
      el.classList.toggle("active",active);
      if(active) el.setAttribute("aria-current","page"); else el.removeAttribute("aria-current");
    }
    for (const el of document.querySelectorAll("[data-kind]")) {
      const chosen = el.dataset.kind === state.kind;
      el.classList.toggle("chosen",chosen); el.setAttribute("aria-pressed",chosen);
    }
    $("page-heading").textContent = $("crumb-page").textContent = titles[state.page];
    document.title = titles[state.page]+" · Luma Vault";
    $("page-intro").textContent = intros[state.page];
    $("total-metric").textContent = locked?"—":items.length;
    $("key-metric").textContent = locked?"—":items.filter(x=>x.kind==="api").length;
    $("grant-metric").textContent = locked?"—":items.filter(x=>x.kind==="password").length;
    $("other-metric").textContent = locked?"—":items.filter(x=>privateKind(x.kind)).length;
    $("mode-label").textContent = {new:"尚未创建",locked:"已锁定",unlocked:"已解锁",offline:"连接中断",loading:"正在连接"}[status];
    $("favorite-count").textContent = locked?"":items.filter(x=>x.favorite).length;
    $("list-count").textContent = locked?"—":visible.length;
    $("list-title").textContent = {vault:"凭据列表",stars:"收藏的凭据",ai:"可供 AI 使用的凭据",input:"输入词库"}[state.page];
    $("sort-caption").textContent = state.sort === "recent" ? "最近更新" : "名称排序";
    $("sort").setAttribute("aria-label","当前"+$("sort-caption").textContent+"，点击切换排序");
    $("owner-control").innerHTML=icon(status==="unlocked"?"lock":"shield",18);
    $("owner-control").title = $("owner-control").ariaLabel = {unlocked:"锁定保险库",locked:"解锁保险库",new:"创建我的保险库",offline:"重新连接",loading:"正在连接"}[status];
    $("add").disabled = $("owner-control").disabled = $("security-settings").disabled = status === "loading";
    $("overview").hidden = state.page !== "vault";
    const aiPage = state.page === "ai";
    const wordsPage = state.page === "input";
    const wordsReady = wordsPage && status === "unlocked";
    const connectionAction = {new:"创建保险库", locked:"解锁保险库", offline:"重新连接", loading:"正在连接",
      unlocked:window.uiData.connected ? "连接设置" : "开启 AI 连接"};
    $("add").querySelector("span").textContent = wordsPage ? (wordsReady ? "添加词条" : connectionAction[status]) : aiPage ? connectionAction[status] : "添加凭据";
    $("add").querySelector("i").innerHTML = icon(aiPage ? "link" : "plus");
    $("ai-connection").hidden = !aiPage;
    $("organizer-settings").hidden = !aiPage || status !== "unlocked";
    $("other-clients").hidden = !aiPage || status !== "unlocked" || !window.uiData.connected;
    $("background-control").hidden = $("other-clients").hidden || !window.uiData.backgroundAvailable || window.uiData.rememberEnabled;
    $("background-toggle").setAttribute("aria-checked",String(Boolean(window.uiData.backgroundEnabled)));
    renderConnection();
    const pending = window.uiData.pending;
    $("request-alert").hidden = aiPage || wordsPage || !pending.length;
    $("alert-text").textContent = pending.length ? pending.length+" 项 AI 使用申请等待你确认" : "";
    $("catalog").hidden = aiPage || wordsReady;
    $("input-words").hidden = !wordsReady;
    $("vault-privacy").hidden = wordsPage;
    window.InputWordsView.setVisible(wordsReady);
    $("operations").hidden = !aiPage || status !== "unlocked";
    document.querySelector(".search").hidden = aiPage || wordsPage;
    if (aiPage && status === "unlocked") renderOperations();
    else $("operations").replaceChildren();
    document.querySelector(".filter-line").hidden = locked || subset.length === 0;
    document.querySelector(".table-head").hidden = visible.length === 0;
    let output;
    if (status==="loading") output=emptyPanel("正在连接本机保险库","","","","vault");
    else if (status==="locked") output=emptyPanel("保险库已锁定",(window.uiData.backgroundActive?"已允许的 AI 操作仍可在后台运行。":"")+"输入"+(window.uiData.authMode==="password"?"主密码":"数字 PIN")+"后即可查看你的凭据。","owner","解锁保险库","lock");
    else if (status==="offline") output=emptyPanel("本机服务未连接","请启动 Luma Vault，然后重新连接。","owner","重新连接","laptop");
    else if (visible.length) output=visible.map(row).join("");
    else if (state.kind!=="all" || query) output=emptyPanel("没有匹配的凭据","试试其他关键词，或清除筛选条件。","clear","清除筛选","search");
    else if (state.page==="stars") output=emptyPanel("还没有星标收藏","点击凭据右侧的星星，把常用凭据收在这里。","home","查看全部凭据","star");
    else output=emptyPanel("保存第一条凭据","给密钥或账号密码起个好记的名字，以后在这里搜索就能找到。","new","添加凭据","vault");
    $("rows").innerHTML=output;
    syncSegment();
  }
  function examplePrompt(approved) {
    const chat = approved.find(entry => entry.route.operation === "文本对话"
      && entry.route.inputs?.includes("messages") && entry.route.outputs?.text);
    if (chat) return "用 Luma Vault 里的「"+chat.name+"」做文本对话，帮我写一句早安问候。";
    const entry = approved[0];
    if (entry) return "请查看 Luma Vault 里「"+entry.name+"」的「"+entry.route.operation+"」操作，告诉我需要提供什么信息。";
    return "请列出 Luma Vault 里我保存了哪些凭据。";
  }
  function renderConnection() {
    const {status, connected, items, approved, backgroundEnabled, backgroundActive} = window.uiData;
    const ready = status === "unlocked" && connected;
    const title = {new:"先创建保险库",locked:backgroundActive ? "后台调用中，个人保险库已锁定" : "保险库已锁定，AI 调用已暂停",offline:"本机保险库未连接",
      loading:"正在检查本机保险库",unlocked:connected ? "AI 连接已开启" : "AI 连接尚未开启"};
    const description = {new:"为保险库设置数字 PIN，保存第一条密钥或账号后，就可以连接 Codex。",
      locked:backgroundActive ? "AI 仍可使用你已允许的操作。解锁后可以查看凭据或处理新申请。" : "点击「解锁保险库」继续。解锁后可以在这里查看连接状态。",
      offline:"从桌面打开 Luma Vault，然后点击「重新连接」。",loading:"",
      unlocked:connected ? (window.uiData.rememberEnabled ? "已记住解锁。即使退出程序或重新登录 Windows，AI 也能在需要时唤起保险库。手动锁定后会暂停调用。" : backgroundEnabled ? "收起到托盘后，AI 仍可调用。开启「记住解锁」后，退出程序或重新登录 Windows 也能按需使用。" : "窗口解锁时，AI 可执行已允许的操作。在安全设置开启「记住解锁」，退出程序后也能按需调用。")
        : "想让 Codex 使用已保存的凭据时，点击「开启 AI 连接」。你可以随时停用连接。"};
    $("connection-status").textContent = title[status];
    $("connection-description").textContent = description[status];
    const hasCallable = items.some(item => !privateKind(item.kind));
    const showExample = ready && hasCallable;
    $("connection-example").hidden = !showExample;
    $("example-prompt").textContent = showExample ? examplePrompt(approved) : "";
    $("connection-new").hidden = !ready || hasCallable;
  }
  function renderOperations() {
    const {pending,approved}=window.uiData;
    const list=(entries,type) => entries.map((entry,index)=>{
      let host="";
      try {host=new URL(entry.route.url).hostname;} catch {host=entry.route.url;}
      return '<button class="operation-row" data-op-type="'+type+'" data-index="'+index+'"><span class="operation-icon">'+icon(type==="pending"?"shield":"link",18)+'</span><span class="operation-name"><strong>'+escape(entry.name)+'</strong><small>'+escape(entry.route.operation)+' · '+escape(host)+'</small></span><span class="operation-action">'+(type==="pending"?"检查申请":"查看")+'</span>'+icon("chevron",14)+'</button>';
    }).join("");
    const group=(heading,entries,type,empty,explanation) => '<section class="op-group"><h2>'+heading+'</h2><div class="tablebox">'+(entries.length?list(entries,type):'<div class="op-empty"><strong>'+empty+'</strong><p>'+explanation+'</p></div>')+'</div></section>';
    $("operations").innerHTML = group("需要你确认",pending,"pending","目前没有申请","AI 请求一项新操作时，你可以在这里核对它要做什么，以及哪个网站会收到凭据。")
      +group("已允许的操作",approved,"approved","还没有允许的操作","允许后，AI 可以再次执行同一操作。你也可以在这里取消许可。");
  }
  function syncSegment() {
    const selected = document.querySelector(".segments .chosen");
    if (!selected) return;
    selected.parentElement.style.setProperty("--segment-x",selected.offsetLeft+"px");
    selected.parentElement.style.setProperty("--segment-width",selected.offsetWidth+"px");
  }
  function resetFilters() {state.query="";state.kind="all";$("search").value="";}
  function changePage(page) {state.page=page;resetFilters();render();}
  window.refreshVault = render;
  window.showSavedItem = () => changePage("vault");
  let timer;
  window.notify = message => {
    clearTimeout(timer);$("toast").textContent=message;$("toast").classList.add("visible");
    timer=setTimeout(()=>{$("toast").classList.remove("visible");$("toast").textContent="";},2900);
  };
  document.querySelectorAll("[data-i]").forEach(el=>el.innerHTML=icon(el.dataset.i));
  document.querySelectorAll("[data-page]").forEach(el=>el.addEventListener("click",()=>changePage(el.dataset.page)));
  document.querySelector(".brand").addEventListener("click",e=>{e.preventDefault();changePage("vault");});
  document.querySelectorAll("[data-kind]").forEach(el=>el.addEventListener("click",()=>{state.kind=el.dataset.kind;render();}));
  new ResizeObserver(syncSegment).observe(document.querySelector(".segments"));
  $("sort").addEventListener("click",()=>{state.sort=state.sort==="recent"?"name":"recent";render();});
  $("search").addEventListener("input",e=>{state.query=e.target.value;render();});
  $("owner-control").addEventListener("click",()=>window.uiData.status==="unlocked"?VaultActions.lock():VaultActions.openOwner());
  $("security-settings").addEventListener("click",()=>VaultActions.securitySettings());
  $("input-nav").hidden = !document.documentElement.classList.contains("desktop-window");
  $("add").addEventListener("click",()=>{
    if (state.page==="input") return window.uiData.status==="unlocked" ? window.InputWordsView.edit() : VaultActions.openOwner();
    if (state.page!=="ai") return VaultActions.newRecord();
    if (window.uiData.status!=="unlocked") return VaultActions.openOwner();
    VaultActions.openConnection();
  });
  $("connection-new").addEventListener("click",()=>VaultActions.newRecord());
  $("copy-example").addEventListener("click",async ()=>{
    if (window.uiData.status !== "unlocked" || !window.uiData.connected || $("connection-example").hidden) return;
    try { await VaultActions.copyText($("example-prompt").textContent); }
    catch { window.notify("请选中示例文字，再按 Ctrl+C 复制。"); }
  });
  $("organizer-settings").addEventListener("click",()=>window.Organizer?.settings());
  $("background-toggle").addEventListener("click",()=>VaultActions.backgroundSettings());
  $("other-clients").addEventListener("click",()=>VaultActions.clientSetup());
  $("review-requests").addEventListener("click",()=>{changePage("ai");$("operations").querySelector("button")?.focus();});
  $("operations").addEventListener("click",event=>{
    const button=event.target.closest("[data-op-type]");
    if(!button) return;
    const pending=button.dataset.opType==="pending";
    const proposal=(pending?window.uiData.pending:window.uiData.approved)[Number(button.dataset.index)];
    if(proposal) VaultActions.viewOperation(proposal,pending);
  });
  $("rows").addEventListener("click",event=>{
    const button=event.target.closest("button"); if(!button) return;
    const id=button.closest("[data-id]")?.dataset.id;
    if (id) {
      if (button.classList.contains("access-control")) VaultActions.approvalSettings(id);
      else if (button.classList.contains("star-btn")) {
        const result=VaultActions.favorite(id);
        Promise.resolve(result).then(()=>document.querySelector('[data-id="'+CSS.escape(id)+'"] .star-btn')?.focus({preventScroll:true}));
      } else VaultActions.openRecord(id);
      return;
    }
    const task=button.dataset.empty;
    if(task==="clear"){resetFilters();render();}else if(task==="owner")VaultActions.openOwner();else if(task==="new")VaultActions.newRecord();else if(task==="home")changePage("vault");
  });
  document.addEventListener("keydown",e=>{
    if(e.key==="/" && !$("search").closest("label").hidden && !e.altKey && !e.ctrlKey && !e.metaKey && !document.querySelector('dialog[open],[aria-modal="true"]') && !e.target.closest("input,textarea,select,[contenteditable=true]")){e.preventDefault();$("search").focus();}
  });
  render();
  VaultActions.init();
})();
