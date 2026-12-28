using Alta.Inventory;
using Alta.Networking;
using HarmonyLib;

namespace WheelOfHebios
{
    /// <summary>
    /// The wheel's hidden docks hold coins as numbers (the result, the countdown, wins still to be paid). A normal game can't
    /// reach them, but the server would obey a hacked game that asks for one anyway, so here the server says no.
    /// The same goes for coins on a stand when somebody else is standing at it.
    /// </summary>
    [HarmonyPatch(typeof(Pickup), nameof(Pickup.Interact), new[] { typeof(Interactor) })]
    internal static class NoGrabFromHiddenDocks
    {
        private static bool Prefix(Pickup __instance, Interactor interactor) => !(NetworkSceneManager.IsServer && __instance.Dock is PickupDock d && !Wheel.ServerAllows(d, interactor));
    }

    /// <summary>The same for asking for a whole pouch.</summary>
    [HarmonyPatch(typeof(PickupContainer), "HandlePouchRequest")]
    internal static class NoPouchFromHiddenDocks
    {
        private static bool Prefix(PickupDock ___dock, Controller controller) => !(NetworkSceneManager.IsServer && ___dock != null && !Wheel.ServerAllows(___dock, controller?.Interactor));
    }
}
