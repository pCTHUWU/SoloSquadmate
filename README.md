# SoloSquadmate

> ## 🤖 Written by AI
>
> **Effectively all of this — the design, the code, the debugging and these docs — was written by
> Claude (Anthropic).** I set the goals, ran it in the game, and reported what broke; the AI did the
> engineering. That includes the parts that were wrong at first, and the fixes for them.
>
> This is stated plainly because you should know what you are running. Read the source before you
> trust it with a profile you care about, and keep backups.

Spawn AI allies that fight alongside you in a solo SPT raid.

Built against **SPT 4.1.2** (EFT `0.16.9.5-40743`, BepInEx 5.4.23). Plugin GUID
`local.solosquadmate`, version 0.3.0.

## What it does

It spawns your allies, puts them in your `BotsGroup` so the game treats them as friendly, and then
**gets out of the way — [SAIN](https://github.com/Solarint/SAIN) drives them.**

That deliberate smallness is the design. Version 0.2.0 did the opposite: a BigBrain follow layer,
suppression fire, need-driven scavenging, a firing-lane safety check, combat regroup, engagement
range caps, callouts and a stuck watchdog. All of it is gone. 4,834 lines of client code became
1,458, and the allies got *better*, because SAIN is a far more capable combat AI than anything
worth reimplementing here.

What survives is only what SAIN cannot do for you:

| Piece | Why it exists |
|---|---|
| `CompanionSpawner` | Spawns allies and puts them in the player's `BotsGroup`. SAIN spawns nothing. |
| `CompanionRoles` | The role → `WildSpawnType` → brain mapping behind the role selector. |
| `CompanionThreatSharing` | Passes contacts between you and the allies. |
| `CompanionEnemyGuardPatch` | Keeps the player off the allies' enemy list — allegiance, not AI. |

## Requirements

- SPT 4.1.2
- **SAIN** — without it the allies have no combat brain worth the name
- BigBrain (SAIN's own dependency)

Ally levels and gear are **not** set here. If [APBS](https://github.com/acidphantasm) is installed
it owns bot generation, so that is where their kit comes from.

## Configuration

Thirteen options, under F12:

| Section | Option |
|---|---|
| General | `Enabled`, `Companion Count`, `Difficulty` |
| Roles | `Ally 1–4 Role`, `Random Includes Bosses` |
| Behaviour | `Keep Allies Near`, `Max Distance From You` |
| Display | `Show On Dynamic Maps`, `Highlight Companion` |

Note that the `.cfg` on disk can also carry dead keys from older versions — BepInEx never prunes
them, so anything not in the table above is inert.

## Building

```powershell
dotnet build "client\SoloSquadmate.csproj" -c Release
dotnet build "server\SoloSquadmate.Server.csproj" -c Release
```

Both deploy straight into `C:\SPT` on build. `libs/` is gitignored, so a fresh clone needs the game
assemblies copied back in first:

```powershell
.\restore-libs.ps1              # -SptPath D:\SPT if the game lives elsewhere
```

It reads the assembly names out of the `.csproj` `HintPath`s, so it cannot drift from what the
project actually references.

`NOTES.md` has the engineering detail — why things are built as they are, and the traps found along
the way. Read that before changing anything.

## Licence

MIT. See [LICENSE](LICENSE).
