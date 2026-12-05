-- Infinite Ammo/Charges: after a weapon shot spends ammo, refill its magazine to full size.
-- Reserve ammo is never touched.
-- Scope is set in ..\config.txt:  scope=all      (every weapon with this ammo component)
--                                 scope=gladius  (Lazarus Gladius only)

local HOOK = "/Script/Cronos.BTWeaponModeAmmoComponent:NotifyOnWeaponModeAmmoConsumed"
local CONFIG = "ue4ss/Mods/InfiniteAmmoCharges/config.txt"
local POLL_MS = 2000
local LOG_LIMIT = 10

local hooked = false
local busy = false
local logged = 0
local scope = "all"

local function log(s)
    if logged < LOG_LIMIT then
        logged = logged + 1
        print("[InfiniteAmmoCharges] " .. s .. "\n")
    end
end

-- Reads scope=... from config.txt. Anything unrecognised falls back to "all".
local function loadScope()
    local f = io.open(CONFIG, "r")
    if not f then return end
    for line in f:lines() do
        local value = string.match(line, "^%s*scope%s*=%s*(%S+)")
        if value == "gladius" or value == "all" then scope = value end
    end
    f:close()
end

-- Hook callbacks pass a wrapper (userdata with :get()). Return the underlying UObject.
local function unwrap(p)
    if type(p) == "userdata" then
        local ok, o = pcall(function() return p:get() end)
        if ok and o ~= nil then return o end
    end
    return p
end

local function fill(comp)
    if busy then return end
    busy = true
    local ok, err = pcall(function()
        if scope == "gladius" then
            local okName, full = pcall(function() return comp:GetFullName() end)
            if not okName or not string.find(tostring(full), "GenesisGladiusContainer", 1, true) then
                return
            end
        end
        local size = comp:GetMagazineSize()
        comp:SetAmmoInMagazine(size, true)
        log("magazine set to " .. tostring(size) .. " (scope=" .. scope .. ")")
    end)
    if not ok then log("error: " .. tostring(err)) end
    busy = false
end

loadScope()
print("[InfiniteAmmoCharges] loaded. scope=" .. scope .. ". Waiting for the ammo component.\n")

LoopAsync(POLL_MS, function()
    ExecuteInGameThread(function()
        if hooked then return end
        local ok = pcall(RegisterHook, HOOK,
            function(self, ...) end,
            function(self, ...) fill(unwrap(self)) end)
        if ok then
            hooked = true
            print("[InfiniteAmmoCharges] hook registered on NotifyOnWeaponModeAmmoConsumed\n")
        end
    end)
    return hooked
end)
