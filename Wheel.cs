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
    /// The wheel as every game sees it: it turns, shows the bets, the payouts and the countdown, clicks, and lights up the
    /// winners. It decides nothing: the server (Core) picks the pocket and moves the coins. Front is +Z; the origin is on
    /// the floor under the wheel. Built in code under a fixed prefab number, so the server and every game agree.
    /// </summary>
    internal sealed class Wheel : MonoBehaviour
    {
        public const string Name = "Wheel of Hebios";
        /// <summary>The game draws text a touch to the left of its position; this puts it back in the middle (-x is the player's right).</summary>
        private static readonly Vector3 Nudge = new Vector3(-0.006f, 0f, 0f);
        public const uint PrefabHash = 21253;   // fixed: placed wheels are saved by this number
        private const int Stations = WheelGame.Stations, Colours = WheelGame.Colours, Pockets = WheelGame.Pockets;
        private const float Step = 360f / Pockets;

        // ---------- places (from the Blender model) ----------

        private static Model.Place Station(int s) => Model.At("station " + s);
        public static Quaternion StationTurn(int s) => Station(s).Turn;
        private static Vector3 InStation(int s, Vector3 local) => Station(s).At + StationTurn(s) * local;
        public static Quaternion SeatTurn(int s, int c) => StationTurn(s) * Model.At("seat " + c).Turn;
        /// <summary>The bet's coin bubble: hidden inside the lectern, under its slot.</summary>
        public static Vector3 BetLocal(int s, int c) => InStation(s, Model.At("seat " + c).At + new Vector3(0f, -0.09f, 0f));
        /// <summary>The mouth of a slot, where coins are dropped.</summary>
        public static Vector3 SlitLocal(int s, int c) => InStation(s, Model.At("seat " + c).At + Model.At("seat " + c).Up * 0.03f);
        public static Vector3 WinningsLocal(int s) => InStation(s, Model.At("tray").At + new Vector3(0f, 0.04f, 0.05f));
        /// <summary>Inside a solid post: the server's number coins are real coins, and the game keeps drawing them.</summary>
        public static readonly Vector3 HiddenLocal = new Vector3(1.42f, 0.5f, 0f);
        private static Vector3 PlayerSpotLocal(int s) => InStation(s, new Vector3(0f, 0f, 0.6f));

        // ---------- docks ----------

        public static string BetName(int s, int c) => $"Hebios S{s + 1} {WheelGame.ColourNames[c]}";
        public static string WinningsName(int s) => $"Hebios S{s + 1} winnings";
        public static string OwedName(int s) => $"Hebios S{s + 1} owed";
        public const string SignalName = "Hebios result", ClockName = "Hebios clock", RatesName = "Hebios rates";
        /// <summary>The docks only the server fills (not the bet slots).</summary>
        public static bool IsServerDock(string name) =>
            IsHiddenDock(name) || (name.Contains("Hebios S") && name.EndsWith(" winnings"));
        public static bool IsHiddenDock(string name) =>
            name.EndsWith(SignalName) || name.EndsWith(ClockName) || name.EndsWith(RatesName) || (name.Contains("Hebios S") && name.EndsWith(" owed"));

        public readonly PickupDock[,] Bet = new PickupDock[Stations, Colours];
        public readonly PickupDock[] Winnings = new PickupDock[Stations], Owed = new PickupDock[Stations];
        public PickupDock Signal, Clock, Rates;
        public static int Count(PickupDock d) => d != null && d.HasDockedPickup ? d.QuantityStored : 0;

        private static readonly HashSet<Wheel> all = new HashSet<Wheel>();
        public static List<Wheel> All => all.Where(w => w != null).ToList();
        public string Id => Parts.IdFor(transform.position);
        private void OnEnable() => all.Add(this);
        private void OnDisable() => all.Remove(this);

        private Transform disc, face;
        private readonly TextRenderer[,] betText = new TextRenderer[Stations, Colours], payText = new TextRenderer[Stations, Colours];
        private readonly Renderer[,][] bubbles = new Renderer[Stations, Colours][];
        private Renderer[] signalBubble, clockBubble, ratesBubble;
        private readonly Renderer[][] owedBubbles = new Renderer[Stations][];
        private TextRenderer clockText, idText;

        private void Awake()
        {
            foreach (PickupDock d in GetComponentsInChildren<PickupDock>(true))
            {
                string n = d.gameObject.name;   // spawned copies are renamed "<id> - <name>"
                if (n.EndsWith(SignalName)) Signal = d;
                else if (n.EndsWith(ClockName)) Clock = d;
                else if (n.EndsWith(RatesName)) Rates = d;
                else
                    for (int s = 0; s < Stations; s++)
                    {
                        if (n.EndsWith(WinningsName(s))) Winnings[s] = d;
                        if (n.EndsWith(OwedName(s))) Owed[s] = d;
                        for (int c = 0; c < Colours; c++) if (n.EndsWith(BetName(s, c))) Bet[s, c] = d;
                    }
            }
            for (int s = 0; s < Stations; s++)
            {
                int station = s;
                InteractionFilter filter = (Interactor i, Interactable it, ref bool result) => OnlyThePlayer(station, i, ref result);
                for (int c = 0; c < Colours; c++) if (Bet[s, c] != null) Bet[s, c].InteractionFilter += filter;
                if (Winnings[s] != null) Winnings[s].InteractionFilter += filter;
            }
            if (ApplicationManager.IsHeadless) return;

            disc = transform.Find("Visual/Wheel");
            face = transform.Find("Visual/Wheel/Face");
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++)
                {
                    betText[s, c] = Text($"Bet {s}-{c}");
                    payText[s, c] = Text($"Pays {s}-{c}");
                    betShown[s, c] = -1;
                }
            clockText = Text("Clock");
            idText = Text("Id");
            awakeAt = Time.time;
        }

        private TextRenderer Text(string name) => transform.Find(name)?.GetComponent<TextRenderer>();

        // ---------- each game: watch the server's codes, turn the wheel, show the numbers ----------

        private const float ReachSpeed = 540f, SettleSpeed = 360f;
        /// <summary>The wheel turns this long before the server says where it lands...</summary>
        public const float ResultDelay = 1.5f;
        /// <summary>...and takes this long to slow down onto that pocket.</summary>
        public const float SettleTime = 6f;   // long enough that it creeps past the last few pockets

        private float awakeAt, nextLook, angle, speed, spinStart, settleStart, settleFrom, settleTo, nextClick;
        private bool spinning, settling, near = true, fitted;
        private int lastSignal, pocket = -1, passed = int.MinValue, clockShown = int.MinValue, ratesShown;
        private readonly int[,] betShown = new int[Stations, Colours];
        private readonly int[,] lastBets = new int[Stations, Colours];
        private readonly float[,] lowerSince = new float[Stations, Colours];
        private int[,] spinBets = new int[Stations, Colours];
        private string idShown;
        private bool mismatch;   // the server runs another protocol: don't act on codes this game may misread

        private void Update()
        {
            if (ApplicationManager.IsHeadless) return;
            float now = Time.time;
            WatchSignal(now);
            Turn(now, Time.deltaTime);
            LevelFace(Time.deltaTime);
            if (now < nextLook) return;
            nextLook = now + 0.2f;
            Vector3? me = ViewerPosition();
            near = me == null || (me.Value - transform.position).sqrMagnitude < 30f * 30f;   // unknown counts as near
            Docks.KeepHidden(Signal, ref signalBubble);
            Docks.KeepHidden(Clock, ref clockBubble);
            Docks.KeepHidden(Rates, ref ratesBubble);
            for (int s = 0; s < Stations; s++) Docks.KeepHidden(Owed[s], ref owedBubbles[s]);
            for (int s = 0; s < Stations; s++) for (int c = 0; c < Colours; c++) Docks.KeepHidden(Bet[s, c], ref bubbles[s, c]);
            if (!near) return;
            if (!fitted && now - awakeAt > 1f) FitText();   // text has no size until the game has drawn it once
            if (!fitted) return;
            ShowBets();
            ShowRates();
            if (!mismatch) ShowClock();
            string id = Id;
            if (id != idShown) { idShown = id; Show(idText, id); }
        }

        private void WatchSignal(float now)
        {
            int code = Count(Signal);
            if (code == lastSignal) return;
            lastSignal = code;
            if (mismatch) return;
            int kind = code % 100;
            if (now - awakeAt < 4f)
            {
                // What the dock holds as the wheel loads in is an old result: just rest on it, like everyone else's.
                if (code >= 100 && kind < Pockets && disc != null) { angle = -kind * Step; disc.localRotation = Quaternion.Euler(0f, 0f, angle); }
                return;
            }
            if (code < 100) return;
            if (!spinning) { spinning = true; settling = false; spinStart = now; speed = 0f; spinBets = (int[,])lastBets.Clone(); }
            if (kind < Pockets) LandOn(kind, now);
        }

        /// <summary>Slows the wheel so this pocket stops under the pointer.</summary>
        private void LandOn(int target, float now)
        {
            pocket = target;
            settleFrom = angle;
            settleTo = angle + Mathf.Max(speed, SettleSpeed) * SettleTime / 3f;   // a cubic ease-out starting at this speed covers this far
            settleTo += Mathf.Repeat((-target + UnityEngine.Random.Range(-0.3f, 0.3f)) * Step - settleTo, 360f);
            settleStart = now;
            settling = true;
        }

        private void Turn(float now, float dt)
        {
            if (!spinning) return;
            if (settling)
            {
                float left = 1f - Mathf.Clamp01((now - settleStart) / SettleTime);
                angle = Mathf.Lerp(settleTo, settleFrom, left * left * left);
                if (left <= 0f) { spinning = settling = false; Landed(); }
            }
            else
            {
                speed = Mathf.MoveTowards(speed, ReachSpeed, dt * 900f);
                angle += speed * dt;
                if (now - spinStart > ResultDelay + 6f) spinning = false;   // never heard back from the server
            }
            if (disc != null) disc.localRotation = Quaternion.Euler(0f, 0f, angle);
            int p = Mathf.FloorToInt(angle / Step + 0.5f);
            if (p == passed) return;
            passed = p;
            if (!near || now < nextClick) return;
            nextClick = now + 0.05f;   // at full speed pockets pass faster than that; it still sounds like a ratchet
            Sounds.Click(gameObject, transform.TransformPoint(Model.At("pointer").At));
        }

        /// <summary>The golden face spins with the wheel, but turns itself upright for the countdown, which stands on its nose.</summary>
        private void LevelFace(float dt)
        {
            if (face == null || spinning || clockShown < 0) return;
            face.localRotation = Quaternion.RotateTowards(face.localRotation, Quaternion.Inverse(disc.localRotation), dt * 240f);
        }

        private void Landed()
        {
            int mine = MyStation();
            if (mine >= 0 && spinBets[mine, WheelGame.ColourOf(pocket)] > 0) Sounds.Win(this);
        }

        private void ShowBets()
        {
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++)
                {
                    int bet = Count(Bet[s, c]);
                    // The spin empties the slots just before it starts here, so a lower count only counts once it has lasted.
                    if (bet >= lastBets[s, c]) lowerSince[s, c] = Time.time;
                    if (!spinning && (bet >= lastBets[s, c] || Time.time - lowerSince[s, c] > 1.5f)) lastBets[s, c] = bet;
                    if (bet == betShown[s, c] || betText[s, c] == null) continue;
                    betShown[s, c] = bet;
                    betText[s, c].transform.localScale = betScale * (bet > 9999 ? 0.62f : 1f);
                    Show(betText[s, c], bet.ToString());
                }
        }

        private void ShowClock()
        {
            int code = Count(Clock);
            int seconds = !spinning && code >= 1 && code < WheelGame.ClockIdle ? code - 1 : -1;
            if (seconds != clockShown)
            {
                clockShown = seconds;
                Show(clockText, seconds >= 0 ? seconds.ToString() : "");
                if (seconds >= 1 && seconds <= 5) Sounds.Tick(gameObject, transform.TransformPoint(Model.At("clock").At));
            }
        }

        private void ShowRates()
        {
            int code = Count(Rates);
            if (code < 10000 || code == ratesShown) return;
            ratesShown = code;
            if (code / 10000 != WheelGame.Protocol) { ShowMismatch(serverOlder: code / 10000 < WheelGame.Protocol); return; }
            int green = code / 100 % 100, redBlack = code % 100;
            MelonLogger.Msg($"Wheel of Hebios {Id}: the server pays {redBlack}x on red or black and {green}x on green.");
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++) Show(payText[s, c], (c == WheelGame.Green ? green : redBlack) + "X");
        }

        /// <summary>The plates of every stand say who has to update, in place of the payouts. The bet counts stay, and the wheel stands still.</summary>
        private void ShowMismatch(bool serverOlder)
        {
            if (mismatch) return;
            mismatch = true;
            spinning = settling = false;
            Show(clockText, "");
            // By colour: red, green, black. The player sees them the other way round.
            string[] words = serverOlder ? new[] { "UPDATE", "NEEDS", "SERVER" } : new[] { "MOD", "YOUR", "UPDATE" };
            float fit = Size(payText[0, 0], "UPDATE", 0.165f, 0.028f);
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++)
                {
                    if (payText[s, c] != null) payText[s, c].transform.localScale *= fit;
                    Show(payText[s, c], words[c]);
                }
            MelonLogger.Warning($"Wheel of Hebios {Id} can't be shown correctly: " + (serverOlder
                ? "the server's copy of the mod is older than this game's. The server needs the same WheelOfHebios.dll as the players, and a restart."
                : "this game's copy of the mod is older than the server's. Put the server's version of WheelOfHebios.dll in this game's Mods folder and restart."));
        }

        private static void Show(TextRenderer t, string text)
        {
            if (t == null) return;
            try { t.gameObject.SetActive(true); t.SetVisibility(true); t.Text = text; t.Refresh(isForced: true); }
            catch (Exception) { }
        }

        // ---------- sizing the text to its plates, once per wheel ----------

        private Vector3 betScale = Vector3.one;

        private void FitText()
        {
            fitted = true;
            float bet = Size(betText[0, 0], "8888", 0.165f, 0.046f), pay = Size(payText[0, 0], "88X", 0.080f, 0.020f);
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++)
                {
                    if (betText[s, c] != null) { betText[s, c].transform.localScale *= bet; betScale = betText[s, c].transform.localScale; }
                    if (payText[s, c] != null) { payText[s, c].transform.localScale *= pay; Show(payText[s, c], ""); }   // blank until the server says
                }
            if (clockText != null) clockText.transform.localScale *= Size(clockText, "88", 0.16f, 0.12f);
            if (idText != null) idText.transform.localScale *= Size(idText, "MMMM", 0.30f, 0.09f);
            Show(clockText, "");
        }

        /// <summary>How much to scale a label so this text fits in width x height.</summary>
        private float Size(TextRenderer t, string sample, float width, float height)
        {
            if (t == null) return 1f;
            Quaternion was = t.transform.rotation;
            try
            {
                Show(t, sample);
                t.transform.rotation = transform.rotation * upright;   // stood up straight, so its bounds are its real size
                Renderer[] rs = t.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray();
                if (rs.Length == 0) return 1f;
                Bounds b = rs[0].bounds;
                foreach (Renderer r in rs) b.Encapsulate(r.bounds);
                float w = Parts.Flat(b.size), h = b.size.y;
                return w < 1e-4f || h < 1e-4f ? 1f : Mathf.Min(width / w, height / h);
            }
            catch (Exception e) { MelonLogger.Warning("Wheel of Hebios: couldn't size a label: " + e.Message); return 1f; }
            finally { t.transform.rotation = was; }
        }

        // ---------- who stands where ----------

        /// <summary>The server allows more than the games do, so a player whose position lags a little is never refused.</summary>
        private const float GrabTolerance = 0.35f, ServerGrabTolerance = 1f;

        /// <summary>Server: may this hand take coins out of this dock? Docks that aren't a wheel's are always fine.</summary>
        public static bool ServerAllows(PickupDock dock, Interactor hand)
        {
            string name = dock.gameObject.name;
            if (IsHiddenDock(name)) return false;
            if (!name.Contains("Hebios S")) return true;
            Wheel w = dock.GetComponentInParent<Wheel>();
            bool allowed = true;
            for (int s = 0; w != null && s < Stations; s++)
                if (name.Contains($"Hebios S{s + 1} ")) w.OnlyThePlayer(s, hand, ref allowed, ServerGrabTolerance);
            return allowed;
        }

        /// <summary>A station's coins can only be taken by the player standing nearest to it.</summary>
        private void OnlyThePlayer(int station, Interactor interactor, ref bool result, float tolerance = GrabTolerance)
        {
            if (!result) return;
            try
            {
                PlayerController me = interactor?.Controller?.PlayerController;
                if (me == null || me.Head == null) return;
                Vector3 spot = transform.TransformPoint(PlayerSpotLocal(station));
                float mine = Parts.Flat(me.Head.position - spot);
                foreach (var ip in global::Player.AllPlayers)
                {
                    PlayerController pc = (ip as global::Player)?.PlayerController;
                    if (pc == null || pc == me || pc.Head == null) continue;
                    if (Parts.Flat(pc.Head.position - spot) + tolerance < mine) { result = false; return; }
                }
            }
            catch (Exception) { }   // never block a grab because of an error
        }

        /// <summary>The player standing nearest a station, or 0.</summary>
        public int PlayerAt(int station)
        {
            Vector3 spot = transform.TransformPoint(PlayerSpotLocal(station));
            int best = 0;
            float bestD = 2.5f;
            foreach (var ip in global::Player.AllPlayers)
            {
                PlayerController pc = (ip as global::Player)?.PlayerController;
                if (pc == null || pc.Head == null || ip.UserInfo == null) continue;
                float d = Parts.Flat(pc.Head.position - spot);
                if (d < bestD) { bestD = d; best = ip.UserInfo.Identifier; }
            }
            return best;
        }

        /// <summary>The station this game's own player stands at, or -1.</summary>
        private int MyStation()
        {
            Vector3? me = ViewerPosition();
            int best = -1;
            float bestD = 1.6f;
            for (int s = 0; me != null && s < Stations; s++)
            {
                float d = Parts.Flat(me.Value - transform.TransformPoint(PlayerSpotLocal(s)));
                if (d < bestD) { bestD = d; best = s; }
            }
            return best;
        }

        private static Vector3? ViewerPosition()
        {
            try
            {
                PlayerController pc = PlayerController.Current;
                if (pc != null && pc.Head != null) return pc.Head.position;
            }
            catch (Exception) { }
            Camera cam = Camera.main;   // the game's VR camera isn't tagged MainCamera, so this is only a fallback
            return cam != null ? cam.transform.position : (Vector3?)null;
        }

        // ---------- building the prefab ----------

        private static GameObject staging;
        /// <summary>How the game's text has to be turned to stand upright and be read from the wheel's front.</summary>
        private static Quaternion upright = Quaternion.identity;

        public static void Register(MelonLogger.Instance log)
        {
            if (PrefabManager.Exists(PrefabHash))
                throw new InvalidOperationException($"Prefab {PrefabHash} is already used by {Parts.OwnerOf(PrefabManager.GetPrefab(PrefabHash))}.");
            Model.Load();
            staging = new GameObject("Wheel of Hebios template (inactive)");
            staging.SetActive(false);
            DontDestroyOnLoad(staging);
            var root = new GameObject(Name);
            root.transform.SetParent(staging.transform, false);

            Build(root, log);
            NetworkEntity entity = root.AddComponent<NetworkEntity>();
            NetworkPrefab prefab = root.AddComponent<NetworkPrefab>();
            prefab.SaveMode = ATT.Saving.SaveMode.Base;
            root.AddComponent<Wheel>();
            Docks.Add(root, prefab, log);
            AddText(root, log);

            Parts.ApplyPrefabAttributes(entity);
            Parts.ApplyPrefabAttributes(prefab);
            const BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(NetworkPrefab).GetField("hash", inst).SetValue(prefab, (int)PrefabHash);
            FieldInfo entityHash = typeof(NetworkEntity).GetField("hash", inst);
            entityHash.SetValue(entity, (int)PrefabHash);
            prefab.Initialize();
            entity.OnValidate();
            typeof(PrefabManager).GetMethod("AddToPrefabMap", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { new[] { prefab } });

            if (prefab.Hash != PrefabHash) throw new InvalidOperationException("the prefab number did not stick.");
            int[] parts = root.GetComponentsInChildren<NetworkEntity>(true).Select(e => (int)entityHash.GetValue(e)).ToArray();
            if (parts.Distinct().Count() != parts.Length)
                throw new InvalidOperationException("parts share a hash: " + string.Join(", ", parts.Select(h => h.ToString()).ToArray()));
            log.Msg($"Registered structure: {Name} (prefab {PrefabHash}, {parts.Length} network parts). Spawn it with: spawn <player> {PrefabHash}");
        }

        private static void Build(GameObject root, MelonLogger.Instance log)
        {
            Material baseMat = Docks.DonorMaterial();
            Model.FindLooks(baseMat, log);
            var v = new GameObject("Visual") { layer = Mathf.Max(0, LayerMask.NameToLayer("Ground")) };
            v.transform.SetParent(root.transform, false);
            Model.Put("Stand", v, "Stand", Vector3.zero, Quaternion.identity, true);
            GameObject wheel = Model.Put("Wheel", v, "Wheel", Model.At("wheel").At, Quaternion.identity, false);
            Model.Put("Face", wheel, "Face", Vector3.zero, Quaternion.identity, false);
            for (int s = 0; s < Stations; s++)
            {
                Model.Put("Lectern", v, "Lectern " + (s + 1), Station(s).At, StationTurn(s), true);
            }
        }

        private static void AddText(GameObject root, MelonLogger.Instance log)
        {
            TextRenderer donor = root.GetComponentsInChildren<TextRenderer>(true).FirstOrDefault(t => InDock(t.transform, WinningsName(0)));
            if (donor == null) { log.Warning("Wheel: the game's coin bubble has no number to copy, so bets and the countdown won't show."); return; }
            // The first station's Winnings number stands upright facing its player, so that turn less the station's own is "upright".
            upright = Quaternion.Inverse(StationTurn(0)) * (Quaternion.Inverse(root.transform.rotation) * donor.transform.rotation);
            Vector3 scale = donor.transform.lossyScale * 0.4f;
            object digits = Parts.FindFieldValue(donor, "material");
            TextFont letters = Parts.LetteredFont(out object letterInk, out _);
            // Seen in the game: the numbers sit with their middle on the position, the letters 11 mm above it.
            var cream = new Color(0.98f, 0.93f, 0.78f);
            var brass = new Color(1f, 0.86f, 0.45f);
            for (int s = 0; s < Stations; s++)
                for (int c = 0; c < Colours; c++)
                {
                    Model.Place p = Model.At("plate " + c);
                    Quaternion flat = StationTurn(s) * Quaternion.LookRotation(p.Up, -p.Facing) * upright;   // lying on the plate, its top away from the player
                    Make(root, donor, $"Bet {s}-{c}", "0", InStation(s, p.At + p.Up * 0.011f - p.Facing * 0.012f + Nudge), flat, scale, null, digits, cream);
                    Make(root, donor, $"Pays {s}-{c}", "2X", InStation(s, p.At + p.Up * 0.011f + p.Facing * 0.042f + Nudge), flat, scale, letters, letterInk, cream);
                }
            Make(root, donor, "Clock", "20", Model.At("clock").At, upright, scale, null, digits, new Color(0.10f, 0.03f, 0.03f));   // dark, to read on the gold
            Make(root, donor, "Id", "ID", Model.At("id").At, Quaternion.Euler(0f, 180f, 0f) * upright, scale, letters, letterInk, brass);
        }

        private static bool InDock(Transform t, string dock)
        {
            for (; t != null; t = t.parent) if (t.name == dock) return true;
            return false;
        }

        private static void Make(GameObject root, TextRenderer donor, string name, string text, Vector3 at, Quaternion turn, Vector3 scale, TextFont font, object ink, Color color)
        {
            Parts.Label(root, donor, text, at, turn, scale, font, ink, color);
            root.transform.Find(Parts.LabelPrefix + text).name = name;
        }
    }
}
