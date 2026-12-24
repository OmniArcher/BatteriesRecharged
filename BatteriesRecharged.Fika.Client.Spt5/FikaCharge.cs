using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BatteriesRecharged.Client;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib.Utils;
using HarmonyLib;
using SPTushonka.GameClasses;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using AbstractOperation = EFT.InventoryLogic.Operations.AbstractOperation;

namespace BatteriesRecharged.Fika;

[BepInPlugin("com.omnia.batteriesrecharged.fika", "Batteries Recharged Fika", "2.0.0")]
[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
[BepInDependency("com.omnia.batteriesrecharged", BepInDependency.DependencyFlags.HardDependency)]
public class FikaChargePlugin : BasePlugin
{
    internal static ManualLogSource Logger;

    public override void Load()
    {
        Logger = Log;
        SPTushonka.Reflection.Il2Cpp.Il2CppInjection.RegisterAll(typeof(FikaChargePlugin).Assembly, Log);
        EFTSerializationExtensions.RegisterPolymorphicType<ChargeDescriptor>(WriteDescriptor, ReadDescriptor);
        new ConvertChargePatch().Enable();
        new ChargeDrainPatch().Enable();
        new OtherPlayerDrainPatch().Enable();
        new DroppedLightDrainPatch().Enable();
        Logger.LogInfo("Fika charge prototype: registered.");
    }

    private static void WriteDescriptor(NetDataWriter writer, ChargeDescriptor descriptor)
    {
        Logger.LogInfo($"Fika charge send: {descriptor.CellId} {descriptor.Amount:0.0000}");
        writer.Put(descriptor.OperationId);
        writer.PutMongoID(descriptor.OwnerId);
        writer.Put(descriptor.CellId);
        writer.Put(descriptor.Amount);
    }

    private static ChargeDescriptor ReadDescriptor(NetDataReader reader)
    {
        var result = new ChargeDescriptor
        {
            OperationId = reader.GetUShort(),
            OwnerId = reader.GetMongoID(),
            CellId = reader.GetString(),
            Amount = reader.GetFloat()
        };
        Logger.LogInfo($"Fika charge receive: {result.CellId} {result.Amount:0.0000}");
        return result;
    }
}

[GameClass]
public sealed partial class ChargeResult : Il2CppSystem.Object, ISyncOperationResult
{
    public Item Cell;
    public float Amount;
    private float _previous;
    private bool _applied;

    public partial ChargeResult();

    public bool CanExecute(ItemController controller) =>
        Cell != null && Amount > 0 && float.IsFinite(Amount) && Cell.GetItemComponent<ResourceComponent>() != null;

    public OperationResult Execute()
    {
        var charge = Cell.GetItemComponent<ResourceComponent>();
        _previous = charge.Value;
        charge.Value = Mathf.Max(0f, charge.Value - Amount);
        _applied = true;
        FikaChargePlugin.Logger.LogInfo($"Fika charge apply: {Cell.Id} {_previous:0.0000} -> {charge.Value:0.0000}");
        return new OperationResult(this);
    }

    public void RollBack()
    {
        var charge = Cell?.GetItemComponent<ResourceComponent>();
        if (_applied && charge != null) charge.Value = _previous;
        _applied = false;
    }

    public void RaiseEvents(IItemOwner owner, CommandStatus status) => Cell?.RaiseRefreshEvent(false, true);
}

public class OtherPlayerDrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("BatteriesRecharged.Client.OtherPlayers"), "Tick");

    [PatchPrefix]
    public static bool Prefix() => FikaGlobals.NetworkManager == null;
}

/// <summary>Ground lights keep their charge during a Fika raid. Solo drain is unchanged.</summary>
public class DroppedLightDrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("BatteriesRecharged.Client.DroppedLights"), "Tick");

    [PatchPrefix]
    public static bool Prefix() => FikaGlobals.NetworkManager == null;
}

[GameClass]
public sealed partial class ChargeOperation : AbstractAsyncOperation<ChargeResult>
{
    private ChargeResult _result;
    public partial ChargeOperation(ushort id, ItemController controller, ChargeResult result);
    partial void OnCreated(ushort id, ItemController controller, ChargeResult result) => _result = result;
    public override Il2CppSystem.Threading.Tasks.Task<IResult> ExecuteInternal() => Task.FromResult(ExecuteAndFinish()).ToIl2Cpp();
    public override InventoryOperationDescriptor ToDescriptor() => new ChargeDescriptor
    {
        Operation = this,
        OwnerId = OwnerId,
        OperationId = Id,
        CellId = _result.Cell.Id.ToString(),
        Amount = _result.Amount
    };
}

[GameClass]
public sealed partial class ChargeDescriptor : InventoryOperationDescriptor
{
    public string CellId;
    public float Amount;
    public partial ChargeDescriptor();

    public override OperationCreationResult<AbstractOperation> ToInventoryOperation(IPlayer player)
    {
        var cell = player.FindItemById(CellId);
        if (cell.Failed) return cell.Error;
        if (!float.IsFinite(Amount) || Amount <= 0 || cell.Value.GetItemComponent<ResourceComponent>() == null)
            return new StringError("Invalid battery charge operation");
        return new ChargeOperation(OperationId, player.InventoryController, new ChargeResult { Cell = cell.Value, Amount = Amount });
    }
}

public class ConvertChargePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemController), nameof(ItemController.ConvertOperationResultToOperation));
    [PatchPrefix]
    public static bool Prefix(ItemController __instance, IOperationResult operationResult, ref AbstractOperation __result)
    {
        if (operationResult is not ChargeResult result) return true;
        __result = new ChargeOperation(__instance.GetAndIncrementNextOperationId(), __instance, result);
        return false;
    }
}

public class ChargeDrainPatch : ModulePatch
{
    private static readonly Dictionary<string, float> Pending = new();
    private static readonly HashSet<string> Running = new();

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Power), nameof(Power.DrainAll));

    [PatchPrefix]
    public static bool Prefix(Item device, float amount, float floor)
    {
        if (FikaGlobals.NetworkManager == null || device == null || floor != 0f) return true;
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null || !player.Inventory.Equipment.GetAllItems().Any(i => i.Id.ToString() == device.Id.ToString())) return true;
        foreach (var slot in Power.CellSlots(device))
        {
            var cell = slot.ContainedItem;
            if (cell?.GetItemComponent<ResourceComponent>() == null) continue;
            var id = cell.Id.ToString();
            Pending[id] = Pending.GetValueOrDefault(id) + amount;
            if (Running.Add(id)) _ = Drain(player, cell, id);
        }
        return false;
    }

    private static async Task Drain(Player player, Item cell, string id)
    {
        try
        {
            while (Pending.TryGetValue(id, out var amount) && amount > 0)
            {
                Pending.Remove(id);
                var result = new ChargeResult { Cell = cell, Amount = amount };
                var reply = await player.InventoryController.TryRunNetworkTransaction(new OperationResult(result));
                if (reply.Failed) { FikaChargePlugin.Logger.LogWarning($"Fika charge operation failed: {reply.Error}"); break; }
            }
        }
        catch (Exception e) { FikaChargePlugin.Logger.LogError($"Fika charge operation error: {e}"); }
        finally { Pending.Remove(id); Running.Remove(id); }
    }
}
