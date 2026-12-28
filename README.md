# Wheel of Hebios

A betting wheel for up to four stations at once in **A Township Tale**, by **Epic**. MelonLoader 0.7 (Mono).

![The Wheel of Hebios with its four betting stands](images/wheel.png)

Everyone puts their coins in, the countdown runs, the wheel spins once for everybody, and each winner gets paid at their own stand.

## In game

![The wheel and its four stands in town](images/in-game-front.jpg)

![The wheel from the side](images/in-game-side.jpg)

## Up close

| The betting slots | The winnings mouth | The golden face |
|---|---|---|
| ![Black, green and red coin slots](images/slots.jpg) | ![The Hebios mouth the winnings come out of](images/winnings.jpg) | ![The golden Hebios face in the middle of the wheel](images/face.jpg) |

## Getting one

The wheel is a fixed structure. An admin spawns it using:

```
spawn <player> 21253
```

It lands on the ground in front of that player and faces them.

## How to play

<img src="images/stand.png" width="420" align="right" alt="A betting stand: coin slots for black, green and red, and the Hebios mouth the winnings come out of">

1. **Pick a stand and place your bet:**
   - Slide coins into the black, green or red slot. You can bet on more than one color.
   - Or touch a coin pouch to a slot, and it empties in.
   - The plate in front of the slots shows how many coins are on each color, and what it pays.
2. **The countdown starts** with the first coin and shows on the golden face in the middle of the wheel. It ticks for the last five seconds.
3. **Changed your mind?** Grab your coins back out before the wheel spins. If every bet is taken back, there's no spin.
4. **The wheel spins** and creeps to a stop.
5. **Collect your winnings** from the Hebios's mouth on the front of your stand.

When several people stand near the same stand, only the one closest to it can take coins out.

### Odds (default settings)

| Color | Pockets | Chance | Pays | Returned on average |
|---|---|---|---|---|
| **Red** | 12 of 25 | 48% | 2 × bet | 96% |
| **Black** | 12 of 25 | 48% | 2 × bet | 96% |
| **Green** | 1 of 25 | 4% | 24 × bet | 96% |

Every pocket is equally likely, so what you see on the wheel is the real chance.

## Install

**Everyone needs it:** the server *and* every player, all on the same version.

1. Get `WheelOfHebios.dll` from the [latest release](../../releases/latest).
2. Put it in the `Mods` folder of the server and of each player's game.

The server takes the bets, draws the pocket and pays out. Each game only shows the wheel, so changing the mod on one player's PC can't change a result or a payout.

If a player's version is too old for the server, the plates on every stand say **UPDATE YOUR MOD** (or **SERVER NEEDS UPDATE** the other way round), and the wheel stands still for them. The server still takes and pays bets as normal.

At start, both sides log `Wheel of Hebios v… fingerprint …` in `MelonLoader/Latest.log`. If the server's fingerprint and a player's differ, they have different DLLs.

## Settings

Settings are on the server, in `UserData/MelonPreferences.cfg` under `[WheelOfHebios]`. Only edit them while the server is closed: the server rewrites this file when it shuts down.

| Key | Default | Meaning |
|---|---|---|
| `RedBlackPays` | `2` | What a winning bet on red or black pays, as a multiple of the bet (1-99). |
| `GreenPays` | `24` | What a winning bet on green pays (1-99). 24 returns 96% on average, like red and black. |
| `RoundSeconds` | `20` | Seconds to bet after the first coin goes in (5-120). |
| `MaxBet` | `100` | The most coins one slot can put into one spin (0 = no limit). Coins over it wait for the next spin. Stay at 5,100 or less while green pays 24: the game can only show stacks up to 123,456 coins. |

Every stand shows the server's payouts. The server's log warns if a color pays back more than 100% on average.

## Bets are safe

- Wins are booked the moment the wheel spins and saved with the wheel, so a server restart doesn't lose them.
- Coins that can't go into a slot or tray straight away are kept and tried again.

## Ledger

The server keeps the wheel's own books in `UserData/WheelOfHebios/Ledger/` (times are the server's local time). The `.csv` files open in Excel or Google Sheets:

| File | What's in it |
|---|---|
| `summary.txt` | The overview: coins bet and paid out, the house's win or loss, red, black and green, each wheel, and whether the results are ordinary luck. |
| `colours.csv` | Red, black and green: times landed, coins bet, coins paid out, house profit, and the real return against the odds. |
| `players.csv` | Each player's totals: spins, wins, losses, bets on each color, net and biggest win. |
| `machines.csv` | The same kind of totals for each wheel. |
| `ledger-YYYY-MM.csv` | One row per event: coins put in, coins taken back, each spin, and winnings picked up. A new file starts each month. |

If one of these files is open in Excel while people play, the server logs a warning. Payouts aren't affected.

## Building from source

The project references the game's own DLLs, so it expects to sit inside the game folder:

```
<A Township Tale>/ModSource/WheelOfHebios/
```

Build it, and check the money rules:

```powershell
dotnet build -c Release
```

```powershell
dotnet run -c Release --project Tests
```

## How it works

| File | What it does |
|---|---|
| `WheelGame.cs` | The rules and the money: pockets, odds, whose coins are whose, and what each spin owes. Nothing from the game is in it, so `Tests` can check it on its own. |
| `Core.cs` | Settings, taking in coins, rounds and payouts. |
| `Wheel.cs` | Builds and registers the wheel, turns it, and shows the numbers. |
| `Docks.cs` | Copies the game's coin docks onto the stands, plus the hidden ones the server uses to send results to every game. |
| `HiddenDocks.cs` | Refuses grabs from those hidden docks. |
| `DockCapacityGuard.cs` | Keeps the wheel working next to mods that cap stack sizes. |
| `Model.cs` | Loads the model (`wheel.bin`, `wheel_paint.png`) and dresses it in the game's own materials. |
| `Ledger.cs` | The books. |
| `SpawnPlacement.cs` | Puts a spawned wheel on the ground, facing the player. |
| `Sounds.cs`, `Parts.cs` | Sounds, and small shared helpers. |

The prefab ID `21253` is fixed. Don't change it, or wheels already placed in a world will break.

## Credits

Made by Epic. Some model pieces, textures and the Hebios design are from A Township Tale and belong to Alta.
