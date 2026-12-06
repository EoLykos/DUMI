-- DirectionalSprintBoost: speeds up walking and sprinting when you move in the direction the camera faces.
-- Strafing and diagonal movement keep the normal speed.
-- Settings are in ..\config.txt: separate walk and sprint boosts for the base game and the Lazarus DLC.
--
-- How it works: the game has its own speed multiplier (CharacterPlayMovementComponent:SetSpeedMultiplier).
-- The game applies that value twice (speed = base x multiplier x multiplier), so to get a boost of B the mod
-- sets the multiplier to the square root of B. Writing MaxWalkSpeed directly does not work, because the game
-- resets it every frame.
--
-- Profiles: the Lazarus DLC uses its own character class (GenesisCharacterPlay_BP_C), so the mod picks the
-- base or Lazarus settings from the class name when the character loads.
--
-- Direction: the camera yaw stays steady while the character turns, and the travel direction is where the
-- character is actually moving. If they differ by no more than `angle`, the movement counts as forward.

local CONFIG = "ue4ss/Mods/DirectionalSprintBoost/config.txt"
-- Keep this slow. Running the loop every frame (16 ms) crashed the game: UE4SS ran out of callback slots.
local POLL_MS = 150
local MIN_SPEED = 20.0     -- below this the character counts as standing still
local LOG_LIMIT = 400
local BASE_SPRINT_SPEED = 300.0
local BASE_WALK_SPEED = 135.0
local SPRINT_GUESS_SPEED = (BASE_SPRINT_SPEED + BASE_WALK_SPEED) / 2  -- used only if IsSprinting() cannot be read

local profiles = {
    base    = { walk = 1.4, sprint = 1.4 },
    lazarus = { walk = 1.0, sprint = 1.15 },
}
local angleLimit = 30.0    -- the boost turns on when travel is within this many degrees of the camera
local angleExit = 31.0     -- once boosted, it stays on until the angle passes this (a W+A or W+D diagonal is about 45)
local NO_DATA_HOLD = math.floor(1000 / POLL_MS)  -- about 1 second of missing readings before the boost drops

local profileName = "base" -- set when the character loads
local boostedNow = false   -- true while the direction rule says "forward"
local lastSetMult = nil    -- the last multiplier value this mod set
local noDataPolls = 0      -- polls in a row without a usable direction reading
local logged = 0
local errorShown = false
local sprintNoteShown = false

local function log(s)
    if logged < LOG_LIMIT then
        logged = logged + 1
        print("[DirectionalSprintBoost] " .. s .. "\n")
    end
end

local function loadConfig()
    local f = io.open(CONFIG, "r")
    if not f then
        log("config.txt not found, using the built-in defaults")
        return
    end
    for line in f:lines() do
        local key, value = string.match(line, "^%s*([%a_]+)%s*=%s*([%d%.]+)")
        local n = tonumber(value)
        if key and n then
            local inRange = n >= 1.0 and n <= 3.0
            if key == "base_walk" and inRange then profiles.base.walk = n end
            if key == "base_sprint" and inRange then profiles.base.sprint = n end
            if key == "lazarus_walk" and inRange then profiles.lazarus.walk = n end
            if key == "lazarus_sprint" and inRange then profiles.lazarus.sprint = n end
            if key == "angle" and n > 0 and n < 90 then angleLimit = n end
            if key == "angle_exit" and n > 0 and n < 90 then angleExit = n end
        end
    end
    f:close()
    if angleExit < angleLimit then angleExit = angleLimit end
    log(string.format("loaded: base walk %.2f sprint %.2f, lazarus walk %.2f sprint %.2f, angle %.0f, exit %.0f",
        profiles.base.walk, profiles.base.sprint, profiles.lazarus.walk, profiles.lazarus.sprint, angleLimit, angleExit))
end

local function num(v)
    local ok, n = pcall(function() return tonumber(v) end)
    if ok then return n end
    return nil
end

local function near(a, b, tol)
    return a ~= nil and b ~= nil and math.abs(a - b) <= tol
end

-- Wraps an angle in degrees into the range -180 to 180.
local function wrap(d)
    while d > 180 do d = d - 360 end
    while d < -180 do d = d + 360 end
    return d
end

loadConfig()

-- Cached references. FindFirstOf is slow, so it only runs when the cached objects stop being valid.
local cachedPc = nil
local cachedMove = nil
local cachedPawn = nil

local function getRefs()
    if cachedPc and cachedPc:IsValid() and cachedMove and cachedMove:IsValid()
        and cachedPawn and cachedPawn:IsValid() then
        return cachedPc, cachedMove
    end
    cachedPc, cachedMove, cachedPawn = nil, nil, nil
    -- A new character (level load, respawn, switching to the DLC) starts at the game's normal multiplier.
    boostedNow, lastSetMult, noDataPolls = false, nil, 0
    local pc = FindFirstOf("PlayerController")
    if not pc or not pc:IsValid() then return nil end
    local pawn = pc.Pawn
    if not pawn or not pawn:IsValid() then return nil end
    local move = pawn.CharacterMovement
    if not move or not move:IsValid() then return nil end
    cachedPc, cachedMove, cachedPawn = pc, move, pawn

    local okName, className = pcall(function() return pawn:GetClass():GetFullName() end)
    if okName and className and string.find(className, "GenesisCharacterPlay", 1, true) then
        profileName = "lazarus"
    else
        profileName = "base"
    end
    log("character loaded, using the " .. profileName .. " profile (" .. tostring(className) .. ")")
    return pc, move
end

-- True while the character is sprinting. If the game call cannot be read, estimate from the unboosted speed.
local function isSprinting(move, speed, currentMult)
    local ok, r = pcall(function() return move:IsSprinting() end)
    if ok and type(r) == "boolean" then return r end
    if not sprintNoteShown then
        sprintNoteShown = true
        log("IsSprinting() was not readable (" .. tostring(ok and type(r) or r) .. "), estimating from speed instead")
    end
    if not speed or not currentMult or currentMult <= 0 then return false end
    return (speed / (currentMult * currentMult)) > SPRINT_GUESS_SPEED
end

LoopAsync(POLL_MS, function()
    ExecuteInGameThread(function()
        local ok, err = pcall(function()
            local pc, move = getRefs()
            if not pc or not move then return end

            local current = num(move.SpeedMultiplier)
            if not current then return end

            -- If something else (the game, for an effect) changed the multiplier, leave it alone.
            local ours = near(current, 1.0, 0.001) or (lastSetMult ~= nil and near(current, lastSetMult, 0.001))
            if not ours then
                boostedNow, lastSetMult, noDataPolls = false, nil, 0
                return
            end

            -- Read the character's travel direction and speed.
            local vel = move.Velocity
            local vx, vy = num(vel and vel.X), num(vel and vel.Y)
            local speed = (vx and vy) and math.sqrt(vx * vx + vy * vy) or nil
            local camYaw = num(pc.ControlRotation and pc.ControlRotation.Yaw)

            local wantBoost = false
            local missing, travel, diff, usedLimit = nil, nil, nil, angleLimit
            if not speed then
                missing = "velocity"
            elseif not camYaw then
                missing = "camera yaw"
            elseif speed <= MIN_SPEED then
                missing = "low speed"
            else
                travel = math.deg(math.atan(vy, vx))
                diff = math.abs(wrap(travel - camYaw))
                -- Hysteresis: turn on within angleLimit, stay on until angleExit.
                usedLimit = boostedNow and math.max(angleExit, angleLimit) or angleLimit
                wantBoost = diff <= usedLimit
            end

            -- A short gap in the readings keeps the current state. Only a longer gap switches the boost off.
            if missing then
                noDataPolls = noDataPolls + 1
                if boostedNow and noDataPolls <= NO_DATA_HOLD then wantBoost = true end
            else
                noDataPolls = 0
            end

            -- Pick the multiplier: walk or sprint boost from the active profile, only while going forward.
            local value = 1.0
            local sprinting = false
            if wantBoost then
                sprinting = isSprinting(move, speed, current)
                local p = profiles[profileName]
                value = math.sqrt(sprinting and p.sprint or p.walk)
            end

            boostedNow = wantBoost

            if not near(value, current, 0.0005) then
                move:SetSpeedMultiplier(value)
                lastSetMult = value
                local what = (value > 1.0005) and (sprinting and "boosted sprint" or "boosted walk") or "normal"
                if diff then
                    log(string.format("%s (multiplier %.3f, travel %.1f, cam %.1f, angle %.1f, limit %.0f)",
                        what, value, travel, camYaw, diff, usedLimit))
                else
                    log(string.format("%s (multiplier %.3f, missing %s, speed %s)",
                        what, value, tostring(missing), speed and string.format("%.1f", speed) or "nil"))
                end
            end
        end)
        if not ok and not errorShown then
            errorShown = true
            log("error (shown once): " .. tostring(err))
        end
    end)
    return false
end)

log("started. Forward movement is boosted using the base or Lazarus profile; strafing and diagonals stay normal.")
