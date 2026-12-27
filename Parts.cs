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
    /// <summary>Small shared helpers for building things out of the game's own parts.</summary>
    internal static class Parts
    {
        public const string LabelPrefix = "Wheel Label ";
        private const string IdLetters = "ABCDEFGHJKLMNPRSTUVWXYZ";   // no I, O or Q, so it reads clearly
        private static readonly Dictionary<KeyValuePair<Material, Color>, Material> inks = new Dictionary<KeyValuePair<Material, Color>, Material>();

        /// <summary>Who made a prefab: its name, and the mod assembly its own components come from (if any).</summary>
        internal static string OwnerOf(NetworkPrefab p)
        {
            if (p == null) return "something else";
            string game = typeof(NetworkPrefab).Assembly.GetName().Name;
            var mods = p.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(b => b != null)
                .Select(b => b.GetType().Assembly)
                .Where(a => a != typeof(NetworkPrefab).Assembly && a != typeof(MonoBehaviour).Assembly && !a.GetName().Name.StartsWith("Unity") && !a.GetName().Name.StartsWith("Alta"))
                .Select(a => System.IO.Path.GetFileName(a.Location ?? a.GetName().Name))
                .Distinct().ToArray();
            return $"'{p.name}'" + (mods.Length > 0 ? " from " + string.Join(", ", mods) : " (a game prefab, or a mod that built it from game parts)");
        }

        /// <summary>
        /// A game font that has capital letters (the dock counter's font is digits only), taken from any of the game's
        /// own text renderers (signs, boards, books...), with that renderer's material. Null if none is found.
        /// </summary>
        internal static TextFont LetteredFont(out object material, out string from)
        {
            material = null; from = null;
            Func<TextFont, int> capitals = f =>
            {
                try
                {
                    var lods = FindFieldValue(f, "textFontLODs") as Array;
                    if (lods == null || lods.Length == 0) return 0;
                    return (FindFieldValue(lods.GetValue(0), "alphaUpper") as Array)?.Length ?? 0;
                }
                catch (Exception) { return 0; }
            };
            TextRenderer best = Resources.FindObjectsOfTypeAll<TextRenderer>()
                .Where(t => t != null && t.Font != null && capitals(t.Font) >= 20)
                .OrderByDescending(t => capitals(t.Font))
                .FirstOrDefault();
            if (best == null) return null;
            material = FindFieldValue(best, "material");
            from = best.gameObject.name;
            return best.Font;
        }

        /// <summary>A copy of a text material with every colour it has set to <paramref name="color"/> (and no glow).</summary>
        internal static Material Ink(Material source, Color color)
        {
            if (inks.TryGetValue(new KeyValuePair<Material, Color>(source, color), out Material ink)) return ink;
            ink = new Material(source) { name = "Wheel Label Ink" };
            foreach (string p in new[] { "_Color", "_BaseColor", "_MainColor", "_TintColor", "_FaceColor", "_Tint" })
                if (ink.HasProperty(p)) ink.SetColor(p, color);
            if (ink.HasProperty("_EmissionColor")) ink.SetColor("_EmissionColor", Color.black);
            ink.DisableKeyword("_EMISSION");
            inks[new KeyValuePair<Material, Color>(source, color)] = ink;
            return ink;
        }

        internal static object FindFieldValue(object target, string field)
        {
            for (Type t = target?.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(target);
            }
            return null;
        }

        internal static void SetField(object target, string field, object value)
        {
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) { f.SetValue(target, value); return; }
            }
        }

        internal static void ApplyPrefabAttributes(Component c)
        {
            for (Type t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    f.GetCustomAttribute<PrefabApplyAttribute>()?.HandleApply(c, f, c.gameObject);
        }

        internal static string IdFor(Vector3 p)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (int v in new[] { Mathf.RoundToInt(p.x * 2f), Mathf.RoundToInt(p.y * 2f), Mathf.RoundToInt(p.z * 2f) })
                    for (int b = 0; b < 4; b++) { h ^= (uint)(v >> (8 * b)) & 0xFF; h *= 16777619; }
                var c = new char[4];
                for (int i = 0; i < 4; i++) { c[i] = IdLetters[(int)(h % (uint)IdLetters.Length)]; h /= (uint)IdLetters.Length; }
                return new string(c);
            }
        }

        internal static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        internal static void Label(GameObject root, TextRenderer donor, string text, Vector3 at, Quaternion facing, Vector3 scale, TextFont font, object fontMaterial, Color color)
        {
            GameObject go = UnityEngine.Object.Instantiate(donor.gameObject, root.transform, false);
            go.name = LabelPrefix + text;
            go.SetActive(true);
            go.transform.localPosition = at;
            go.transform.localRotation = facing;
            go.transform.localScale = scale;
            TextRenderer tr = go.GetComponent<TextRenderer>();
            SetField(tr, "text", text);
            SetField(tr, "tintColor", color);
            if (font != null) SetField(tr, "font", font);
            // The font's own material is a bright colour that ignores the tint, so each label gets a copy in its own colour.
            if (fontMaterial is Material m) SetField(tr, "material", Ink(m, color));
        }

        /// <summary>A flat-colour copy of the ATM's own (opaque) material, so the wheel matches the game's look.</summary>
        internal static Material Mat(Material baseMat, string name, Color tint, Color glow, float smooth, float metal)
        {
            Material m = baseMat != null ? new Material(baseMat) : new Material(Shader.Find("Standard"));
            m.name = name;
            foreach (string p in new[] { "_Color", "_BaseColor", "_MainColor", "_Tint", "_TintColor", "_Albedo" })
                if (m.HasProperty(p)) m.SetColor(p, tint);
            foreach (string p in new[] { "_MainTex", "_BaseMap", "_DetailAlbedoMap", "_BumpMap", "_MetallicGlossMap", "_EmissionMap" })
                if (m.HasProperty(p)) m.SetTexture(p, null);
            if (m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", glow);
            }
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
            return m;
        }

        internal static Material FindMaterial(string name)
        {
            try
            {
                return PrefabManager.AllPrefabs.Where(p => p != null)
                    .SelectMany(p => p.GetComponentsInChildren<MeshRenderer>(true))
                    .SelectMany(r => r.sharedMaterials)
                    .FirstOrDefault(x => x != null && x.name == name)
                    ?? Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(x => x != null && x.name == name);
            }
            catch (Exception) { return null; }
        }
    }
}
