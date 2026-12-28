using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Alta.Inventory;
using Alta.Networking;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: MelonInfo(typeof(WheelOfHebios.Core), "Wheel of Hebios", WheelOfHebios.Core.Version, "Epic")]
[assembly: MelonGame("Alta", "A Township Tale")]

namespace WheelOfHebios
{
    /// <summary>
    /// A betting wheel for up to four stations at once: spawn &lt;player&gt; 21253. Coins in a lectern's red, green or black slot
    /// are that player's bet. The first bet starts the countdown; then the server takes the bets, draws a pocket, and pays the
    /// winners into their own coin tray. Install on BOTH server and games. Everything that decides money runs on the server.
    /// </summary>
    public sealed class Core : MelonMod
    {
        public const string Version = "0.1.11";

        private MelonPreferences_Entry<int> redBlackPays, greenPays, maxBet;
        private MelonPreferences_Entry<float> roundSeconds;
        private readonly RandomNumberGenerator rng = RandomNumberGenerator.Create();
        private readonly Dictionary<Wheel, Round> rounds = new Dictionary<Wheel, Round>();
        private Ledger ledger;
        private bool ready;
        private float nextCheck;

        private sealed class Round
        {
            public string Id;
            public readonly Bets Bets = new Bets();
            public readonly List<Put> Puts = new List<Put>();
            public float SpinAt = -1f, ResultAt, SettleAt;
            public bool Spinning, ResultSent;
            public int Pocket;
            public Bets.Result Result;
            /// <summary>Coins won at each station and not in its tray yet. Saved in the wheel's hidden "owed" docks (see Mirror).</summary>
            public readonly long[] Owed = new long[WheelGame.Stations];
            public readonly float[] PayAt = new float[WheelGame.Stations], PrimedAt = Enumerable.Repeat(-100f, WheelGame.Stations).ToArray();
            public readonly int[] PayTries = new int[WheelGame.Stations];
            public float NextClock;
            public readonly int[,] PutBy = new int[WheelGame.Stations, WheelGame.Colours];
            public long Held(int s) => Owed[s] + Puts.Where(p => p.S == s).Sum(p => (long)p.Coins);
            public readonly int[,] TakenBy = new int[WheelGame.Stations, WheelGame.Colours];
            public readonly int[] CashedBy = new int[WheelGame.Stations], LastWinnings = Enumerable.Repeat(-1, WheelGame.Stations).ToArray();
            public readonly float[] TookBackAt = Enumerable.Repeat(-100f, WheelGame.Stations).ToArray();
        }

        /// <summary>Coins the server has picked up at a slot and still has to put in it.</summary>
        private sealed class Put { public int S, C, Player, Coins, Tries; public float Next; }

        // ---------- start-up ----------

        public override void OnInitializeMelon()
        {
            var cat = MelonPreferences.CreateCategory("WheelOfHebios", "Wheel of Hebios");
            redBlackPays = cat.CreateEntry("RedBlackPays", 2, description: "Server: what a winning bet on red or black pays, as a multiple of the bet (1-99). " +
                "Each has 12 of the 25 pockets (48%), so 2 pays back 96% on average.");
            greenPays = cat.CreateEntry("GreenPays", 24, description: "Server: what a winning bet on green pays (1-99). Green has 1 of the 25 pockets (4%), so 24 pays back 96% on average, like red and black.");
            roundSeconds = cat.CreateEntry("RoundSeconds", 20f, description: "Server: seconds to bet after the first coin goes in (5-120).");
            maxBet = cat.CreateEntry("MaxBet", 100, description: "Server: most coins one slot can put into one spin (0 = no limit). Coins over it wait for the next spin. " +
                "Stay at 5,100 or less with green paying 24: the game can only show stacks up to 123,456 coins.");
        }

        public override void OnLateInitializeMelon()
        {
            try
            {
                LoggerInstance.Msg($"Wheel of Hebios v{Version} on the {(ApplicationManager.IsHeadless ? "server" : "game")}, fingerprint {Fingerprint()}. The server's and the game's have to match.");
                Wheel.Register(LoggerInstance);
                if (ApplicationManager.IsHeadless)
                {
                    float rb = WheelGame.Rate(redBlackPays.Value) * 12f / 25f, g = WheelGame.Rate(greenPays.Value) / 25f;
                    LoggerInstance.Msg($"Red and black pay {WheelGame.Rate(redBlackPays.Value)}x (return {rb * 100:0.#}%), green pays {WheelGame.Rate(greenPays.Value)}x (returns {g * 100:0.#}%), {RoundSeconds:0} s to bet.");
                    if (rb > 1f || g > 1f) LoggerInstance.Warning("A colour pays back more than 100% on average, so players will win coins over time.");
                    ledger = new Ledger(Path.Combine(MelonEnvironment.UserDataDirectory, "WheelOfHebios", "Ledger"), LoggerInstance);
                    ledger.SetRates(redBlackPays.Value, greenPays.Value);
                }
                ready = true;
            }
            catch (Exception e) { LoggerInstance.Error("The wheel couldn't be set up, so it's off: " + e); }
        }

        private static string Fingerprint()
        {
            try
            {
                using (var sha = SHA256.Create()) using (FileStream f = File.OpenRead(typeof(Core).Assembly.Location))
                    return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").Substring(0, 12);
            }
            catch (Exception) { return "?"; }
        }

        private float RoundSeconds => Mathf.Clamp(roundSeconds.Value, 5f, 120f);

        // ---------- the server's tick ----------

        public override void OnFixedUpdate()
        {
            if (!ready || ledger == null || !NetworkSceneManager.IsServer) return;
            float now = Time.time;
            if (now < nextCheck) return;
            nextCheck = now + 0.1f;
            foreach (Wheel gone in rounds.Keys.Where(w => w == null).ToList())
            {
                // Everyone walked off and the area unloaded. Wins and coins on their way in were saved with the wheel (see Mirror).
                Round r = rounds[gone];
                rounds.Remove(gone);
                if (r.Spinning) Try(r.Id, () => Landed(r));
            }
            foreach (Wheel w in Wheel.All)
            {
                if (!rounds.TryGetValue(w, out Round r)) rounds[w] = r = Start(w);
                Try(r.Id, () =>
                {
                    try
                    {
                        TrackHands(w, r);
                        if (AnyoneNear(w)) TakeInCoins(w, r, now);
                        PutCoins(w, r, now);
                        RunRound(w, r, now);
                        PayOut(w, r, now);
                    }
                    finally { for (int s = 0; s < WheelGame.Stations; s++) Mirror(w, r, s); }
                });
            }
            ledger.Flush(now);
        }

        private readonly Dictionary<string, float> complained = new Dictionary<string, float>();

        /// <summary>One wheel's trouble mustn't stop the others, or fill the log ten times a second.</summary>
        private void Try(string what, Action work)
        {
            try { work(); }
            catch (Exception e)
            {
                if (complained.TryGetValue(what, out float last) && Time.time - last < 30f) return;
                complained[what] = Time.time;
                LoggerInstance.Error($"Wheel {what}: {e}");
            }
        }

        private Round Start(Wheel w)
        {
            var r = new Round { Id = w.Id };
            for (int s = 0; s < WheelGame.Stations; s++)
            {
                int station = s;
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    int colour = c;
                    if (w.Bet[s, c] != null) w.Bet[s, c].ItemDocked += (hand, pickup, dock) =>
                    {
                        if (hand == null) return;   // the server's own coins
                        int who = PlayerOf(hand, pickup);
                        if (who != 0) r.PutBy[station, colour] = who;
                    };
                    if (w.Bet[s, c] != null) w.Bet[s, c].ItemUndocked += (hand, pickup, dock) =>
                    {
                        // Coins just taken back out are left alone for a few seconds, so the hand can carry them away.
                        if (pickup != null && pickup.Entity != null) takenBack[pickup.Entity.Identifier] = Time.time;
                        int who = PlayerOf(hand, pickup);
                        if (who != 0) r.TakenBy[station, colour] = who;
                    };
                }
                if (w.Winnings[s] != null) w.Winnings[s].ItemUndocked += (hand, pickup, dock) =>
                {
                    int who = PlayerOf(hand, pickup);
                    if (who != 0) r.CashedBy[station] = who;
                };
            }
            for (int s = 0; s < WheelGame.Stations; s++)
            {
                r.Owed[s] = Wheel.Count(w.Owed[s]);
                if (r.Owed[s] > 0) LoggerInstance.Msg($"Wheel {r.Id} station {s + 1}: {r.Owed[s]} coin(s) were still owed when it was saved; paying them now.");
            }
            Vector3 at = w.transform.position;
            LoggerInstance.Msg($"Wheel {r.Id} is running at {at.x:0}, {at.y:0}, {at.z:0}.");
            return r;
        }

        private static bool AnyoneNear(Wheel w)
        {
            foreach (var ip in global::Player.AllPlayers)
            {
                PlayerController pc = (ip as global::Player)?.PlayerController;
                if (pc != null && pc.Head != null && (pc.Head.position - w.transform.position).sqrMagnitude < 64f) return true;
            }
            return false;
        }

        // ---------- bets ----------

        private const float TakeBackGrace = 6f;
        private readonly Dictionary<uint, float> takenBack = new Dictionary<uint, float>();
        private readonly Collider[] hits = new Collider[96], inside = new Collider[32];

        /// <summary>Coins hands have put into or taken out of the slots and trays since the last look.</summary>
        private void TrackHands(Wheel w, Round r)
        {
            for (int s = 0; s < WheelGame.Stations; s++)
            {
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    PickupDock dock = w.Bet[s, c];
                    if (dock == null) continue;
                    int count = Wheel.Count(dock), by = r.TakenBy[s, c], here = w.PlayerAt(s);
                    int adder = r.PutBy[s, c] != 0 ? r.PutBy[s, c] : count > 0 && dock.DockedPickup.LastInteractorPlayerId != 0 ? dock.DockedPickup.LastInteractorPlayerId : here;
                    int taker = by != 0 ? by : here;
                    int change = r.Bets.Observe(s, c, count, adder, taker);
                    r.PutBy[s, c] = 0;
                    if (change > 0) Bet(r, s, c, adder, change, count);
                    if (change >= 0) continue;
                    r.TakenBy[s, c] = 0;
                    r.TookBackAt[s] = Time.time;
                    ledger.TakenBack(taker, r.Id, -change, WheelGame.ColourNames[c]);
                    LoggerInstance.Msg($"Wheel {r.Id} station {s + 1}: player {taker} took {-change} coin(s) back off {WheelGame.ColourNames[c]} ({count} left).");
                }
                int win = Wheel.Count(w.Winnings[s]);
                if (win < r.LastWinnings[s])
                {
                    int who = r.CashedBy[s] != 0 ? r.CashedBy[s] : w.PlayerAt(s);
                    r.CashedBy[s] = 0;
                    ledger.CashedOut(who, r.Id, r.LastWinnings[s] - win);
                    LoggerInstance.Msg($"Wheel {r.Id} station {s + 1}: player {who} took {r.LastWinnings[s] - win} coin(s) out of the tray ({win} left).");
                }
                r.LastWinnings[s] = win;
            }
        }

        private void Bet(Round r, int s, int c, int player, int coins, int now)
        {
            ledger.Inserted(player, r.Id, coins, WheelGame.ColourNames[c]);
            LoggerInstance.Msg($"Wheel {r.Id} station {s + 1}: player {player} bet {coins} coin(s) on {WheelGame.ColourNames[c]} ({now} there now).");
        }

        /// <summary>Loose coins at a slot, and coin pouches touched to it, go in.</summary>
        private void TakeInCoins(Wheel w, Round r, float now)
        {
            uint coin = CommonPrefabs.CoinPrefab.Hash;
            for (int s = 0; s < WheelGame.Stations; s++)
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    if (w.Bet[s, c] == null) continue;
                    // At the slot's mouth, and round the hidden bubble under it, where a coin that slipped through lands.
                    int n = Physics.OverlapSphereNonAlloc(w.transform.TransformPoint(Wheel.SlitLocal(s, c)), 0.07f, hits, ~0, QueryTriggerInteraction.Ignore), mouth = n;
                    int m = Physics.OverlapSphereNonAlloc(w.transform.TransformPoint(Wheel.BetLocal(s, c)), 0.09f, inside, ~0, QueryTriggerInteraction.Ignore);
                    for (int k = 0; k < m && n < hits.Length; k++) hits[n++] = inside[k];
                    var seen = new HashSet<Pickup>();
                    for (int i = 0; i < n; i++)
                    {
                        Rigidbody body = hits[i] != null ? hits[i].attachedRigidbody : null;
                        Pickup p = body != null ? body.GetComponent<Pickup>() : null;
                        if (p == null || !seen.Add(p) || p.IsDocked) continue;
                        NetworkEntity e = p.Entity;
                        if (e == null || e.IsBeingDestroyed || e.Prefab == null) continue;
                        if (takenBack.TryGetValue(e.Identifier, out float when) && now - when < TakeBackGrace) continue;
                        bool loose = e.Prefab.Hash == coin, held = p.IsInteractedWith;
                        if (loose && held) continue;                                                      // still in a hand
                        if (!loose && (i >= mouth || p.SubDocks == null || now - r.TookBackAt[s] < TakeBackGrace)) continue;   // a pouch carrying coins away
                        int player = p.LastInteractorPlayerId, coins = 0;
                        long room = WheelGame.MaxSynced - r.Held(s);   // what the save can still hold for this station
                        if (!loose) coins = Empty(p, coin, room);
                        else if (room > 0) { coins = 1; e.SceneDestroy(); }
                        if (coins <= 0) continue;
                        Put same = r.Puts.FirstOrDefault(x => x.S == s && x.C == c && x.Player == player);
                        if (same != null) same.Coins += coins;
                        else r.Puts.Add(new Put { S = s, C = c, Player = player, Coins = coins, Next = now });
                    }
                }
            if (takenBack.Count > 500) foreach (uint old in takenBack.Where(kv => now - kv.Value > TakeBackGrace).Select(kv => kv.Key).ToList()) takenBack.Remove(old);
        }

        /// <summary>Takes the coins out of a pouch (and pouches in it), up to this many. Returns how many.</summary>
        private static int Empty(Pickup container, uint coin, long room)
        {
            int total = 0;
            foreach (PickupDock dock in container.SubDocks.TotalDocks.ToList())
            {
                if (dock == null || !dock.HasDockedPickup || dock.QuantityStored <= 0) continue;
                NetworkEntity docked = dock.DockedPickup.Entity;
                if (docked == null || docked.Prefab == null || docked.Prefab.Hash != coin) continue;
                int had = dock.QuantityStored;
                dock.DestroyAmount((int)Math.Min(had, room - total));
                total += had - (dock.HasDockedPickup ? dock.QuantityStored : 0);
                if (total >= room) break;
            }
            return total;
        }

        /// <summary>
        /// An empty slot gets one coin first and the rest a moment later: players' games miss a big stack that arrives in an
        /// empty bubble all at once. Coins that won't go in are kept and tried again, never dropped.
        /// </summary>
        private void PutCoins(Wheel w, Round r, float now)
        {
            foreach (Put p in r.Puts.ToList())
            {
                if (now < p.Next) continue;
                PickupDock dock = w.Bet[p.S, p.C];
                int before = Wheel.Count(dock), add = before == 0 ? 1 : Math.Min(p.Coins, WheelGame.MaxSynced - before);
                string why = add <= 0 ? "the slot is full" : Docks.SetCount(dock, before + add);
                if (why != null)
                {
                    p.Next = now + 1f;
                    if (++p.Tries % 30 == 1) LoggerInstance.Warning($"Couldn't put {p.Coins} coin(s) from player {p.Player} on {WheelGame.ColourNames[p.C]} at wheel {r.Id} ({why}); trying again.");
                    continue;
                }
                r.Bets.Observe(p.S, p.C, before + add, p.Player, p.Player);
                Bet(r, p.S, p.C, p.Player, add, before + add);
                p.Coins -= add;
                p.Next = now + 0.25f;
                p.Tries = 0;
                if (p.Coins <= 0) r.Puts.Remove(p);
            }
        }

        // ---------- the round ----------

        private void RunRound(Wheel w, Round r, float now)
        {
            if (r.Spinning)
            {
                if (!r.ResultSent && now >= r.ResultAt) { r.ResultSent = true; Signal(w, r, r.Pocket); }
                if (now >= r.SettleAt) Landed(r);
            }
            else
            {
                bool any = false;
                foreach (PickupDock d in w.Bet) any |= Wheel.Count(d) > 0;
                if (any && r.SpinAt < 0f) { r.SpinAt = now + RoundSeconds; LoggerInstance.Msg($"Wheel {r.Id}: bets are open for {RoundSeconds:0} s."); }
                if (!any && r.SpinAt >= 0f) { r.SpinAt = -1f; LoggerInstance.Msg($"Wheel {r.Id}: every bet was taken back, so there's no spin."); }
                // Coins on their way in get a moment to land, but feeding in more can't hold up the wheel.
                if (r.SpinAt >= 0f && now >= r.SpinAt && (now >= r.SpinAt + 3f || !r.Puts.Any(p => p.Tries == 0))) Spin(w, r, now);
            }
            if (now < r.NextClock) return;
            string why = ShowCode(w.Clock, r.SpinAt >= 0f ? WheelGame.EncodeClock(Mathf.CeilToInt(r.SpinAt - now)) : WheelGame.ClockIdle)
                ?? ShowCode(w.Rates, WheelGame.EncodeRates(redBlackPays.Value, greenPays.Value))
                ?? (Wheel.Count(w.Signal) == 0 ? ShowCode(w.Signal, 1) : null);   // ready before the first spin needs it
            if (why == null) return;
            r.NextClock = now + 5f;
            LoggerInstance.Warning($"Couldn't show wheel {r.Id}'s countdown or payouts ({why}).");
        }

        /// <summary>Puts a number in a hidden dock: one coin first, as in PutCoins. Returns null, or what went wrong.</summary>
        private static string ShowCode(PickupDock dock, int code)
        {
            int shown = Wheel.Count(dock);
            return dock == null || shown == code ? null : Docks.SetCount(dock, shown == 0 ? 1 : code);
        }

        /// <summary>
        /// Takes the bets, draws the pocket and books the wins, all in one go, so nothing that happens during the show (a
        /// restart, everyone leaving) can change or lose the outcome. The tray fills when the wheel has stopped.
        /// </summary>
        private void Spin(Wheel w, Round r, float now)
        {
            r.SpinAt = -1f;
            int total = 0;
            for (int s = 0; s < WheelGame.Stations; s++)
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    PickupDock dock = w.Bet[s, c];
                    int before = Wheel.Count(dock);
                    if (before <= 0) continue;
                    // Never more than could be paid out: coins over the limit stay in the slot for the next spin.
                    long most = (WheelGame.MaxSynced - r.Held(s)) / WheelGame.Rate(c == WheelGame.Green ? greenPays.Value : redBlackPays.Value);
                    if (maxBet.Value > 0) most = Math.Min(most, maxBet.Value);
                    if (most <= 0) { LoggerInstance.Warning($"Wheel {r.Id} station {s + 1} sits this spin out: {r.Held(s)} coins are still waiting to go into its tray."); continue; }
                    Try(r.Id + " bets", () => dock.DestroyAmount((int)Math.Min(before, most)));
                    int staked = before - Wheel.Count(dock);   // what really left the slot is what's at stake
                    if (staked <= 0) continue;
                    r.Bets.Stake(s, c, staked, w.PlayerAt(s));
                    total += staked;
                }
            if (total <= 0) return;
            int players = r.Bets.Players;
            r.Pocket = WheelGame.Draw(rng);
            r.Result = r.Bets.Settle(r.Pocket, redBlackPays.Value, greenPays.Value);
            r.Spinning = true;
            r.ResultSent = false;
            r.ResultAt = now + Wheel.ResultDelay;
            r.SettleAt = r.ResultAt + Wheel.SettleTime + 0.5f;
            for (int s = 0; s < WheelGame.Stations; s++)
                if (r.Result.StationPay[s] > 0) { r.Owed[s] += r.Result.StationPay[s]; r.PayAt[s] = r.SettleAt; }
            Signal(w, r, WheelGame.SpinStarts);
            LoggerInstance.Msg($"Wheel {r.Id} spins for {total} coin(s) from {players} player(s).");
        }

        private void Signal(Wheel w, Round r, int kind)
        {
            string why = w.Signal == null ? "it has no signal dock" : Docks.SetCount(w.Signal, WheelGame.NextSignal(Wheel.Count(w.Signal), kind));
            if (why != null) LoggerInstance.Warning($"Couldn't show wheel {r.Id}'s spin to players ({why}). Bets still pay as normal.");
        }

        /// <summary>The wheel has stopped: tell the log and the ledger. The wins themselves were booked in Spin.</summary>
        private void Landed(Round r)
        {
            r.Spinning = false;
            Bets.Result result = r.Result;
            string landed = WheelGame.ColourNames[result.Colour];
            LoggerInstance.Msg($"Wheel {r.Id} landed on {landed} (pocket {r.Pocket}).");
            ledger.Landed(r.Id, result);
            foreach (var kv in result.Players)
            {
                long bet = kv.Value.Key, won = kv.Value.Value;
                ledger.Spin(kv.Key, r.Id, result.PlayerBets[kv.Key], $"{landed} {r.Pocket}", won, result.Colour);
                LoggerInstance.Msg($"Wheel {r.Id}: player {kv.Key} bet {bet} and {(won > 0 ? "won " + won : "lost")}. {ledger.Describe(kv.Key)}");
            }
        }

        // ---------- paying ----------

        /// <summary>Moves what's owed into the trays: one coin first, the rest a moment later, as in PutCoins.</summary>
        private void PayOut(Wheel w, Round r, float now)
        {
            for (int s = 0; s < WheelGame.Stations; s++)
            {
                if (r.Owed[s] <= 0 || now < r.PayAt[s]) continue;
                PickupDock tray = w.Winnings[s];
                int there = Wheel.Count(tray), add = 0;
                string why = tray == null ? "it has no coin tray" : null;
                if (why == null && there == 0)
                {
                    r.PayAt[s] = now + 0.25f;
                    if (now - r.PrimedAt[s] < 3f) continue;   // the first coin is still settling, or was just taken
                    why = Docks.SetCount(tray, 1);
                    if (why == null) { add = 1; r.PrimedAt[s] = now; }
                }
                else if (why == null)
                {
                    add = (int)Math.Min(r.Owed[s], WheelGame.MaxSynced - there);
                    if (add <= 0) why = "the tray is full; take some coins out";
                    else tray.QuantityStored = there + add;
                }
                if (why != null)
                {
                    r.PayAt[s] = now + 1f;
                    if (r.PayTries[s]++ % 60 == 0) LoggerInstance.Warning($"Wheel {r.Id} station {s + 1}: {r.Owed[s]} coins are waiting: {why}.");
                    continue;
                }
                r.PayTries[s] = 0;
                r.Owed[s] -= add;
                r.LastWinnings[s] = Wheel.Count(tray);   // a payout, not a hand
                if (r.Owed[s] > 0) continue;
                r.PrimedAt[s] = -100f;
                LoggerInstance.Msg($"Wheel {r.Id} station {s + 1}: the win is in the tray ({r.LastWinnings[s]} there now).");
            }
        }

        /// <summary>
        /// Keeps a hidden dock holding exactly what the server still has to hand out at a station. Docks are saved with the
        /// world, so a restart, a crash or an unloaded area can't lose those coins, or pay them twice.
        /// </summary>
        private void Mirror(Wheel w, Round r, int s)
        {
            int want = (int)Math.Min(r.Held(s), WheelGame.MaxSynced), have = Wheel.Count(w.Owed[s]);
            if (want == have || w.Owed[s] == null) return;
            if (want == 0) { w.Owed[s].DestroyAmountToEmpty(); return; }
            string why = Docks.SetCount(w.Owed[s], want);
            if (why != null) Try(r.Id + " owed", () => throw new InvalidOperationException($"couldn't save the {want} coins owed at station {s + 1} ({why})"));
        }

        public override void OnApplicationQuit()
        {
            if (ledger == null) return;
            foreach (Round r in rounds.Values.Where(x => x.Spinning).ToList()) Try(r.Id, () => Landed(r));
            ledger.Flush(Time.time, force: true);
        }

        /// <summary>The player whose hand took something out of a dock, or 0.</summary>
        private static int PlayerOf(Interactor hand, Pickup pickup)
        {
            try
            {
                var np = hand?.Controller?.PlayerController?.NetworkPlayer;
                if (np != null && np.UserInfo != null) return np.UserInfo.Identifier;
            }
            catch (Exception) { }
            return pickup != null ? pickup.LastInteractorPlayerId : 0;
        }
    }
}
