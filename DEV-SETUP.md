# SoloSquadmate (dev) — 0.2.0

Development fork of SoloSquadmate 0.1.0. The 0.1.0 tree at `..\SoloSquadmate` is frozen and stays
playable; all new work happens here.

## Changes in 0.2.0

- **Suppression fire** (`CompanionSuppression.cs`). Drives EFT's native `BotSuppressShoot` so
  companions put bursts onto an enemy's last known position when they know where it is but can't
  see it. Added no new Harmony patch, route or BigBrain layer, so the identifier table below is
  unaffected.
- `FriendlyLane.cs` — the firing-lane geometry, extracted from `CompanionFireSafetyPatch` so
  suppression checks the same lane against a remembered position instead of duplicating the maths.
- **Suppression ammo gating.** A companion will not suppress on its last magazine
  (`Reload.GetMagazineForReload` returning null), so speculative fire can only ever spend ammo it
  can replace. The magazine threshold is a fraction of capacity rather than a round count, and
  non-magazine-fed weapons are excluded because they don't report counts reliably.

- **Need-driven scavenging** (`CompanionScavenging.cs`). Companions walk to a nearby body and take
  a bandage when bleeding with nothing usable, or a compatible loaded magazine when down to the one
  in the gun. Out of combat only, bounded by distance from the player. Weapons are deliberately
  excluded — moving a weapon item without rebuilding `BotWeaponManager.Info[slot]` leaves reload and
  fire-mode bound to the old gun.

- **Stuck-recovery fix.** `CompanionWatchdog` treated any displacement as progress, so the re-path's
  own nudge reset the escalation counter and companions ping-ponged between stuck and nudged (23
  re-paths and 3 teleports in one raid). Progress is now *closing distance to the player*.
- **Suppression diagnostics.** `Debug -> Log Why Suppression Declined` reports the first failing
  gate whenever the reason changes. On by default while suppression is unproven.

## API note: this build has no `InteractionsHandlerClass`

`SPT-PitFireTeam` is a useful **design** reference but its source does not compile against SPT
4.1.2 — it calls `InteractionsHandlerClass`, which does not exist in this `Assembly-CSharp` (the
assembly is byte-identical to the one it ships, so this is a game-version gap, not a build gap).

The current equivalents:

| old (PIT Fireteam / SPT 3.x) | SPT 4.1.2 |
|---|---|
| `InteractionsHandlerClass.Move` | `EFT.InventoryLogic.ItemManipulator.Move` |
| `InteractionsHandlerClass.QuickFindAppropriatePlace` | `ItemManipulator.QuickFindAppropriatePlace` |
| `InteractionsHandlerClass.EMoveItemOrder` | `ItemManipulator.EMoveItemOrder` (nested) |

`ItemController.TryRunNetworkTransaction(result, null)` takes the whole `OperationResult`, not its
`.Value`. Verify against the assembly before copying any inventory code out of that repo.

## Layout

| | stable (play) | dev (this tree) |
|---|---|---|
| source | `..\SoloSquadmate` | `.` |
| release archive | `..\SoloSquadmate\release\0.1.0\` | (rebuilt from source) |
| live plugin folder | `C:\SPT\BepInEx\plugins\SoloSquadmate` | `...\plugins\SoloSquadmate-Dev` |
| live server mod | `...\user\mods\SoloSquadmate-Server` | `...\user\mods\SoloSquadmate-Server-Dev` |

Both projects deploy straight into SPT on build. **Building a project also activates it** — the
post-build step calls `..\solosquadmate-activate.ps1`, which disables the other build in the same
step. Only one may ever be enabled: both loaded at once means two squads, doubled Harmony patches
and two server routes.

The two halves are disabled differently, because the loaders differ:

- **BepInEx plugin** — the DLL is renamed to `<name>.dll.disabled`. BepInEx only picks up `*.dll`.
- **SPT server mod** — the whole folder moves to `C:\SPT\SPT_Runtime\_disabled-mods\`. The server
  enumerates *every* directory under `user\mods` and throws `No Assemblies found in path` for any
  that contains no assembly, so a disabled DLL cannot be left behind in place. `_disabled-mods` sits
  outside `user\mods` precisely so it isn't scanned.

Nothing is deleted either way, and switching back is a rename or a move.

## Workflow

```powershell
# building dev deploys it live AND disables stable
dotnet build "C:\Claude Code\SoloSquadmate-Dev\client\SoloSquadmate.Dev.csproj" -c Release
dotnet build "C:\Claude Code\SoloSquadmate-Dev\server\SoloSquadmate.Server.Dev.csproj" -c Release

C:\Claude Code\switch-solosquadmate.ps1 stable   # go back to playing
C:\Claude Code\switch-solosquadmate.ps1 dev      # back to testing
C:\Claude Code\switch-solosquadmate.ps1 status
```

Build the client and server together. Building only one leaves the pair half-installed, and the
activate script emits an MSBuild warning naming the DLL that is still missing.

Two things worth knowing:

- `switch-solosquadmate.ps1` refuses to run while SPT is open. The **post-build step does not** —
  otherwise every rebuild would fail whenever the launcher happened to be running. So a rebuild can
  flip the active build under an open launcher without stopping you.
- Check which one loaded: stable logs `SoloSquadmate loaded.`, dev logs
  `SoloSquadmate (dev) 0.2.0 loaded.`, and every dev log line is prefixed `[SoloSquadmate:dev]`.

## What diverges from stable

Every identifier the game keys off of is suffixed, so a mistaken double-install is inert rather than
silently doubling your squad:

| | stable | dev |
|---|---|---|
| assembly | `SoloSquadmate.dll` | `SoloSquadmate.Dev.dll` |
| BepInEx GUID | `local.solosquadmate` | `local.solosquadmate.dev` |
| plugin name | `SoloSquadmate` | `SoloSquadmate (dev)` |
| Harmony ID | `local.solosquadmate` | `local.solosquadmate.dev` |
| BigBrain layer | `soloSquadmate.Follow` | `soloSquadmate.Follow.Dev` |
| server route | `/singleplayer/solosquadmate/generateCompanions` | `/singleplayer/solosquadmate-dev/generateCompanions` |
| server ModGuid | `local.solosquadmate.server` | `local.solosquadmate.server.dev` |
| spawn / group id | `SoloSquadmate` | `SoloSquadmate-Dev` |
| log prefix | `[SoloSquadmate]` | `[SoloSquadmate:dev]` |

The separate BepInEx GUID also means dev gets its own config file
(`BepInEx\config\local.solosquadmate.dev.cfg`), so retuning dev cannot disturb your stable settings.

**Keep this table honest.** Any new Harmony patch, route, BigBrain layer or named Unity object added
during development needs a dev-distinct identifier for the same reason.

## Rolling a dev build into a release

1. Bump `<Version>`, the `[BepInPlugin]` attribute and the server metadata `Version`.
2. Build Release, copy `dist\` DLLs into `..\SoloSquadmate\release\<version>\`.
3. `switch-solosquadmate.ps1` picks the highest-numbered release folder automatically.
