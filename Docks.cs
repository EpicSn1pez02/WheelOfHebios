using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Alta.Inventory;
using Alta.Networking;
using MelonLoader;
using UnityEngine;

namespace WheelOfHebios
{
    /// <summary>
    /// The wheel's coin bubbles (PickupDocks), copied from the game's ATM and market stall. Each lives on its own embedded
    /// NetworkEntity. Server and games build them identically and in the same order, so their hashes match.
    /// </summary>
    internal static class Docks
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Add(GameObject root, NetworkPrefab prefab, MelonLogger.Instance log)
        {
            FindDonors(out PickupDock inDonor, out PickupDock outDonor, out string donorName);
            Item coin = CommonPrefabs.CoinPrefab.GetComponent<Pickup>()?.Item
                ?? throw new InvalidOperationException("Coin prefab has no item.");
            PickupDock slotDonor = StallCoinSlot(log) ?? inDonor;
            bool fromStall = slotDonor != inDonor;

            var grafted = new List<GameObject>();
            for (int s = 0; s < WheelGame.Stations; s++)
            {
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    GameObject g = Graft(root, slotDonor, Wheel.BetName(s, c), Wheel.BetLocal(s, c), coin, isPayout: false, log,
                                         grabbable: true, keepDonorTurn: fromStall, frame: Wheel.SeatTurn(s, c));
                    g.transform.localScale *= 0.55f;
                    // Hidden inside the lectern: coins go in through the slot above it, and the plate shows how many.
                    foreach (Renderer r in g.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                    foreach (TextRenderer t in g.GetComponentsInChildren<TextRenderer>(true)) t.gameObject.SetActive(false);
                    grafted.Add(g);
                }
                GameObject w = Graft(root, outDonor, Wheel.WinningsName(s), Wheel.WinningsLocal(s), coin, isPayout: true, log, frame: Wheel.StationTurn(s));
                w.transform.localScale *= 0.6f;
                grafted.Add(w);
            }
            foreach (string hidden in new[] { Wheel.SignalName, Wheel.ClockName, Wheel.RatesName }.Concat(Enumerable.Range(0, WheelGame.Stations).Select(Wheel.OwedName)))
            {
                GameObject h = Graft(root, inDonor, hidden, Wheel.HiddenLocal, coin, isPayout: false, log);
                HideSignal(h);
                grafted.Add(h);
            }
            Bind(root, prefab, grafted);
            log.Msg($"Wheel: {grafted.Count} coin docks, copied from {donorName}{(fromStall ? " and the market stall" : "")}.");
        }

        /// <summary>The coin slot buyers pay into on the game's market stall (TradeVendor.temporaryCoinDock), or null.</summary>
        private static PickupDock StallCoinSlot(MelonLogger.Instance log)
        {
            try
            {
                NetworkPrefab stall = PrefabManager.AllPrefabs.FirstOrDefault(p => p != null && p.GetComponentInChildren<Alta.Trading.TradeVendor>(true) != null);
                if (stall == null) return null;
                var vendor = stall.GetComponentInChildren<Alta.Trading.TradeVendor>(true);
                return Field<PickupDock>(vendor, "temporaryCoinDock") ?? Field<PickupDock>(vendor, "payments");
            }
            catch (Exception e) { log.Warning("Couldn't read the market stall: " + e.Message); return null; }
        }

        /// <summary>
        /// Keeps a hidden dock hidden on this game: the game shows a dock's bubble and its number again whenever its coin
        /// count changes, and these docks' counts change all the time (they carry the server's messages). Cheap: the
        /// renderers are looked up once and only touched when one has come back on.
        /// </summary>
        public static void KeepHidden(PickupDock dock, ref Renderer[] cache)
        {
            if (dock == null) return;
            if (cache == null) cache = dock.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in cache) if (r != null && r.enabled) r.enabled = false;
        }

        /// <summary>Nobody can see, reach or fill the signal dock: no auto-docking, no colliders, no hand docking.</summary>
        private static void HideSignal(GameObject signal)
        {
            foreach (Behaviour b in signal.GetComponentsInChildren<Behaviour>(true))
                if (b.GetType().Name == "AutomaticDockArea") b.enabled = false;
            foreach (Collider c in signal.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            foreach (Renderer r in signal.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            PickupDock dock = signal.GetComponent<PickupDock>();
            Set(dock.Settings, "isHandDockingAllowed", false);
            Set(dock.Settings, "isDockingAutomatic", false);
            Field<List<Collider>>(dock, "hasContentsRange")?.Clear();   // the game would switch these back on with every new count
        }

        /// <summary>Sets a dock's coin count, spawning the coin stack the first time. Returns null, or why it failed.</summary>
        public static string SetCount(PickupDock dock, int count)
        {
            if (dock.HasDockedPickup && dock.QuantityStored > 0)
            {
                dock.QuantityStored = count;
                return null;
            }
            string leftover = null;
            if (dock.HasDockedPickup)
            {
                // A saved machine can load with an empty (0-coin) stack still in the dock. The game checks a big count
                // against that stack's size limit and refuses it as Full, so remove the stack and dock a fresh one.
                leftover = dock.DockedPickup.name;
                dock.DockedPickup.Entity.SceneDestroy();
            }
            NetworkEntity coin = SpawnHelper.SpawnUnchunked(CommonPrefabs.CoinPrefab, SpawnData.Default);
            if (coin == null || coin.CommonPickup == null) return "couldn't spawn a coin";
            PickupDock.AllowedResult r = coin.CommonPickup.DockInto(null, dock, count, isInstantMovementForced: true);
            if (r == PickupDock.AllowedResult.Ok) return null;
            coin.SceneDestroy();
            return "the dock refused the coins: " + r + (leftover != null ? $", after removing an empty '{leftover}' stack" : "");
        }

        /// <summary>An opaque, coloured material from the ATM's model, to build the machine's look from.</summary>
        public static Material DonorMaterial()
        {
            NetworkPrefab atm = PrefabManager.AllPrefabs.FirstOrDefault(p => p != null && p.GetComponentInChildren<ATMMachine>(true) != null);
            if (atm == null) return null;
            return atm.GetComponentsInChildren<MeshRenderer>(true)
                .SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.renderQueue < 2500 && (m.HasProperty("_Color") || m.HasProperty("_BaseColor")))
                .GroupBy(m => m)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefault();
        }

        private static void FindDonors(out PickupDock inDonor, out PickupDock outDonor, out string donorName)
        {
            NetworkPrefab atm = PrefabManager.AllPrefabs.FirstOrDefault(p => p != null && p.GetComponentInChildren<ATMMachine>(true) != null);
            if (atm != null)
            {
                ATMMachine m = atm.GetComponentInChildren<ATMMachine>(true);
                inDonor = Field<PickupDock>(m, "depositDock");
                outDonor = Field<PickupDock>(m, "withdrawDock");
                if (inDonor != null && outDonor != null) { donorName = "the ATM (" + atm.name + ")"; return; }
            }

            // Fallback: the Repair Box's input dock (the Pet mod's vendor stalls use the same one).
            NetworkPrefab box = PrefabManager.AllPrefabs.FirstOrDefault(p => p != null && p.GetComponentInChildren<RepairBox>(true) != null);
            PickupDock dock = box != null ? Field<PickupDock>(box.GetComponentInChildren<RepairBox>(true), "dock1") : null;
            if (dock == null) throw new InvalidOperationException("Found no ATM or Repair Box dock to copy.");
            inDonor = outDonor = dock;
            donorName = "the Repair Box (" + box.name + ")";
        }

        private static GameObject Graft(GameObject root, PickupDock donor, string name, Vector3 localPos, Item coin, bool isPayout, MelonLogger.Instance log,
                                        bool? grabbable = null, bool keepDonorTurn = false, Quaternion? frame = null)
        {
            GameObject copy = UnityEngine.Object.Instantiate(donor.gameObject, root.transform, false);
            copy.name = name;
            copy.SetActive(true);
            copy.transform.localPosition = localPos;
            // The game's machines face the other way to this one; turn the copy round to face the player. The stall's slot
            // also keeps its own tilt within the stall.
            Quaternion turn = Quaternion.identity;
            if (keepDonorTurn)
            {
                Transform top = donor.transform;
                while (top.parent != null) top = top.parent;
                turn = Quaternion.Inverse(top.rotation) * donor.transform.rotation;
            }
            // The stall's slot already faces the same way as this machine (its coins showed backwards when turned round).
            copy.transform.localRotation = (frame ?? Quaternion.identity) * (keepDonorTurn ? turn : Quaternion.Euler(0f, 180f, 0f));
            copy.transform.localScale = donor.transform.lossyScale;

            foreach (NetworkPrefab np in copy.GetComponentsInChildren<NetworkPrefab>(true))
                UnityEngine.Object.DestroyImmediate(np);
            if (copy.GetComponent<NetworkEntity>() == null) copy.AddComponent<NetworkEntity>();

            PickupDock dock = copy.GetComponent<PickupDock>();
            if (dock == null) throw new InvalidOperationException("Copied dock lost its PickupDock.");

            // References the copy didn't take with it would still point into the ATM; repoint or clear them.
            foreach (string field in new[] { "snapPoint", "pickupRange", "dockVisual" })
                FixRef(dock, field, copy, log);
            if (Field<IList<Collider>>(dock, "hasContentsRange") is List<Collider> range)
                range.RemoveAll(c => c == null || !c.transform.IsChildOf(copy.transform));
            Set(dock, "quantityStored", 0);
            Set(dock, "dockedType", null);

            // Coins only. Bets can't be taken back out; winnings can.
            PickupDockSettings s = UnityEngine.Object.Instantiate(dock.Settings);
            s.name = name + " Settings";
            s.IncludedTags.Clear();
            s.ExcludedTags.Clear();
            s.IncludedItems.Clear();
            s.IncludedItems.Add(coin);
            Set(s, "isGrabbable", grabbable ?? isPayout);
            Set(s, "isHandDockingAllowed", !isPayout);   // winnings can only be taken out, never put in
            Set(s, "allowContainerInteraction", true);
            Set(s, "isAllowingSubDocking", false);
            if (isPayout) Set(s, "isDockingAutomatic", false);   // Coin In keeps the ATM chute's auto-docking
            Set(s, "isAllowingCraftedItems", false);
            Set(s, "maxContainedStacks", -1);
            Set(dock, "settings", s);

            // Coin In is the ATM's deposit chute: its AutomaticDockArea pulls in coins dropped near it, so keep it.
            // The Winnings bubble must never pull coins in by itself.
            if (isPayout)
                foreach (Behaviour b in copy.GetComponentsInChildren<Behaviour>(true))
                    if (b.GetType().Name == "AutomaticDockArea") b.enabled = false;
            return copy;
        }

        private static void Bind(GameObject root, NetworkPrefab prefab, List<GameObject> grafted)
        {
            List<NetworkEntity> embedded = prefab.Embedded;
            int next = 1 + embedded.Where(e => e != null).Select(e => (int)e.Hash).DefaultIfEmpty(0).Max();

            var entities = grafted.SelectMany(g => g.GetComponentsInChildren<NetworkEntity>(true)).Distinct().ToList();
            foreach (NetworkEntity e in entities)
            {
                Set(e, "hash", next++);
                embedded.Add(e);
            }

            FieldInfo entityField = typeof(NetworkEntityBehaviour).GetField("entity", BindingFlags.Instance | BindingFlags.NonPublic);
            foreach (GameObject g in grafted)
                foreach (NetworkEntityBehaviour b in g.GetComponentsInChildren<NetworkEntityBehaviour>(true))
                {
                    NetworkEntity owner = NearestEntity(b.transform);
                    if (owner == null) throw new InvalidOperationException("No entity for " + b.GetType().Name);
                    entityField.SetValue(b, owner);
                }

            foreach (NetworkEntity e in entities)
            {
                // Every network behaviour whose closest entity is this one, including ones on child objects.
                MonoBehaviour[] behaviours = e.GetComponentsInChildren<MonoBehaviour>(true)
                    .Where(b => b is INetworkEntityBehaviour && NearestEntity(b.transform) == e).ToArray();
                Set(e, "networkEntityBehaviours", behaviours);
                Set(e, "hasNetworkBehaviours", behaviours.Length != 0);
            }
        }

        /// <summary>
        /// The closest NetworkEntity on this object or above it. Done by hand because GetComponentInParent skips
        /// inactive objects, and the template lives under an inactive holder.
        /// </summary>
        private static NetworkEntity NearestEntity(Transform t)
        {
            for (; t != null; t = t.parent)
            {
                NetworkEntity e = t.GetComponent<NetworkEntity>();
                if (e != null) return e;
            }
            return null;
        }

        /// <summary>If a dock field points outside the copied dock, repoint it at the same kind of component inside the copy.</summary>
        private static void FixRef(object target, string field, GameObject copy, MelonLogger.Instance log)
        {
            FieldInfo f = FindField(target.GetType(), field);
            if (f == null || !typeof(Component).IsAssignableFrom(f.FieldType)) return;
            var value = f.GetValue(target) as Component;
            if (value == null || value.transform.IsChildOf(copy.transform)) return;
            Component replacement = copy.GetComponentInChildren(f.FieldType, true);
            f.SetValue(target, replacement);
            log.Warning($"{copy.name}: '{field}' pointed outside the copied dock; now {(replacement == null ? "unset" : replacement.name)}.");
        }

        private static T Field<T>(object target, string field) where T : class =>
            target == null ? null : FindField(target.GetType(), field)?.GetValue(target) as T;

        private static void Set(object target, string field, object value)
        {
            FieldInfo f = FindField(target.GetType(), field) ?? throw new MissingFieldException(target.GetType().Name, field);
            f.SetValue(target, value);
        }

        private static FieldInfo FindField(Type t, string name)
        {
            for (; t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, Any | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }
    }
}
