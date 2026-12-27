using Alta.Inventory;
using HarmonyLib;

namespace WheelOfHebios
{
    /// <summary>
    /// Some servers run mods that cap every dock's stack size (AllPouchGatherer caps non-bank docks at 1,000).
    /// The wheel's own docks carry numbers well over that (the result codes, the payout rates and big wins), so for
    /// those docks a "Full" from such a mod is replaced by the game's own capacity rule. The bet slots keep the server's cap.
    /// </summary>
    [HarmonyPatch(typeof(PickupDock), nameof(PickupDock.CheckAllowed),
        new[] { typeof(Interactor), typeof(Pickup), typeof(int), typeof(PickupDock) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
    internal static class DockCapacityGuard
    {
        private static bool loggedOverride;

        /// <summary>
        /// Harmony asks this first. If a game update renamed or changed CheckAllowed (or its "quantity"/"finalDock"
        /// arguments), this one patch is skipped with a warning instead of failing the mod's start-up.
        /// </summary>
        private static bool Prepare()
        {
            try
            {
                var m = AccessTools.Method(typeof(PickupDock), nameof(PickupDock.CheckAllowed),
                    new[] { typeof(Interactor), typeof(Pickup), typeof(int), typeof(PickupDock).MakeByRefType() });
                bool ok = m != null && System.Linq.Enumerable.Any(m.GetParameters(), p => p.Name == "quantity")
                                    && System.Linq.Enumerable.Any(m.GetParameters(), p => p.Name == "finalDock");
                if (!ok) MelonLoader.MelonLogger.Warning("Dock capacity guard is off: this version of the game changed PickupDock.CheckAllowed. " +
                                                          "The wheel still works unless another mod caps dock sizes.");
                return ok;
            }
            catch (System.Exception e)
            {
                MelonLoader.MelonLogger.Warning("Dock capacity guard is off: " + e.Message);
                return false;
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(PickupDock __instance, int quantity, ref PickupDock finalDock, ref PickupDock.AllowedResult __result)
        {
            if (__result != PickupDock.AllowedResult.Full || __instance == null) return;
            string name = __instance.gameObject.name;
            if (!Wheel.IsServerDock(name)) return;

            // The game's own rule: an empty dock takes any amount; otherwise up to its stack size times its stack count.
            if (__instance.HasDockedPickup && __instance.Settings.MaxContainedStacks > -1)
            {
                long max = (long)__instance.DockedPickup.Item.DockedStackSize * __instance.Settings.MaxContainedStacks;
                if (quantity + (long)__instance.QuantityStored > max) return;
            }
            __result = PickupDock.AllowedResult.Ok;
            if (finalDock == null) finalDock = __instance;
            if (!loggedOverride)
            {
                loggedOverride = true;
                MelonLoader.MelonLogger.Msg($"Another mod capped the wheel's '{name}' dock and refused {quantity} coin(s) as Full; " +
                                            "using the game's own capacity for the wheel's docks instead.");
            }
        }
    }
}
