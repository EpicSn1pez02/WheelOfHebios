using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace WheelOfHebios
{
    /// <summary>
    /// The model made in Blender (wheel.bin, written by export_mod.py): the stand, the turning wheel, one lectern (used four
    /// times), and every place the mod needs. Change the look in Blender, export again and rebuild; no code changes.
    /// </summary>
    internal static class Model
    {
        internal struct Place
        {
            public Vector3 At, Facing, Up;
            /// <summary>+Z towards the player, +Y out of the surface.</summary>
            public Quaternion Turn => Quaternion.LookRotation(Facing, Up);
        }

        internal sealed class Shape { public Mesh Mesh; public string[] Materials; }

        public static readonly Dictionary<string, Shape> Shapes = new Dictionary<string, Shape>();
        private static readonly Dictionary<string, Place> places = new Dictionary<string, Place>();
        public static Place At(string name) => places.TryGetValue(name, out Place p) ? p : throw new InvalidDataException("wheel.bin has no place called " + name);

        private static byte[] Resource(string name)
        {
            using (Stream s = typeof(Model).Assembly.GetManifestResourceStream("WheelOfHebios." + name))
            {
                if (s == null) throw new FileNotFoundException("Embedded file missing: " + name);
                var m = new MemoryStream();
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        public static void Load()
        {
            if (Shapes.Count > 0) return;
            using (var zip = new GZipStream(new MemoryStream(Resource("wheel.bin")), CompressionMode.Decompress))
            using (var r = new BinaryReader(zip))
            {
                if (new string(r.ReadChars(4)) != "WOH1") throw new InvalidDataException("wheel.bin isn't a wheel model.");
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    string name = r.ReadString();
                    int count = r.ReadInt32();
                    var at = new Vector3[count]; var normal = new Vector3[count]; var uv = new Vector2[count];
                    for (int i = 0; i < count; i++) { at[i] = V3(r); normal[i] = V3(r); uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle()); }
                    var mesh = new Mesh { name = "Wheel of Hebios " + name, vertices = at, normals = normal, uv = uv };
                    var materials = new string[r.ReadInt32()];
                    mesh.subMeshCount = materials.Length;
                    for (int s = 0; s < materials.Length; s++)
                    {
                        materials[s] = r.ReadString();
                        var tris = new int[r.ReadInt32()];
                        for (int i = 0; i < tris.Length; i++) tris[i] = r.ReadUInt16();
                        mesh.SetTriangles(tris, s);
                    }
                    mesh.RecalculateBounds();
                    mesh.RecalculateTangents();
                    Shapes[name] = new Shape { Mesh = mesh, Materials = materials };
                }
                for (int n = r.ReadInt32(); n > 0; n--) places[r.ReadString()] = new Place { At = V3(r), Facing = V3(r), Up = V3(r) };
            }
        }

        private static Vector3 V3(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        /// <summary>Puts a shape under a parent. Its materials are the game's own, found by name.</summary>
        public static GameObject Put(string shape, GameObject parent, string name, Vector3 at, Quaternion turn, bool collide)
        {
            Shape s = Shapes[shape];
            var go = new GameObject(name) { layer = parent.layer };
            go.transform.SetParent(parent.transform, false);
            go.transform.localPosition = at;
            go.transform.localRotation = turn;
            go.AddComponent<MeshFilter>().sharedMesh = s.Mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = s.Materials.Select(m => looks[m]).ToArray();
            if (collide) go.AddComponent<MeshCollider>().sharedMesh = s.Mesh;
            return go;
        }

        private static readonly Dictionary<string, Material> looks = new Dictionary<string, Material>();

        /// <summary>Plain colours, for a game material that can't be found (after a game update, say).</summary>
        private static readonly Dictionary<string, Color> plain = new Dictionary<string, Color>
        {
            { "woodenPlanks_m", new Color(0.50f, 0.27f, 0.13f) }, { "rug_m", new Color(0.27f, 0.07f, 0.09f) }, { "cloth_flag_hebios_m", new Color(0.35f, 0.05f, 0.07f) }, { "GoldCoin_m", new Color(0.85f, 0.62f, 0.2f) },
            { "MetalPanels_castGold_m", new Color(0.9f, 0.68f, 0.18f) }, { "MetalPanels_castIron_m", new Color(0.27f, 0.28f, 0.32f) }, { "slot dark", new Color(0.03f, 0.025f, 0.02f) },
            
        };

        /// <summary>The betting plates and slots: the game's cast metal in its own Red Iron, Viridium (the game's files call it Orchi) and Darksteel colours.</summary>
        private static readonly Dictionary<string, Color> metals = new Dictionary<string, Color>
        {
            { "enamel red", new Color(0.632f, 0.308f, 0.289f) }, { "enamel green", new Color(0.469f, 0.726f, 0.339f) }, { "enamel black", new Color(0.290f, 0.259f, 0.310f) },
        };

        public static void FindLooks(Material baseMat, MelonLogger.Instance log)
        {
            looks.Clear();
            var missing = new List<string>();
            foreach (string name in Shapes.Values.SelectMany(s => s.Materials).Distinct())
            {
                Material m = null;
                if (name.EndsWith("_m")) m = Parts.FindMaterial(name);
                else if (metals.TryGetValue(name, out Color metal))
                {
                    if (Parts.FindMaterial("MetalPanels_castGold_m") is Material cast) m = new Material(cast) { name = "Wheel of Hebios " + name, color = metal };
                    else m = Parts.Mat(baseMat, "Wheel of Hebios " + name, metal, Color.black, 0.35f, 0f);
                }
                else if (name == "Fortune Wheel" && Parts.FindMaterial("woodenPlanks_m") is Material planks)
                {
                    // The wheel's red, black and green planks: the game's plank material wearing our painted picture.
                    var paint = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "Wheel of Hebios paint" };
                    if (paint.LoadImage(Resource("wheel_paint.png"), true))
{
                        m = new Material(planks) { name = "Wheel of Hebios paint", mainTexture = paint, mainTextureOffset = Vector2.zero, mainTextureScale = Vector2.one };
                        // The planks' own bumps don't line up with the painted picture: use a flat surface.
                        var flat = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { name = "Wheel of Hebios flat" };
                        flat.SetPixels(Enumerable.Repeat(new Color(1f, 0.5f, 1f, 0.5f), 4).ToArray());
                        flat.Apply();
                        if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", flat);
                    }
                }
                if (m == null)
                {
                    if (name.EndsWith("_m") || name == "Fortune Wheel") missing.Add(name);
                    m = Parts.Mat(baseMat, "Wheel of Hebios " + name, plain.TryGetValue(name, out Color c) ? c : new Color(0.5f, 0.3f, 0.2f), Color.black, 0.35f, 0f);
                }
                looks[name] = m;
            }
            if (missing.Count == 0) log.Msg("Wheel: every material found in the game.");
            else log.Warning("Wheel: these game materials weren't found, so plain colours stand in: " + string.Join(", ", missing.ToArray()) + ".");
        }
    }
}
