using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;

namespace BatteriesRecharged.Client;

/// <summary>
/// Fika: sends the real charge of your batteries to the other players, and the new condition of a device a hit wore.
///
/// Each player's game drains only its own gear, and the game never sends a battery's charge over the network: moving,
/// dropping or looting an item only sends the item's id and its new place. So without this, a device you drop, or that
/// someone loots from your body, has its charge from the start of the raid in the other players' games.
///
///  - Every SendEverySeconds in raid, your game sends the charge of the batteries inside your devices that changed by
///    at least MinChange since the last time. (Only batteries in devices drain; spare batteries never change.)
///  - The other games write it into their copy of the item. This also corrects OtherPlayers' simulated drain.
///  - Nobody takes a value for an item in their own inventory: the owner's game is always right about its own gear.
///  - A Fika client sends to the host with "broadcast", and the host passes it on to the other clients and reads it
///    too; what the host sends goes to every client. So one message type works in every direction.
///
/// This is its own DLL (BatteriesRecharged.Fika.dll), loaded by Plugin.InitFika only when Fika is installed. Keep ALL
/// Fika types in this project: a type that cannot load in the main DLL breaks the game's JSON reading for every item: stacks show as 1 and magazines hold 1 round (found 2026-12-04)..
/// </summary>
public static class FikaBatterySync
{
    public const string FikaGuid = "com.fika.core";
    private const float SendEverySeconds = 5f;
    private const float MinChange = 0.1f; // charge points (0-100)

    private static IFikaNetworkManager _manager;
    private static float _timer;
    private static readonly Dictionary<string, float> LastSent = new Dictionary<string, float>();

    public static void Init()
    {
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(e =>
        {
            _manager = e.Manager;
            _timer = 0f;
            LastSent.Clear();
            _manager.RegisterPacket<BatteryChargePacket>(Receive);
            _manager.RegisterPacket<DeviceConditionPacket>(ReceiveCondition);
            Plugin.Verbose("Fika: battery charge and device condition sync ready.");
        });
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(_ =>
        {
            _manager = null;
            LastSent.Clear();
        });
        Plugin.FikaTick = Tick;
        Plugin.FikaConditionChanged = SendCondition;
    }

    /// <summary>Called when a hit wears a device: sends its new durability to the other players at once (hits are rare).</summary>
    private static void SendCondition(Item device)
    {
        if (_manager == null || device == null) return;
        try
        {
            var repairable = device.GetItemComponent<RepairableComponent>();
            if (repairable == null) return;
            var packet = new DeviceConditionPacket();
            packet.Ids.Add(device.Id.ToString());
            packet.Durabilities.Add(repairable.Durability);
            _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
            Plugin.Verbose($"Fika: sent the condition of {device.ShortName.Localized()} ({repairable.Durability:0.#}).");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Fika condition send failed: {e}");
        }
    }

    /// <summary>
    /// Takes the lower durability, also for your own gear: another player's shot can decide a hit on your light.
    /// Durability only falls in a raid, so the lower value is the newer one, and a hit counted twice does no harm.
    /// </summary>
    private static void ReceiveCondition(DeviceConditionPacket packet)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || packet.Ids.Count == 0) return;
            var changed = 0;
            for (var i = 0; i < packet.Ids.Count; i++)
            {
                var found = world.FindItemById(packet.Ids[i]);
                if (found.Failed) continue;
                var repairable = found.Value.GetItemComponent<RepairableComponent>();
                if (repairable == null || packet.Durabilities[i] >= repairable.Durability) continue;
                repairable.Durability = Math.Max(0f, packet.Durabilities[i]);
                found.Value.RaiseRefreshEvent();
                changed++;
            }
            Plugin.Verbose($"Fika: received the condition of {packet.Ids.Count} devices, updated {changed}.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Fika condition sync failed: {e}");
        }
    }

    /// <summary>Called once a second in raid, while you're alive.</summary>
    private static void Tick(Player me, float seconds)
    {
        if (_manager == null || me == null) return;
        _timer += seconds;
        if (_timer < SendEverySeconds) return;
        _timer = 0f;

        var packet = new BatteryChargePacket();
        foreach (var device in me.Inventory.Equipment.GetAllItems())
        {
            foreach (var slot in Power.CellSlots(device))
            {
                var battery = slot.ContainedItem;
                var charge = battery?.GetItemComponent<ResourceComponent>();
                if (charge == null) continue;
                var id = battery.Id.ToString();
                if (LastSent.TryGetValue(id, out var last) && Math.Abs(last - charge.Value) < MinChange) continue;
                LastSent[id] = charge.Value;
                packet.Ids.Add(id);
                packet.Values.Add(charge.Value);
            }
        }
        if (packet.Ids.Count == 0) return;
        _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
        Plugin.Verbose($"Fika: sent the charge of {packet.Ids.Count} batteries.");
    }

    private static void Receive(BatteryChargePacket packet)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || packet.Ids.Count == 0) return;
            var mine = world.MainPlayer != null
                ? new HashSet<Item>(world.MainPlayer.Inventory.Equipment.GetAllItems())
                : new HashSet<Item>();
            var changed = 0;
            for (var i = 0; i < packet.Ids.Count; i++)
            {
                var found = world.FindItemById(packet.Ids[i]);
                if (found.Failed) continue;
                var battery = found.Value;
                if (mine.Contains(battery)) continue; // your own gear: your game is right
                var charge = battery.GetItemComponent<ResourceComponent>();
                if (charge == null) continue;
                charge.Value = Math.Max(0f, Math.Min(charge.MaxResource, packet.Values[i]));
                changed++;
            }
            Plugin.Verbose($"Fika: received the charge of {packet.Ids.Count} batteries, updated {changed}.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Fika battery sync failed: {e}");
        }
    }
}

/// <summary>Device ids and their durability (Component Wear condition). Sent by FikaBatterySync when a hit wears a device.</summary>
public class DeviceConditionPacket : INetSerializable
{
    public List<string> Ids = new List<string>();
    public List<float> Durabilities = new List<float>();

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Ids.Count);
        for (var i = 0; i < Ids.Count; i++)
        {
            writer.Put(Ids[i]);
            writer.Put(Durabilities[i]);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        var count = reader.GetInt();
        Ids = new List<string>(count);
        Durabilities = new List<float>(count);
        for (var i = 0; i < count; i++)
        {
            Ids.Add(reader.GetString());
            Durabilities.Add(reader.GetFloat());
        }
    }
}

/// <summary>Battery ids and their charge (0-100). Sent by FikaBatterySync.</summary>
public class BatteryChargePacket : INetSerializable
{
    public List<string> Ids = new List<string>();
    public List<float> Values = new List<float>();

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Ids.Count);
        for (var i = 0; i < Ids.Count; i++)
        {
            writer.Put(Ids[i]);
            writer.Put(Values[i]);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        var count = reader.GetInt();
        Ids = new List<string>(count);
        Values = new List<float>(count);
        for (var i = 0; i < count; i++)
        {
            Ids.Add(reader.GetString());
            Values.Add(reader.GetFloat());
        }
    }
}
