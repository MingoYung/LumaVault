(() => {
  "use strict";
  const domainNames = {
    LLM: "文本生成", VLM: "视觉理解", ImageGeneration: "图片生成", VideoGeneration: "视频生成",
    "3DGeneration": "3D 生成", Audio: "音频", Embedding: "向量化"
  };
  let snapshotPromise;
  function readSnapshot() {
    if (!snapshotPromise) {
      snapshotPromise = fetch("/ark-catalog.json", {credentials:"omit"}).then(response => {
        if (!response.ok) throw new Error();
        return response.json();
      }).catch(() => {
        snapshotPromise = null;
        throw new Error("读取内置目录失败，请收起后重试。");
      });
    }
    return snapshotPromise;
  }

  function mount(host, {credential, selected, setSelected, request}) {
    host.innerHTML = '<button type="button" class="ark-toggle" data-ark-open aria-expanded="false" aria-controls="ark-browser">'+
      '查看火山方舟模型<span aria-hidden="true">⌄</span></button>'+
      '<section id="ark-browser" aria-label="火山方舟模型目录" hidden>'+
      '<div class="ark-modes" role="group" aria-label="名单来源">'+
        '<button type="button" data-ark-mode="public" aria-pressed="true">公开目录</button>'+
        '<button type="button" data-ark-mode="key" aria-pressed="false">这把 Key 可见</button></div>'+
      '<p class="org-hint" data-ark-source></p>'+
      '<button type="button" class="org-assist-go" data-ark-fetch hidden>用这把方舟官方 Key 查询</button>'+
      '<p class="ark-error" role="alert" data-ark-error hidden></p>'+
      '<input type="search" data-ark-search aria-label="搜索型号或用途" placeholder="搜索型号或用途，如 Seedance、图片">'+
      '<p class="ark-count" data-ark-count role="status"></p>'+
      '<div class="ark-list" data-ark-list role="group" aria-label="可选模型"></div></section>';
    const find = selector => host.querySelector(selector);
    const toggle = find("[data-ark-open]"), panel = find("#ark-browser");
    const tabs = [...host.querySelectorAll("[data-ark-mode]")];
    const fetchButton = find("[data-ark-fetch]"), search = find("[data-ark-search]");
    const source = find("[data-ark-source]"), error = find("[data-ark-error]");
    const count = find("[data-ark-count]"), list = find("[data-ark-list]");
    let mode = "public", snapshot = null, account = null, generation = 0, busy = false;
    let accountError = "", publicError = "";

    function labels(model) {
      return model.groups || [domainNames[model.domain] || ""].filter(Boolean);
    }
    function options() {
      const inventory = mode === "key" ? account : snapshot;
      const models = inventory?.models || [];
      const needle = search.value.trim().toLowerCase();
      const filtered = models.filter(model => [model.id, ...labels(model), ...(model.aliases || [])]
        .some(value => value.toLowerCase().includes(needle)));
      search.hidden = !inventory || !models.length;
      list.hidden = !filtered.length || !inventory;
      count.hidden = !inventory;
      if (inventory) {
        count.textContent = !models.length ? "方舟返回了 0 个可见型号。" :
          needle ? "找到 "+filtered.length+" 项，共 "+models.length+" 个型号" : "共 "+models.length+" 个型号 · 勾选你已开通的型号";
        if (models.length && !filtered.length) count.textContent += "。可换个关键词，或手动输入接入点 ID。";
      }
      const fragment = document.createDocumentFragment();
      for (const model of filtered) {
        const label = document.createElement("label"), input = document.createElement("input");
        const idText = document.createElement("span");
        input.type = "checkbox"; input.value = model.id; input.checked = selected(model.id);
        idText.textContent = model.id;
        const groups = labels(model);
        if (groups.length) {
          const group = document.createElement("small");
          group.textContent = groups[0];
          idText.append(group);
        }
        label.append(input, idText);
        fragment.append(label);
      }
      list.replaceChildren(fragment);
      list.scrollTop = 0;
    }
    function paint() {
      for (const tab of tabs) tab.setAttribute("aria-pressed", String(tab.dataset.arkMode === mode));
      const keyMode = mode === "key";
      source.textContent = keyMode ?
        (account ? "上次查询 "+account.time+"。方舟返回账号可见的型号，开通情况以控制台为准。" :
          "查询会把这把 Key 发送到 ark.cn-beijing.volces.com。请使用火山方舟官方发放的 Key。") :
        (snapshot ? "来自火山方舟官方文档，收录于 "+snapshot.asOf+"。查看公开目录无需密钥。" :
          (publicError ? "火山方舟公开目录" : "正在读取公开目录…"));
      fetchButton.hidden = !keyMode;
      fetchButton.disabled = busy;
      fetchButton.textContent = busy ? "正在查询方舟…" : account ? "重新查询" : "用这把方舟官方 Key 查询";
      error.textContent = keyMode ? accountError : publicError;
      error.hidden = !error.textContent;
      options();
    }
    async function showPublic() {
      if (snapshot) return;
      publicError = "";
      try { snapshot = await readSnapshot(); }
      catch (failure) { publicError = failure.message; }
      if (host.isConnected && !panel.hidden && mode === "public") paint();
    }
    function open(value) {
      panel.hidden = !value;
      toggle.setAttribute("aria-expanded", String(value));
      if (value) {
        paint();
        if (mode === "public") void showPublic();
      }
    }
    toggle.addEventListener("click", () => open(panel.hidden));
    for (const tab of tabs) tab.addEventListener("click", () => {
      if (tab.dataset.arkMode === mode) return;
      mode = tab.dataset.arkMode;
      search.value = "";
      paint();
      if (mode === "public") void showPublic();
    });
    fetchButton.addEventListener("click", async () => {
      if (busy || host.hidden || mode !== "key") return;
      const args = credential();
      if (!args || (!args.id && !args.secret)) {
        accountError = "先在「API 密钥」里填写方舟官方 Key，或切到「公开目录」。"; paint(); return;
      }
      const ticket = ++generation;
      busy = true; accountError = ""; paint();
      try {
        const result = await request({...args, official:true});
        if (ticket !== generation || !host.isConnected) return;
        const time = new Date().toLocaleTimeString("zh-CN", {hour:"2-digit", minute:"2-digit"});
        account = {models:result.models, time};
      } catch (failure) {
        if (ticket !== generation || !host.isConnected) return;
        accountError = (account ? "刷新失败，仍显示上次查询结果。" : "") + (failure.message || "查询失败，请重试。");
      } finally {
        if (ticket === generation && host.isConnected) { busy = false; paint(); }
      }
    });
    search.addEventListener("input", options);
    search.addEventListener("keydown", event => { if (event.key === "Enter") event.preventDefault(); });
    list.addEventListener("change", event => {
      const input = event.target;
      if (input.type !== "checkbox") return;
      try { setSelected(input.value, input.checked); }
      catch (failure) {
        input.checked = selected(input.value);
        error.textContent = failure.message; error.hidden = false;
      }
    });
    function resetKey() {
      generation++;
      account = null; accountError = ""; busy = false;
      if (!panel.hidden && mode === "key") paint();
    }
    return {
      resetKey,
      update(available) {
        if (!available && !host.hidden) {
          open(false); resetKey(); search.value = ""; mode = "public";
        }
        host.hidden = !available;
        if (available && !panel.hidden) {
          for (const input of list.querySelectorAll("input")) input.checked = selected(input.value);
        }
      }
    };
  }
  window.ArkCatalog = {mount};
})();
