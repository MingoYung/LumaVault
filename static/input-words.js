(() => {
  "use strict";
  const $ = id => document.getElementById(id);
  const api = window.VaultActions.organizerApi;
  let visible = false, busy = false, state = null, editing = "", viewVersion = 0;
  const editor = $("words-form");
  const profileEditor = $("words-profile-form");
  const predictionForm = $("prediction-form");
  const predictionMessage = $("prediction-status");
  const showStatus = (message, error = false) => {
    $("words-status").textContent = message;
    $("words-status").classList.toggle("words-error", error);
  };

  function edit(row) {
    if (busy || !state) return;
    editing = row?.id || "";
    profileEditor.hidden = true;
    editor.hidden = false;
    $("words-text").value = row?.text || "";
    $("words-code").value = row?.code || "";
    $("words-pin").checked = row?.pinned || false;
    $("words-text").focus();
    showStatus("");
  }

  function leaveEditor() {
    editing = "";
    editor.reset();
    editor.hidden = true;
  }

  function button(label, description, click) {
    const control = document.createElement("button");
    control.type = "button";
    control.className = "words-row-button";
    control.textContent = label;
    control.setAttribute("aria-label", description);
    control.addEventListener("click", click);
    return control;
  }

  function rows(words, pending) {
    if (!words.length) {
      const empty = document.createElement("p");
      empty.className = "words-empty";
      empty.textContent = pending ? "词条被多次选中后会显示在这里。" : "添加一个常用词，下次输入它的编码就能直接选用。";
      return [empty];
    }
    return words.map(word => {
      const row = document.createElement("div");
      row.className = "words-row";
      const title = document.createElement("strong");
      title.textContent = word.text;
      const description = document.createElement("small");
      description.textContent = pending ? (word.suggested ? "AI 推荐 · " : "") + "已选 " + word.count + " 次"
        : [word.pinned && "优先", word.origin === "learned" && "学到的词"].filter(Boolean).join(" · ");
      const name = document.createElement("div");
      name.append(title);
      if (description.textContent) name.append(description);
      const code = document.createElement("kbd");
      code.textContent = word.code;
      const actions = document.createElement("div");
      actions.className = "words-actions";
      if (pending) {
        actions.append(button("收录", "收录 " + word.text, () => request("accept", {id: word.id}, "词条已收录。")),
          button("忽略", "忽略 " + word.text, () => request("dismiss", {id: word.id}, "已忽略这个词。")));
      } else {
        actions.append(button("编辑", "编辑 " + word.text, () => edit(word)),
          button("删除", "删除 " + word.text, () => request("remove", {id: word.id}, "词条已删除。")));
      }
      row.append(name, code, actions);
      return row;
    });
  }

  function paint(predictionChanged) {
    const profile = $("words-profile");
    profile.replaceChildren(...Object.entries(state.profiles).map(([id, name]) => new Option(name, id)));
    profile.value = state.active;
    $("words-mode").value = state.mode;
    $("words-count").textContent = String(state.words.length);
    $("words-entries").replaceChildren(...rows(state.words, false));
    $("words-suggestions").replaceChildren(...rows(state.suggestions, true));
    $("words-learning").hidden = state.mode === "off" && !state.suggestions.length;
    $("words-review").hidden = !state.suggestions.length;
    if (predictionChanged && state.prediction) {
      const {enabled, apps, sites, organize} = state.prediction;
      $("prediction-enabled").checked = enabled;
      $("prediction-apps").value = apps.map(app => app + ".exe").join(", ");
      $("prediction-sites").value = sites.join(", ");
      $("prediction-organize").checked = organize;
    }
    if (state.memory) {
      const {samples, organized, modelReady} = state.memory;
      $("prediction-memory").textContent = samples
        ? `已学习 ${samples} 条语境${organized ? ` · 已整理 ${organized} 个词` : ""}`
        : "选词后会逐渐积累联想。";
      $("prediction-clear").hidden = !samples;
      $("prediction-model").textContent = modelReady ? "管理 DeepSeek" : "设置 DeepSeek";
    }
  }

  function enableControls(enabled) {
    for (const control of $("input-words").querySelectorAll("input,button,select")) control.disabled = !enabled;
  }

  async function request(action, values = {}, message = "") {
    if (!visible || busy) return false;
    busy = true;
    const version = viewVersion;
    enableControls(false);
    const predictionAction = action === "prediction" || action === "prediction_clear";
    if (!predictionAction) showStatus(action === "review" ? "DeepSeek 正在筛选待收录的词…" : action === "view" && !state ? "正在加载词库…" : "");
    try {
      const data = action === "review"
        ? await api("input_review", {profile: state.active})
        : await api("input_words", {action, profile: state?.active, ...values});
      if (version !== viewVersion) return false;
      state = data;
      paint(action === "prediction" || action === "view");
      if (!predictionAction) showStatus(message);
      return true;
    } catch (error) {
      if (version === viewVersion) {
        if (state) paint(false);
        if (predictionAction) {
          predictionMessage.textContent = error.message;
          predictionMessage.classList.add("words-error");
        } else {
          showStatus(error.message, true);
        }
      }
      return false;
    } finally {
      busy = false;
      enableControls(true);
      if (visible && version !== viewVersion) void request("view");
    }
  }

  $("words-profile").addEventListener("change", async event => {
    if (await request("profile", {profile: event.target.value}, "已切换当前词库。")) leaveEditor();
  });
  $("words-mode").addEventListener("change", event => {
    void request("mode", {mode: event.target.value}, "学习方式已保存。");
  });
  $("words-new-profile").addEventListener("click", () => {
    leaveEditor();
    profileEditor.hidden = false;
    $("words-profile-name").focus();
  });
  $("words-profile-cancel").addEventListener("click", () => {
    profileEditor.hidden = true;
    $("words-new-profile").focus();
  });
  profileEditor.addEventListener("submit", async event => {
    event.preventDefault();
    if (!await request("new-profile", {name: $("words-profile-name").value}, "已创建并切换词库。")) return;
    profileEditor.reset();
    profileEditor.hidden = true;
    $("words-profile").focus();
  });
  editor.addEventListener("submit", async event => {
    event.preventDefault();
    const values = {id: editing, text: $("words-text").value, code: $("words-code").value,
      pinned: $("words-pin").checked};
    if (await request("save", values, "词条已保存，可以在小狼毫使用。")) {
      leaveEditor();
      $("add").focus();
    }
  });
  $("words-cancel").addEventListener("click", () => { leaveEditor(); $("add").focus(); });
  $("words-refresh").addEventListener("click", () => request("view", {}, "已更新词库。"));
  $("words-review").addEventListener("click", () => request("review", {}, "筛选完成。可逐条查看和收录。"));
  $("prediction-model").addEventListener("click", () => window.Organizer?.settings());
  $("prediction-clear").addEventListener("click", () => {
    window.VaultActions.organizerModal("清除联想学习记录", "重新选词后，本地联想会再开始积累。",
      '<div class="vd-footer"><button type="button" class="vd-btn vd-secondary" data-act="close" data-focus>取消</button><button type="button" class="primary" data-act="clear-memory">清除学习记录</button></div>',
      {"clear-memory": async () => {
        if (!await request("prediction_clear")) throw new Error(predictionMessage.textContent);
        window.VaultActions.closeOrganizer();
        predictionMessage.classList.remove("words-error");
        predictionMessage.textContent = "学习记录已清除。";
        $("prediction-save").focus();
      }});
  });
  predictionForm.addEventListener("submit", async event => {
    event.preventDefault();
    const split = value => value.split(/[,，\s]+/).filter(Boolean);
    const enabled = $("prediction-enabled").checked;
    predictionMessage.classList.remove("words-error");
    const organize = $("prediction-organize").checked;
    if (!await request("prediction", {enabled, organize, apps: split($("prediction-apps").value), sites: split($("prediction-sites").value)})) return;
    predictionMessage.textContent = !enabled ? "联想已关闭" : organize && !state.memory?.modelReady
      ? "本地联想已开启。设置 DeepSeek 后会开始后台整理。" : "联想已开启";
  });

  window.InputWordsView = {
    edit: () => edit(),
    setVisible(show) {
      if (visible === show) return;
      visible = show;
      viewVersion += 1;
      if (visible) {
        void request("view");
      } else {
        state = null;
        leaveEditor();
        profileEditor.reset();
        profileEditor.hidden = true;
        $("words-entries").replaceChildren();
        $("words-suggestions").replaceChildren();
        predictionForm.reset();
        predictionMessage.textContent = "";
        $("prediction-memory").textContent = "选词后会逐渐积累联想。";
        $("prediction-clear").hidden = true;
        predictionMessage.classList.remove("words-error");
      }
    },
  };
})();
