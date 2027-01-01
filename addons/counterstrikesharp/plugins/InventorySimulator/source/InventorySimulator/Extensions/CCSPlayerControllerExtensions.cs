/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Ian Lucas. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/

using System.Collections.Concurrent;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace InventorySimulator;

public static class CCSPlayerControllerExtensions
{
    private static readonly ConcurrentDictionary<
        uint,
        CCSPlayerControllerState
    > _controllerStateManager = [];

    private const float UseTapMaxDuration = 0.25f;

    public static IEnumerable<CCSPlayerControllerState> GetAllStates() =>
        _controllerStateManager.Values;

    extension(CCSPlayerController self)
    {
        public CCSPlayerControllerState GetState()
        {
            return _controllerStateManager.GetOrAdd(self.Index, _ => new(self.SteamID));
        }

        public void Revalidate()
        {
            if (self.GetState().SteamID != self.SteamID)
                self.RemoveState();
        }

        public void RemoveState()
        {
            var controllerState = self.GetState();
            controllerState.DisposeUseCmdTimer();
            controllerState.ClearEconItemView();
            _controllerStateManager.TryRemove(self.Index, out var _);
        }

        public void HandleConnect()
        {
            PlayerHelper.Observe(self);
            self.Revalidate();
            self.RefreshInventory();
        }

        public async void RefreshInventory(bool force = false)
        {
            var state = self.GetState();
            if (!force)
            {
                await self.FetchInventory();
                Server.NextWorldUpdate(() =>
                {
                    if (self.IsValid && self.SteamID == state.SteamID && self.GetState() == state)
                        self.HandleInventoryLoad();
                });
                return;
            }
            var oldInventory = self.GetState().Inventory;
            await self.FetchInventory(force: true);
            Server.NextWorldUpdate(() =>
            {
                if (self.IsValid && self.SteamID == state.SteamID && self.GetState() == state)
                {
                    self.PrintToChat(
                        Runtime.Plugin.Localizer["invsim.ws_completed", Rules.GetChatPrefix()]
                    );
                    self.HandleInventoryLoad();
                    self.HandlePostRefreshInventory(oldInventory);
                }
            });
        }

        public ulong InventoryRequestId()
        {
            var id = self.AuthorizedSteamID?.SteamId64 ?? self.SteamID;
            return (uint)id == (uint)self.SteamID ? id : 0;
        }

        public async Task FetchInventory(bool force = false)
        {
            var controllerState = self.GetState();
            if (!force && controllerState.Inventory != null)
                return;
            if (controllerState.IsFetching)
                return;
            var id = self.InventoryRequestId();
            if (id == 0 || self.SteamID != controllerState.SteamID)
                return;
            controllerState.IsFetching = true;
            try
            {
                var response = await Api.FetchEquippedAsync(id);
                if (response != null)
                {
                    var inventory = new PlayerInventory(response);
                    inventory.InitializeWearOverrides();
                    controllerState.WsUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    controllerState.FetchedFor = id;
                    controllerState.Inventory = inventory;
                }
            }
            finally
            {
                controllerState.IsFetching = false;
                controllerState.TriggerPostFetch();
            }
        }

        public void HandleInventoryLoad()
        {
            InventoryTrace.Snapshot(self, "load");
            var inventory = self.InventoryServices?.Inventory;
            if (inventory?.IsValid == true)
                inventory.SendInventoryUpdateEvent();
            if (self.GetState().AwaitingSpawnInventory && self.GetState().Inventory != null)
                self.QueueSpawnCosmetics(late: true);
        }

        public void HandlePostRefreshInventory(PlayerInventory? oldInventory)
        {
            var inventory = self.GetState().Inventory;
            if (inventory != null && ConVars.IsWsImmediately.Value)
            {
                self.RegiveAgent(inventory, oldInventory);
                self.RegiveGloves(inventory, oldInventory);
                self.RegiveWeapons(inventory, oldInventory);
                self.RegivePet(inventory, oldInventory);
            }
        }

        public void HandleSpawn()
        {
            PlayerHelper.Observe(self);
            if (self.SteamID != 0 && self.GetState().SteamID != self.SteamID)
                self.HandleConnect();
            var state = self.GetState();
            // A listen host can finish authentication between the connect and spawn events.
            if (state.Inventory == null && !state.IsFetching && self.TeamNum is 2 or 3 &&
                !self.IsHLTV && self.InventoryRequestId() != 0)
                self.RefreshInventory();
            InventoryTrace.Snapshot(self, "spawn");
            self.QueueSpawnCosmetics();
            if (!state.VerificationScheduled && self.TeamNum is 2 or 3 && !self.IsHLTV)
            {
                state.VerificationScheduled = true;
                var slot = self.Slot;
                var handle = self.EntityHandle.Raw;
                var remaining = 15;
                void CheckIdentity()
                {
                    var current = Utilities.GetPlayerFromSlot(slot);
                    if (current?.IsValid != true || current.IsBot || current.IsHLTV ||
                        current.EntityHandle.Raw != handle || current.GetState() != state)
                        return;
                    if (current.InventoryRequestId() == 0)
                    {
                        // Poll only local identity while Steam is starting. Never request a mismatched account.
                        if (remaining-- > 0)
                            Runtime.Plugin.AddTimer(2f, CheckIdentity, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
                        else
                            state.VerificationScheduled = false;
                        return;
                    }
                    current.VerifyInventory(state);
                }
                Runtime.Plugin.AddTimer(12f, CheckIdentity, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            }
            var id = self.SteamID;
            Runtime.Plugin.AddTimer(2f, () =>
            {
                if (self.IsValid && self.SteamID == id)
                    InventoryTrace.Snapshot(self, "spawn+2s");
            }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            Server.NextWorldUpdate(() =>
            {
                if (!self.IsValid)
                    return;
                self.RespawnPet();
            });
        }

        private async void VerifyInventory(CCSPlayerControllerState state)
        {
            InventoryTrace.Snapshot(self, "verify");
            if (self.SteamID != state.SteamID)
            {
                self.HandleConnect();
                self.QueueSpawnCosmetics();
                return;
            }
            var old = state.Inventory;
            var slot = self.Slot;
            if (state.IsFetching || Inventories.Has(state.SteamID) ||
                (old?.MusicKit?.MusicId > 0 && old.Agents.GetValueOrDefault(self.TeamNum)?.Def > 0 &&
                 state.FetchedFor == self.InventoryRequestId()))
                return;
            await self.FetchInventory(force: true);
            Server.NextWorldUpdate(() =>
            {
                var current = Utilities.GetPlayerFromSlot(slot);
                if (current?.IsValid != true || current.IsBot || current.GetState() != state ||
                    current.SteamID != state.SteamID || state.Inventory == old)
                    return;
                state.AwaitingSpawnInventory = true;
                current.HandleInventoryLoad();
            });
        }

        private void QueueSpawnCosmetics(bool late = false)
        {
            var state = self.GetState();
            state.AwaitingSpawnInventory = state.Inventory == null;
            if (state.AwaitingSpawnInventory || self.SteamID == 0 || self.IsHLTV)
                return;
            var pawnId = self.PlayerPawn.Raw;
            var team = self.TeamNum;
            if (team is not (2 or 3))
                return;
            Runtime.Plugin.AddTimer(0.35f, () =>
            {
                if (!self.IsValid || self.IsBot || self.SteamID != state.SteamID ||
                    self.TeamNum != team || self.PlayerPawn.Raw != pawnId || !self.PawnIsAlive ||
                    self.GetState() != state || state.Inventory is not { } data ||
                    self.InventoryServices is not { } services ||
                    self.PlayerPawn.Value is not { IsValid: true } pawn)
                    return;

                var inv = services.Inventory;
                var missingOwner = !inv.IsValid || PlayerHelper.GetPlayerFromSteamId(inv.SteamID)?.Slot != self.Slot;
                var glove = data.GetGloves(team, ConVars.IsFallbackTeam.Value);
                var agent = data.Agents.GetValueOrDefault(team);
                var expected = ConVars.MinModels.Value == 0 && agent?.Def is ushort def
                    ? AgentModels.Get(team, def) : null;
                var changedModel = false;
                if (expected != null)
                {
                    var current = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName;
                    if (!string.Equals(current?.Replace('\\', '/'), expected, StringComparison.OrdinalIgnoreCase))
                    {
                        pawn.SetModel(expected);
                        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
                        changedModel = true;
                        InventoryTrace.Snapshot(self, "agent-retry");
                    }
                }
                else if (agent != null && (missingOwner || late))
                    self.RegiveAgent(data, null);

                var hands = pawn.EconGloves;
                if (glove?.Def is > 0 && !state.HasEquippedGloves(team, hands, glove))
                {
                    hands.AttributeList.Attributes.RemoveAll();
                    hands.ApplyAttributes(glove, loadout_slot_t.LOADOUT_SLOT_CLOTHING_HANDS, state.SteamID);
                    foreach (var (name, value) in glove.GetAttributes())
                        hands.AttributeList.SetOrAddAttributeValueByName(name, value);
                    Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_EconGloves");
                    pawn.AcceptInput("SetBodygroup", value: "first_or_third_person,0");
                    var gloveId = hands.ItemID;
                    var slot = self.Slot;
                    Runtime.Plugin.AddTimer(0.2f, () =>
                    {
                        var current = Utilities.GetPlayerFromSlot(slot);
                        if (current?.IsValid == true && current.GetState() == state &&
                            current.PlayerPawn.Raw == pawnId && current.TeamNum == team &&
                            current.PlayerPawn.Value is { IsValid: true } active &&
                            active.EconGloves.ItemID == gloveId)
                            active.SyncGlovesBodygroup();
                    }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
                    InventoryTrace.Snapshot(self, "glove-retry");
                }
                else if (changedModel)
                    pawn.SyncGlovesBodygroup();
                if (data.MusicKit?.MusicId is int music && music is > 0 and <= ushort.MaxValue &&
                    (services.MusicID != music || self.MusicKitID != music))
                {
                    services.MusicID = (ushort)music;
                    self.MusicKitID = music;
                    Utilities.SetStateChanged(self, "CCSPlayerController", "m_pInventoryServices");
                    Utilities.SetStateChanged(self, "CCSPlayerController", "m_iMusicKitID");
                    InventoryTrace.Snapshot(self, "music-retry");
                }
            }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
        }

        public bool IsUseCmdBusy()
        {
            if (self.PlayerPawn.Value?.IsBuyMenuOpen == true)
                return true;
            if (self.PlayerPawn.Value?.IsDefusing == true)
                return true;
            var weapon = self.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
            if (weapon?.DesignerName != "weapon_c4")
                return false;
            var c4 = weapon.As<CC4>();
            return c4.IsPlantingViaUse;
        }

        public void HandleUsePressed()
        {
            var controllerState = self.GetState();
            controllerState.DisposeUseCmdTimer();
            controllerState.UsePressedAt = Server.CurrentTime;
            controllerState.IsUseCmdBlocked = self.IsUseCmdBusy();
        }

        public void HandleUseReleased()
        {
            var controllerState = self.GetState();
            // Only a tap sprays, longer holds are for using something else, like defusing the bomb.
            if (
                controllerState.IsUseCmdBlocked
                || Server.CurrentTime - controllerState.UsePressedAt > UseTapMaxDuration
                || self.IsUseCmdBusy()
                || self.PlayerPawn.Value?.IsAbleToApplySpray() != true
            )
                return;
            // The buy menu opened by the use key only reaches the server a round trip later.
            controllerState.UseCmdTimer = Runtime.Plugin.AddTimer(0.1f, () =>
            {
                if (self.IsValid && !self.IsUseCmdBusy())
                    self.ExecuteClientCommandFromServer("css_spray");
            });
        }

        public void RegiveAgent(PlayerInventory inventory, PlayerInventory? oldInventory)
        {
            if (ConVars.MinModels.Value > 0)
                return;
            var pawn = self.PlayerPawn.Value;
            if (pawn == null)
                return;
            var teamNum = self.TeamNum;
            var item = inventory.Agents.TryGetValue(teamNum, out var a) ? a : null;
            var oldItem =
                oldInventory != null && oldInventory.Agents.TryGetValue(teamNum, out a) ? a : null;
            if (oldItem == item)
                return;
            pawn.SetModelFromLoadout();
            pawn.SetModelFromClass();
            var itemServices = pawn.ItemServices?.As<CCSPlayer_ItemServices>();
            if (itemServices != null)
                pawn.AcceptInput(
                    "SetBodygroup",
                    value: $"defusekit,{(itemServices.HasDefuser ? 1 : 0)}"
                );
            pawn.RefreshGloves();
        }

        public void RegiveGloves(PlayerInventory inventory, PlayerInventory? oldInventory)
        {
            var pawn = self.PlayerPawn.Value;
            if (pawn == null || pawn.ItemServices == null)
                return;
            var isFallbackTeam = ConVars.IsFallbackTeam.Value;
            var teamNum = self.TeamNum;
            var item = inventory.GetGloves(teamNum, isFallbackTeam);
            var oldItem = oldInventory?.GetGloves(teamNum, isFallbackTeam);
            if (oldItem == item)
                return;
            pawn.RefreshGloves();
        }

        public void RegivePet(PlayerInventory inventory, PlayerInventory? oldInventory)
        {
            if (!ConVars.IsPetEnabled.Value)
                return;
            if (oldInventory?.Pet == inventory.Pet)
                return;
            var chicken = self.GetPetChicken();
            if (chicken == null || chicken.LifeState != (byte)LifeState_t.LIFE_ALIVE)
                return;
            var sceneNode = chicken.CBodyComponent?.SceneNode;
            if (sceneNode == null)
                return;
            var position = (Vector3)sceneNode.AbsOrigin;
            var angles = (Vector3)sceneNode.AbsRotation;
            var canRoam = chicken.CanRoam;
            chicken.Remove();
            // The client only applies the pet's look when the chicken is created.
            var pet = CChicken.CreatePet(self, position, angles);
            pet?.CanRoam = canRoam;
        }

        public void RespawnPet()
        {
            if (!ConVars.IsPetRespawn.Value || !ConVars.IsPetEnabled.Value)
                return;
            if (ConVars.IsPetRespawnWarmupOnly.Value && !EntityHelper.IsWarmupPeriod())
                return;
            var chicken = self.GetPetChicken();
            if (chicken != null && chicken.LifeState == (byte)LifeState_t.LIFE_ALIVE)
                return;
            // The game spawns pets at a random spot near their team's spawn points, or anywhere
            // on the map in deathmatch.
            var position = EntityHelper.GetRandomSpawnPoint(self.TeamNum)?.AbsOrigin;
            if (position != null)
                CChicken.CreatePet(self, (Vector3)position, null);
        }

        public void RegiveWeapons(PlayerInventory inventory, PlayerInventory? oldInventory)
        {
            var pawn = self.PlayerPawn.Value;
            var weaponServices = pawn?.WeaponServices?.As<CCSPlayer_WeaponServices>();
            if (pawn == null || weaponServices == null)
                return;
            var activeDesignerName = weaponServices.ActiveWeapon.Value?.DesignerName;
            var targets = new List<(string, string, int, int, bool, gear_slot_t)>();
            foreach (var handle in weaponServices.MyWeapons)
            {
                var weapon = handle.Value?.As<CCSWeaponBase>();
                if (weapon == null || weapon.DesignerName.Contains("weapon_") != true)
                    continue;
                if (weapon.OriginalOwnerXuidLow != (uint)self.SteamID)
                    continue;
                var data = weapon.VData?.As<CCSWeaponBaseVData>();
                if (
                    data != null
                    && data.GearSlot
                        is gear_slot_t.GEAR_SLOT_RIFLE
                            or gear_slot_t.GEAR_SLOT_PISTOL
                            or gear_slot_t.GEAR_SLOT_KNIFE
                )
                {
                    var entityDef = weapon.AttributeManager.Item.ItemDefinitionIndex;
                    var isFallbackTeam = ConVars.IsFallbackTeam.Value;
                    var oldItem =
                        data.GearSlot is gear_slot_t.GEAR_SLOT_KNIFE
                            ? oldInventory?.GetKnife(self.TeamNum, isFallbackTeam)
                            : oldInventory?.GetWeapon(self.TeamNum, entityDef, isFallbackTeam);
                    var item =
                        data.GearSlot is gear_slot_t.GEAR_SLOT_KNIFE
                            ? inventory.GetKnife(self.TeamNum, isFallbackTeam)
                            : inventory.GetWeapon(self.TeamNum, entityDef, isFallbackTeam);
                    if (oldItem == item)
                        continue;
                    var clip = weapon.Clip1;
                    var reserve = weapon.ReserveAmmo[0];
                    targets.Add(
                        (
                            weapon.DesignerName,
                            weapon.GetDesignerName(),
                            clip,
                            reserve,
                            activeDesignerName == weapon.DesignerName,
                            data.GearSlot
                        )
                    );
                }
            }
            foreach (var target in targets)
            {
                var designerName = target.Item1;
                var actualDesignerName = target.Item2;
                var clip = target.Item3;
                var reserve = target.Item4;
                var active = target.Item5;
                var gearSlot = target.Item6;
                var oldWeapon = weaponServices
                    .MyWeapons.FirstOrDefault(h => h.Value?.DesignerName == designerName)
                    ?.Value;
                if (oldWeapon != null)
                {
                    weaponServices.DropWeapon(oldWeapon);
                    oldWeapon.Remove();
                }
                var weapon = self.GiveNamedItem<CBasePlayerWeapon>(actualDesignerName);
                if (weapon != null)
                    Server.RunOnTick(Server.TickCount + 32, () =>
                    {
                        if (weapon.IsValid)
                        {
                            weapon.Clip1 = clip;
                            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
                            weapon.ReserveAmmo[0] = reserve;
                            Utilities.SetStateChanged(
                                weapon,
                                "CBasePlayerWeapon",
                                "m_pReserveAmmo"
                            );
                            Server.NextWorldUpdate(() =>
                            {
                                if (active && self.IsValid)
                                {
                                    var command = gearSlot switch
                                    {
                                        gear_slot_t.GEAR_SLOT_RIFLE => "slot1",
                                        gear_slot_t.GEAR_SLOT_PISTOL => "slot2",
                                        gear_slot_t.GEAR_SLOT_KNIFE => "slot3",
                                        _ => null,
                                    };
                                    if (command != null)
                                        self.ExecuteClientCommand(command);
                                }
                            });
                        }
                    });
            }
        }

        public async void SignIn()
        {
            var controllerState = self.GetState();
            if (controllerState.IsFetching)
                return;
            controllerState.IsFetching = true;
            var response = await Api.SendSignIn(self.SteamID.ToString());
            controllerState.IsFetching = false;
            Server.NextWorldUpdate(() =>
            {
                var prefix = Rules.GetChatPrefix();
                if (response == null)
                {
                    self?.PrintToChat(Runtime.Plugin.Localizer["invsim.login_failed", prefix]);
                    return;
                }
                self?.PrintToChat(
                    Runtime.Plugin.Localizer[
                        "invsim.login",
                        prefix,
                        $"{Api.GetUrl("/api/sign-in/callback")}?token={response.Token}"
                    ]
                );
            });
        }

        public unsafe void SprayGraffiti()
        {
            if (!self.IsValid)
                return;
            var item = self.GetState().Inventory?.Graffiti;
            if (item == null || item.Def == null || item.Tint == null)
                return;
            var pawn = self.PlayerPawn.Value;
            if (pawn == null || pawn.LifeState != (int)LifeState_t.LIFE_ALIVE)
                return;
            var movementServices = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
            if (movementServices == null)
                return;
            byte* traceBuffer = stackalloc byte[Natives.CGameTrace_Size];
            var trace = new CGameTrace((nint)traceBuffer);
            if (!pawn.IsAbleToApplySpray(trace.Handle) || !trace.IsValid)
                return;
            self.EmitSound("SprayCan.Shake");
            self.GetState().SprayUsedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var endPos = SchemaHelper.ToVector(trace.EndPos);
            var hitNormal = SchemaHelper.ToVector(trace.HitNormal);
            var sprayDecal = Utilities.CreateEntityByName<CPlayerSprayDecal>("player_spray_decal");
            if (sprayDecal != null)
            {
                sprayDecal.EndPos.Add(endPos);
                sprayDecal.Start.Add(endPos);
                sprayDecal.Left.Add(movementServices.Left);
                sprayDecal.Normal.Add(hitNormal);
                sprayDecal.AccountID = (uint)self.SteamID;
                sprayDecal.Player = item.Def.Value;
                sprayDecal.TintID = item.Tint.Value;
                sprayDecal.DispatchSpawn();
                self.EmitSound("SprayCan.Paint");
                self.ConsumeGraffitiCharge(item);
            }
        }

        public void ConsumeGraffitiCharge(InventoryItem item)
        {
            if (item.Charges == null)
                return;
            item.Charges -= 1;
            if (item.Uid != null)
                Api.SendConsumeItemSpray(self.SteamID, item.Uid.Value);
            var prefix = Rules.GetChatPrefix();
            if (item.Charges <= 0)
            {
                self.GetState().Inventory?.ClearGraffiti();
                self.PrintToChat(Runtime.Plugin.Localizer["invsim.spray_charges_empty", prefix]);
            }
            else
                self.PrintToChat(
                    Runtime.Plugin.Localizer["invsim.spray_charges", prefix, item.Charges.Value]
                );
        }

        public void HandleSprayDecalCreated(CPlayerSprayDecal sprayDecal)
        {
            var item = self.GetState().Inventory?.Graffiti;
            if (item != null && item.Def != null && item.Tint != null)
            {
                sprayDecal.Player = item.Def.Value;
                Utilities.SetStateChanged(sprayDecal, "CPlayerSprayDecal", "m_nPlayer");
                sprayDecal.TintID = item.Tint.Value;
                Utilities.SetStateChanged(sprayDecal, "CPlayerSprayDecal", "m_nTintID");
            }
        }

        public void IncrementWeaponStatTrak(string designerName, string weaponItemId)
        {
            var weapon = self.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
            if (
                weapon == null
                || !weapon.HasCustomItemID()
                || !ulong.TryParse(weaponItemId, out var parsedItemId)
                || weapon.AttributeManager.Item.AccountID
                    != new CSteamID(self.SteamID).GetAccountID().m_AccountID
                || weapon.AttributeManager.Item.ItemID != parsedItemId
            )
                return;
            var inventory = self.GetState().Inventory;
            var isFallbackTeam = ConVars.IsFallbackTeam.Value;
            var item = ItemHelper.IsMeleeDesignerName(designerName)
                ? inventory?.GetKnife(self.TeamNum, isFallbackTeam)
                : inventory?.GetWeapon(
                    self.TeamNum,
                    weapon.AttributeManager.Item.ItemDefinitionIndex,
                    isFallbackTeam
                );
            if (item == null || item.Stattrak == null || item.Stattrak < 0 || item.Uid == null)
                return;
            item.Stattrak += 1;
            var statTrak = TypeHelper.ViewAs<int, float>(item.Stattrak.Value);
            weapon.AttributeManager.Item.NetworkedDynamicAttributes.SetOrAddAttributeValueByName(
                "kill eater",
                statTrak
            );
            Api.SendStatTrakIncrement(self.SteamID, item.Uid.Value);
        }

        public void IncrementMusicKitStatTrak(EventRoundMvp @event)
        {
            var item = self.GetState().Inventory?.MusicKit;
            if (item != null && item.Uid != null && item.Stattrak != null && item.Stattrak >= 0)
            {
                item.Stattrak += 1;
                @event.Musickitmvps = item.Stattrak.Value;
                Api.SendStatTrakIncrement(self.SteamID, item.Uid.Value);
            }
        }

        public void HandleDisconnect()
        {
            PlayerHelper.Forget(self);
            if (!ConVars.IsPersistInventory.Value && !Inventories.Has(self.SteamID))
                self.GetState().Inventory = null;
        }

        public CChicken? GetPetChicken()
        {
            var ptr = Natives.CCSPlayerController_GetPetChicken.Invoke(self.Handle);
            return ptr != nint.Zero ? new CChicken(ptr) : null;
        }

        public void SetPetChicken(CChicken chicken)
        {
            Natives.CCSPlayerController_SetPetChicken.Invoke(self.Handle, chicken.Handle);
        }
    }
}
