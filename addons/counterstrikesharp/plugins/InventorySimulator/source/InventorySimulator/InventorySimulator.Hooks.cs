/*---------------------------------------------------------------------------------------------
 *  Copyright (c) Ian Lucas. All rights reserved.
 *  Licensed under the MIT License. See License.txt in the project root for license information.
 *--------------------------------------------------------------------------------------------*/

using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;

namespace InventorySimulator;

public partial class InventorySimulator
{
    public HookResult OnActivatePlayerPre(DynamicHook hook)
    {
        var thisPtr = hook.GetParam<nint>(0);
        var userid = new CServerSideClientBase(thisPtr).UserID;
        var player = Utilities.GetPlayerFromUserid(userid);
        if (player != null && !player.IsBot)
        {
            player.Revalidate();
            var controllerState = player.GetState();
            if (controllerState.Inventory == null && player.InventoryRequestId() != 0)
            {
                controllerState.PostFetchCallback = () =>
                    Server.NextWorldUpdate(() =>
                    {
                        if (player.IsValid)
                            Natives.CServerSideClientBase_ActivatePlayer.Invoke(thisPtr);
                    });
                if (!controllerState.IsFetching)
                    player.RefreshInventory();
                return HookResult.Stop;
            }
        }
        return HookResult.Continue;
    }

    public HookResult OnGiveNamedItemPre(DynamicHook hook)
    {
        var itemServices = hook.GetParam<CCSPlayer_ItemServices>(0);
        var designerName = hook.GetParam<string>(1);
        var controller = itemServices.GetController();
        if (controller?.SteamID != 0 && controller?.InventoryServices != null)
        {
            var itemDef = SchemaHelper.GetItemSchema()?.GetItemDefinitionByName(designerName);
            if (itemDef != null)
            {
                var controllerState = controller.GetState();
                var item = controllerState.Inventory?.GetItemForSlot(
                    controller.TeamNum,
                    itemDef.DefaultLoadoutSlot,
                    itemDef.DefIndex,
                    ConVars.IsFallbackTeam.Value
                );
                if (item != null)
                    hook.SetParam(
                        3,
                        controllerState.GetEconItemView(
                            controller.TeamNum,
                            (int)itemDef.DefaultLoadoutSlot,
                            item
                        )
                    );
            }
        }
        return HookResult.Continue;
    }

    public HookResult OnSetWearablesPost(DynamicHook hook)
    {
        var pawn = hook.GetParam<CCSPlayer_ItemServices>(0).Pawn.Value?.As<CCSPlayerPawn>();
        if (pawn?.IsValid == true)
            pawn.SyncGlovesBodygroup();
        return HookResult.Continue;
    }

    public HookResult GetItemInLoadout(DynamicHook hook)
    {
        var team = hook.GetParam<int>(1);
        var slot = hook.GetParam<int>(2);
        // Same as an unequipped slot, the game's base item for pets is empty.
        if (slot == (int)loadout_slot_t.LOADOUT_SLOT_PET && !ConVars.IsPetEnabled.Value)
        {
            hook.SetReturn(
                SchemaHelper
                    .GetInventoryManager()
                    .GetBaseItemForTeam((byte)team, (loadout_slot_t)slot)
            );
            return HookResult.Changed;
        }
        var inventory = new CCSPlayerInventory(hook.GetParam<nint>(0));
        var cosmetic = (loadout_slot_t)slot is loadout_slot_t.LOADOUT_SLOT_CLOTHING_CUSTOMPLAYER
            or loadout_slot_t.LOADOUT_SLOT_CLOTHING_HANDS or loadout_slot_t.LOADOUT_SLOT_MUSICKIT;
        var valid = inventory.IsValid;
        if (!valid && !cosmetic)
        {
            return HookResult.Continue;
        }
        var ret = hook.GetReturn<nint>();
        if (ret == 0 && !cosmetic)
            return HookResult.Continue;
        var player = valid ? PlayerHelper.GetPlayerFromSteamId(inventory.SteamID) : null;
        if (cosmetic && player?.InventoryServices?.Inventory.Handle != inventory.Handle)
        {
            var direct = PlayerHelper.FindInventoryOwner(inventory.Handle);
            InventoryTrace.Lookup(inventory, team, slot, valid ? "owner-check" : "invalid-cache", direct);
            player = direct ?? player;
        }
        if (player == null || (cosmetic && (player.IsBot || player.IsHLTV || player.SteamID == 0)))
        {
            InventoryTrace.Lookup(inventory, team, slot, "owner-unmatched");
            return HookResult.Continue;
        }
        var controllerState = player.GetState();
        if (cosmetic && controllerState.SteamID != player.SteamID)
            return HookResult.Continue;
        if (ret == 0)
            InventoryTrace.Lookup(inventory, team, slot, "empty-original", player);
        ushort def = ret == 0 ? (ushort)0 : new CEconItemView(ret).ItemDefinitionIndex;
        var loadoutDef = !cosmetic && ConVars.IsLoadoutEnabled.Value
            ? controllerState.Inventory?.GetLoadoutDef((byte)team, (loadout_slot_t)slot)
            : null;
        var item = controllerState.Inventory?.GetItemForSlot(
            (byte)team,
            (loadout_slot_t)slot,
            loadoutDef ?? def,
            ConVars.IsFallbackTeam.Value,
            ConVars.MinModels.Value
        );
        if (item == null)
            InventoryTrace.Lookup(inventory, team, slot, controllerState.Inventory == null ? "pending" : "no-item", player);
        // Buying, the buy menu and the spawn weapons all read the weapon from here. The player
        // may have it equipped in another slot of their game loadout, otherwise the game
        // returns this same stock item when a default-equipped weapon has no skin.
        if (item == null && loadoutDef != null && loadoutDef != def)
        {
            var gameItem = inventory.FindWeaponInLoadout((byte)team, loadoutDef.Value);
            if (gameItem == nint.Zero)
                gameItem = SchemaHelper
                    .GetInventoryManager()
                    .GetReferenceEconItem(loadoutDef.Value);
            if (gameItem == nint.Zero)
                return HookResult.Continue;
            hook.SetReturn(gameItem);
            return HookResult.Changed;
        }
        if (item != null)
        {
            hook.SetReturn(controllerState.GetEconItemView(team, slot, item, ret));
            InventoryTrace.Lookup(inventory, team, slot, "returned", player, item);
            return HookResult.Changed;
        }
        return HookResult.Continue;
    }

    public HookResult OnChickenManagerServerGamePostSimulate(DynamicHook hook)
    {
        if (
            !ConVars.IsPetFreeRoam.Value
            && !(ConVars.IsPetRespawn.Value && EntityHelper.IsWarmupPeriod())
        )
            return HookResult.Continue;
        foreach (var player in Utilities.GetPlayers())
        {
            var chicken = player.GetPetChicken();
            if (chicken != null && !chicken.CanRoam)
                chicken.CanRoam = true;
        }
        return HookResult.Continue;
    }
}
