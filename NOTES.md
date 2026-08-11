# SoloSquadmate — 0.2.0

Engineering notes: why things are built the way they are, and the traps found along the way.
There is one build. It deploys straight into `C:\SPT` on `dotnet build`.

```powershell
dotnet build "C:\Claude Code\SoloSquadmate\client\SoloSquadmate.csproj" -c Release
dotnet build "C:\Claude Code\SoloSquadmate\server\SoloSquadmate.Server.csproj" -c Release
```

`libs/` is gitignored, so a fresh clone needs those game assemblies re-copied from `C:\SPT`
before it will build. `.\restore-libs.ps1` does that, reading the names out of the `.csproj`
HintPaths so it cannot drift from what the project actually references
(`-SptPath D:\SPT` if the game lives elsewhere). The frozen 0.1.0 tree is archived at
`..\SoloSquadmate-0.1.0-archive`.

## Behaviour notes

- **Suppression fire** (`CompanionSuppression.cs`). Drives EFT's native `BotSuppressShoot` so
  companions put bursts onto an enemy's last known position when they know where it is but can't
  see it. Added no new Harmony patch, route or BigBrain layer.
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

- **Ally corpses can be sealed** (`Combat -> Allies Lootable`, on by default = vanilla). Off makes a
  dead companion's body unlootable by *anyone*, which takes two hooks because the player and the AI
  reach a corpse by different routes:
  - `Patches\CompanionCorpseLootPatch.cs` — the player. Prefixes
    `InteractionContextHelper.GetAvailableActions(GamePlayerOwner, LootItem)` and returns `null`,
    copying what the game itself does for zombie corpses, so callers already handle the result.
  - `LootingBotsIntegration.cs` — the AI. Bound reflectively like the other `*Integration.cs` files
    and prefixes `LootingBots.Components.LootingBrain.SetLoot`, the one point where a bot commits to
    a loot target regardless of which scan found it. Refusing there lets the bot pick another target
    next scan rather than stranding it. No-ops when Looting Bots isn't installed.

  `CompanionSpawner` also keeps a `HashSet<string>` of companion profile ids for the raid.
  `RemoveCompanion` drops a companion from `Companions` the instant it dies — which is exactly when
  its corpse appears — so neither hook could have used that list. Cleared by `ResetForNewRaid`.
  Added no new named identifier.

- **Yields to SAIN** (`SainIntegration.cs`). SAIN 4.4.3 is a full bot-AI overhaul and now runs on the
  same bots we do — its brain lists cover PMCs, followers, goons and bosses, which is every role a
  companion can roll. Where both mods have an opinion, SAIN's wins. Three places, found from the
  `patch-audit.md` contested list plus a manual check of what Harmony can't see:
  - `BotsGroup.AddEnemy` — SAIN's `BotGroupAddEnemyPatch` and our `CompanionEnemyGuardPatch` are
    *both* cancelling prefixes at priority 400, so the winner was registration order. Ours is now
    `Priority.Low`: SAIN goes first, and we only get a say on calls it lets through. The
    companion-vs-boss block still works, because SAIN has no opinion on that relationship.
  - `ShootData.Shoot` — the one place where yielding to SAIN was the *wrong* call, and it took
    reading `BotShootPatch` to see it. Unlike the `AddEnemy` patch, SAIN's rate-of-fire prefix
    never hands control back: the moment `GetSAIN` resolves for a bot it presses the trigger
    itself and returns `false` down every path. `Priority.Low` therefore didn't mean "vetoes
    shots SAIN already allowed", it meant the friendly-fire lane check never ran at all, on any
    companion, because SAIN drives all of them. Ours is now `Priority.High` and goes first: a
    blocked lane cancels the shot before SAIN sees it, a clear lane returns `true` and SAIN's
    fire control still sets the rate. Pre-empting SAIN is only safe here because the prefix bails
    out to `true` unless the bot is a companion with a friendly in its lane.

    The general lesson, since the same shape will come up again: a cancelling prefix is only
    something you can queue up behind if it cancels *selectively*. Check what the upstream prefix
    returns on its common path before choosing a priority — `AddEnemy` cancels for null and for
    AI without a player and lets everything else through, which is what makes deferring to it
    work there.
  - **The BigBrain layer, which no patch audit can see** — layers aren't Harmony patches. Our follow
    layer was 70; SAIN's combat layers are 20/22/24. We outranked its entire combat AI. With SAIN
    present the layer now registers *below* SAIN's lowest combat layer, read from SAIN's loaded
    preset rather than hardcoded so a user raising those numbers doesn't silently get outranked
    again. Without SAIN it stays at 70.

  **Load order is part of the fix, not a detail.** The first build of this shipped without it and
  did nothing: we load at BepInEx plugin 637, SAIN at 652, so `Chainloader.PluginInfos` had no SAIN
  entry when `Register()` ran and the layer went in at 70 anyway — silently outranking the AI it
  was meant to yield to, with the log line reading `at priority 70` as the only sign. `Plugin` now
  carries `[BepInDependency("me.sol.sain", SoftDependency)]` so BepInEx loads SAIN first, and
  `SainIntegration.IsPresent` also probes for the `SAIN.SAINPlugin` type so a detection miss cannot
  quietly put us back on top. **Check the startup line every time: `at priority 19` with a
  "SAIN detected" line above it means it worked; `at priority 70` with SAIN installed means it did
  not.**

  **The settings walk uses plain reflection, not `AccessTools`, on purpose.** AccessTools logs a
  HarmonyX warning on every miss, and a helper that probes two member kinds always misses one of
  them: the property-first version printed five
  `AccessTools.Property: Could not find property` warnings per launch while working correctly.
  Swapping the order would only have moved the noise — SAIN's config members are fields, but the
  `GlobalSettings` hop is a property, so either order leaves a miss. `Type.GetField`/`GetProperty`
  over the base chain is silent. `AccessTools.TypeByName` was dropped for the same reason: it warns
  when the type is absent, i.e. for anyone *without* SAIN installed.

  **Known cost:** the recall-from-combat behaviour is weaker under SAIN. `IsActive()` still returns
  true past the recall distance, but at a lower priority it no longer wins the arbitration while
  SAIN has the bot engaged — a companion will finish its fight before regrouping. That is the
  direct consequence of yielding and is intentional.

  Not conflicts, checked and left alone: `CompanionTuning` writes `MAX_AGGRO_BOT_DIST`,
  `COVER_SELF_ALWAYS_IF_DAMAGED`, `CAN_TAKE_ITEMS`, `CAN_STAND_BY` and `CAN_TALK`, none of which
  SAIN reads; the one setting both write, `CAN_USE_MEDS`, they both set to `true`. Our isolated
  `BotSettings` copy is also safe — SAIN reads `BotOwner.Settings` live rather than caching it, so
  its own per-bot writes land on the companion's private copy instead of leaking to every PMC of
  that role.

- **SAIN property check** (`SainIntegration.ReportCompanion`, `Debug -> Log SAIN Checks`). SAIN
  resolves a bot's entire tuning from two profile fields — `Profile.Info.Settings.Role` and
  `.BotDifficulty` (its `BotProfile.SetDiffModifier`) — so a companion whose *generated* profile
  disagrees with what was requested runs on the wrong tier with nothing to show for it. Audited and
  verified:
  - All 12 roles `CompanionRoles` can produce have a SAIN settings group. `marksman` looks missing
    from the shipped `BotTypes.json`, but that file is not the runtime source: `SAINSettings` is
    built in code from `BotTypeDefinitions`, where `marksman` carries a `0.3f` difficulty modifier.
  - SAIN accepted every companion — its `VerifyBrain` rejects a PMC whose base brain is not in
    `AllowedPMCBrains` with a logged error, and there were none.
  - SAIN never assigns over `BotOwner.Settings` / `.FileSettings`, so `CompanionTuning`'s isolated
    copy and SAIN's per-bot writes coexist; SAIN reads `BotOwner.Settings` live rather than caching.
  - `Memory.IsPeace = true` at spawn is not a conflict: SAIN sets it false itself on acquiring an
    enemy (`SAINEnemyController`), so it is an initial state SAIN takes ownership of.

  **The difficulty toggle is already the single source of truth** and the check now proves it per
  raid: `Companion Difficulty` → the spawn request → the server's `BotGenerationDetails.BotDifficulty`
  → the generated profile → which `CompanionSpawner` reads back (`profile.Info.Settings.BotDifficulty`)
  and SAIN then reads for its tier. The check compares the profile's value against the configured one
  and prints `MISMATCH` if generation ever drops it. The report is deferred ~3s after spawn because
  SAIN attaches its `BotComponent` from its own spawn controller — checking immediately would
  falsely report that SAIN skipped the bot.

- **Corpse-marker diagnostic** (`CompanionCorpseDiagnostics.cs`, `Debug -> Log Corpse Marker Checks`).
  **Off by default — there was no bug.** Ally bodies were reported missing from Dynamic Maps on
  2026-08-10 and confirmed working the same day; they had simply not been seen in that raid. The
  static audit below found nothing wrong, which was the correct answer rather than a dead end, and
  the diagnostic is kept as the first thing to switch on if they ever genuinely stop appearing.

  Every link in the chain checks out —
  `Show Friendly Corpses In Raid = true` with intel gate 0, `Player.GroupId` really is
  `=> Profile.Info.GroupId` on 0.16.9, `ApplyGroupId` sets both sides (the raid log shows
  `groupId='SoloSquadmate'`), Dynamic Maps' `HasCorpse()` reflects `Player.Corpse` which exists,
  `RemoveMapMarker` removes by instance so our live marker cannot take the corpse marker with it,
  and SAIN touches neither group ids nor player registration.

  The reason it is worth keeping rather than deleting: Dynamic Maps
  needs three things and draws **nothing** if any fails — "Show Other Corpses In Raid" is off, so a
  misclassified companion looks exactly like one it never saw:

  1. still in `GameWorld.AllPlayersEverExisted`,
  2. `Player.Corpse` non-null,
  3. `player.GroupId == mainPlayer.GroupId`, non-empty.

  The check reproduces those rather than calling into Dynamic Maps, so it stays truthful if Dynamic
  Maps is absent or its internals move. `grouped=False` means the group id is being lost between
  spawn and death; `hasCorpse=False` means the body never materialised; `inAllPlayersEverExisted=False`
  means the bot was removed from the world. Each points somewhere different.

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
