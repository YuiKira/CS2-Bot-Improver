using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace InventorySimulator;

internal static class InventoryTrace
{
    // Map-local labels let us correlate failed lookups without logging addresses or Steam IDs.
    private static readonly Dictionary<nint, int> Labels = [];
    private static readonly HashSet<(nint, int, int, string, int?, ushort?, int?, int?)> Seen = [];

    private static int Label(nint handle)
    {
        if (handle == 0) return 0;
        if (!Labels.TryGetValue(handle, out var label))
            Labels[handle] = label = Labels.Count + 1;
        return label;
    }

    public static void Reset()
    {
        Labels.Clear();
        Seen.Clear();
        Write("3.8.4 listen2 ready");
    }

    private static void Write(string message) =>
        Runtime.Plugin.Logger.LogInformation("[InvDiag] {Message}", message);

    public static void Lookup(CCSPlayerInventory inv, int team, int slot, string result,
        CCSPlayerController? player = null, InventoryItem? item = null)
    {
        var kind = (loadout_slot_t)slot;
        if (kind is not (loadout_slot_t.LOADOUT_SLOT_CLOTHING_CUSTOMPLAYER
            or loadout_slot_t.LOADOUT_SLOT_CLOTHING_HANDS or loadout_slot_t.LOADOUT_SLOT_MUSICKIT))
            return;
        if (Seen.Count >= 4096 || !Seen.Add((inv.Handle, team, slot, result, player?.Slot,
            item?.Def, item?.Paint, item?.MusicId))) return;
        Write($"inv={Label(inv.Handle)} team={team} {kind} result={result} slot={player?.Slot} def={item?.Def} paint={item?.Paint} music={item?.MusicId}");
    }

    public static void Snapshot(CCSPlayerController player, string stage)
    {
        try
        {
            if (!player.IsValid || player.IsBot) return;
            var services = player.InventoryServices;
            var inv = services?.Inventory;
            var state = player.GetState();
            var data = state.Inventory;
            var team = player.TeamNum;
            var glove = data?.GetGloves(team, ConVars.IsFallbackTeam.Value);
            var pawn = player.PlayerPawn.Value;
            var valid = inv?.IsValid == true;
            var owner = valid ? PlayerHelper.GetPlayerFromSteamId(inv!.SteamID)?.Slot : null;
            if (stage is "load" or "spawn" or "verify")
            {
                var auth = player.AuthorizedSteamID?.SteamId64;
                Write($"identity slot={player.Slot} maxPlayers={Server.MaxPlayers} connected={player.Connected} auth={(auth is null ? "pending" : auth == player.SteamID ? "match" : "mismatch")} cacheMatchesController={valid && inv!.SteamID == player.SteamID} agents={data?.Agents.Count} hasKit={data?.MusicKit != null}");
            }
            var model = pawn?.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName;
            Write($"{stage} slot={player.Slot} team={team} inv={Label(inv?.Handle ?? 0)} cache={valid} ownerSlot={owner} stateMatch={state.SteamID == player.SteamID} loaded={data != null} fetching={state.IsFetching} agent={data?.Agents.GetValueOrDefault(team)?.Def} glove={glove?.Def}/{glove?.Paint} music={data?.MusicKit?.MusicId} actualModel={model} actualGlove={pawn?.EconGloves.ItemDefinitionIndex} initialized={pawn?.EconGloves.Initialized} actualMusic={services?.MusicID}/{player.MusicKitID} minmodels={ConVars.MinModels.Value} require={ConVars.IsRequireInventory.Value}");
        }
        catch (Exception ex)
        {
            Write($"{stage} snapshot error={ex.GetType().Name}");
        }
    }
}
