-- Windows Rime add-on. Login actions carry an empty signal. Words are local data.
local M = {}
local prediction = require("luma_prediction")
local snapshots = {}
local sequence = 0
local fill_command = "/lv"

local function directory(env)
    return env.engine.schema.config:get_string("luma_input/directory")
end

local function snapshot(root)
    if not root then return {} end
    local now = os.time()
    local current = snapshots[root]
    if current and current.read_at == now then return current end
    current = { read_at = now, words = {} }
    local file = io.open(root .. "/words.tsv", "rb")
    if file then
        local header = (file:read("*l") or ""):gsub("\r$", "")
        local profile, learn, epoch = header:match("^1\t([a-z0-9]+)\t([01])\t([a-f0-9]+)$")
        if profile then
            current.profile, current.learn, current.epoch = profile, learn == "1", epoch
            for _ = 1, 500 do
                local line = file:read("*l")
                if not line then break end
                line = line:gsub("\r$", "")
                local key, word, pinned = line:match("^([a-z0-9']+)\t([^\t]+)\t([01])$")
                if key and #key <= 40 and #word <= 288 then
                    local choices = current.words[key] or {}
                    current.words[key] = choices
                    choices[#choices + 1] = { text = word, pinned = pinned == "1" }
                end
            end
        end
        file:close()
    end
    snapshots[root] = current
    return current
end

local function request_fill(root)
    local source = root .. "/fill.pending"
    local file = io.open(source, "wb")
    if file then
        file:close()
        -- Rename publishes an already-closed file to the tray's watcher.
        if not os.rename(source, root .. "/fill.request") then os.remove(source) end
    end
end

local function short_chinese_word(text)
    local length = utf8.len(text)
    if not length or length < 2 or length > 10 then return false end
    for _, character in utf8.codes(text) do
        if character < 0x3400 or character > 0x9fff then return false end
    end
    return true
end

local function observe(root, code, text)
    local data = snapshot(root)
    if not data.learn or #code > 40 or not code:match("^[a-z][a-z']+$") or not short_chinese_word(text) then return end
    local file = io.open(root .. "/words.events", "ab")
    if not file then return end
    local size = file:seek("end")
    if size and size < 120 * 1024 then
        sequence = sequence + 1
        file:write(table.concat({ data.epoch, data.profile, code, text, os.time() .. "-" .. sequence }, "\t") .. "\n")
    end
    file:close()
end

-- Publish a fixed warmup token or three row digits. Only Weasel handles keys.
local function signal_menu(root, payload, replace)
    -- An old tray knows only candidate.request. Its exclusive read of a
    -- notice must never race with an optional hint from a newer scheme.
    local target = root .. (replace and "/candidate" or "/candidate-warm")
    local pending = target .. ".pending"
    local ready = target .. ".request"
    local file = io.open(pending, "wb")
    if not file then return end
    file:write(payload)
    file:close()
    if not os.rename(pending, ready) then
        if not replace then os.remove(pending); return end
        -- Windows does not replace on rename. Coalesce a busy or absent tray's
        -- unread position into the most recent one without growing a queue.
        os.remove(ready)
        if not os.rename(pending, ready) then os.remove(pending) end
    end
end

local function notify_menu(env, ctx)
    if not ctx:is_composing() or not ctx:has_menu() then
        env.menu_index = nil
        return
    end
    local previous = env.menu_index
    local segment = ctx.composition:back()
    local index = segment.selected_index
    env.menu_index = index
    if previous == index then return end
    local page_size = env.engine.schema.page_size
    if page_size < 1 or page_size > 9 then return end
    local row = index % page_size
    local first = index - row
    local count = math.min(page_size, segment.menu:prepare(first + page_size) - first)
    if count <= row then return end
    local from = previous and previous - first or row
    if from < 0 or from >= count then from = row end
    signal_menu(env.root, string.format("%d%d%d", from, row, count), true)
end

M.S = {
    init = function(env)
        env.root = directory(env)
        env.native = Component.Processor(env.engine, "selector", "selector")
        if env.root then
            env.menu_update = env.engine.context.update_notifier:connect(function(ctx)
                notify_menu(env, ctx)
            end)
        end
    end,
    func = function(key, env)
        local result = env.native:process_key_event(key)
        -- The native selector changes its highlighted index in place, without
        -- notifying context.update_notifier. Observe its result at the same
        -- processor position, after all upstream bindings have run.
        if result == 1 and env.root then notify_menu(env, env.engine.context) end
        return result
    end,
    fini = function(env)
        if env.menu_update then env.menu_update:disconnect() end
    end,
}

M.P = {
    init = function(env)
        env.root = directory(env)
        if not env.root then return end
        prediction.init(env)
        env.commit = env.engine.context.commit_notifier:connect(function(ctx)
            prediction.committed(ctx, env.root)
            local choice = ctx:get_selected_candidate()
            if not choice then return end
            if ctx.input == fill_command and choice.type == "luma_fill" then
                request_fill(env.root)
            elseif (choice.type == "phrase" or choice.type == "user_phrase") and choice.text == ctx:get_commit_text() then
                observe(env.root, ctx.input, choice.text)
            end
        end)
    end,
    func = function(key, env)
        local ctx = env.engine.context
        if env.root and not ctx:is_composing() and not ctx:get_option("ascii_mode") and key:repr():match("^[a-z]$") then
            -- Ask the tray to wait for the native candidate SHOW before lookup.
            -- This optional hint cannot replace an unread ready notification.
            signal_menu(env.root, "pre", false)
        end
        return prediction.key(key, env)
    end,
    fini = function(env)
        if env.commit then env.commit:disconnect() end
    end,
}

M.T = {
    init = function(env) env.root = directory(env) end,
    func = function(input, segment, env)
        if input == fill_command then
            yield(Candidate("luma_fill", segment.start, segment._end, "", "Luma Vault · 填账号和密码"))
            return
        end
        if input == prediction.command and segment.start == 0 then
            prediction.translate(env.engine.context, segment, env.root)
            return
        end
        if segment.start ~= 0 or input ~= env.engine.context.input then return end
        for index, row in ipairs((snapshot(env.root).words or {})[input] or {}) do
            local candidate = Candidate("luma_word", segment.start, segment._end, row.text, "我的词库")
            candidate.quality = (row.pinned and 10000 or 20) - index / 1000
            yield(candidate)
        end
    end,
}

function M.F(incoming, env)
    local ctx = env.engine.context
    local input = ctx.input
    local iterator, state, control = incoming:iter()
    if input == prediction.command then
        for candidate in iterator, state, control do
            if candidate.type == "luma_prediction" then
                yield(Candidate(candidate.type, candidate.start, candidate._end, candidate.text, "本地联想"))
            elseif candidate.type == "luma_prediction_status" then
                yield(Candidate(candidate.type, candidate.start, candidate._end, "", prediction.status(ctx, directory(env))))
            end
        end
        return
    end
    if prediction.filter(iterator, state, control, ctx, directory(env)) then return end
    for candidate in iterator, state, control do
        if input == fill_command then
            if candidate.type == "luma_fill" then
                yield(Candidate("luma_fill", candidate.start, candidate._end, "", "Luma Vault · 填账号和密码"))
            end
        else
            if candidate.type == "luma_word" then candidate.comment = "我的词库" end
            yield(candidate)
        end
    end
end

return M
