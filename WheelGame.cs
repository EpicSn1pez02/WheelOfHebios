using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace WheelOfHebios
{
    /// <summary>
    /// The rules and the money, with nothing from the game in it, so WheelOfHebios.Tests can check it on its own.
    /// Only the server uses the money half; every game uses the pocket colours and reads the codes.
    /// </summary>
    internal static class WheelGame
    {
        public const int Stations = 4, Colours = 3, Pockets = 25;
        public const int Red = 0, Green = 1, Black = 2;
        public static readonly string[] ColourNames = { "red", "green", "black" };

        /// <summary>Pocket 0 is green and at the top of the wheel; going clockwise, odd pockets are red and even ones black.</summary>
        public static int ColourOf(int pocket) => pocket == 0 ? Green : pocket % 2 == 1 ? Red : Black;

        // ---------- what the server tells every game, as a hidden dock's coin count. The game syncs counts only up to 123,456. ----------

        public const int MaxSynced = 123456;
        public const int SpinStarts = 99;
        /// <summary>What the clock dock holds when no bets are open.</summary>
        public const int ClockIdle = 1000;

        /// <summary>
        /// Raise this by one (up to 11) when a change means older copies of the mod would show the wheel wrongly: new timing,
        /// codes or pockets. It travels with the payout rates, and a game that differs from its server says so on the stands.
        /// </summary>
        public const int Protocol = 1;

        /// <summary>The next result code: a running number (so two equal results in a row still differ) x 100 + the pocket, or 99 = it starts turning.</summary>
        public static int NextSignal(int previous, int kind) => (Math.Max(previous, 0) / 100 % 1000 + 1) * 100 + kind;

        /// <summary>The clock dock: 1-999 = that many seconds, less one, left to bet; ClockIdle = no bets open. The rates dock: Protocol x 10,000 + the rates.</summary>
        public static int EncodeClock(int secondsLeft) => Math.Min(Math.Max(secondsLeft, 0), 998) + 1;
        public static int EncodeRates(int redBlack, int green) => Protocol * 10000 + Rate(green) * 100 + Rate(redBlack);
        public static int Rate(int setting) => Math.Min(Math.Max(setting, 1), 99);

        /// <summary>Coins a spin should pay back on average for these bets (one number per colour), and how far luck can swing it.</summary>
        public static void Odds(long[] bets, int redBlack, int green, out double mean, out double variance)
        {
            mean = 0; double square = 0;
            for (int c = 0; c < Colours; c++)
            {
                double pays = (double)bets[c] * Rate(c == Green ? green : redBlack), chance = Enumerable.Range(0, Pockets).Count(p => ColourOf(p) == c) / (double)Pockets;
                mean += pays * chance; square += pays * pays * chance;
            }
            variance = Math.Max(0, square - mean * mean);
        }

        /// <summary>A fair pocket: every one equally likely, from the system's secure random numbers, so it can't be predicted.</summary>
        public static int Draw(RandomNumberGenerator rng)
        {
            var b = new byte[1];
            do rng.GetBytes(b); while (b[0] >= 250);   // 250 = 10 x 25: past that the first pockets would come up more often
            return b[0] % Pockets;
        }
    }

    /// <summary>One wheel's bets: whose coins are in each slot, and what went into the running spin.</summary>
    internal sealed class Bets
    {
        private readonly int[,] last = new int[WheelGame.Stations, WheelGame.Colours];
        private readonly bool[,] known = new bool[WheelGame.Stations, WheelGame.Colours];
        private readonly Dictionary<int, int>[,] owners = Grid(), stakes = Grid();

        private static Dictionary<int, int>[,] Grid()
        {
            var g = new Dictionary<int, int>[WheelGame.Stations, WheelGame.Colours];
            for (int s = 0; s < WheelGame.Stations; s++) for (int c = 0; c < WheelGame.Colours; c++) g[s, c] = new Dictionary<int, int>();
            return g;
        }

        /// <summary>
        /// The slot holds <paramref name="count"/> coins now. Returns how many a hand put in (+) or took out (-) since last time.
        /// Added coins belong to <paramref name="adder"/>; removed ones come off <paramref name="taker"/>'s share first.
        /// </summary>
        public int Observe(int s, int c, int count, int adder, int taker)
        {
            int change = count - last[s, c];
            last[s, c] = count;
            if (!known[s, c]) { known[s, c] = true; if (count > 0) Give(owners[s, c], adder, count); return 0; }   // bets saved with the world
            if (change > 0) Give(owners[s, c], adder, change);
            else if (change < 0) TakeFrom(owners[s, c], taker, -change);
            return change;
        }

        /// <summary>The spin takes <paramref name="coins"/> out of this slot (they've already left the dock).</summary>
        public void Stake(int s, int c, int coins, int fallback)
        {
            last[s, c] -= coins;
            foreach (var kv in TakeFrom(owners[s, c], fallback, coins)) Give(stakes[s, c], kv.Key, kv.Value);
        }

        public int Players => stakes.Cast<Dictionary<int, int>>().SelectMany(d => d.Keys).Distinct().Count();

        /// <summary>What the finished spin owes: coins per station, and each player's bet and win for the books. Clears the stakes.</summary>
        public Result Settle(int pocket, int redBlack, int green)
        {
            var r = new Result { Colour = WheelGame.ColourOf(pocket) };
            int rate = WheelGame.Rate(r.Colour == WheelGame.Green ? green : redBlack);
            for (int s = 0; s < WheelGame.Stations; s++)
                for (int c = 0; c < WheelGame.Colours; c++)
                {
                    foreach (var kv in stakes[s, c])
                    {
                        long pay = c == r.Colour ? (long)kv.Value * rate : 0;
                        r.Players.TryGetValue(kv.Key, out var had);
                        r.Players[kv.Key] = new KeyValuePair<long, long>(had.Key + kv.Value, had.Value + pay);
                        r.StationPay[s] += pay;
                        if (!r.PlayerBets.TryGetValue(kv.Key, out long[] on)) r.PlayerBets[kv.Key] = on = new long[WheelGame.Colours];
                        on[c] += kv.Value;
                    }
                    stakes[s, c].Clear();
                }
            return r;
        }

        public sealed class Result
        {
            public int Colour;
            public readonly long[] StationPay = new long[WheelGame.Stations];
            /// <summary>Player -> coins bet on each colour.</summary>
            public readonly Dictionary<int, long[]> PlayerBets = new Dictionary<int, long[]>();
            /// <summary>Player -> (coins bet, coins won).</summary>
            public readonly Dictionary<int, KeyValuePair<long, long>> Players = new Dictionary<int, KeyValuePair<long, long>>();
        }

        private static void Give(Dictionary<int, int> to, int player, int coins) => to[player] = (to.TryGetValue(player, out int k) ? k : 0) + coins;

        private static Dictionary<int, int> TakeFrom(Dictionary<int, int> from, int first, int coins)
        {
            var given = new Dictionary<int, int>();
            foreach (int p in from.Keys.OrderBy(k => k == first ? 0 : 1).ToList())
            {
                int take = Math.Min(coins, from[p]);
                if (take <= 0) break;
                if ((from[p] -= take) == 0) from.Remove(p);
                given[p] = take;
                coins -= take;
            }
            if (coins > 0) Give(given, first, coins);   // coins nobody was recorded for
            return given;
        }
    }
}
