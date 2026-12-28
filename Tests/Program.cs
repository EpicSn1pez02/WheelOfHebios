using System;
using System.Linq;
using System.Security.Cryptography;
using WheelOfHebios;

// Checks the wheel's money rules without the game: dotnet run
static void Is<T>(T got, T want, string what) { if (!Equals(got, want)) { Console.WriteLine($"FAILED {what}: got {got}, wanted {want}"); Environment.Exit(1); } }

var colours = Enumerable.Range(0, 25).Select(WheelGame.ColourOf).ToArray();
Is(colours.Count(c => c == WheelGame.Red), 12, "red pockets"); Is(colours.Count(c => c == WheelGame.Black), 12, "black pockets"); Is(colours.Count(c => c == WheelGame.Green), 1, "green pockets");

// codes stay inside what the game can sync, and no two in a row are alike
int code = 0;
for (int i = 0; i < 5000; i++) { int next = WheelGame.NextSignal(code, 7); Is(next != code && next <= WheelGame.MaxSynced && next % 100 == 7, true, "signal " + next); code = next; }
Is(WheelGame.EncodeRates(2, 24), 12402, "rates"); Is(WheelGame.EncodeRates(500, -3) <= WheelGame.MaxSynced, true, "wild rates"); Is(WheelGame.EncodeClock(0), 1, "clock 0"); Is(WheelGame.EncodeClock(120), 121, "clock 120");

// two players share red at station 0, one of them hedges on green at station 3
var b = new Bets();
Is(b.Observe(0, 0, 0, 1, 1), 0, "empty slot"); Is(b.Observe(0, 0, 10, 1, 1), 10, "player 1 adds"); Is(b.Observe(0, 0, 15, 2, 2), 5, "player 2 adds");
Is(b.Observe(0, 0, 12, 0, 2), -3, "player 2 takes 3 back");          // 1 has 10, 2 has 2
b.Observe(3, 1, 0, 2, 2); b.Observe(3, 1, 4, 2, 2);
b.Stake(0, 0, 12, 0); b.Stake(3, 1, 4, 0); Is(b.Players, 2, "players in the spin");
Is(b.Observe(0, 0, 0, 1, 1), 0, "the spin emptying a slot isn't a hand taking coins");
b.Observe(0, 0, 50, 1, 1);                                            // bet while it spins: for the next one
var r = b.Settle(1, 2, 24);
Is(r.StationPay[0], 24L, "red pays station 0"); Is(r.StationPay[3], 0L, "green lost");
Is(r.Players[1].Value, 20L, "player 1 won"); Is(r.Players[2].Key, 6L, "player 2 bet"); Is(r.Players[2].Value, 4L, "player 2 won");
Is(b.Settle(1, 2, 24).StationPay.Sum(), 0L, "a spin can't pay twice");
b.Stake(0, 0, 30, 0); Is(b.Settle(1, 2, 24).StationPay[0], 60L, "bet limit: only 30 of the 50 played");
b.Stake(0, 0, 20, 0); Is(b.Settle(2, 2, 24).StationPay[0], 0L, "the other 20 lost on black");

// bets saved with the world count as bets, but aren't announced as new coins
var saved = new Bets(); Is(saved.Observe(1, 2, 100, 9, 9), 0, "saved bet"); saved.Stake(1, 2, 100, 0); Is(saved.Settle(2, 2, 24).Players[9].Value, 200L, "saved bet pays");
var big = new Bets(); big.Observe(0, 1, 0, 1, 1); big.Observe(0, 1, 123456, 1, 1); big.Stake(0, 1, 123456, 0); Is(big.Settle(0, 2, 99).StationPay[0], 123456L * 99, "big win");

// a million bets of 1 coin on each colour, and a flat spread over the pockets
using var rng = RandomNumberGenerator.Create(); var seen = new int[25]; const int N = 1_000_000;
for (int i = 0; i < N; i++) seen[WheelGame.Draw(rng)]++;
Is(seen.All(n => Math.Abs(n - N / 25.0) < 5 * Math.Sqrt(N / 25.0)), true, "fair pockets");
double red = 2.0 * seen.Where((_, p) => WheelGame.ColourOf(p) == WheelGame.Red).Sum() / N, green = 24.0 * seen[0] / N;
// the ledger's odds: red/black 96%, green 96%; one coin on each colour pays 2, 2 or 24
WheelGame.Odds(new long[] { 100, 0, 0 }, 2, 24, out double mr, out _); Is(Math.Round(mr, 6), 96.0, "red odds"); WheelGame.Odds(new long[] { 0, 100, 0 }, 2, 24, out double mg, out _); Is(Math.Round(mg, 6), 96.0, "green odds");
WheelGame.Odds(new long[] { 1, 1, 1 }, 2, 24, out double me, out double va); Is(Math.Round(me, 6), 2.88, "mixed odds"); Is(Math.Round(va, 4), Math.Round(4 * .96 + 576 * .04 - 2.88 * 2.88, 4), "mixed swing");
// the rates code carries the version, survives the game's sync limit even at the highest version, and reads back
int rates = WheelGame.EncodeRates(2, 24); Is(rates / 10000, WheelGame.Protocol, "version"); Is(rates / 100 % 100, 24, "green rate"); Is(rates % 100, 2, "red rate");
Is(WheelGame.EncodeRates(99, 99) <= WheelGame.MaxSynced, true, "the biggest rates code still syncs");
var pb = new Bets(); pb.Observe(0, 0, 0, 0, 0); pb.Observe(0, 1, 0, 0, 0); pb.Observe(0, 0, 3, 7, 7); pb.Observe(0, 1, 2, 7, 7); pb.Stake(0, 0, 3, 0); pb.Stake(0, 1, 2, 0);
Is(string.Join(",", pb.Settle(0, 2, 24).PlayerBets[7]), "3,2,0", "bets by colour");
Console.WriteLine($"All passed. Over {N:N0} spins: red returns {red:P1}, green returns {green:P1}.");
