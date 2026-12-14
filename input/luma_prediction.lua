-- The foreground editor's text never enters Rime or the file exchange.
local P = { command = "/ai" }
local policies, sessions = {}, setmetatable({}, { __mode = "v" })
local serial = 0
local browser = {}
for name in ("chrome msedge firefox brave ego chromium vivaldi opera quark 360se 360chrome 360chromex qqbrowser"):gmatch("%S+") do
    browser[name] = true
end

local function read_policy(root)
    if not root then return {} end
    local now = os.time()
    local observed = policies[root]
    if observed and observed.time == now then return observed end
    local policy = { time = now, apps = {} }
    local file = io.open(root .. "/prediction.tsv", "rb")
    if file then
        local epoch = (file:read("*l") or ""):gsub("\r$", "")
        if #epoch == 16 and epoch:match("^[a-f0-9]+$") then
            policy.epoch = epoch
            for _ = 1, 26 do
                local scope = file:read("*l")
                if not scope then break end
                policy.apps[(scope:gsub("\r$", ""))] = true
            end
        end
        file:close()
    end
    policies[root] = policy
    return policy
end

local function session(ctx, root)
    local state = sessions[ctx:get_property("luma_prediction_session")]
    local policy = read_policy(root)
    if not state or not policy.epoch then return nil end
    local app = (ctx:get_property("client_app") or ""):lower():match("([^/\\]+)$") or ""
    app = app:gsub("%.exe$", "")
    if not policy.apps[app] and not (policy.apps["@web"] and browser[app]) then return nil end
    if state.epoch ~= policy.epoch or state.app ~= app then
        state.epoch, state.app, state.turn = policy.epoch, app, state.turn + 1
        state.rank_sent, state.frame, state.last_next, state.next_turn = nil, nil, nil, nil
    end
    return state
end

function P.init(env)
    serial = serial + 1
    local nonce = math.random(0, 0x7fffffff)
    local state = { id = string.format("%08x%08x", os.time() % 2^32, (nonce + serial) % 2^32), turn = 0, sequence = 0 }
    sessions[state.id] = state
    env.prediction_session = state
    env.engine.context:set_property("luma_prediction_session", state.id)
end

local function request(root, state, kind, code, words)
    state.sequence = state.sequence % 99999999 + 1
    local id = state.id .. "-" .. state.sequence
    local path = root .. "/" .. kind
    local temporary = path .. "-" .. state.id .. ".pending"
    local file = io.open(temporary, "wb")
    if not file then return false end
    local header = { state.epoch, id, state.turn, state.app, code }
    local out = table.concat(header, "\t") .. (words and "\t" .. table.concat(words, "\t") or "") .. "\n"
    file:write(out)
    file:close()
    if os.rename(temporary, path .. ".request") then return true end
    os.remove(temporary)
    return false
end

local function result(root, state, kind)
    local file = io.open(root .. "/prediction-" .. state.id .. "-" .. kind .. ".reply", "rb")
    if not file then return nil end
    local line = (file:read("*l") or ""):gsub("\r$", "")
    file:close()
    local fields = {}
    for field in line:gmatch("[^\t]+") do fields[#fields + 1] = field end
    local stamp = tonumber(fields[4])
    if fields[1] ~= state.epoch or tonumber(fields[2]) ~= state.turn or not stamp or os.time() - stamp > 6 then return nil end
    return fields
end

local function next_word(root, state, observation)
    local now = os.time()
    if state.next_turn == state.turn and state.last_next and now <= state.last_next + 1 then return end
    if request(root, state, "next", "-", observation) then
        state.last_next, state.next_turn = now, state.turn
    end
end

local function move_on(state)
    state.turn = state.turn % 99999999 + 1
    state.rank_sent, state.frame = nil, nil
end

local function eligible(text)
    if text:match("^[A-Za-z]+['%-]?[A-Za-z]+$") then return #text <= 25 end
    local length = utf8.len(text)
    if not length or length == 0 or length > 10 then return false end
    for _, cp in utf8.codes(text) do if cp < 0x3400 or cp > 0x9fff then return false end end
    return true
end

local function selection_proof(state, word)
    local bytes = state.id .. word
    local value = 0x811C9DC5
    for index = 1, #bytes do value = ((value ~ bytes:byte(index)) * 0x01000193) & 0xFFFFFFFF end
    return string.format("%08x", value)
end

function P.committed(ctx, root)
    local state = session(ctx, root)
    if not state or ctx.input == "/lv" then return end
    local committed = ctx:get_commit_text()
    if committed ~= "" then
        local choice = ctx:get_selected_candidate()
        local word = committed:match("^%s*(.-)%s*$")
        local code, observed = ctx.input, nil
        if choice and choice.text == committed and eligible(word) then
            if code == P.command then code = "-" end
            if code == "-" or (#code <= 32 and code:match("^[a-z][a-z']+$")) then
                observed = {"selected", utf8.len(word), selection_proof(state, word), code}
            end
        end
        move_on(state)
        next_word(root, state, observed)
    end
end

function P.key(key, env)
    if key:release() then return 2 end
    local ctx, root = env.engine.context, env.root
    local state = session(ctx, root)
    if not state then return 2 end
    local pressed = key:repr()
    if state.restore_ascii and ctx.input == "" then
        state.restore_ascii = nil
        ctx:set_option("ascii_mode", true)
    end
    if pressed == "F8" then
        if ctx.input == "" or ctx.input == P.command then
            if ctx:get_option("ascii_mode") then
                state.restore_ascii = true
                ctx:set_option("ascii_mode", false)
            end
            local words = result(root, state, "next")
            if not words or words[6] ~= "ok" then next_word(root, state) end
            if ctx.input == "" then ctx.input = P.command else ctx:refresh_non_confirmed_composition() end
            return 1
        end
        local sorted = result(root, state, "rank")
        local next = result(root, state, "next")
        if (sorted and sorted[6] == "ok" and ctx.input:sub(1, #sorted[5]) == sorted[5])
            or (next and next[6] == "ok" and ctx.input:match("^[a-z][a-z']+$")) then
            state.frame = nil
            ctx:refresh_non_confirmed_composition()
            return 1
        end
        return ctx.input:match("^[a-z][a-z']*$") and 1 or 2
    end
    if ctx.input ~= "" then return 2 end
    if pressed == "Left" or pressed == "Right" or pressed == "Up" or pressed == "Down" or pressed == "Home" or
        pressed == "End" or pressed == "BackSpace" or pressed == "Delete" or pressed == "Escape" or
        pressed:match("^Control%+[avxz]$") or pressed == "Shift+Left" or pressed == "Shift+Right" or pressed == "Shift+Insert" then
        move_on(state)
        return 2
    end
    if ctx:get_option("ascii_mode") then
        if pressed == "space" or pressed == "Return" then
            move_on(state)
            next_word(root, state, {"ascii"})
        elseif pressed:match("^[A-Za-z]$") and not key:ctrl() and not key:alt() then
            move_on(state)
        end
    end
    return 2
end

function P.status(ctx, root)
    local state = session(ctx, root)
    if not state then return "请在 Luma Vault 的输入词库开启联想" end
    local row = result(root, state, "next")
    if row and row[6] == "error" then return "联想暂不可用 · F8 重试" end
    if not state.last_next or os.time() - state.last_next > 3 or row then
        return "这个语境暂无续词"
    end
    return "正在联想 · F8 查看"
end

function P.translate(ctx, segment, root)
    local state = session(ctx, root)
    if state then
        local row = result(root, state, "next")
        if row and row[6] == "ok" and row[9] then
            for i = 9, #row do
                local text = row[i]
                if #text > 0 and #text <= 42 then
                    if row[8] == "1" and text:match("^[A-Za-z]") then text = " " .. text end
                    yield(Candidate("luma_prediction", segment.start, segment._end, text, "本地联想"))
                end
            end
            return
        end
        next_word(root, state)
    end
    yield(Candidate("luma_prediction_status", segment.start, segment._end, "", P.status(ctx, root)))
end

local function publish(candidate)
    if candidate.type == "luma_word" then candidate.comment = "我的词库" end
    yield(candidate)
end

function P.filter(iterator, stream, control, ctx, root)
    local input = ctx.input
    if #input < 2 or #input > 32 or not input:match("^[a-z][a-z']+$") then return false end
    local state = session(ctx, root)
    if not state then return false end
    local first, options, seen = {}, {}, {}
    for candidate in iterator, stream, control do
        first[#first + 1] = candidate
        if candidate.start == 0 and candidate._end == #input and not seen[candidate.text] and eligible(candidate.text) then
            options[#options + 1], seen[candidate.text] = candidate.text, true
        end
        if #first >= 8 then break end
    end
    if #input >= 3 and #options >= 2 and state.rank_sent ~= input and request(root, state, "rank", input, options) then
        state.rank_sent = input
    end
    if not state.frame or state.frame.input ~= input then
        local predicted = result(root, state, "rank")
        local favoured = predicted and predicted[6] == "ok" and input:sub(1, #predicted[5]) == predicted[5] and predicted[9]
        if not favoured or not seen[favoured] then
            predicted = result(root, state, "next")
            favoured = nil
            if predicted and predicted[6] == "ok" then
                for i = 9, #predicted do
                    if seen[predicted[i]] then favoured = predicted[i]; break end
                end
            end
        end
        -- Repeated reads of the menu for the same code keep the numbers stable.
        state.frame = { input = input, word = favoured }
    end
    local place = 1
    while first[place] and first[place].type == "luma_word" and first[place].quality > 1000 do place = place + 1 end
    if state.frame.word then
        for i = place, #first do
            local choice = first[i]
            if choice.start == 0 and choice._end == #input and choice.text == state.frame.word then
                choice.comment = "本地联想"
                table.insert(first, place, table.remove(first, i))
                break
            end
        end
    end
    for _, candidate in ipairs(first) do publish(candidate) end
    for candidate in iterator, stream, control do publish(candidate) end
    return true
end

return P
