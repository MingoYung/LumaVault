(() => {
  "use strict";
  const brands = {deepseek:["DeepSeek","deepseek-brand"], qwen:["千问 · 阿里云","qwen-brand"],
    doubao:["火山引擎","volcengine-brand"], kimi:["Kimi","kimi-brand"], minimax:["MiniMax","minimax-brand"],
    openai:["OpenAI","openai"], github:["GitHub","github"], google:["Google","google-brand"], anthropic:["Anthropic","anthropic-brand"],
    netease126:["网易 126 邮箱","netease126-brand.png"]};
  const forms = new WeakMap();
  const esc = value => String(value ?? "").replace(/[&<>"']/g,ch=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[ch]));
  const api = (action,body={},signal) => window.VaultActions.organizerApi(action,body,signal);
  function validIcon(data) {
    return typeof data === "string" && data.length <= 16384 && data.length % 4 === 0 &&
      /^iVBORw0KGgo[A-Za-z0-9+/]*={0,2}$/.test(data);
  }
  function badge(key,name="",iconData="") {
    if (validIcon(iconData)) {
      return '<span class="service org-brand" aria-hidden="true"><img alt="" src="data:image/png;base64,'+iconData+'"></span>';
    }
    if (key === "monogram") {
      const label=String(name).trim();
      const first = Array.from(new Intl.Segmenter(undefined,{granularity:"grapheme"}).segment(label))[0]?.segment;
      return '<span class="service org-monogram" aria-hidden="true">'+esc((first||"·").toLocaleUpperCase())+'</span>';
    }
    const brand = Object.hasOwn(brands,key) && brands[key];
    const file = brand && (brand[1].endsWith(".png") ? brand[1] : brand[1]+".svg");
    return file ? '<span class="service org-brand"><img alt="" src="/art/'+file+'"></span>' : "";
  }
  function keyOptions(info) {
    return '<option value="">选择已保存的 DeepSeek 官方 Key</option>' + info.candidates.map(item =>
      '<option value="'+esc(item.id)+'" '+(item.id === info.selectedId ? "selected" : "")+'>'+esc(item.name)+'</option>').join("");
  }
  const officialKeyText = "我确认这把 Key 来自 DeepSeek 官网，并同意使用该账户的 API 额度。";
  function mentionsAccount(text,account) {
    if (!account || !text.includes(account)) return false;
    if (account.length>=4 || /[^\x00-\x7f]/.test(account)) return true;
    const escaped=account.replace(/[.*+?^{}$()|[\]\\]/g,"\\$&");
    return new RegExp("(^|[^A-Za-z0-9_])"+escaped+"(?![A-Za-z0-9_])").test(text);
  }
  function includesPrivate(form, value) {
    const text = value.toLowerCase();
    const account = form.elements.account?.value.trim().toLowerCase();
    if (mentionsAccount(text,account)) return true;
    const fields = new Set([form.elements.secret, ...form.querySelectorAll("[data-private-field]")]);
    fields.delete(form.elements.account);
    for (const field of fields) {
      const secret = field && !field.disabled ? field.value.trim().toLowerCase() : "";
      if (secret && text.includes(secret)) return true;
    }
    return false;
  }
  function websiteDomain(value) {
    const input = typeof value === "string" ? value.trim() : "";
    if (!input || /[\s\\@?#]/u.test(input)) return "";
    try {
      const url = new URL(/^https:\/\//i.test(input) ? input : "https://"+input);
      const host = url.hostname.replace(/\.$/,"");
      if (url.port || host.length > 253 ||
          !/^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,62}$/.test(host)) return "";
      return host;
    } catch {return "";}
  }
  function platformIconEditor(sheet, item, state, isApi, onBrandChange) {
    const form = sheet.querySelector(".vd-form"), field = sheet.querySelector(".org-icon-field");
    field.innerHTML = '<div class="org-icon-heading"><label for="org-icon-choice">平台图标</label>'+
      '<button type="button" class="org-text-action" data-icon-open aria-controls="org-icon-lookup" aria-expanded="false">'+icon("search",15)+'查找官网图标</button></div>'+
      '<div class="org-icon-choice"><span class="org-icon-preview" aria-hidden="true"></span>'+
      '<select id="org-icon-choice"><option value="">按名称匹配</option><option value="monogram">名称首字</option><option value="custom">通用图标</option>'+
      '<option value="website" hidden>官网图标</option>'+
      Object.entries(brands).map(([id,brand])=>'<option value="'+id+'">'+esc(brand[0])+'</option>').join("")+'</select></div>'+
      '<div id="org-icon-lookup" class="org-icon-lookup" hidden>'+
      '<label for="org-icon-domain">官网域名</label><div class="org-icon-search-row">'+
      '<input id="org-icon-domain" type="text" inputmode="url" maxlength="512" placeholder="例如 example.com" autocomplete="off" spellcheck="false" aria-describedby="org-icon-hint">'+
      '<button type="button" class="org-model-add" data-icon-find>查找</button></div>'+
      '<p id="org-icon-hint" class="org-hint"></p><p class="org-hint" data-icon-status role="status" hidden></p>'+
      '<div class="org-icon-result" hidden><span class="org-icon-preview" aria-hidden="true"></span>'+
      '<span class="org-icon-origin"></span><button type="button" class="org-solid-action" data-icon-use>使用此图标</button></div></div>';
    const choose = field.querySelector("select"), shown = field.querySelector(".org-icon-choice .org-icon-preview");
    const websiteOption = choose.querySelector('[value="website"]'), toggle = field.querySelector("[data-icon-open]");
    const panel = field.querySelector(".org-icon-lookup"), input = field.querySelector("input");
    const find = field.querySelector("[data-icon-find]"), use = field.querySelector("[data-icon-use]");
    const hint = field.querySelector("#org-icon-hint"), status = field.querySelector("[data-icon-status]");
    const result = field.querySelector(".org-icon-result"), resultIcon = result.querySelector(".org-icon-preview");
    const resultOrigin = result.querySelector(".org-icon-origin");
    let selected = validIcon(item?.iconData) ? {iconData:item.iconData,iconDomain:item.iconDomain || ""} : null;
    let modified = false, candidate = null, sequence = 0, suggested = "", typed = false;
    const isPrivate = domain => includesPrivate(form,domain);
    function announce(text, error = false) {
      status.textContent = text;
      status.hidden = !text;
      status.classList.toggle("org-icon-error",error);
    }
    function resetResult() {
      ++sequence;
      candidate = null; result.hidden = true; resultIcon.replaceChildren(); resultOrigin.textContent = "";
      find.disabled = false; find.textContent = "查找"; find.removeAttribute("aria-busy");
      input.removeAttribute("aria-invalid"); announce("");
    }
    function updateHint() {
      hint.textContent = !typed && suggested && input.value === suggested ?
        "整理时已使用这个域名。也可以在这里换一个官网。" : "查找时只访问这个网站的公开图标。";
    }
    function suggest(value) {
      const domain = websiteDomain(value);
      const previous = suggested;
      suggested = domain && !isPrivate(domain) ? domain : "";
      if (!panel.hidden && !typed && (!input.value || input.value === previous)) {
        if (input.value !== suggested) resetResult();
        input.value = suggested;
      }
      updateHint();
      return Boolean(suggested);
    }
    function togglePanel(open) {
      panel.hidden = !open;
      toggle.setAttribute("aria-expanded",String(open));
      if (open) {
        if (!typed) {
          const nameDomain = websiteDomain(form.elements.name.value);
          input.value = nameDomain && !isPrivate(nameDomain) ? nameDomain : suggested || selected?.iconDomain || "";
        }
        updateHint();
        input.focus();
      } else resetResult();
    }
    function refresh() {
      const brand = state.chosenBrand || state.brand;
      shown.innerHTML = badge(brand,form.elements.name.value,selected?.iconData) || icon(isApi()?"key":"user",20);
      websiteOption.hidden = !selected;
      choose.value = selected ? "website" : state.chosenBrand || "";
      choose.title = selected?.iconDomain || "";
      choose.options[0].textContent = !state.chosenBrand && Object.hasOwn(brands,brand) ? "自动匹配 · "+brands[brand][0] : "按名称匹配";
    }
    function chooseBrand(brand) {
      if (selected) { selected = null; modified = true; }
      state.chosenBrand = state.brand = brand;
      if (!brand) state.rematch?.();
      onBrandChange();
    }
    async function lookup() {
      if (find.disabled) return;
      const domain = websiteDomain(input.value);
      if (!domain || isPrivate(domain)) {
        input.setAttribute("aria-invalid","true");
        announce("请输入官网域名，例如 example.com。",true);
        input.focus();
        return;
      }
      resetResult();
      const serial = sequence;
      find.disabled = true; find.textContent = "查找中…"; find.setAttribute("aria-busy","true");
      announce("正在查找网站图标…");
      try {
        const response = await api("find_icon",{domain});
        if (!sheet.isConnected || serial !== sequence) return;
        const origin = websiteDomain(response.domain);
        if (origin !== domain || !validIcon(response.iconData)) throw new Error("这个网站没有返回可用的图标。");
        candidate = {iconData:response.iconData,iconDomain:origin};
        resultIcon.innerHTML = badge("","",candidate.iconData);
        resultOrigin.textContent = origin;
        result.hidden = false;
        announce("找到图标。");
      } catch(error) {
        if (sheet.isConnected && serial === sequence) announce(error.message || "未找到图标，可检查官网域名后重试。",true);
      } finally {
        if (serial === sequence) {find.disabled = false; find.textContent = "查找"; find.removeAttribute("aria-busy");}
      }
    }
    toggle.addEventListener("click",()=>togglePanel(panel.hidden));
    find.addEventListener("click",lookup);
    input.addEventListener("input",()=>{typed = true; resetResult(); updateHint();});
    input.addEventListener("keydown",event => {
      if (event.key === "Enter" && !event.isComposing && event.keyCode !== 229) {event.preventDefault(); void lookup();}
    });
    choose.addEventListener("change",()=>{if (choose.value !== "website") chooseBrand(choose.value);});
    function adopt(website) {
      const host = websiteDomain(website.domain);
      if (!host || isPrivate(host) || !validIcon(website.iconData)) return;
      selected = {iconData:website.iconData,iconDomain:host};
      modified = true;
      refresh(); togglePanel(false);
    }
    use.addEventListener("click",()=>{
      if (!candidate) return;
      adopt({domain:candidate.iconDomain,iconData:candidate.iconData}); toggle.focus();
    });
    state.readIcon = () => modified ? (selected || {iconData:"",iconDomain:""}) : {};
    function clearSuggestion() {
      suggested = "";
      if (!typed) input.value = "";
      resetResult();
      updateHint();
    }
    form.elements.name.addEventListener("input",clearSuggestion);
    form.elements.aiDescription.addEventListener("input",clearSuggestion);
    form.querySelector(".vd-types").addEventListener("change",clearSuggestion);
    return {refresh,chooseBrand,suggest,adopt,hasImage:()=>Boolean(selected),
      sameImage:website=>selected?.iconData===website.iconData && selected?.iconDomain===website.domain};
  }
  function profileEditor(sheet, item, state, kind) {
    const form = sheet.querySelector(".vd-form");
    const isApi = () => kind() === "api";
    const assist = sheet.querySelector(".org-assist");
    const modelField = sheet.querySelector(".org-models");
    const modelNames = [...(item?.enabledModels || [])];
    let info, draft, sequence = 0, active = null, clock = 0;
    assist.innerHTML = '<div class="org-assist-bar"><button type="button" class="org-assist-go" data-draft-go>'+icon("bot",18)+'让 AI 帮我整理</button>'+
      '<button type="button" class="org-text-action" data-draft-settings aria-expanded="false">设置整理模型</button></div>'+
      '<p class="org-hint" data-model-status></p><div class="org-inline-settings" data-inline-settings hidden></div>';
    const review = document.createElement("section");
    review.className="org-review"; review.hidden=true;
    review.innerHTML='<header class="org-review-header"><button class="org-review-back" type="button" data-review-back aria-label="返回编辑">'+icon("chevron",18)+'返回编辑</button>'+
      '<span data-review-service></span></header><div class="org-review-scroll"><h2 tabindex="-1" id="org-review-title">正在整理</h2>'+
      '<div class="org-progress" data-draft-progress hidden><span class="org-signal" aria-hidden="true"></span>'+
      '<div class="org-progress-copy" role="status" aria-live="polite" aria-atomic="true"><strong data-progress-label></strong><span data-progress-detail></span></div>'+
      '<span class="org-elapsed" data-progress-time aria-hidden="true"></span>'+
      '<button type="button" class="org-text-action" data-stop-wait>停止等待</button></div>'+
      '<div class="org-draft" data-draft-preview hidden></div></div>'+
      '<footer class="vd-footer org-review-footer" hidden>'+
      '<button type="button" class="vd-btn vd-secondary" data-edit-draft>采用后继续编辑</button>'+
      '<button type="button" class="vd-btn vd-primary" data-use-draft>采用所选内容</button></footer>';
    form.after(review);
    const title=review.querySelector("h2"), reviewFooter=review.querySelector("footer");
    const status=document.createElement("p");
    status.className="org-hint"; status.hidden=true; status.setAttribute("role","status"); assist.append(status);
    function enterReview() {
      sheet.classList.add("org-reviewing"); review.hidden=false; form.hidden=true;
      sheet.setAttribute("aria-labelledby","org-review-title"); title.textContent="正在整理";
      review.querySelector("[data-review-service]").textContent=form.elements.name.value.trim();
      reviewFooter.hidden=true; preview.hidden=true; review.querySelector(".org-review-scroll").scrollTop=0;
      status.hidden=true; progress.after(status); title.focus({preventScroll:true});
    }
    function backToEditor() {
      invalidate(); review.hidden=true; form.hidden=false; assist.append(status);
      sheet.classList.remove("org-reviewing"); sheet.setAttribute("aria-labelledby","vd-title");
      go.focus({preventScroll:true});
    }
    const platformIcon = platformIconEditor(sheet,item,state,isApi,refresh);
    modelField.innerHTML = '<label for="org-model-input">已开通的模型 <small>选填 · 连接后 AI 可见</small></label>'+
      '<div class="org-model-row"><input type="text" id="org-model-input" placeholder="输入模型名称或接入点 ID"><button class="org-model-add" type="button">添加</button></div>'+
      '<div class="org-model-tags" aria-label="已添加的模型"></div><div class="ark-catalog" hidden></div>'+
      '<p class="org-hint" data-model-error role="status" hidden></p>';
    const modelInput = modelField.querySelector("input"), modelTags = modelField.querySelector(".org-model-tags");
    const modelError = modelField.querySelector("[data-model-error]");
    const go = assist.querySelector("[data-draft-go]"), configButton = assist.querySelector("[data-draft-settings]");
    const config = assist.querySelector("[data-inline-settings]"), preview = review.querySelector("[data-draft-preview]");
    const progress = review.querySelector("[data-draft-progress]");
    function stage(label, detail) {
      progress.querySelector("[data-progress-label]").textContent = label;
      progress.querySelector("[data-progress-detail]").textContent = detail;
    }
    function message(el,text) {el.textContent=text; el.hidden=!text;}
    function normalize(value) {return value.normalize("NFKC").toLowerCase();}
    function hasModel(value) {return modelNames.some(name=>normalize(name)===normalize(value));}
    function mergeModels(values) {
      const next = [...modelNames];
      const seen = new Set(next.map(normalize));
      for (const raw of values) {
        const name = raw.trim();
        if (!name || seen.has(normalize(name))) continue;
        if (Array.from(name).length>120) throw new Error("每个模型名称最多 120 个字符。");
        if (next.length>=256) throw new Error("一把密钥最多记录 256 个模型。");
        seen.add(normalize(name)); next.push(name);
      }
      modelNames.splice(0,modelNames.length,...next);
    }
    const ark = window.ArkCatalog.mount(modelField.querySelector(".ark-catalog"), {
      credential() {
        if (!isApi()) return null;
        const secret = form.elements.secret.value;
        return {...(item?.kind === "api" ? {id:item.id} : {}), ...(secret ? {secret} : {})};
      },
      selected:hasModel,
      setSelected(id, enabled) {
        if (enabled) mergeModels([id]);
        else {
          const index = modelNames.findIndex(name => normalize(name) === normalize(id));
          if (index >= 0) modelNames.splice(index,1);
        }
        message(modelError,""); tags();
      },
      request:body => api("ark_models",body)
    });
    form.elements.secret?.addEventListener("input", ark.resetKey);
    function updateCatalog() {
      ark.update(isApi() && (state.brand === "doubao" ||
        /火山方舟|火山引擎|seedream|seedance|volcengine/i.test(form.elements.name.value)));
    }
    function tags() {
      modelTags.innerHTML = modelNames.map((name,i)=>'<span class="org-model-tag"><span>'+esc(name)+'</span><button type="button" data-remove-model="'+i+'" aria-label="移除模型 '+esc(name)+'">'+icon("x",13)+'</button></span>').join("");
      modelTags.hidden = !modelNames.length;
      updateCatalog();
    }
    function flushInput() {
      mergeModels(modelInput.value.split(/[,，、；;\n]/u));
      modelInput.value=""; message(modelError,""); tags();
    }
    state.readModels = () => {flushInput(); return [...modelNames];};
    modelField.querySelector(".org-model-add").addEventListener("click",()=>{
      try {flushInput();} catch (error) {message(modelError,error.message);}
      modelInput.focus();
    });
    modelInput.addEventListener("keydown",event=>{
      if (event.key === "Enter" && !event.isComposing && event.keyCode !== 229) {
        event.preventDefault(); modelField.querySelector(".org-model-add").click();
      }
    });
    modelField.addEventListener("click",event=>{
      const removal = event.target.closest("[data-remove-model]");
      if (!removal) return;
      modelNames.splice(Number(removal.dataset.removeModel),1);
      message(modelError,""); tags(); modelInput.focus({preventScroll:true});
    });
    function refresh() {
      modelField.hidden = !isApi();
      platformIcon.refresh();
      updateCatalog();
    }
    function setInfo(value) {
      if (info && info.selectedId !== value.selectedId) invalidate();
      info = value;
      state.selectedId = info.selectedId || "";
      assist.querySelector("[data-model-status]").textContent = state.selectedId ?
        "DeepSeek 根据名称、简介和类型整理。查找官网时只使用公开产品名。" :
        "在本机识别名称和官网。连接 DeepSeek 后也可以生成简介。";
    }
    async function getInfo() {
      if (!info) setInfo(await api("organizer_info"));
      return info;
    }
    function closeConfig() {
      config.hidden=true; config.replaceChildren(); configButton.setAttribute("aria-expanded","false");
    }
    async function configure() {
      const choices = await getInfo();
      if (!sheet.isConnected) return;
      const hasKeys = choices.candidates.length > 0;
      config.innerHTML = (hasKeys ?
        '<label class="org-choice">用哪把 Key 连接 DeepSeek？<select data-inline-key>'+keyOptions(choices)+'</select></label>'+
        '<label class="org-confirm"><input type="checkbox" data-inline-official><span>'+officialKeyText+'</span></label>' :
        '<p class="org-hint">先保存一把 DeepSeek 官方 API 密钥，就能在这里连接。当前也可以使用本机建议。</p>')+
        '<div class="org-inline-actions">'+(hasKeys?'<button type="button" class="org-solid-action" data-connect-key>保存模型设置</button>':'')+
        '<button type="button" class="org-text-action" data-local-draft>先看本机建议</button>'+
        '<button type="button" class="org-text-action" data-close-config>收起</button></div>';
      config.hidden=false; configButton.setAttribute("aria-expanded","true");
      const key = config.querySelector("[data-inline-key]"), consent = config.querySelector("[data-inline-official]");
      if (key) {
        const sync = () => {consent.checked=Boolean(key.value && key.value===choices.selectedId);};
        sync(); key.addEventListener("change",sync);
      }
    }
    function startBusy(busy) {
      go.disabled=busy;
      for (const retry of preview.querySelectorAll("[data-refresh-draft],[data-retry-icon]")) retry.disabled = busy;
      go.setAttribute("aria-busy",String(busy));
      review.setAttribute("aria-busy",String(busy));
      go.lastChild.textContent=busy?"正在整理…":"让 AI 帮我整理";
      progress.hidden = !busy;
      clearInterval(clock);
      if (busy) {
        const started = performance.now(), time = progress.querySelector("[data-progress-time]");
        time.textContent = "0 秒";
        clock = setInterval(() => {
          if (!sheet.isConnected) {clearInterval(clock); return;}
          time.textContent = Math.floor((performance.now()-started)/1000)+" 秒";
        },1000);
      }
    }
    function closeDraft() {
      draft=null; preview.replaceChildren(); preview.hidden=true;
    }
    function invalidate() {
      ++sequence; active?.controller.abort(); active=null;
      closeDraft(); startBusy(false); message(status,"");
    }
    function showDraft(result) {
      draft=result;
      const website = result.iconPreview;
      platformIcon.suggest(website?.domain);
      const hasWebsite = website && validIcon(website.iconData) && websiteDomain(website.domain) === website.domain
        && !includesPrivate(form,website.domain);
      const siteLabel = ["catalog","product"].includes(website?.siteEvidence) ? "官网" : website?.siteEvidence==="title" ? "候选官网" : "网站";
      const brandLabel = result.brand==="monogram" ? "名称首字" : brands[result.brand]?.[0];
      const modelOptions=isApi() ? (result.modelSuggestions || []).filter(name=>!hasModel(name)) : [];
      const brandChoice = hasWebsite ? (
        '<label class="org-confirm"><input type="checkbox" data-use-website aria-label="采用 '+esc(website.domain)+' 的网站图标" checked'+
        '><span class="org-suggested-brand">'+badge("","",website.iconData)+
        '<span><strong>'+esc(result.productName || form.elements.name.value)+'</strong><small class="org-draft-domain">'+siteLabel+' · '+esc(website.domain)+'</small></span></span></label>') : brandLabel && result.brand!=="monogram" ?
        '<label class="org-confirm"><input type="checkbox" data-use-brand '+(platformIcon.hasImage()?"":"checked")+'><span class="org-suggested-brand">'+badge(result.brand,form.elements.name.value)+'图标 · '+esc(brandLabel)+'</span></label>' : '';
      const descriptionChoice = result.description ?
        '<label class="org-confirm"><input type="checkbox" data-use-description checked><span><strong>简介</strong><span class="org-draft-copy">'+esc(result.description)+'</span></span></label>' : '';
      const models = modelOptions.length ? '<fieldset class="org-draft-models"><legend>从你填写的资料中找到的模型 · 已开通才勾选</legend>'+modelOptions.map(name=>
        '<label class="org-confirm"><input type="checkbox" data-use-model="'+esc(name)+'"><span>'+esc(name)+'</span></label>').join("")+'</fieldset>' : '';
      const canApply=Boolean(brandChoice || descriptionChoice || models);
      const ark = sheet.querySelector("[data-ark-open]");
      const directory = isApi() && ark && !ark.closest(".ark-catalog").hidden ?
        '<button type="button" class="org-text-action" data-browse-ark>浏览火山方舟模型目录</button>' : '';
      const trail = [result.joined ? "已等到上一次整理请求的完整回复" : result.reused ? "已载入此前保存的整理建议" :
        result.source==="deepseek" ? "已收到 DeepSeek 的完整回复" : "已完成本机名称匹配"];
      if (hasWebsite && website.cached) trail.push("已载入本机保存的官网图标");
      if (result.iconSteps) trail.push(...result.iconSteps);
      else if (hasWebsite) trail.push("已取得 "+website.domain+" 的图标");
      else if (Object.hasOwn(brands,result.brand)) trail.push("已匹配内置图标");
      else if (!result.iconDomain) trail.push("暂未确认官网域名，保留名称首字");
      const trace = '<details class="org-trace"><summary>查看整理过程</summary><ol>'+
        trail.map(line=>'<li>'+esc(line)+'</li>').join("")+'</ol></details>';
      const failure = result.iconError ? '<div class="org-lookup-feedback"><p>'+esc(result.iconError)+'</p>'+
        '<button type="button" class="org-text-action" data-retry-icon>只重试图标</button></div>' :
        (!hasWebsite && result.brand==="monogram" ? '<p class="org-hint">暂未核实这个产品的官网图标，仍可采用简介。</p>' : '');
      title.textContent="确认整理结果";
      preview.innerHTML = '<p class="org-review-origin">'+(result.source==="deepseek"?"DeepSeek 的建议":"本机建议")+'</p>'+
        (result.question?'<p class="org-hint">'+esc(result.question)+'</p>':'')+brandChoice+descriptionChoice+models+
        directory+failure+trace+
        (canApply?'':'<p class="org-hint">现有资料已经包含这些建议。你也可以在表单里手动修改。</p>')+
        '<div class="org-inline-actions">'+
        (result.source==="deepseek"?'<button type="button" class="org-text-action" data-refresh-draft title="再次请求 DeepSeek，使用所选密钥的额度">'+
          (!result.iconDomain && !Object.hasOwn(brands,result.brand) ? '重新识别平台':'重新生成简介')+'</button>':'')+
        '</div>';
      reviewFooter.hidden=false;
      const complete=form.checkValidity();
      const primary=reviewFooter.querySelector("[data-use-draft]");
      primary.dataset.save=String(complete); primary.textContent=complete?"采用并保存":"采用并返回编辑";
      reviewFooter.querySelector("[data-edit-draft]").hidden=!complete;
      updateApplyButtons();
      preview.hidden=false;
      title.focus({preventScroll:true});
    }
    async function generate(cloud, refresh = false, existing = null) {
      const name = form.elements.name.value.trim(), description = form.elements.aiDescription.value.trim();
      if (!name) {message(status,"先填一个凭据名称，再生成建议。");form.elements.name.focus();return;}
      if ([name,description].some(text=>includesPrivate(form,text))) {
        message(status,"名称或简介中包含凭据信息。请移除后再整理。");return;
      }
      if (active) return;
      const serial=++sequence, controller=new AbortController();
      active={controller,partial:existing};
      const current=()=>sheet.isConnected && serial===sequence;
      const checkKey = input => JSON.stringify(Object.entries(input.dataset));
      const previousChoices = new Map(existing ? [...preview.querySelectorAll('input[type="checkbox"]')].map(input=>
        [checkKey(input),input.checked]) : []);
      closeConfig(); message(status,""); enterReview(); startBusy(true);
      try {
        let result=existing;
        if (!result) {
          stage("正在读取整理设置","检查所选模型和本机建议");
          if (cloud == null) cloud = Boolean((await getInfo()).selectedId);
          if (!current()) return;
          stage(cloud ? "正在整理平台资料" : "正在本机识别名称",cloud ? "DeepSeek · 等待完整建议" : "匹配平台名称和图标");
          result=await api("organizer_draft",{name,description,kind:kind(),cloud,refresh,previewIcon:true},controller.signal);
          if (!current()) return;
          active.partial=result;
        }
        const domain = websiteDomain(result.iconDomain);
        const product = result.productName || "";
        const alternatives=(result.alternateDomains || []).map(websiteDomain).filter(d=>d && !includesPrivate(form,d));
        if ((domain || product) && !includesPrivate(form,domain) && !includesPrivate(form,product)) {
          const history = existing ? [...(result.iconSteps || []).slice(-12),"已选择只重试官网图标"] : [];
          stage("正在获取官网图标",product ? "核对"+product+"的官网和图标来源" : domain+" · 平台资料已就绪");
          try {
            const website = await api("find_icon",{domain,reuse:true,details:true,...(product ? {product,alternatives,directory:result.searchDirectory===true} : {})},controller.signal);
            if (!current()) return;
            if (!(product ? website.verifiedProduct===product : website.domain===domain) || !validIcon(website.iconData)) throw new Error("官网返回的图片无法生成预览。");
            Object.assign(result,{iconPreview:website,iconError:"",iconSteps:[...history,...(website.steps || [])]});
          } catch(error) {
            if (!current()) return;
            result.iconError = error.message || "这次未取到官网图标。";
            result.iconSteps = [...history,...(error.steps || ["已尝试获取 "+domain+" 的图标"])];
          }
        }
        if (current()) {
          showDraft(result);
          for (const input of preview.querySelectorAll('input[type="checkbox"]')) {
            if (previousChoices.has(checkKey(input))) input.checked=previousChoices.get(checkKey(input));
          }
          updateApplyButtons();
        }
      } catch(error) {
        if (sheet.isConnected && serial===sequence) {title.textContent="整理未完成"; message(status,error.message || "暂时无法生成建议，请返回后重试。");}
      } finally {if(serial===sequence) {active=null; startBusy(false);}}
    }
    async function reviewAction(event) {
      const button=event.target.closest("button");
      if (!button || button.disabled) return;
      try {
        if (button.matches("[data-review-back],[data-discard-draft]")) {
          backToEditor();
        } else if (button===go) {
          if (draft) preview.querySelector("input,button")?.focus();
          else await generate(null);
        } else if (button.matches("[data-stop-wait]")) {
          const partial=active?.partial;
          invalidate();
          if (partial) {
            partial.iconError="已停止等待图标。可以先采用已完成的建议。";
            showDraft(partial);
          } else {backToEditor(); message(status,"已停止等待。再次整理可接着读取已有结果。");}
        } else if (button.matches("[data-retry-icon]") && draft) {
          await generate(false,false,draft);
        } else if (button.matches("[data-refresh-draft]")) {
          await generate(true, true);
        } else if (button.matches("[data-browse-ark]")) {
          backToEditor();
          const toggle = sheet.querySelector("[data-ark-open]");
          if (toggle?.getAttribute("aria-expanded") === "false") toggle.click();
          toggle?.focus();
          toggle?.scrollIntoView({block:"nearest"});
        } else if (button===configButton) {
          if (config.hidden) await configure(); else closeConfig();
        } else if (button.matches("[data-close-config]")) {
          closeConfig(); configButton.focus({preventScroll:true});
        } else if (button.matches("[data-connect-key]")) {
          const key=config.querySelector("[data-inline-key]").value;
          if (!key || !config.querySelector("[data-inline-official]").checked) throw new Error("请选一把 DeepSeek 官方 Key，并确认来源。");
          button.disabled=true;
          await api("organizer_select",{id:key});
          if (!sheet.isConnected) return;
          setInfo({...info,selectedId:key}); closeConfig(); message(status,"已连接 DeepSeek。点击「让 AI 帮我整理」可生成建议。"); go.focus();
        } else if (button.matches("[data-local-draft]")) {
          await generate(false);
        } else if (button.matches("[data-use-draft],[data-edit-draft]") && draft) {
          const checked=[...preview.querySelectorAll("[data-use-model]:checked")].map(input=>input.dataset.useModel);
          mergeModels(checked);
          const applied = [];
          if (preview.querySelector("[data-use-description]:checked")) {
            form.elements.aiDescription.value=draft.description;
            applied.push(form.elements.aiDescription);
          }
          if (preview.querySelector("[data-use-website]:checked,[data-use-brand]:checked")) applied.push(form.querySelector(".org-icon-choice select"));
          if (checked.length) applied.push(modelTags);
          if (preview.querySelector("[data-use-website]:checked")) platformIcon.adopt(draft.iconPreview);
          else if (preview.querySelector("[data-use-brand]:checked")) platformIcon.chooseBrand(draft.brand);
          backToEditor(); refresh(); tags(); message(status,"所选内容已填入表单，保存后生效。");
          if(button.dataset.save==="true") {form.requestSubmit();return;}
          if (matchMedia("(prefers-reduced-motion: no-preference)").matches) {
            for (const field of applied) field.animate([{backgroundColor:"#e8dff8"},{backgroundColor:getComputedStyle(field).backgroundColor}],
              {duration:480,easing:"ease-out"});
          }
        }
      } catch(error) {
        if (sheet.isConnected) {button.disabled=false; message(status,error.message || "设置未完成，请重试。");}
      }
    }
    assist.addEventListener("click",reviewAction);
    review.addEventListener("click",reviewAction);
    function updateApplyButtons() {
      for(const button of reviewFooter.querySelectorAll("button")) button.disabled=!preview.querySelector("input:checked");
    }
    preview.addEventListener("change",updateApplyButtons);
    sheet.addEventListener("close",invalidate,{once:true});
    form.addEventListener("input",event=>{
      if (event.target.matches("[data-private-field],[name=account],[name=secret]") && (active || draft)) invalidate();
    });
    tags(); refresh();
    return {refresh,setInfo,invalidate};
  }
  function mount(sheet, item) {
    const form = sheet.querySelector(".vd-form");
    if (!form) return;
    const state = {brand:item?.brand || "", chosenBrand:item?.brand || "", selectedId:""};
    forms.set(sheet, state);
    const name = form.elements.name, brief = form.elements.aiDescription;
    const kind = () => form.querySelector('[name=kind]:checked').value;
    const profile = profileEditor(sheet,item,state,kind);
    let matchRequest, matchLabel;
    function identify() {
      const label = name.value.trim(), description = brief.value.trim();
      if (state.chosenBrand || !label) return Promise.resolve(state.chosenBrand || "custom");
      const fingerprint = JSON.stringify([label,description]);
      if (fingerprint !== matchLabel || !matchRequest) {
        matchLabel = fingerprint;
        matchRequest = api("organize",{name:label,description,cloud:false}).then(result=>result.brand || "custom").catch(()=>"custom");
      }
      return matchRequest;
    }
    state.rematch = async () => {
      const label = name.value, description = brief.value;
      const brand = await identify();
      if (sheet.isConnected && !state.chosenBrand && name.value === label && brief.value === description) {
        state.brand = brand;
        profile.refresh();
      }
    };
    state.savedBrand = identify;
    function invalidate() {
      state.brand = state.chosenBrand;
      profile.invalidate();
      profile.refresh();
    }
    for (const field of [name, brief]) {
      field.addEventListener("input",invalidate);
      field.addEventListener("blur",state.rematch);
    }
    form.querySelector(".vd-types").addEventListener("change",()=>{invalidate(); void state.rematch();});
    api("organizer_info").then(info => {
      if (sheet.isConnected) profile.setInfo(info);
    }).catch(() => {});
  }
  async function fields(sheet) {
    const state = forms.get(sheet);
    if (!state) return {};
    const isApi = sheet.querySelector('[name=kind]:checked').value === "api";
    const description = sheet.querySelector('[name=aiDescription]').value.trim();
    return {brand:await state.savedBrand(), aiDescription:description,
      ...(isApi ? {enabledModels:state.readModels()} : {}), ...state.readIcon()};
  }
  async function settings() {
    const actions = window.VaultActions;
    if (window.uiData.status !== "unlocked") return actions.openOwner(settings);
    const title = "平台识别设置";
    const intro = "为添加和编辑凭据时的「让 AI 帮我整理」选择模型。";
    const loading = actions.organizerModal(title,intro,'<p class="vd-info" role="status">正在读取设置…</p>');
    try {
      const info = await api("organizer_info");
      if (!loading.isConnected) return;
      const dialog = actions.organizerModal(title,intro,'<form class="vd-form">' +
        '<label>识别方式<select name="classifyMode"><option value="local">在本机识别（默认）</option><option value="cloud" '+(info.selectedId ? "selected" : "")+'>用 DeepSeek 辅助识别</option></select></label>' +
        '<p class="org-method-help" data-org-local>在这台电脑上匹配常见平台，免费使用。</p>' +
        '<div class="org-cloud-options" data-org-cloud hidden><p class="org-method-help">整理会将名称、简介和凭据类型发给 api.deepseek.com，并尝试获取建议网站的公开图标。生成建议会使用所选账户的 API 额度。</p>' +
        (info.candidates.length ?
          '<label class="org-choice">用于整理的 DeepSeek 官方 Key<select name="classifier">'+keyOptions(info)+'</select></label>' +
            '<label class="org-confirm"><input type="checkbox" name="official"><span>'+officialKeyText+'</span></label>' :
          '<p class="vd-info">先到「我的保险库」添加一把 DeepSeek 官方 API 密钥，再回来选择。</p>') +
        '</div><footer class="vd-footer"><button type="button" data-act="close" class="vd-btn vd-secondary">取消</button><button type="submit" class="vd-btn vd-primary">保存设置</button></footer></form>',{},async sheet => {
          const form = sheet.querySelector("form");
          let id = "";
          if (form.elements.classifyMode.value === "cloud") {
            id = form.elements.classifier?.value || "";
            if (!id || !form.elements.official.checked) throw new Error("请先选择 DeepSeek 官方 Key，并确认来源。");
          }
          await api("organizer_select",{id}); actions.closeOrganizer(); window.notify("平台识别设置已保存");
        });
      const form = dialog.querySelector("form"), mode = form.elements.classifyMode, key = form.elements.classifier;
      function updateMode() {
        const cloud = mode.value === "cloud";
        form.querySelector("[data-org-cloud]").hidden = !cloud;
        form.querySelector("[data-org-local]").hidden = cloud;
        form.querySelector('[type=submit]').disabled = cloud && !key;
        if (key) {
          key.required = cloud; form.elements.official.required = cloud;
          form.elements.official.checked = Boolean(info.selectedId && key.value === info.selectedId);
        }
      }
      mode.addEventListener("change",updateMode); key?.addEventListener("change",updateMode);
      updateMode();
    } catch (e) {
      if (loading.isConnected) loading.querySelector(".vd-info").textContent = e.message || "设置读取失败，请重新打开。";
    }
  }
  window.Organizer={badge,mount,fields,settings};
})();
