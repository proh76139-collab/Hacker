
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using GTA;
using GTA.Math;
using GTA.Native;

public class SmartBodyguard : Script
{
    int squadSize = 3;
    int modeIndex = 0;
    int weaponIndex = 0;
    bool autoHeal = true;
    bool autoSpawn = true;
    bool invincible = false;
    float recallDistance = 80f;

    int menuKey = 118;      // F7
    int modeKey = 119;      // F8
    int spawnKey = 120;     // F9
    int weaponKey = 121;    // F10
    int healKey = 122;      // F11
    int addKey = 116;       // F5
    int removeKey = 115;    // F4
    int dismissKey = 117;   // F6
    int autoHealKey = 45;   // INSERT

    bool showHud = true;
    int lastScan = 0;
    int lastSpawn = 0;

    readonly string[] modes = { "ESCORT", "ASSAULT", "GUARD", "SNIPER", "TANK" };
    readonly string[] weapons = {
        "WEAPON_CARBINE_RIFLE",
        "WEAPON_ASSAULTRIFLE",
        "WEAPON_SMG",
        "WEAPON_PUMPSHOTGUN",
        "WEAPON_HEAVYSNIPER",
        "WEAPON_MINIGUN"
    };

    class GuardInfo
    {
        public int Handle;
        public int Blip;
    }

    readonly List<GuardInfo> guards = new List<GuardInfo>();
    Vector3 anchorPos = Vector3.Zero;
    bool anchorSet = false;

    public SmartBodyguard()
    {
        LoadConfig();
        Tick += OnTick;
        Aborted += OnAborted;
    }

    void LoadConfig()
    {
        try
        {
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            string iniPath = Path.Combine(dir, "SmartBodyguard.ini");
            if (!File.Exists(iniPath))
            {
                string content =
                    "# SmartBodyguard (VK: F4=115 F5=116 F6=117 F7=118 F8=119 F9=120 F10=121 F11=122 INSERT=45)\r\n" +
                    "SquadSize=3\r\nMode=0\r\nWeapon=0\r\nAutoHeal=true\r\nAutoSpawn=true\r\nInvincible=false\r\nRecallDistance=80\r\n" +
                    "MenuKey=118\r\nModeKey=119\r\nSpawnKey=120\r\nWeaponKey=121\r\nHealKey=122\r\n" +
                    "AddKey=116\r\nRemoveKey=115\r\nDismissKey=117\r\nAutoHealKey=45\r\n";
                File.WriteAllText(iniPath, content);
            }
            foreach (string raw in File.ReadAllLines(iniPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                int iv; bool bv; float fv;
                switch (k)
                {
                    case "squadsize": if (int.TryParse(v, out iv)) squadSize = Math.Max(1, Math.Min(6, iv)); break;
                    case "mode": if (int.TryParse(v, out iv)) modeIndex = ((iv % modes.Length) + modes.Length) % modes.Length; break;
                    case "weapon": if (int.TryParse(v, out iv)) weaponIndex = ((iv % weapons.Length) + weapons.Length) % weapons.Length; break;
                    case "autoheal": if (bool.TryParse(v, out bv)) autoHeal = bv; break;
                    case "autospawn": if (bool.TryParse(v, out bv)) autoSpawn = bv; break;
                    case "invincible": if (bool.TryParse(v, out bv)) invincible = bv; break;
                    case "recalldistance": if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) recallDistance = Math.Max(15f, Math.Min(200f, fv)); break;
                    case "menukey": if (int.TryParse(v, out iv)) menuKey = iv; break;
                    case "modekey": if (int.TryParse(v, out iv)) modeKey = iv; break;
                    case "spawnkey": if (int.TryParse(v, out iv)) spawnKey = iv; break;
                    case "weaponkey": if (int.TryParse(v, out iv)) weaponKey = iv; break;
                    case "healkey": if (int.TryParse(v, out iv)) healKey = iv; break;
                    case "addkey": if (int.TryParse(v, out iv)) addKey = iv; break;
                    case "removekey": if (int.TryParse(v, out iv)) removeKey = iv; break;
                    case "dismisskey": if (int.TryParse(v, out iv)) dismissKey = iv; break;
                    case "autohealkey": if (int.TryParse(v, out iv)) autoHealKey = iv; break;
                }
            }
        }
        catch { }
    }

    bool KeyPressed(int vk) { return Function.Call<bool>(Hash.IS_KEYBOARD_KEY_JUST_PRESSED, vk); }

    void OnAborted(object sender, EventArgs e) { DismissAll(); }

    void DismissAll()
    {
        for (int i = guards.Count - 1; i >= 0; i--) DeleteGuard(guards[i]);
        guards.Clear();
    }

    void DeleteGuard(GuardInfo g)
    {
        if (g == null) return;
        try
        {
            if (g.Blip != 0) Function.Call(Hash.REMOVE_BLIP, g.Blip);
            if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, g.Handle))
            {
                Function.Call(Hash.REMOVE_PED_FROM_GROUP, g.Handle);
                Function.Call(Hash.DELETE_PED, g.Handle);
            }
        }
        catch { }
    }

    float Dist(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    Vector3 Fwd(int ped)
    {
        Vector3 f = Function.Call<Vector3>(Hash.GET_ENTITY_FORWARD_VECTOR, ped);
        f.Z = 0f;
        float len = (float)Math.Sqrt(f.X * f.X + f.Y * f.Y);
        if (len < 0.001f) return new Vector3(0f, 1f, 0f);
        return new Vector3(f.X / len, f.Y / len, 0f);
    }

    Vector3 RightOf(Vector3 fwd) { return new Vector3(fwd.Y, -fwd.X, 0f); }

    Vector3 PlayerPos(int playerPed) { return Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, playerPed, true); }

    Vector3 OffsetFromPlayer(int playerPed, float forward, float right)
    {
        Vector3 pos = PlayerPos(playerPed);
        Vector3 f = Fwd(playerPed);
        Vector3 r = RightOf(f);
        return new Vector3(
            pos.X + f.X * forward + r.X * right,
            pos.Y + f.Y * forward + r.Y * right,
            pos.Z
        );
    }

    void OnTick(object sender, EventArgs e)
    {
        int now = Function.Call<int>(Hash.GET_GAME_TIMER);
        int playerId = Function.Call<int>(Hash.PLAYER_ID);
        int playerPed = Function.Call<int>(Hash.PLAYER_PED_ID);
        if (playerPed == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, playerPed)) return;

        bool playerDead = Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, playerPed, true);

        if (KeyPressed(menuKey)) showHud = !showHud;
        if (KeyPressed(modeKey)) { modeIndex = (modeIndex + 1) % modes.Length; ApplyLoadout(); }
        if (KeyPressed(weaponKey)) { weaponIndex = (weaponIndex + 1) % weapons.Length; ApplyLoadout(); }
        if (KeyPressed(addKey)) { if (squadSize < 6) { squadSize++; if (guards.Count < squadSize) SpawnOne(playerPed, playerId); } }
        if (KeyPressed(removeKey))
        {
            if (squadSize > 1)
            {
                squadSize--;
                if (guards.Count > squadSize)
                {
                    DeleteGuard(guards[guards.Count - 1]);
                    guards.RemoveAt(guards.Count - 1);
                }
            }
        }
        if (KeyPressed(dismissKey)) DismissAll();
        if (KeyPressed(autoHealKey)) autoHeal = !autoHeal;
        if (KeyPressed(healKey)) HealAndRefresh(playerPed);
        if (KeyPressed(spawnKey))
        {
            if (guards.Count < squadSize) SpawnMissing(playerPed, playerId);
            else RecallAll(playerPed);
        }

        if (!playerDead)
        {
            for (int i = guards.Count - 1; i >= 0; i--)
            {
                int h = guards[i].Handle;
                if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h) ||
                    Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, h, true))
                {
                    DeleteGuard(guards[i]);
                    guards.RemoveAt(i);
                }
            }

            if (autoSpawn && guards.Count < squadSize && now - lastSpawn > 900)
            {
                lastSpawn = now;
                SpawnOne(playerPed, playerId);
            }

            if (now - lastScan > 350)
            {
                lastScan = now;
                SmartUpdate(playerPed, playerId);
            }
        }

        DrawHud(playerPed);
    }

    void SpawnOne(int playerPed, int playerId)
    {
        if (guards.Count >= 6) return;

        uint modelHash = (uint)Function.Call<int>(Hash.GET_HASH_KEY, "s_m_y_swat_01");
        if (!Function.Call<bool>(Hash.IS_MODEL_IN_CDIMAGE, modelHash) ||
            !Function.Call<bool>(Hash.IS_MODEL_VALID, modelHash))
        {
            modelHash = (uint)Function.Call<int>(Hash.GET_HASH_KEY, "s_m_m_highsec_01");
        }

        Function.Call(Hash.REQUEST_MODEL, modelHash);
        int tries = 0;
        while (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, modelHash) && tries < 40)
        {
            Thread.Sleep(10);
            tries++;
        }
        if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, modelHash)) return;

        int idx = guards.Count;
        float side = (idx - (squadSize - 1) * 0.5f) * 1.3f;
        Vector3 pos = OffsetFromPlayer(playerPed, -1.5f, side);
        float heading = Function.Call<float>(Hash.GET_ENTITY_HEADING, playerPed);

        int ped = Function.Call<int>(Hash.CREATE_PED, 1, modelHash, pos.X, pos.Y, pos.Z, heading, false, false);
        Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, modelHash);
        if (ped == 0 || !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, ped)) return;

        int blip = Function.Call<int>(Hash.ADD_BLIP_FOR_ENTITY, ped);
        Function.Call(Hash.SET_BLIP_COLOUR, blip, 2);
        Function.Call(Hash.SET_BLIP_SCALE, blip, 0.55f);

        guards.Add(new GuardInfo { Handle = ped, Blip = blip });
        SetupGuard(ped, playerPed, playerId);
        if (!anchorSet) { anchorPos = pos; anchorSet = true; }
    }

    void SpawnMissing(int playerPed, int playerId)
    {
        int need = squadSize - guards.Count;
        for (int i = 0; i < need; i++) SpawnOne(playerPed, playerId);
    }

    void SetupGuard(int ped, int playerPed, int playerId)
    {
        int mode = modeIndex;
        int maxHp = 400;
        int acc = 80;
        string weaponName = weapons[weaponIndex];

        if (mode == 1) { maxHp = 500; acc = 90; }
        else if (mode == 2) { maxHp = 450; acc = 85; }
        else if (mode == 3) { maxHp = 350; acc = 100; weaponName = "WEAPON_HEAVYSNIPER"; }
        else if (mode == 4) { maxHp = 1500; acc = 100; weaponName = "WEAPON_MINIGUN"; }

        Function.Call(Hash.SET_PED_MAX_HEALTH, ped, maxHp);
        Function.Call(Hash.SET_ENTITY_HEALTH, ped, maxHp, 0);
        Function.Call(Hash.SET_PED_ARMOUR, ped, 100);
        Function.Call(Hash.SET_ENTITY_INVINCIBLE, ped, invincible);
        Function.Call(Hash.SET_PED_SUFFERS_CRITICAL_HITS, ped, false);
        Function.Call(Hash.SET_PED_ACCURACY, ped, acc);
        Function.Call(Hash.SET_PED_COMBAT_ABILITY, ped, 2);
        Function.Call(Hash.SET_PED_COMBAT_RANGE, ped, mode == 3 ? 3 : 2);
        Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, ped, 2);
        Function.Call(Hash.SET_PED_FLEE_ATTRIBUTES, ped, 0, false);
        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 46, true);
        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 1, true);
        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, ped, 5, true);
        Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, ped, true);
        Function.Call(Hash.SET_PED_CAN_BE_TARGETTED, ped, false);
        Function.Call(Hash.SET_PED_CAN_BE_TARGETTED_BY_PLAYER, ped, playerId, false);
        Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, ped, false, false);

        int rel = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, playerPed);
        Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, ped, rel);

        int group = Function.Call<int>(Hash.GET_PLAYER_GROUP, playerId);
        Function.Call(Hash.SET_PED_AS_GROUP_MEMBER, ped, group);

        uint wHash = (uint)Function.Call<int>(Hash.GET_HASH_KEY, weaponName);
        Function.Call(Hash.GIVE_WEAPON_TO_PED, ped, wHash, 9999, false, true);
        Function.Call(Hash.SET_CURRENT_PED_WEAPON, ped, wHash, true);

        if (mode == 4)
        {
            uint rpg = (uint)Function.Call<int>(Hash.GET_HASH_KEY, "WEAPON_RPG");
            Function.Call(Hash.GIVE_WEAPON_TO_PED, ped, rpg, 50, false, false);
        }
    }

    void ApplyLoadout()
    {
        int playerId = Function.Call<int>(Hash.PLAYER_ID);
        int playerPed = Function.Call<int>(Hash.PLAYER_PED_ID);
        foreach (var g in guards)
        {
            if (Function.Call<bool>(Hash.DOES_ENTITY_EXIST, g.Handle))
                SetupGuard(g.Handle, playerPed, playerId);
        }
    }

    void HealAndRefresh(int playerPed)
    {
        Vector3 pPos = PlayerPos(playerPed);
        foreach (var g in guards)
        {
            int h = g.Handle;
            if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h)) continue;
            int maxHp = modeIndex == 4 ? 1500 : modeIndex == 3 ? 350 : 500;
            Function.Call(Hash.SET_PED_MAX_HEALTH, h, maxHp);
            Function.Call(Hash.SET_ENTITY_HEALTH, h, maxHp, 0);
            Function.Call(Hash.SET_PED_ARMOUR, h, 100);
            Vector3 gp = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, h, true);
            if (Dist(gp, pPos) > 25f)
            {
                Vector3 np = OffsetFromPlayer(playerPed, -1.5f, (float)(new Random().NextDouble() - 0.5) * 4f);
                Function.Call(Hash.SET_ENTITY_COORDS, h, np.X, np.Y, np.Z, false, false, false, true);
            }
        }
    }

    void RecallAll(int playerPed)
    {
        for (int i = 0; i < guards.Count; i++)
        {
            int h = guards[i].Handle;
            if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h)) continue;
            float side = (i - (guards.Count - 1) * 0.5f) * 1.3f;
            Vector3 np = OffsetFromPlayer(playerPed, -1.5f, side);
            Function.Call(Hash.SET_ENTITY_COORDS, h, np.X, np.Y, np.Z, false, false, false, true);
        }
    }

    void SmartUpdate(int playerPed, int playerId)
    {
        Vector3 pPos = PlayerPos(playerPed);
        if (!anchorSet) { anchorPos = pPos; anchorSet = true; }
        if (modeIndex != 2) anchorPos = pPos;

        bool playerInVeh = Function.Call<bool>(Hash.IS_PED_IN_ANY_VEHICLE, playerPed, false);
        int playerVeh = playerInVeh ? Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN, playerPed, false) : 0;

        int aimTarget = 0;
        try
        {
            OutputArgument outArg = new OutputArgument();
            bool found = Function.Call<bool>(Hash.GET_ENTITY_PLAYER_IS_FREE_AIMING_AT, playerId, outArg);
            if (found)
            {
                int h = outArg.GetResult<int>();
                if (h != 0 &&
                    Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h) &&
                    !Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, h, true) &&
                    !Function.Call<bool>(Hash.IS_PED_A_PLAYER, h))
                    aimTarget = h;
            }
        }
        catch { }

        List<int> hostiles = new List<int>();
        try
        {
            Ped[] nearby = World.GetNearbyPeds(pPos, 65f);
            foreach (Ped p in nearby)
            {
                if (p == null) continue;
                int h = p.Handle;
                if (h == playerPed || !p.Exists() || p.IsPlayer || p.IsDead) continue;
                bool isGuard = false;
                foreach (var g in guards) if (g.Handle == h) { isGuard = true; break; }
                if (isGuard) continue;

                int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, h, playerPed);
                bool hostile = rel >= 4
                    || Function.Call<bool>(Hash.IS_PED_IN_COMBAT, h, playerPed)
                    || Function.Call<bool>(Hash.IS_PED_IN_COMBAT, playerPed, h)
                    || Function.Call<bool>(Hash.IS_PED_SHOOTING, h);
                if (hostile) hostiles.Add(h);
            }
        }
        catch { }

        for (int i = 0; i < guards.Count; i++)
        {
            int h = guards[i].Handle;
            if (!Function.Call<bool>(Hash.DOES_ENTITY_EXIST, h)) continue;
            if (Function.Call<bool>(Hash.IS_PED_DEAD_OR_DYING, h, true)) continue;

            if (autoHeal)
            {
                int curHp = Function.Call<int>(Hash.GET_ENTITY_HEALTH, h);
                int maxHp = modeIndex == 4 ? 1500 : modeIndex == 3 ? 350 : 500;
                if (curHp < maxHp * 0.6f)
                {
                    Function.Call(Hash.SET_ENTITY_HEALTH, h, maxHp, 0);
                    Function.Call(Hash.SET_PED_ARMOUR, h, 100);
                }
            }

            Vector3 gp = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, h, true);
            float dist = Dist(gp, pPos);

            if (playerInVeh && playerVeh != 0)
            {
                bool inSameVeh = Function.Call<bool>(Hash.IS_PED_IN_VEHICLE, h, playerVeh, false);
                if (!inSameVeh && dist > 25f)
                {
                    int seat = -1;
                    for (int s = 0; s < 4; s++)
                    {
                        if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, playerVeh, s)) { seat = s; break; }
                    }
                    if (seat >= 0)
                    {
                        Function.Call(Hash.SET_PED_INTO_VEHICLE, h, playerVeh, seat);
                    }
                    else if (dist > 70f)
                    {
                        Function.Call(Hash.SET_ENTITY_COORDS, h, pPos.X + 1.5f, pPos.Y + 1.5f, pPos.Z, false, false, false, true);
                    }
                }
            }
            else
            {
                if (dist > recallDistance)
                {
                    float side = (i - (guards.Count - 1) * 0.5f) * 1.3f;
                    Vector3 np = OffsetFromPlayer(playerPed, -1.5f, side);
                    Function.Call(Hash.SET_ENTITY_COORDS, h, np.X, np.Y, np.Z, false, false, false, true);
                }
                else if (modeIndex == 2 && Dist(gp, anchorPos) > 15f)
                {
                    Function.Call(Hash.SET_ENTITY_COORDS, h, anchorPos.X, anchorPos.Y, anchorPos.Z, false, false, false, true);
                }
            }

            int target = 0;
            if (aimTarget != 0)
            {
                target = aimTarget;
            }
            else if ((modeIndex == 1 || modeIndex == 4) && hostiles.Count > 0)
            {
                float bestDist = float.MaxValue;
                foreach (int enemy in hostiles)
                {
                    Vector3 ep = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, enemy, true);
                    float d = Dist(ep, gp);
                    if (d < bestDist) { bestDist = d; target = enemy; }
                }
            }
            else if (hostiles.Count > 0 && (modeIndex == 0 || modeIndex == 3))
            {
                bool playerCombat = Function.Call<bool>(Hash.IS_PED_IN_COMBAT, playerPed, 0);
                if (playerCombat)
                {
                    float bestDist = float.MaxValue;
                    foreach (int enemy in hostiles)
                    {
                        Vector3 ep = Function.Call<Vector3>(Hash.GET_ENTITY_COORDS, enemy, true);
                        float d = Dist(ep, gp);
                        if (d < bestDist) { bestDist = d; target = enemy; }
                    }
                }
            }

            if (target != 0)
                Function.Call(Hash.TASK_COMBAT_PED, h, target, 0, 16);
        }
    }

    void DrawRect(float x, float y, float w, float h, int r, int g, int b, int a)
    {
        Function.Call(Hash.DRAW_RECT, x, y, w, h, r, g, b, a);
    }

    void DrawText(string text, float x, float y, float scale, int r, int g, int b, int a)
    {
        Function.Call(Hash.SET_TEXT_FONT, 4);
        Function.Call(Hash.SET_TEXT_SCALE, scale, scale);
        Function.Call(Hash.SET_TEXT_COLOUR, r, g, b, a);
        Function.Call(Hash.SET_TEXT_OUTLINE);
        Function.Call(Hash.SET_TEXT_DROP_SHADOW);
        Function.Call(Hash.SET_TEXT_JUSTIFICATION, 0);
        Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
        Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
        Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y, 0);
    }

    void DrawHud(int playerPed)
    {
        if (!showHud) return;
        float x = 0.01f;
        float y = 0.20f;
        float w = 0.27f;
        int lines = 9;
        float lineH = 0.021f;
        float h = 0.012f + lines * lineH;

        DrawRect(x + w / 2f, y + h / 2f, w, h, 0, 10, 8, 190);
        DrawRect(x + w / 2f, y + 0.001f, w, 0.002f, 0, 255, 156, 220);

        float tx = x + 0.008f;
        float ty = y + 0.006f;

        DrawText("SMART BODYGUARD v1.0", tx, ty, 0.30f, 0, 255, 156, 255); ty += lineH;
        string status = "SQUAD " + guards.Count + "/" + squadSize + " | MODE " + modes[modeIndex] + " | " + weapons[weaponIndex].Replace("WEAPON_", "");
        DrawText(status, tx, ty, 0.24f, 255, 176, 0, 255); ty += lineH;
        DrawText("F7 HUD | F8 Mode | F9 Spawn/Recall", tx, ty, 0.21f, 220, 255, 235, 230); ty += lineH;
        DrawText("F10 Weapon | F11 Heal | F5+ F4- | F6 Dismiss", tx, ty, 0.21f, 220, 255, 235, 230); ty += lineH;
        DrawText("INSERT AutoHeal: " + (autoHeal ? "ON" : "OFF") + " | INV: " + (invincible ? "ON" : "OFF"), tx, ty, 0.21f, 220, 255, 235, 230); ty += lineH;
        DrawText("AutoSpawn: " + (autoSpawn ? "ON" : "OFF") + " | Recall: " + recallDistance.ToString("0") + "m", tx, ty, 0.21f, 220, 255, 235, 230); ty += lineH;
        DrawText("Aim at enemy: squad locks target", tx, ty, 0.20f, 150, 220, 180, 220); ty += lineH;
        DrawText("TANK = minigun+RPG | SNIPER = heavy", tx, ty, 0.20f, 150, 220, 180, 220); ty += lineH;
        DrawText("ini: scripts/SmartBodyguard.ini", tx, ty, 0.20f, 150, 220, 180, 220);
    }
}
