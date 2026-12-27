using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace WheelOfHebios
{
    /// <summary>The game's own sounds, played by each game for itself.</summary>
    internal static class Sounds
    {
        private static readonly HashSet<string> failed = new HashSet<string>();

        /// <summary>The ratchet: a pocket passing the pointer.</summary>
        public static void Click(GameObject context, Vector3 at) => Try("click", () => SoundEffect.CustomizationCategoryWheel.Resolve(context)?.PlayAtPosition(at));
        /// <summary>Each of the last five seconds to bet.</summary>
        public static void Tick(GameObject context, Vector3 at) => Try("tick", () => SoundEffect.ButtonPressed.Resolve(context)?.PlayAtPosition(at));
        /// <summary>For the player who won.</summary>
        public static void Win(Component at) => Try("win", () => SoundEffect.QuestCompleted.Resolve(at.gameObject)?.PlayAtObject(at));

        private static void Try(string what, Action play)
        {
            try { play(); }
            catch (Exception e) { if (failed.Add(what)) MelonLogger.Warning($"Wheel of Hebios: couldn't play the {what} sound: {e.Message}"); }
        }
    }
}
