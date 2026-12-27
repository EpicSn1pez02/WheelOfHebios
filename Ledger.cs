using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MelonLoader;

namespace WheelOfHebios
{
    /// <summary>
    /// The wheel's own books, kept by the server in UserData/WheelOfHebios/Ledger:
    ///  - ledger-YYYY-MM.csv: every coin put in, every take-back, every spin (bet, result, payout) and every winnings
    ///    pickup, one row each, as it happens. Opens in Excel or Google Sheets.
    ///  - players.csv: each player's running totals (spins, wins, bet, won, net, return, biggest win...). Rewritten as
    ///    play happens, and read back on start, so totals carry over restarts.
    ///  - colours.csv: red, black and green: times landed, bet, paid out, house profit, real return against the odds.
    ///  - machines.csv: each wheel's totals: bet, paid out, house profit, its real return against the odds.
    ///  - summary.txt: all machines together, how their real payouts compare with what the odds should pay, and
    ///    whether any difference is ordinary luck or more than luck explains.
    /// Times are the server's local time.
    /// </summary>
    internal sealed class Ledger
    {
        private sealed class PlayerTotals
        {
            public int Id;
            public string Name = "";
            public DateTime FirstSeen, LastSeen;
            public long Spins, Wins, Losses, GreenWins;
            public long TotalBet, TotalWon, BiggestWin;
            public readonly long[] BetOn = new long[WheelGame.Colours];
            public long Inserted, TakenBack, CashedOut;
            public long Net => TotalWon - TotalBet;
        }

        private sealed class MachineTotals
        {
            public string Id;
            public DateTime FirstSpin, LastSpin;
            public long Spins, Wins, Greens, TotalBet, TotalWon;
            public double Expected, Variance;   // what the odds should have paid for these bets, and how much luck can swing it
            public long Profit => TotalBet - TotalWon;
        }

        private readonly Dictionary<string, MachineTotals> machines = new Dictionary<string, MachineTotals>(StringComparer.OrdinalIgnoreCase);
        private readonly long[] landed = new long[WheelGame.Colours], colourBet = new long[WheelGame.Colours], colourPaid = new long[WheelGame.Colours];
        private static readonly int[] Order = { WheelGame.Red, WheelGame.Black, WheelGame.Green };
        private int redBlack = 2, green = 25;
        private const string ColoursHeader = "Colour,TimesLanded,CoinsBet,CoinsPaidOut,HouseProfit,ActualReturnPercent,ExpectedReturnPercent";
        private const string MachinesHeader = "Machine,FirstSpin,LastSpin,Spins,PayingSpins,GreenSpins,CoinsBet,CoinsPaidOut,HouseProfit,ActualReturnPercent,ExpectedReturnPercent,Verdict,ExpectedPaid,Variance";

        private readonly string dir;
        private readonly Dictionary<int, PlayerTotals> players = new Dictionary<int, PlayerTotals>();
        private readonly MelonLogger.Instance log;
        private bool warned;

        private const string LedgerHeader = "Time,Event,PlayerId,Player,Machine,Coins,Result,Payout,PlayerNet,BetRed,BetBlack,BetGreen";
        private const string PlayersHeader = "PlayerId,Player,FirstSeen,LastSeen,Spins,Wins,Losses,GreenWins,TotalBet,TotalWon,Net,ReturnPercent,BiggestWin,CoinsInserted,CoinsTakenBack,CoinsCashedOut,BetRed,BetBlack,BetGreen";

        public Ledger(string folder, MelonLogger.Instance log)
        {
            this.log = log;
            dir = folder;
            Directory.CreateDirectory(dir);
            Load();
        }

        public void SetRates(int redBlackPays, int greenPays) { redBlack = redBlackPays; green = greenPays; }

        // ---------- events ----------

        public void Inserted(int player, string machine, int coins, string colour)
        {
            PlayerTotals p = Touch(player);
            p.Inserted += coins;
            Row("Insert", p, machine, coins, colour, 0);
        }

        public void TakenBack(int player, string machine, int coins, string colour)
        {
            PlayerTotals p = Touch(player);
            p.TakenBack += coins;
            Row("TakeBack", p, machine, coins, colour, 0);
        }

        public void CashedOut(int player, string machine, int coins)
        {
            PlayerTotals p = Touch(player);
            p.CashedOut += coins;
            Row("CashOut", p, machine, coins, "", 0);
            dirty = true;
        }

        /// <summary>The wheel stopped: its own totals and each colour's, once per spin however many people bet.</summary>
        public void Landed(string machine, Bets.Result r)
        {
            var bets = new long[WheelGame.Colours];
            foreach (long[] b in r.PlayerBets.Values) for (int c = 0; c < bets.Length; c++) bets[c] += b[c];
            long paid = r.StationPay.Sum();
            if (!machines.TryGetValue(machine, out MachineTotals m))
                machines[machine] = m = new MachineTotals { Id = machine, FirstSpin = DateTime.Now };
            WheelGame.Odds(bets, redBlack, green, out double mean, out double variance);
            m.LastSpin = DateTime.Now;
            m.Spins++;
            m.TotalBet += bets.Sum();
            m.TotalWon += paid;
            m.Expected += mean;
            m.Variance += variance;
            if (paid > 0) m.Wins++;
            if (r.Colour == WheelGame.Green) m.Greens++;
            landed[r.Colour]++;
            colourPaid[r.Colour] += paid;
            for (int c = 0; c < bets.Length; c++) colourBet[c] += bets[c];
            dirty = true;
        }

        /// <summary>One player's part of a finished spin. <paramref name="result"/> is where it landed, e.g. "red 5".</summary>
        public void Spin(int player, string machine, long[] bets, string result, long payout, int colour)
        {
            PlayerTotals p = Touch(player);
            long bet = bets.Sum();
            p.Spins++;
            p.TotalBet += bet;
            p.TotalWon += payout;
            for (int c = 0; c < bets.Length; c++) p.BetOn[c] += bets[c];
            if (payout > 0) p.Wins++; else p.Losses++;
            if (payout > 0 && colour == WheelGame.Green) p.GreenWins++;
            if (payout > p.BiggestWin) p.BiggestWin = payout;
            Row("Spin", p, machine, bet, result, payout, bets);
            dirty = true;
        }

        /// <summary>"(this player: 12 spins, 1,200 bet, 900 won, net -300)" for the server log.</summary>
        public string Describe(int player) =>
            players.TryGetValue(player, out PlayerTotals p)
                ? $"({p.Name}: {p.Spins} spins, {p.TotalBet:N0} bet, {p.TotalWon:N0} won, net {p.Net:+#,0;-#,0;0})"
                : "";

        // ---------- files ----------

        private PlayerTotals Touch(int id)
        {
            if (!players.TryGetValue(id, out PlayerTotals p))
                players[id] = p = new PlayerTotals { Id = id, FirstSeen = DateTime.Now };
            p.LastSeen = DateTime.Now;
            string name = NameOf(id);
            if (!string.IsNullOrEmpty(name)) p.Name = name;
            return p;
        }

        /// <summary>The player's name, while they're on the server.</summary>
        private static string NameOf(int id)
        {
            try
            {
                foreach (var ip in global::Player.AllPlayers)
                    if (ip?.UserInfo != null && ip.UserInfo.Identifier == id) return ip.UserInfo.Username;
            }
            catch (Exception) { }
            return null;
        }

        private void Row(string kind, PlayerTotals p, string machine, long coins, string result, long payout, long[] bets = null)
        {
            DateTime now = DateTime.Now;
            string file = Path.Combine(dir, $"ledger-{now:yyyy-MM}.csv");
            string line = string.Join(",", new[]
            {
                now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), kind, p.Id.ToString(CultureInfo.InvariantCulture),
                Csv(p.Name), Csv(machine), coins.ToString(CultureInfo.InvariantCulture), Csv(result),
                payout.ToString(CultureInfo.InvariantCulture), p.Net.ToString(CultureInfo.InvariantCulture),
                bets == null ? ",," : string.Join(",", Order.Select(c => N(bets[c]))),
            });
            Write(() =>
            {
                if (!File.Exists(file)) File.WriteAllText(file, LedgerHeader + Environment.NewLine);
                File.AppendAllText(file, line + Environment.NewLine);
            });
        }

        private bool dirty;
        private float nextSave;

        /// <summary>
        /// The totals files (players.csv, machines.csv, summary.txt) are rewritten at most every 30 seconds, and when
        /// the server closes, instead of after every spin. Each spin's row is still added to the month's ledger at once.
        /// </summary>
        public void Flush(float now, bool force = false)
        {
            if (!dirty || (!force && now < nextSave)) return;
            nextSave = now + 30f;
            dirty = false;
            SavePlayers();
        }

        private void SavePlayers()
        {
            var sb = new StringBuilder(PlayersHeader + Environment.NewLine);
            foreach (PlayerTotals p in players.Values.OrderByDescending(x => x.TotalBet))
            {
                string ret = p.TotalBet > 0 ? (100.0 * p.TotalWon / p.TotalBet).ToString("0.0", CultureInfo.InvariantCulture) : "";
                sb.AppendLine(string.Join(",", new[]
                {
                    p.Id.ToString(CultureInfo.InvariantCulture), Csv(p.Name), Time(p.FirstSeen), Time(p.LastSeen),
                    N(p.Spins), N(p.Wins), N(p.Losses), N(p.GreenWins), N(p.TotalBet), N(p.TotalWon), N(p.Net),
                    ret, N(p.BiggestWin), N(p.Inserted), N(p.TakenBack), N(p.CashedOut), N(p.BetOn[WheelGame.Red]), N(p.BetOn[WheelGame.Black]), N(p.BetOn[WheelGame.Green]),
                }));
            }
            Write(() => Replace(Path.Combine(dir, "players.csv"), sb.ToString()));

            var mb = new StringBuilder(MachinesHeader + Environment.NewLine);
            foreach (MachineTotals m in machines.Values.OrderBy(x => x.Id))
                mb.AppendLine(string.Join(",", new[]
                {
                    Csv(m.Id), Time(m.FirstSpin), Time(m.LastSpin), N(m.Spins), N(m.Wins), N(m.Greens),
                    N(m.TotalBet), N(m.TotalWon), N(m.Profit), Percent(m.TotalWon, m.TotalBet), Percent(m.Expected, m.TotalBet),
                    Csv(Verdict(m.Spins, m.TotalBet, m.TotalWon, m.Expected, m.Variance)), m.Expected.ToString("R", CultureInfo.InvariantCulture), m.Variance.ToString("R", CultureInfo.InvariantCulture),
                }));
            Write(() => Replace(Path.Combine(dir, "machines.csv"), mb.ToString()));
            var cb = new StringBuilder(ColoursHeader + Environment.NewLine);
            foreach (int c in Order)
                cb.AppendLine(string.Join(",", WheelGame.ColourNames[c], N(landed[c]), N(colourBet[c]), N(colourPaid[c]), N(colourBet[c] - colourPaid[c]), Percent(colourPaid[c], colourBet[c]), Percent(ShouldPay(c), 1)));
            Write(() => Replace(Path.Combine(dir, "colours.csv"), cb.ToString()));
            Write(() => Replace(Path.Combine(dir, "summary.txt"), Summary()));
        }

        /// <summary>Writes a whole file through a temporary copy, so a crash mid-write never leaves it half written.</summary>
        private static void Replace(string file, string text)
        {
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, text);
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        /// <summary>What one coin on this colour pays back on average.</summary>
        private double ShouldPay(int colour)
        {
            var one = new long[WheelGame.Colours]; one[colour] = 1;
            WheelGame.Odds(one, redBlack, green, out double mean, out _);
            return mean;
        }

        /// <summary>All machines together, against the odds, then each machine.</summary>
        public string Summary()
        {
            long spins = machines.Values.Sum(m => m.Spins), bet = machines.Values.Sum(m => m.TotalBet), won = machines.Values.Sum(m => m.TotalWon);
            double expectedPaid = machines.Values.Sum(m => m.Expected), variance = machines.Values.Sum(m => m.Variance);
            var sb = new StringBuilder();
            sb.AppendLine("Wheel of Hebios: house summary, all wheels (all time)");
            sb.AppendLine($"Updated:              {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Wheels:               {machines.Count:N0}    Players: {players.Count:N0}");
            sb.AppendLine($"Spins:                {spins:N0}  ({machines.Values.Sum(m => m.Wins):N0} paid someone)");
            sb.AppendLine();
            sb.AppendLine("WIN / LOSS (coins)");
            sb.AppendLine($"Coins bet:            {bet:N0}");
            sb.AppendLine($"Coins paid out:       {won:N0}");
            sb.AppendLine($"House win/loss:       {bet - won:+#,0;-#,0;0}  ({(bet - won >= 0 ? "the house is ahead" : "the players are ahead")})");
            sb.AppendLine();
            sb.AppendLine("EACH COLOUR");
            long turns = Math.Max(1, landed.Sum());
            foreach (int c in Order)
                sb.AppendLine($"  {WheelGame.ColourNames[c],-6} landed {landed[c]:N0} times ({100.0 * landed[c] / turns:0.#}%, should be {(c == WheelGame.Green ? 4 : 48)}%), {colourBet[c]:N0} bet, {colourPaid[c]:N0} paid, " +
                              $"house {colourBet[c] - colourPaid[c]:+#,0;-#,0;0}, return {Percent(colourPaid[c], colourBet[c])}% (should be {Percent(ShouldPay(c), 1)}%)");
            sb.AppendLine();
            sb.AppendLine("AGAINST THE ODDS");
            sb.AppendLine($"Should pay back:      {Percent(expectedPaid, bet)}% of the coins bet (from the payout settings and the colours people chose)");
            sb.AppendLine($"Actually paid back:   {Percent(won, bet)}%");
            if (bet > 0)
            {
                sb.AppendLine($"Expected to pay out:  {expectedPaid:N0} coins for what's been bet");
                sb.AppendLine($"Difference:           {won - expectedPaid:+#,0;-#,0;0} coins ({(won >= expectedPaid ? "players got more than the odds give" : "players got less than the odds give")})");
            }
            sb.AppendLine($"Verdict:              {Verdict(spins, bet, won, expectedPaid, variance)}");
            sb.AppendLine();
            if (machines.Count > 0)
            {
                sb.AppendLine("EACH WHEEL");
                foreach (MachineTotals m in machines.Values.OrderBy(x => x.Id))
                    sb.AppendLine($"  Wheel {m.Id}: {m.Spins:N0} spins, {m.TotalBet:N0} bet, {m.TotalWon:N0} paid, house {m.Profit:+#,0;-#,0;0}, " +
                                  $"return {Percent(m.TotalWon, m.TotalBet)}%. {Verdict(m.Spins, m.TotalBet, m.TotalWon, m.Expected, m.Variance)}");
                sb.AppendLine();
            }
            // Only someone actually ahead counts as a winner, and only someone actually behind as a loser.
            PlayerTotals top = players.Values.Where(p => p.Spins > 0 && p.Net > 0).OrderByDescending(p => p.Net).FirstOrDefault();
            PlayerTotals bottom = players.Values.Where(p => p.Spins > 0 && p.Net < 0).OrderBy(p => p.Net).FirstOrDefault();
            sb.AppendLine(top != null ? $"Biggest winner:       {top.Name} ({top.Id}), net {top.Net:+#,0;-#,0;0}" : "Biggest winner:       nobody is ahead yet");
            sb.AppendLine(bottom != null ? $"Biggest loser:        {bottom.Name} ({bottom.Id}), net {bottom.Net:+#,0;-#,0;0}" : "Biggest loser:        nobody is behind yet");
            sb.AppendLine();
            sb.AppendLine("How the verdict works: wheel results swing a lot in the short run, especially with big bets. The verdict");
            sb.AppendLine("works out how far the real payout can drift from the odds by plain luck for the bets made so far, and");
            sb.AppendLine("only flags a wheel when the difference is bigger than luck would explain about 19 times in 20.");
            return sb.ToString();
        }

        /// <summary>
        /// Whether a real return is ordinary luck or more than luck explains. Each spin adds what its bets should pay and
        /// how far luck can swing that (WheelGame.Odds); more than 2 of the total wobble away from the odds is flagged.
        /// </summary>
        private static string Verdict(long spins, long bet, long won, double expected, double variance)
        {
            if (bet <= 0) return "No spins yet.";
            if (spins < 30) return $"Too few spins to judge yet ({spins}; check again after 30 or more).";
            double wobble = Math.Sqrt(variance) / bet, expectedReturn = expected / bet;
            if (wobble <= 0) return "Within the odds.";
            double actual = (double)won / bet;
            double z = (actual - expectedReturn) / wobble;
            string range = $"normal luck range {Math.Max(0, expectedReturn - 2 * wobble) * 100:0.#}% to {(expectedReturn + 2 * wobble) * 100:0.#}%";
            if (z > 2) return $"PAYING TOO MUCH: more than luck explains ({range}). Check the payout settings.";
            if (z < -2) return $"PAYING TOO LITTLE: less than luck explains ({range}). Check the payout settings.";
            return $"Normal: within ordinary luck ({range}).";
        }

        private static string Percent(double won, long bet) => bet > 0 ? (100.0 * won / bet).ToString("0.0", CultureInfo.InvariantCulture) : "-";

        private void Load()
        {
            string file = Path.Combine(dir, "players.csv");
            if (!Readable(file, PlayersHeader)) { LoadMachines(); return; }
            try
            {
                foreach (string line in File.ReadAllLines(file).Skip(1))
                {
                    List<string> f = Split(line);
                    if (f.Count < 19 || !int.TryParse(f[0], out int id)) continue;
                    var p = new PlayerTotals
                    {
                        Id = id, Name = f[1], FirstSeen = ParseTime(f[2]), LastSeen = ParseTime(f[3]),
                        Spins = L(f[4]), Wins = L(f[5]), Losses = L(f[6]), GreenWins = L(f[7]),
                        TotalBet = L(f[8]), TotalWon = L(f[9]), BiggestWin = L(f[12]),
                        Inserted = L(f[13]), TakenBack = L(f[14]), CashedOut = L(f[15]),
                    };
                    for (int i = 0; i < Order.Length; i++) p.BetOn[Order[i]] = L(f[16 + i]);
                    players[id] = p;
                }
                log.Msg($"Ledger: loaded totals for {players.Count} player(s) from {file}.");
                LoadMachines();
            }
            catch (Exception e) { log.Warning("Ledger: couldn't read players.csv (" + e.Message + "); starting fresh totals."); }
        }

        /// <summary>Whether a totals file is there in today's layout. One in another layout is kept beside it, not overwritten.</summary>
        private bool Readable(string file, string header)
        {
            if (!File.Exists(file)) return false;
            try
            {
                if (File.ReadLines(file).FirstOrDefault() == header) return true;
                File.Copy(file, file + $".old-{DateTime.Now:yyyyMMdd-HHmmss}");
                log.Warning($"Ledger: {Path.GetFileName(file)} has an older layout; kept a copy and starting it fresh.");
            }
            catch (Exception e) { log.Warning($"Ledger: couldn't read {Path.GetFileName(file)} ({e.Message}); starting it fresh."); }
            return false;
        }

        private void LoadColours()
        {
            string file = Path.Combine(dir, "colours.csv");
            if (!Readable(file, ColoursHeader)) return;
            foreach (string line in File.ReadAllLines(file).Skip(1))
            {
                List<string> f = Split(line);
                int c = f.Count < 4 ? -1 : Array.IndexOf(WheelGame.ColourNames, f[0]);
                if (c >= 0) { landed[c] = L(f[1]); colourBet[c] = L(f[2]); colourPaid[c] = L(f[3]); }
            }
        }

        private void LoadMachines()
        {
            string file = Path.Combine(dir, "machines.csv");
            LoadColours();
            if (!Readable(file, MachinesHeader)) return;
            try
            {
                foreach (string line in File.ReadAllLines(file).Skip(1))
                {
                    List<string> f = Split(line);
                    if (f.Count < 14 || string.IsNullOrEmpty(f[0])) continue;
                    string id = f[0];
                    machines[id] = new MachineTotals
                    {
                        Id = id, FirstSpin = ParseTime(f[1]), LastSpin = ParseTime(f[2]), Spins = L(f[3]), Wins = L(f[4]), Greens = L(f[5]),
                        TotalBet = L(f[6]), TotalWon = L(f[7]), Expected = D(f[12]), Variance = D(f[13]),
                    };
                }
            }
            catch (Exception e) { log.Warning("Ledger: couldn't read machines.csv (" + e.Message + "); starting fresh machine totals."); }
        }

        private void Write(Action write)
        {
            try { write(); }
            // Any error at all, not just IOException: a read-only file or a locked folder throws something else, and
            // left alone, that error would escape and cancel the spin's payout. Now the spin always pays; only the books miss it.
            catch (Exception e)
            {
                dirty = true;   // try the totals again at the next save
                // Usually the file is open in Excel. Keep playing; the next write tries again.
                if (!warned) { warned = true; log.Warning("Ledger: couldn't write a ledger file (" + e.Message + "). Is it open in another program?"); }
            }
        }

        // ---------- small helpers ----------

        private static string Csv(string s) =>
            string.IsNullOrEmpty(s) ? "" : s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

        private static List<string> Split(string line)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else cur.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { parts.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts;
        }

        private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        private static long L(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
        private static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
        private static string Time(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        private static DateTime ParseTime(string s) =>
            DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t) ? t : DateTime.Now;
    }
}
