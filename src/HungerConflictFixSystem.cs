using System;
using System.Collections.Generic;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace HungerConflictFix;

public sealed class HungerConflictFixSystem : ModSystem
{
    private const float VanillaMaxSaturation = 1500f;
    private const string MaxSaturationFactorStat = "maxSaturationFactor";
    private static HungerConflictFixSystem? serverInstance;

    private readonly Harmony harmony = new("hungerconflictfix");
    private ICoreServerAPI? sapi;
    private long tickListenerId;

    public override void Start(ICoreAPI api)
    {
        base.Start(api);
        PatchXSkillsHugeStomach(api);
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        sapi = api;
        serverInstance = this;

        api.Event.PlayerJoin += OnPlayerJoin;
        tickListenerId = api.Event.RegisterGameTickListener(OnServerTick, 1000);
    }

    public override void Dispose()
    {
        harmony.UnpatchAll("hungerconflictfix");

        if (sapi != null)
        {
            sapi.Event.PlayerJoin -= OnPlayerJoin;
            if (tickListenerId != 0) sapi.Event.UnregisterGameTickListener(tickListenerId);
        }

        if (ReferenceEquals(serverInstance, this)) serverInstance = null;
    }

    private void PatchXSkillsHugeStomach(ICoreAPI api)
    {
        try
        {
            Type? survivalType = AccessTools.TypeByName("XSkills.Survival");
            var onHugeStomach = survivalType == null ? null : AccessTools.Method(survivalType, "OnHugeStomach");
            if (onHugeStomach == null)
            {
                api.Logger.Warning("[HungerConflictFix] XSkills.Survival.OnHugeStomach was not found; runtime hunger normalization will still run.");
                return;
            }

            harmony.Patch(
                onHugeStomach,
                prefix: new HarmonyMethod(typeof(HungerConflictFixSystem), nameof(BlockXSkillsHugeStomach))
            );
            api.Logger.Notification("[HungerConflictFix] Blocked xSkills Huge Stomach saturation handler.");
        }
        catch (Exception e)
        {
            api.Logger.Error("[HungerConflictFix] Failed to patch xSkills Huge Stomach: " + e);
        }
    }

    private static bool BlockXSkillsHugeStomach(object? playerAbility)
    {
        EntityPlayer? player = TryGetEntityPlayerFromPlayerAbility(playerAbility);
        if (player != null) serverInstance?.NormalizePlayerHunger(player);
        return false;
    }

    private void OnPlayerJoin(IServerPlayer player)
    {
        sapi?.Event.RegisterCallback(_ => NormalizePlayerHunger(player.Entity), 1000);
        sapi?.Event.RegisterCallback(_ => NormalizePlayerHunger(player.Entity), 5000);
    }

    private void OnServerTick(float dt)
    {
        if (sapi?.World?.AllOnlinePlayers == null) return;

        foreach (IPlayer player in sapi.World.AllOnlinePlayers)
        {
            if (player is IServerPlayer serverPlayer)
            {
                NormalizePlayerHunger(serverPlayer.Entity);
            }
        }
    }

    private void NormalizePlayerHunger(EntityPlayer? player)
    {
        if (player?.Stats == null || player.WatchedAttributes == null) return;

        RemoveXSkillsHugeStomachAttributes(player);
        NormalizeMaxSaturation(player);
    }

    private static void RemoveXSkillsHugeStomachAttributes(EntityPlayer player)
    {
        player.Attributes.RemoveAttribute("hugeStomachBonus");
        player.Attributes.RemoveAttribute("hugeStomachExpected");
    }

    private static void NormalizeMaxSaturation(EntityPlayer player)
    {
        ITreeAttribute? hungerTree = player.WatchedAttributes.GetTreeAttribute("hunger");
        if (hungerTree == null) return;

        float factor = 1f;
        try
        {
            factor = player.Stats.GetBlended(MaxSaturationFactorStat);
        }
        catch (KeyNotFoundException)
        {
            factor = 1f;
        }

        if (!float.IsFinite(factor) || factor < 0.001f) factor = 1f;

        float targetMaxSaturation = VanillaMaxSaturation * factor;
        float currentMaxSaturation = hungerTree.GetFloat("maxsaturation", VanillaMaxSaturation);
        float currentMultiplier = hungerTree.GetFloat("maxSaturationStatMultiplier", 1f);

        if (Math.Abs(currentMaxSaturation - targetMaxSaturation) <= 0.5f &&
            Math.Abs(currentMultiplier - factor) <= 0.0001f)
        {
            return;
        }

        hungerTree.SetFloat("maxsaturation", targetMaxSaturation);
        hungerTree.SetFloat("maxSaturationStatMultiplier", factor);

        ClampHungerTreeFloat(hungerTree, "currentsaturation", targetMaxSaturation);
        ClampHungerTreeFloat(hungerTree, "fruitLevel", targetMaxSaturation);
        ClampHungerTreeFloat(hungerTree, "grainLevel", targetMaxSaturation);
        ClampHungerTreeFloat(hungerTree, "vegetableLevel", targetMaxSaturation);
        ClampHungerTreeFloat(hungerTree, "proteinLevel", targetMaxSaturation);
        ClampHungerTreeFloat(hungerTree, "dairyLevel", targetMaxSaturation);

        player.WatchedAttributes.MarkPathDirty("hunger");
    }

    private static void ClampHungerTreeFloat(ITreeAttribute tree, string key, float max)
    {
        float value = tree.GetFloat(key, 0f);
        if (value > max) tree.SetFloat(key, max);
    }

    private static EntityPlayer? TryGetEntityPlayerFromPlayerAbility(object? playerAbility)
    {
        try
        {
            object? playerSkill = AccessTools.Property(playerAbility?.GetType(), "PlayerSkill")?.GetValue(playerAbility);
            object? playerSkillSet = AccessTools.Property(playerSkill?.GetType(), "PlayerSkillSet")?.GetValue(playerSkill);
            object? player = AccessTools.Property(playerSkillSet?.GetType(), "Player")?.GetValue(playerSkillSet);
            return AccessTools.Property(player?.GetType(), "Entity")?.GetValue(player) as EntityPlayer;
        }
        catch
        {
            return null;
        }
    }
}
