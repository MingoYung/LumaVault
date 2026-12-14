(() => {
  'use strict';
  const state = () => window.uiData;
  const toast = message => window.notify?.(message);
  const redraw = () => window.refreshVault?.();
  const getItem = id => state().items.find(item => item.id === id);
  const isNew = () => state().status === 'new';

  const escaped = value => String(value ?? '').replace(/[&<>"']/g, char => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
  })[char]);

  const button = (action, label, style = 'secondary') =>
    `<button type="button" data-act="${action}" class="vd-btn vd-${style}">${label}</button>`;
  const footer = (...controls) => `<footer class="vd-footer">${controls.join('')}</footer>`;
  const submit = label => `<button type="submit" class="vd-btn vd-primary">${label}</button>`;
  let dialog, originalFocus, hideTimer, epoch = 0;
  const pendingStars = new Set();
  const approvalModes = Object.freeze({request:'请求批准', smart:'智能批准', full:'完全使用权'});
  const entryParameters = new URLSearchParams(location.hash.slice(1));
  let bootstrap = entryParameters.get('bootstrap') || '';
  let launch = entryParameters.get('launch') || '';
  if (launch) {
    entryParameters.delete('launch');
    const rest = entryParameters.toString();
    history.replaceState(null, '', location.pathname + location.search + (rest ? '#' + rest : ''));
  }
  function clientNonce() {
    const storageKey = 'luma-client';
    try {
      const saved = sessionStorage.getItem(storageKey);
      if (saved && /^[0-9a-f]{64}$/.test(saved)) return saved;
    } catch { /* This browsing mode disables session storage. */ }
    const bytes = crypto.getRandomValues(new Uint8Array(32));
    const nonce = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
    try { sessionStorage.setItem(storageKey, nonce); }
    catch { /* Keep the nonce in this page's memory until navigation. */ }
    return nonce;
  }
  const client = clientNonce();

  function setState(status, items = []) {
    if (status !== state().status) epoch++;
    state().status = status;
    state().items = items;
    if (status !== 'unlocked') {
      state().connected = false;
      state().backgroundEnabled = false;
      if (status !== 'locked') state().backgroundActive = false;
      state().pending = [];
      state().approved = [];
    }
    redraw();
  }
  function replaceItem(item) {
    const index = state().items.findIndex(old => old.id === item.id);
    if (index === -1) state().items.push(item);
    else state().items[index] = item;
    redraw();
  }
  function dispose() {
    clearTimeout(hideTimer);
    if (!dialog) return;
    const old = dialog;
    dialog = null;
    old.close();
    old.replaceChildren();
    old.remove();
    document.body.classList.remove('vd-showing');
    window.chrome?.webview?.postMessage('caption-normal');
  }
  function closeDialog() {
    dispose();
    if (originalFocus?.isConnected) originalFocus.focus({preventScroll: true});
    originalFocus = null;
  }
  function locked() {
    state().rememberEnabled = false;
    dispose();
    setState('locked');
  }
  async function api(action, body = {}, signal) {
    let response;
    try {
      response = await fetch('/api/' + action, {
        method: 'POST', headers: {'Content-Type': 'application/json', 'X-Luma-Client': client},
        credentials: 'same-origin', cache: 'no-store', body: JSON.stringify(body), signal
      });
    } catch (error) {
      if (signal?.aborted) throw error;
      throw new Error('连接不到本机保险库，请确认启动程序仍在运行。');
    }
    let data;
    try { data = await response.json(); }
    catch { throw new Error('保险库服务没有响应，请通过启动程序打开。'); }
    if (!response.ok) {
      if (response.status === 401) {
        if (['change_pin','remember','portable_backup','background'].includes(action)) await checkStatus();
        else if (!['init','unlock','resume'].includes(action)) locked();
      }
      const failure = new Error(data.error || '操作未完成，请重试。');
      if (Array.isArray(data.steps)) failure.steps = data.steps;
      throw failure;
    }
    return data;
  }
  function updateSecurity(info) {
    state().authMode = info.authMode === 'password' ? 'password' : 'pin';
    state().rememberAvailable = info.rememberAvailable === true;
    state().rememberEnabled = info.rememberEnabled === true;
    state().rememberPreferred = info.rememberPreferred === true;
    state().backgroundAvailable = info.backgroundAvailable === true;
    state().backgroundEnabled = info.backgroundEnabled === true;
    state().backgroundActive = info.backgroundActive === true;
  }
  async function init() {
    try {
      let info = await api('status');
      if (launch) {
        const proof = launch;
        launch = '';
        if (info.initialized && !info.unlocked && info.rememberAvailable) {
          try { await api('resume',{launch:proof}); } catch { /* Manual unlock is always available. */ }
          info = await api('status');
        }
      }
      updateSecurity(info);
      if (!info.initialized) {
        setState('new');
        return;
      }
      bootstrap = '';
      if (location.hash.includes('bootstrap=')) history.replaceState(null, '', location.pathname + location.search);
      if (!info.unlocked) { locked(); return; }
      const {items,connected} = await api('list');
      state().connected = Boolean(connected);
      setState('unlocked', items);
      window.chrome?.webview?.postMessage('quick-ready');
      void pollOperations();
    } catch {
      dispose();
      setState('offline');
    }
  }
  async function checkStatus() {
    const start = epoch;
    try {
      const info = await api('status');
      if (epoch !== start) return;
      const wasBackground = state().backgroundActive;
      updateSecurity(info);
      if (state().status === 'unlocked' && !info.unlocked) {
        locked(); toast('保险库已锁定');
      } else if (wasBackground !== state().backgroundActive) redraw();
    } catch {
      if (epoch === start && state().status === 'unlocked') {
        dispose(); setState('offline');
      }
    }
  }
  function showError(message, target = dialog) {
    if (!target || !target.isConnected) { toast(message); return; }
    const error = target.querySelector('.vd-error');
    error.textContent = message;
    error.hidden = false;
    error.scrollIntoView({block: 'nearest'});
  }
  function modal(title, subtitle, content, actions = {}, onSubmit) {
    if (!dialog) originalFocus = document.activeElement;
    dispose();
    const sheet = document.createElement('dialog');
    dialog = sheet;
    sheet.className = 'vault-dialog';
    sheet.setAttribute('aria-labelledby', 'vd-title');
    if (subtitle) sheet.setAttribute('aria-describedby', 'vd-subtitle');
    sheet.innerHTML = `<div class="vd-wrap"><header class="vd-header"><div><h2 id="vd-title">${escaped(title)}</h2>
      ${subtitle ? `<p id="vd-subtitle">${escaped(subtitle)}</p>` : ''}</div>
      <button type="button" class="vd-dismiss" data-act="close" aria-label="关闭"><svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18"/></svg></button></header>
      <div class="vd-error" role="alert" hidden></div>${content}</div>`;
    document.body.append(sheet);
    document.body.classList.add('vd-showing');
    let busy = false;
    async function run(fn) {
      if (busy || !fn) return;
      busy = true;
      sheet.setAttribute('aria-busy', 'true');
      sheet.querySelector('.vd-error').hidden = true;
      try { await fn(sheet); }
      catch (error) { showError(error.message || '操作未完成，请重试。', sheet); }
      finally { busy = false; sheet.removeAttribute('aria-busy'); }
    }
    sheet.addEventListener('click', event => {
      if (busy) return;
      if (event.target === sheet) {
        const b = sheet.getBoundingClientRect();
        if (event.clientX < b.left || event.clientX > b.right || event.clientY < b.top || event.clientY > b.bottom) closeDialog();
        return;
      }
      const control = event.target.closest('[data-act]');
      const action = control?.dataset.act;
      if (action === 'close') return closeDialog();
      if (Object.hasOwn(actions, action)) void run(target => actions[action](target, control));
    });
    sheet.addEventListener('cancel', event => {
      event.preventDefault();
      if (sheet.classList.contains('org-reviewing')) { sheet.querySelector('[data-review-back]').click(); return; }
      if (!busy) closeDialog();
    });
    sheet.addEventListener('submit', event => {
      event.preventDefault();
      void run(onSubmit);
    });
    sheet.showModal();
    window.chrome?.webview?.postMessage('caption-dim');
    const focus = sheet.querySelector('[data-focus]') || sheet.querySelector('.vd-dismiss');
    focus.focus({preventScroll: true});
    return sheet;
  }
  function secretInput(label, name, mode, fresh, autofocus=false) {
    const pin = mode === 'pin';
    const bounds = pin ? 'inputmode="numeric" pattern="[0-9]{4,6}" minlength="4" maxlength="6" title="请输入 4 至 6 位数字"' : 'maxlength="1024"';
    return `<label>${label}<input type="password" name="${name}" ${bounds} autocomplete="${fresh ? 'new-password' : 'current-password'}" placeholder="${pin ? '4–6 位数字' : '输入原主密码'}" required ${autofocus ? 'data-focus' : ''}></label>`;
  }
  const rememberText = '在此 Windows 账户保持解锁，直到你手动锁定。重新登录后，已连接的 AI 也能按需唤起保险库。';
  function rememberChoice(checked=state().rememberPreferred) {
    if (!state().rememberAvailable) return '';
    return `<label class="vd-remember"><input type="checkbox" name="remember" ${checked?'checked':''}><span><strong>记住解锁</strong><small>${rememberText}</small></span></label>`;
  }
  function checkPin(pin, confirmation) {
    if (!/^[0-9]{4,6}$/.test(pin)) throw new Error('PIN 需使用 4 至 6 位数字。');
    if (pin !== confirmation) throw new Error('两次输入的 PIN 不同，请再确认一次。');
  }
  function securitySettings() {
    if (state().status !== 'unlocked') return openOwner(securitySettings);
    const legacy = state().authMode === 'password';
    const enabled = state().rememberEnabled;
    const remember = state().rememberAvailable ? `<div class="vd-security-line">
      <div><strong id="remember-label">记住解锁</strong><p id="remember-help">${rememberText}</p></div>
      <button type="button" class="vd-switch" role="switch" aria-checked="${enabled}" aria-labelledby="remember-label" aria-describedby="remember-help" data-act="remember"><span></span></button></div>` : '';
    modal('安全设置','管理这台电脑上的保险库解锁方式。',
      `<div class="vd-security-line"><div><strong>${legacy?'主密码':'数字 PIN'}</strong><p>${legacy?'这个保险库使用旧版主密码。':'使用 4 至 6 位数字解锁保险库。'}</p></div>
        ${button('pin',legacy?'改用数字 PIN':'更换 PIN')}</div>
      ${remember}<button class="vd-backup-link" type="button" data-act="backup">可迁移备份</button>`+
      footer(button('lock','锁定保险库'),button('close','完成','primary')),
      {pin:changePin, backup:portableBackup, lock, remember:async () => {
        if (!enabled) return enableRemember();
        await api('remember',{enabled:false});
        updateSecurity(await api('status'));
        redraw(); securitySettings(); toast('已取消记住解锁');
      }});
  }
  function changePin() {
    const legacy = state().authMode === 'password';
    modal(legacy?'改用数字 PIN':'更换 PIN', 'PIN 保险库绑定当前 Windows 用户。换电脑前可在安全设置中生成可迁移备份。',
      `<form class="vd-form">
        ${secretInput(legacy?'当前主密码':'当前 PIN','current',state().authMode,false,true)}
        ${secretInput('新 PIN','newPin','pin',true)}
        ${secretInput('确认新 PIN','confirm','pin',true)}
        ${rememberChoice(state().rememberEnabled)}
        ${footer(button('back','返回'),submit('保存新 PIN'))}
      </form>`, {back:securitySettings}, async sheet => {
        const values = new FormData(sheet.querySelector('form'));
        const pin = values.get('newPin');
        checkPin(pin, values.get('confirm'));
        await api('change_pin',{currentPassword:values.get('current'),pin,remember:values.has('remember')});
        updateSecurity(await api('status'));
        redraw();securitySettings();toast('数字 PIN 已更新');
      });
  }
  function enableRemember() {
    modal('记住解锁', rememberText,
      `<form class="vd-form">${secretInput(state().authMode==='password'?'主密码':'数字 PIN','password',state().authMode,false,true)}
        ${footer(button('back','返回'),submit('开启记住解锁'))}</form>`, {back:securitySettings}, async sheet => {
        const values=new FormData(sheet.querySelector('form'));
        await api('remember',{enabled:true,password:values.get('password')});
        updateSecurity(await api('status'));
        redraw(); securitySettings();toast('已记住解锁');
      });
  }
  function portableBackup() {
    const label = state().authMode==='password'?'当前主密码':'当前 PIN';
    modal('生成可迁移备份','输入当前解锁凭证，在本机备份目录保存保险库的加密副本。',
      `<form class="vd-form">${secretInput(label,'password',state().authMode,false,true)}
      <p class="vd-info">此次备份有独立的恢复密码。请把它和备份文件分开保管。</p>
      ${footer(button('back','返回'),submit('生成备份'))}</form>`, {back:securitySettings}, async sheet=>{
        const {path,recoveryCode}=await api('portable_backup',{password:new FormData(sheet.querySelector('form')).get('password')});
        if (!sheet.isConnected || state().status!=='unlocked') return;
        const result = modal('可迁移备份已保存','请先保管好这次备份的恢复密码，关闭窗口后无法再次查看。',
          `<div class="vd-backup-result"><label>备份文件<input readonly name="backupPath"></label>
            <label>恢复密码<input type="password" name="recoveryCode" readonly autocomplete="off" spellcheck="false"></label>
            <div class="vd-config-actions">${button('reveal','显示密码') + button('copy','复制恢复密码')}</div></div>
            <details class="vd-external"><summary>换电脑后如何恢复</summary><p class="vd-help">关闭目标电脑上的 Luma Vault，备份已有库后，将这个文件复制到 %LOCALAPPDATA%\\LumaVault 并命名为 vault.luma。启动后用恢复密码解锁，再在安全设置中改用数字 PIN。</p></details>
            ${footer(button('close','完成','primary'))}`, {
            copy:()=>copyText(recoveryCode),
            reveal:target=>{
              const field=target.querySelector('[name=recoveryCode]');
              clearTimeout(hideTimer);
              if (field.type==='text') {maskRecovery(target);return;}
              field.type='text';
              target.querySelector('[data-act=reveal]').textContent='隐藏密码';
              hideTimer=setTimeout(()=>maskRecovery(target),15000);
            }
          });
        result.querySelector('[name=backupPath]').value=path;
        result.querySelector('[name=recoveryCode]').value=recoveryCode;
      });
  }
  function maskRecovery(sheet) {
    const field=sheet?.querySelector('[name=recoveryCode]');
    if (!field) return;
    field.type='password';
    sheet.querySelector('[data-act=reveal]').textContent='显示密码';
  }
  function openOwner(after) {
    if (typeof after !== 'function') after = null;
    if (state().status === 'offline') {
      modal('连接本机保险库','请打开保险库启动程序，然后重试连接。',footer(button('retry','重新连接','primary')),{
        retry: async () => {await init();if(state().status!=='offline') openOwner(after);else throw new Error('暂时无法连接，请重新打开 Luma Vault。');}
      });
      return;
    }
    if (state().status === 'unlocked') return after ? after() : securitySettings();
    const setup = isNew();
    if (setup && !bootstrap) {
      modal('创建个人保险库','请从 Luma Vault 桌面快捷方式打开保险库，然后设置数字 PIN。',footer(button('close','知道了','primary')));
      return;
    }
    const mode = setup ? 'pin' : state().authMode;
    modal(setup?'创建个人保险库':'解锁保险库',
      setup?'为这台电脑上的保险库设置 4 至 6 位数字 PIN。':mode==='password'?'输入原主密码解锁。你可以在安全设置中改用数字 PIN。':'输入数字 PIN，查看保存在本机的凭据。',
      `<form class="vd-form">${secretInput(mode==='password'?'主密码':'数字 PIN','password',mode,setup,true)}
      ${setup?secretInput('确认 PIN','confirm','pin',true):''}
      ${rememberChoice()}
      ${footer(button('close','取消'),submit(setup?'创建保险库':'解锁'))}</form>`, {},async sheet=>{
        const values=new FormData(sheet.querySelector('form'));
        const password=values.get('password');
        if(setup) checkPin(password,values.get('confirm'));
        const body={password,remember:values.has('remember')};
        if(setup) body.bootstrap=bootstrap;
        await api(setup?'init':'unlock',body);
        await init();
        if(state().status!=='unlocked') throw new Error('请重新连接保险库。');
        closeDialog();toast(setup?'个人保险库已创建':'保险库已解锁');
        after?.();
      });
  }

  async function lock() {
    if (state().status !== 'unlocked') return openOwner();
    try { await api('lock'); window.chrome?.webview?.postMessage('vault-locked'); state().rememberPreferred=state().rememberEnabled; state().backgroundActive=false; locked(); toast('保险库已锁定，AI 调用已暂停'); }
    catch (error) { showError(error.message); }
  }
  const credentialTypes = {api:'API 密钥',password:'账户密码',access_key:'Access Key',custom:'自定义凭据'};
  const privateKind = kind => kind === 'access_key' || kind === 'custom';

  function customFields(sheet, labels) {
    const group = sheet.querySelector('.vd-custom-fields');
    const rows = group.querySelector('.vd-custom-rows');
    const add = group.querySelector('[data-add-field]');
    const announce = group.querySelector('[role=status]');
    const originalLabels = new WeakMap();
    const maxFields = 12;
    let serial = 0;
    function append(previousLabel = '') {
      const row = document.createElement('div');
      row.className = 'vd-custom-row';
      row.innerHTML = '<label>字段名<input data-field-label maxlength="80" placeholder="例如 Client ID" autocomplete="off"></label>'
        + '<label>字段值<input data-private-field type="password" maxlength="8192" autocomplete="new-password"></label>'
        + '<button class="vd-field-remove" type="button" aria-label="移除此字段" data-remove-field>'+icon('x',16)+'</button>';
      const label = row.querySelector('[data-field-label]');
      const value = row.querySelector('[data-private-field]');
      label.id = 'vd-field-name-'+serial;
      value.id = 'vd-field-value-'+serial++;
      label.value = previousLabel;
      value.placeholder = previousLabel ? '留空保留原值' : '输入字段值';
      originalLabels.set(row, previousLabel);
      rows.append(row);
      add.disabled = rows.children.length >= maxFields;
      group.querySelector('[data-field-limit]').hidden = !add.disabled;
      return row;
    }
    for (const label of labels?.length ? labels : ['']) append(label);
    add.addEventListener('click', () => {
      const row = append();
      row.querySelector('input').focus();
      announce.textContent = '已添加字段';
    });
    rows.addEventListener('click', event => {
      const remove = event.target.closest('[data-remove-field]');
      if (!remove) return;
      const row = remove.closest('.vd-custom-row');
      const other = row.nextElementSibling || row.previousElementSibling;
      row.remove();
      add.disabled = false;
      group.querySelector('[data-field-limit]').hidden = true;
      (other?.querySelector('input') || add).focus();
      announce.textContent = '已移除字段';
    });
    return () => {
      const fields = Array.from(rows.children, row => {
        const label = row.querySelector('[data-field-label]').value.trim();
        const value = row.querySelector('[data-private-field]').value;
        const previousLabel = originalLabels.get(row);
        if (!label && !value && !previousLabel) return null;
        if (!label) throw new Error('请填写自定义字段的名称。');
        if (value) return {label,value};
        if (!previousLabel) throw new Error('请填写「'+label+'」的字段值。');
        return previousLabel === label ? {label} : {label,previousLabel};
      }).filter(Boolean);
      if (!fields.length) throw new Error('请至少添加一个自定义字段。');
      return fields;
    };
  }

  function editor(item) {
    const edit = Boolean(item);
    const val = key => escaped(item?.[key] || '');
    const initialKind = item?.kind || 'api';
    let kind = initialKind;
    let tokenEnabled = Boolean(item?.hasSessionToken);
    const keepsSecret = type => edit && (type === initialKind || (!privateKind(type) && !privateKind(initialKind)));
    const sheet = modal(edit ? '编辑凭据' : '添加凭据', '', `<form class="vd-form org-entry-form" autocomplete="off">
      <div class="org-editor-scroll"><div class="org-entry-grid"><div class="org-basics">
      <fieldset class="vd-types"><legend>凭据类型</legend><div class="vd-segments">
      ${Object.entries(credentialTypes).map(([type,label]) => `<label><input type="radio" value="${type}" name="kind" ${initialKind === type ? 'checked' : ''}><span>${label}</span></label>`).join('')}</div></fieldset>
      <label>名称<input name="name" maxlength="120" required value="${val('name')}" data-focus></label>
      <label class="vd-account"><span class="vd-account-label"></span><input name="account" data-private-field maxlength="320" autocomplete="off" spellcheck="false" value="${val('account')}"></label>
      <label class="vd-secret-entry"><span class="vd-secret-label"></span><input name="secret" data-private-field type="password" autocomplete="new-password" maxlength="8192"></label>
      <div class="vd-session" hidden>
        <label data-token-entry hidden><span>Session Token <small>选填</small></span><input name="sessionToken" data-private-field type="password" maxlength="8192" autocomplete="new-password"></label>
        <button class="vd-field-action" type="button" data-session-toggle></button>
      </div>
      <div class="vd-custom-fields" hidden>
        <div class="vd-custom-rows"></div>
        <button class="vd-field-action" type="button" data-add-field>${icon('plus',15)}添加字段</button>
        <small data-field-limit hidden>已达到 12 个字段的上限。</small>
        <span class="vd-screen-reader" role="status"></span>
      </div>
      </div><div class="org-profile">
      <div class="org-assist"></div>
      <div class="org-icon-field"></div>
      <label><span>简介 <small data-description-scope>选填 · 连接后 AI 可见</small></span><textarea name="aiDescription" maxlength="2000" rows="2">${val('aiDescription')}</textarea></label>
      <div class="org-models"></div></div></div>
      </div>
      ${footer(button('close','取消'), submit(edit ? '保存更改' : '保存凭据'))}</form>`, {}, async target => {
        const form = Object.fromEntries(new FormData(target.querySelector('form')));
        form.name = form.name.trim();
        if (!form.name) throw new Error('请填写凭据名称。');
        form.provider = edit && form.kind === item.kind ? item.provider : 'other';
        form.notes = item?.notes || '';
        if (form.kind === 'api') form.account = edit && item.kind === 'api' ? item.account : '';
        if (form.kind === 'access_key') {
          if (!tokenEnabled && item?.hasSessionToken) form.sessionToken = '';
          else if (!form.sessionToken) delete form.sessionToken;
        }
        if (form.kind === 'custom') form.fields = readFields();
        if (edit) {
          form.id = item.id;
          if (keepsSecret(form.kind) && !form.secret) delete form.secret;
        }
        if (window.Organizer) Object.assign(form,await window.Organizer.fields(target));
        const {item: saved} = await api('save', form);
        replaceItem(saved);
        closeDialog();
        window.showSavedItem?.(saved);
        toast(edit ? '更改已保存' : '凭据已保存');
        void pollOperations();
      });
    sheet.classList.add('org-entry-dialog');
    sheet.querySelector('.org-editor-scroll').prepend(sheet.querySelector('.vd-error'));
    const readFields = customFields(sheet, item?.fieldLabels);
    const {account,secret,sessionToken,name,aiDescription} = sheet.querySelector('form').elements;
    const drafts = new Map([[initialKind,{account:account.value,secret:''}]]);
    const tokenEntry = sheet.querySelector('[data-token-entry]');
    const toggleToken = sheet.querySelector('[data-session-toggle]');
    function updateToken() {
      tokenEntry.hidden = !tokenEnabled;
      sessionToken.disabled = kind !== 'access_key' || !tokenEnabled;
      toggleToken.textContent = tokenEnabled ? '移除会话令牌' : '添加会话令牌';
      sessionToken.placeholder = item?.hasSessionToken ? '留空保留原值' : '粘贴临时凭据的会话令牌';
    }
    toggleToken.addEventListener('click', () => {
      tokenEnabled = !tokenEnabled;
      if (!tokenEnabled) sessionToken.value = '';
      updateToken();
      if (tokenEnabled) sessionToken.focus();
    });
    const update = () => {
      const selected = sheet.querySelector('[name=kind]:checked').value;
      if (selected !== kind) {
        drafts.set(kind,{account:account.value,secret:secret.value});
        kind = selected;
        account.value = drafts.get(kind)?.account || '';
        secret.value = drafts.get(kind)?.secret || '';
      }
      const access = kind === 'access_key', custom = kind === 'custom', password = kind === 'password';
      const keep = keepsSecret(kind);
      sheet.querySelector('.vd-account').hidden = account.disabled = !access && !password;
      account.required = access;
      account.placeholder = access ? '粘贴云平台提供的 Access Key ID' : '用户名或邮箱';
      sheet.querySelector('.vd-account-label').textContent = access ? 'Access Key ID' : '账号';
      sheet.querySelector('.vd-secret-entry').hidden = secret.disabled = custom;
      secret.required = !custom && !keep;
      sheet.querySelector('.vd-secret-label').textContent = access ? 'Secret Access Key' : password ? '密码' : 'API 密钥';
      secret.placeholder = keep ? (password ? '不修改就留空，原密码会保留' : '不修改就留空，原密钥会保留')
        : access ? '粘贴云平台提供的 Secret Access Key' : password ? '输入这个账号的密码' : '粘贴服务商提供的 API Key';
      sheet.querySelector('.vd-session').hidden = !access;
      sheet.querySelector('.vd-custom-fields').hidden = !custom;
      sheet.querySelector('[data-description-scope]').textContent = privateKind(kind) ? '选填' : '选填 · 连接后 AI 可见';
      name.placeholder = {api:'例如 火山视频',password:'例如 GitHub 工作账号',access_key:'例如 火山 TOS',custom:'例如 应用客户端凭据'}[kind];
      aiDescription.placeholder = privateKind(kind) ? '例如 用于工作项目' : password ? '例如 工作用的账号' : '例如 火山方舟，用于生成视频';
      updateToken();
    };
    sheet.querySelector('.vd-types').addEventListener('change', update);
    update();
    window.Organizer?.mount(sheet,item);
  }

  function newRecord() {
    if (state().status !== 'unlocked') return openOwner(() => editor(null));
    editor(null);
  }
  function editRecord(id) {
    if (state().status !== 'unlocked') return newRecord();
    const item = getItem(id);
    if (item) editor(item);
  }
  async function favorite(id) {
    const item = getItem(id);
    if (!item || pendingStars.has(id)) return;
    pendingStars.add(id);
    try {
      const next = !item.favorite;
      replaceItem((await api('favorite', {id, favorite: next})).item);
      toast(next ? '已加入收藏' : '已取消收藏');
    } catch (error) { showError(error.message); }
    finally { pendingStars.delete(id); }
  }
  function confirmDelete(item) {
    modal('删除这条凭据？', `“${item.name}”将从本机保险库移除，此操作无法撤销。`,
      (item.legacyGranted || item.routes?.length ? '<p class="vd-info">这条凭据已允许的 AI 操作也会一并移除。</p>' : '') +
      footer(button('back','保留凭据'), button('remove','确认删除','danger')),
      {back: () => openRecord(item.id), remove: async () => {
        await api('delete', {id:item.id});
        setState('unlocked', state().items.filter(entry => entry.id !== item.id));
        closeDialog(); toast('凭据已删除');
      }});
  }
  const masked = '•••• •••• •••• ••••';
  function setSecret(section, text) {
    const box = section.querySelector('.vd-secret-value');
    const control = section.querySelector('[data-act=reveal]');
    const shown = text !== undefined;
    box.textContent = shown ? text : masked;
    box.dataset.shown = String(shown);
    control.textContent = shown ? '隐藏' : '显示';
    const label = section.querySelector('strong').textContent;
    if (control.hasAttribute('aria-label')) control.setAttribute('aria-label',control.textContent+' '+label);
  }
  function hideSecret() {
    clearTimeout(hideTimer);
    dialog?.querySelectorAll('.vd-secret').forEach(section => setSecret(section));
  }
  async function copyText(value) {
    if (!navigator.clipboard?.writeText) throw new Error('当前窗口无法复制，请显示内容并手动复制。');
    try { await navigator.clipboard.writeText(value); }
    catch { throw new Error('复制权限未开启，请显示内容并手动复制。'); }
    toast('已复制到剪贴板');
  }
  async function approvalSettings(id) {
    const item = getItem(id);
    if (!item) return;
    const current = item.approval || {mode: 'request', targets: []};
    const help = {
      request: 'AI 请求新操作时，由你确认。',
      smart: '由内置 AI 判断新请求，拿不准时请你确认。',
      full: 'AI 可直接在你允许的目标使用这条凭据。'
    };
    const options = Object.entries(approvalModes).map(([mode,label])=>`<label class="vd-approval-option">
      <input type="radio" name="mode" value="${mode}" ${current.mode===mode?'checked data-focus':''}>
      <span><strong>${label}</strong><small>${help[mode]}</small></span></label>`).join('');
    const sheet = modal('使用方式', item.name, `<form class="vd-form vd-approval-form" autocomplete="off">
      <fieldset class="vd-approval-options" aria-label="AI 使用方式">${options}</fieldset>
      <div class="vd-approval-scope" data-scope hidden>
        <label for="vd-approval-targets">允许的网站或软件</label>
        <textarea id="vd-approval-targets" name="targets" rows="2" maxlength="3084" spellcheck="false"
          placeholder="https://api.example.com 或 steam.exe，每行一个">${escaped(current.targets.join('\n'))}</textarea>
        <div class="vd-approval-suggestions" data-suggestions hidden aria-label="建议添加的目标"></div>
        <p class="vd-help" data-smart-status hidden role="status"></p>
        <button type="button" class="vd-approval-model" data-act="setup-model" hidden>设置内置 AI</button>
      </div>${footer(button('close','取消'),submit('保存设置'))}</form>`, {'setup-model':()=>window.Organizer?.settings()}, async target=>{
      const form = target.querySelector('form');
      const mode = form.elements.mode.value;
      const targets = mode==='request' ? current.targets : targetList();
      const result = await api('set_approval',{id,mode,targets});
      closeDialog();
      replaceItem(result.item);
      document.querySelector(`[data-id="${CSS.escape(id)}"] .access-control`)?.focus({preventScroll:true});
      toast('已更新使用方式');
      void pollOperations();
    });
    const form = sheet.querySelector('form');
    const scope = form.querySelector('[data-scope]');
    const suggestions = form.querySelector('[data-suggestions]');
    const smartStatus = form.querySelector('[data-smart-status]');
    const setup = form.querySelector('[data-act="setup-model"]');
    let info;
    const targetList = () => form.elements.targets.value.split(/\r?\n/).map(line=>line.trim()).filter(Boolean);
    function sync() {
      const mode = form.elements.mode.value;
      scope.hidden = mode === 'request';
      form.elements.targets.required = mode !== 'request';
      smartStatus.hidden = mode !== 'smart';
      smartStatus.textContent = info ? (info.smartReady ? '内置 AI 只接收操作和目标信息。' : '请先设置内置 AI，设置前按请求批准处理。') : '正在检查内置 AI…';
      setup.hidden = mode !== 'smart' || !info || info.smartReady;
      const chosen = new Set(targetList());
      for (const chip of suggestions.querySelectorAll('button')) {
        chip.setAttribute('aria-pressed',String(chosen.has(chip.dataset.target)));
      }
    }
    form.addEventListener('change',sync);
    form.elements.targets.addEventListener('input',sync);
    suggestions.addEventListener('click',event=>{
      const chip = event.target.closest('[data-target]');
      if (!chip) return;
      const targets = targetList();
      const value = chip.dataset.target;
      form.elements.targets.value = (targets.includes(value) ? targets.filter(target=>target!==value) : [...targets,value]).join('\n');
      sync();
    });
    sync();
    try {
      info = await api('approval_options',{id});
      if (!sheet.isConnected) return;
      suggestions.hidden = info.suggestions.length === 0;
      suggestions.innerHTML = info.suggestions.map(target=>`<button type="button" data-target="${escaped(target)}" aria-pressed="false">${escaped(target)}</button>`).join('');
      sync();
    } catch (error) {
      if (!sheet.isConnected) return;
      smartStatus.textContent = '暂时无法检查内置 AI。';
      showError(error.message,sheet);
    }
  }

  function openRecord(id) {
    const item = getItem(id);
    if (!item) return;

    const key = item.kind === 'api';
    const access = item.kind === 'access_key';
    const extra = privateKind(item.kind);
    let fields;
    if (item.kind === 'custom') {
      fields = (item.fieldLabels || []).map(label => ({label, value:record => record.fields?.find(field => field.label === label)?.value}));
    } else if (access) {
      fields = [{label:'Access Key ID',value:record => record.account},{label:'Secret Access Key',value:record => record.secret}];
      if (item.hasSessionToken) fields.push({label:'Session Token',value:record => record.sessionToken});
    } else fields = [{label:key ? 'API 密钥' : '密码',value:record => record.secret}];

    const secretMarkup = fields.map(({label},index) => {
      const title = escaped(label);
      const controls = ['reveal','copy'].map((action,i) => {
        const text = i ? '复制' : '显示';
        const aria = extra ? ` aria-label="${text} ${title}"` : '';
        return `<button type="button" data-act="${action}" class="vd-btn vd-text"${aria}>${text}</button>`;
      }).join('');
      return `<section class="vd-secret" data-secret-index="${index}"><div class="vd-secret-heading"><strong>${title}</strong><div>${controls}</div></div>
        <code class="vd-secret-value" data-shown="false">${masked}</code></section>`;
    }).join('');
    const facts = [];

    if (item.account && !extra) facts.push(['账户名称',item.account]);
    if (item.aiDescription) facts.push(['简介',item.aiDescription]);
    if (key && item.enabledModels?.length) facts.push(['已开通的模型',item.enabledModels.join('、')]);
    if (item.notes) facts.push(['私人备注',item.notes]);
    const date = new Date(item.updatedAt);
    if (!isNaN(date.getTime())) facts.push(['更新日期', date.toLocaleDateString('zh-CN', {year:'numeric', month:'short', day:'numeric'})]);

    async function readField(index) {
      const value = fields[index].value(await api('reveal',{id}));
      if (typeof value !== 'string' || !value) throw new Error('读取字段失败，请关闭后重新打开这条凭据。');
      return value;
    }
    modal(item.name, credentialTypes[item.kind],
      `${secretMarkup}
      <dl class="vd-facts">${facts.map(([k,v]) => `<div><dt>${k}</dt><dd>${escaped(v)}</dd></div>`).join('')}
      ${item.legacyGranted ? '<div><dt>旧版调用令牌</dt><dd>'+button('revoke','停用旧令牌','text')+'</dd></div>' : ''}</dl>
      ${footer(button('delete','删除','text-danger'), button('star',item.favorite?'取消收藏':'加入收藏'),button('edit','编辑凭据','primary'))}`,
      {reveal: async (sheet,control) => {
        const section = control.closest('[data-secret-index]');
        const wasShown = section.querySelector('.vd-secret-value').dataset.shown === 'true';
        hideSecret();
        if (wasShown) return;
        const value = await readField(Number(section.dataset.secretIndex));
        if (dialog !== sheet || document.hidden) return;
        setSecret(section, value);
        hideTimer = setTimeout(hideSecret, 15000);
      }, copy: async (sheet,control) => {
        const value = await readField(Number(control.closest('[data-secret-index]').dataset.secretIndex));
        if (dialog === sheet && !document.hidden) await copyText(value);
      }, delete: () => confirmDelete(item),
      revoke:async () => { replaceItem((await api('revoke',{id})).item);openRecord(id);toast('旧版调用令牌已停用'); },
      star: async () => { await favorite(id); if (getItem(id)) openRecord(id); },
      edit: () => editRecord(id)});
  }
  let polling = false;
  async function pollOperations() {
    if (state().status !== 'unlocked' || polling) return;
    const generation = epoch;
    polling = true;
    try {
      const data = await api('operations');
      if (generation !== epoch || state().status !== 'unlocked') return;
      const incoming = JSON.stringify([data.pending, data.approved, data.connected]);
      const current = JSON.stringify([state().pending, state().approved, state().connected]);
      if (incoming !== current) {
        state().pending = data.pending;
        state().approved = data.approved;
        state().connected = data.connected;
        redraw();
      }
    } catch { /* Refresh on the next poll. api() handles an expired owner session. */ }
    finally { polling = false; }
  }
  setInterval(() => { if (!document.hidden) void pollOperations(); }, 2500);

  function openConnection() {
    if (state().status !== 'unlocked') return openOwner(openConnection);
    const enabled = state().connected;
    const summary = enabled
      ? '连接已开启。保险库解锁时，已接入的 AI 工具可以看到可用凭据的名称、类型、简介和已允许的操作。'
      : '开启后，Codex 等已接入的 AI 工具可以看到可用凭据的名称、类型、简介和已允许的操作。';
    const information = enabled
      ? '<div class="vd-config-actions">'+button('setup','接入其他 AI 工具')+'</div><details class="vd-external"><summary>高级设置</summary><p class="vd-help">手动配置了旧连接码的工具需要换用新码。</p><div class="vd-config-actions">'+button('rotate','更换连接码')+'</div></details>'
      : '<p class="vd-info">需要新操作时，回到「AI 连接」查看申请。你允许后，保险库才会把凭据发给申请中列出的网站。</p>';
    modal(enabled ? '连接设置' : '开启 AI 连接？', summary, information +
      (enabled ? footer(button('disconnect','停用连接','text-danger'),button('close','完成','primary'))
               : footer(button('close','取消'),button('connect','开启连接','primary'))), {
        connect: issueConnection, setup: clientSetup,
        rotate: () => modal('更换连接码？','现有连接码会立即失效。使用旧连接码的 AI 工具需要重新配置。',footer(button('back','返回'), button('replace','更换连接码','primary')), {back:openConnection, replace:issueConnection}),
        disconnect: () => modal('停用 AI 连接？','AI 将无法通过这条连接按名称查找或使用凭据。已经发出的服务请求可能继续执行。',footer(button('back','保留连接'), button('off','停用连接','danger')), {
          back:openConnection, off:async () => {await api('disconnect');state().connected=false;state().backgroundEnabled=false;state().pending=[];closeDialog();redraw();toast('AI 连接已停用');void pollOperations();}
        })
      });
  }
  function backgroundSettings() {
    if (state().status !== 'unlocked' || !state().connected || !state().backgroundAvailable) return;
    const turnOn = !state().backgroundEnabled;
    const proof = state().authMode === 'pin' ? 'PIN' : '主密码';
    const message = turnOn ? '开启后，在解锁时点 × 会把程序收到时钟旁的托盘。AI 可以继续调用，直到你在托盘选择锁定或退出。'
      : '关闭后，下次点 × 会退出程序。窗口保持打开并解锁时，AI 仍可调用。';
    const form = '<form class="vd-form" autocomplete="off">'+(turnOn
      ? secretInput('当前'+proof,'password',state().authMode,false,true)+'<p class="vd-help">再次打开窗口查看密码或同意新操作，需要输入'+proof+'。</p>' : '')+
      footer(button('close','取消'),submit(turnOn?'开启后台调用':'关闭后台调用'))+'</form>';
    modal(turnOn?'后台供 AI 使用':'关闭后台调用？',message,form,{},async sheet=>{
      const body = {enabled:turnOn};
      if (turnOn) body.password = sheet.querySelector('[name=password]').value;
      const result = await api('background',body);
      state().backgroundEnabled = result.backgroundEnabled;
      closeDialog(); redraw(); toast(turnOn ? '已开启。点 × 即可收到托盘' : '已关闭后台调用');
    });
  }
  function clientConfiguration(result, token) {
    const entry = {command:result.command,args:result.args};
    if (result.port !== 8765) entry.env = {LUMA_PORT:String(result.port)};
    if (token) entry.env = {...entry.env,LUMA_TOKEN:token};
    return JSON.stringify({mcpServers:{luma_vault:entry}},null,2);
  }
  async function clientSetup() {
    if (state().status !== 'unlocked' || !state().connected) return;
    const title = '接入其他 AI 工具';
    const loading = modal(title,'','<p class="vd-help" role="status">正在读取本机配置…</p>');
    try {
      const result = await api('client_info');
      if (!loading.isConnected) return;
      if (!result.local) {
        modal(title,'本机连接凭证不可用。可以在连接设置里更换连接码，再把生成的配置加入工具。',footer(button('manage','连接设置','primary')),{manage:openConnection});
        return;
      }
      const config = clientConfiguration(result);
      const argText = result.args.map(arg => /\s/.test(arg) ? '"'+arg+'"' : arg).join(' ');
      const lines = [['程序路径',result.command],['启动参数',argText]];
      if (result.port !== 8765) lines.push(['环境变量','LUMA_PORT='+result.port]);
      const details = '<dl class="vd-facts vd-route">'+lines.map(([label,value])=>'<div><dt>'+label+'</dt><dd dir="ltr">'+escaped(value)+'</dd></div>').join('')+'</dl>';
      modal(title,'在同一 Windows 账户下，打开 AI 工具的 MCP 设置，添加一个本地服务（stdio）。',
        details+'<p class="vd-help">如果工具接受 mcpServers 格式的 JSON，可以直接复制配置。同一账户下的工具共用已允许的操作。</p>'+
        footer(button('close','完成'),button('copy','复制 MCP 配置','primary')),{copy:()=>copyText(config)});
    } catch (error) {
      if (loading.isConnected) showError(error.message,loading);
    }
  }
  async function issueConnection() {
    const result = await api('connect');
    state().connected = true;
    state().backgroundEnabled = false;
    state().pending = [];
    redraw();
    const privateConfig = clientConfiguration(result,result.token);
    const title = result.local ? 'AI 连接已开启' : '将保险库接入 AI 工具';
    const note = result.local ? '本机已保存连接。在已接入 Luma Vault 的 Codex 聊天中，说出凭据名称和想做的事即可。' : '复制下方 MCP 配置，粘贴到 AI 工具的私有设置，然后启动连接。';
    const fields = `<p class="vd-help">配置中包含连接码，请保存在客户端的私有设置里。关闭此窗口后，需要更换连接才能重新生成。</p>
      <div class="vd-config-actions">${button('config','复制 MCP 配置') + button('token','复制连接码')}</div>`;
    const localSetup = '<div class="vd-config-actions">'+button('setup','接入其他 AI 工具')+'</div>'+
      '<details class="vd-external"><summary>工具需要单独的连接码？</summary>'+fields+'</details>';
    modal(title,note,(result.local ? localSetup : fields)+footer(button('close','完成','primary')),{
      setup:clientSetup, config: () => copyText(privateConfig), token: () => copyText(result.token)
    });
  }
  function displayValue(value) {
    const text = typeof value === 'string' ? value : JSON.stringify(value,null,2);
    return escaped(String(text ?? '—').replace(/[\u200B-\u200F\u202A-\u202E\u2066-\u2069]/g,
      c => '[U+' + c.charCodeAt(0).toString(16).toUpperCase()+']'));
  }
  function authText(value) {
    const labels = {bearer:'将密钥放入 Authorization: Bearer 请求头',basic:'将账号与密码写入 HTTP Basic 认证请求头',
      'vip16888-session':'保险库在 VIP16888 官网登录并保管会话，只返回端口与维修状态'};
    if (typeof value === 'string' && Object.hasOwn(labels,value)) return labels[value];
    return typeof value === 'string' ? value : JSON.stringify(value);
  }
  function viewOperation(proposal, pending) {
    const route = proposal.route;
    let hostname = '';
    try { hostname = new URL(route.url).hostname; } catch { /* The service validates proposed addresses. */ }
    const outputFields = Object.entries(route.outputs || {}).map(([key,value])=>key+' ← '+value).join('\n') || '无';
    const summary = [['使用哪条凭据',proposal.name],['要做什么',route.operation],['完整地址',route.url]];
    if (route.auth === 'vip16888-session') summary.push(['仅允许这一出口',route.exit]);
    const details = [['请求方式',route.method],['如何验证身份',authText(route.auth)],
      ['AI 可以填写',route.inputs?.join('、') || '无'],['AI 可以收到',outputFields]];
    for (const [key,val] of Object.entries(route)) {
      if (!['method','url','auth','operation','inputs','outputs','exit'].includes(key)) details.push([key,val]);
    }
    const facts = rows => '<dl class="vd-facts vd-route">'+rows.map(([key,val])=>'<div><dt>'+escaped(key)+'</dt><dd dir="auto">'+displayValue(val)+'</dd></div>').join('')+'</dl>';
    const body = `<div class="vd-destination"><span>接收凭据的网站</span><strong dir="ltr">${displayValue(hostname)}</strong></div>
      ${facts(summary)}<details class="vd-external"><summary>查看请求参数和返回内容</summary>${facts(details)}</details>`;
    const note = route.auth === 'vip16888-session'
      ? '<p class="vd-help">此授权限于上面的固定出口，允许后台登录官网并在故障后更换入口端口。官网确认时旧端口会失效。可随时移除此授权。</p>'
      : '<p class="vd-help">请核对网站和操作。允许后，AI 可以重复执行这项操作，并可能消耗你的账户额度。</p>';
    const allow = async accepted => {
      const data = await api(accepted?'approve':'deny',{id:proposal.id});
      if(data.item) replaceItem(data.item);
      state().pending=state().pending.filter(row=>row.id!==proposal.id);
      if(accepted && !state().approved.some(row=>row.itemId===proposal.itemId && row.route.operation===route.operation))
        state().approved.push({itemId:proposal.itemId,name:proposal.name,route});
      closeDialog();redraw();toast(accepted?'已允许此操作，AI 可再次调用':'已拒绝申请');void pollOperations();
    };
    modal(pending?'允许 AI 执行这项操作？':'已允许的操作', '', body+(pending?note:'')+
      (pending?footer(button('deny','拒绝申请'),button('allow','允许此操作','primary')):footer(button('remove','移除操作','text-danger'),button('close','完成','primary'))),{
        deny:()=>allow(false),allow:()=>allow(true),
        remove:async () => {
          const data=await api('remove_operation',{id:proposal.itemId,operation:route.operation});
          if(data.item) replaceItem(data.item);
          state().approved=state().approved.filter(row=>!(row.itemId===proposal.itemId && row.route.operation===route.operation));
          closeDialog();redraw();toast('已移除操作');void pollOperations();
        }
      });
  }

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      hideSecret();
      maskRecovery(dialog);
    } else if (state()?.status === 'unlocked' || state()?.backgroundActive) void checkStatus();
  });
  window.addEventListener('pagehide', () => {
    dispose();
    if (state()?.status === 'unlocked') setState('locked');
  });
  window.addEventListener('pageshow', event => { if (event.persisted) void init(); });
  window.chrome?.webview?.addEventListener('message',async event=>{
    const notice=event.data;
    if (typeof notice!=='string' || (notice!=='quick-refresh' && !/^quick-edit:[a-f0-9]{24}$/.test(notice)) || state().status!=='unlocked') return;
    try {
      const {items}=await api('list');
      if (state().status!=='unlocked') return;
      setState('unlocked',items);
      if (notice==='quick-refresh') return;
      const id=notice.slice(11);
      const organize=()=>{
        if(state().status!=='unlocked' || !getItem(id)) return;
        if(dialog) {dialog.addEventListener('close',()=>setTimeout(organize,0),{once:true});return;}
        editRecord(id); dialog?.querySelector('[data-draft-go]')?.click();
      };
      if(dialog) toast('凭据已保存。完成当前编辑后会打开整理页。');
      organize();
    } catch {toast('凭据已保存，可在保险库中按名称查找。');}
  });
  window.VaultActions = {init, newRecord, editRecord, edit:editRecord, favorite, toggleFavorite:favorite, openRecord, approvalSettings, approvalModes, openOwner, securitySettings, lock, openConnection, backgroundSettings, clientSetup, viewOperation, pollOperations, copyText, organizerApi:api, organizerModal:modal, closeOrganizer:closeDialog, credentialTypes, privateKind};
})();
