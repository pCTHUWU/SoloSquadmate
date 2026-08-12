# SoloSquadmate — 0.3.0

Engineering notes: why things are built the way they are, and the traps found along the way.
There is one build. It deploys straight into `C:\SPT` on `dotnet build`.

```powershell
dotnet build "C:\Claude Code\SoloSquadmate\client\SoloSquadmate.csproj" -c Release
dotnet build "C:\Claude Code\SoloSquadmate\server\SoloSquadmate.Server.csproj" -c Release
```

`libs/` is gitignored, so a fresh clone needs those game assemblies re-copied from `C:\SPT`.
`.\restore-libs.ps1` does that, reading the names out of the `.csproj` HintPaths so it cannot
drift from what the project actually references (`-SptPath D:\SPT` if the game lives elsewhere).
The frozen 0.1.0 tree is archived at `..\SoloSquadmate-0.1.0-archive`.

## What this mod is, as of 0.3.0

It spawns allies and then gets out of the way. **SAIN drives them.** 0.2.0 did the opposite — a
BigBrain follow layer, suppression fire, need-driven scavenging, a firing-lane safety check,
combat regroup, engagement-range caps, callouts and a stuck watchdog — and all of it is gone.
4,834 lines of client code became 1,458.

What is left is only what SAIN cannot do for you:

| Piece | Why it survives |
|---|---|
| `CompanionSpawner` | Spawns the allies and puts them in the player's `BotsGroup` as allies. SAIN does not spawn anything. |
| `CompanionRoles` | The role → WildSpawnType → brain table behind the brain selector. |
| `CompanionThreatSharing` | The one behaviour still driven here; see below. |
| `CompanionEnemyGuardPatch` | Keeps the player off the allies' enemy list. Allegiance, not AI. |
| `AllyFollowLayer` | Moves an ally only in the window SAIN declines to act. Registered *below* SAIN's combat layers. |
| `SainMoverRedirect` | Shortens a destination SAIN already chose, when it would take the ally past the leash. |
| `SainAllyCheck` | Reports whether SAIN actually took each ally. |
| `AccessibilityIndicatorsIntegration`, `RoamingBotsIntegration` | Defensive shims against *other* mods, not AI. |
| `CompanionHighlight`, `DynamicMapsIntegration` | Where the ally *is*. Not behaviour, and load-bearing because a leashed ally is still not glued to you. |

## Why threat sharing is the exception

Vanilla bots react only to what they personally see or hear, so an ally can stand beside you doing
nothing while you are shot from a direction it has not noticed. **SAIN does not fix that**, because
the gap is not between bots — it is between the player and the bots, and the player is not a squad
member SAIN coordinates with. So this stays.

Read what it actually does before relying on it: it shares a threat when **you are hit**
(`Player.BeingHitAction`), and it shares an enemy one ally is **already engaging** with the others.
It does **not** currently share an enemy you merely have line of sight on — there is no
"looked at an enemy" hook in it. If that is what you want, it is a new feature, not a setting.

## Why the follow layer is not what it was

`CompanionRoles` carries a constraint that still applies: BigBrain attaches a custom layer *by
brain name*, so a role whose brain is not in `AllBrains()` spawns an ally that is friendly and then
never comes back to you. What changed is the layer's *rank*. 0.2.0 registered at 70 — above SAIN's
combat layers — which is what made it a competing AI. It now sits one below SAIN's lowest, so it
can only act when SAIN has none.

Bosses were excluded in 0.2.0 because their dedicated combat layers (`BossKillaLayer`,
`BossTagillaMainLayer`, the Gluhar hierarchy) outranked the follow layer. At priority 19 that is no
longer a conflict to avoid but the intended arrangement — a boss ally fights with its own boss AI
and is walked back to you only when that AI is idle.

None of that applies now — and the either/or it implied turned out to be false, though not in the
way first assumed. An ally can run entirely on SAIN and still stay near you, via two separate
mechanisms for two separate windows: `AllyFollowLayer` moves it when SAIN is idle, and
`SainMoverRedirect` shortens SAIN's own destinations when it is not. Neither outranks SAIN.

The outline and the Dynamic Maps marker came back after being cut for the same reason. Even
leashed, an ally is not glued to you, and they are how you find it.

**Bosses joined the roster in 0.3.0** for the same reason the follow layer's removal allowed —
nothing outranks anything any more. Spawn types are verified against `EFT.WildSpawnType` in the
live assembly and brain names against SAIN's own `EBrain` enum, so SAIN covers every one.

`bossZryachiy` is deliberately absent despite the spawn type existing: **SAIN has no Zryachiy
brain**, so it would destroy its component for that bot and the ally would drop silently to
vanilla AI. Checking the roster against SAIN's enum rather than against EFT's is the difference
between a boss ally and a boss-shaped bot standing still.

**Random Includes Bosses** governs whether a Random slot may roll one: on, it picks from all 25
roles of which 13 are bosses, so a Random ally is a boss slightly more often than not; off, it
picks from the original 12. The pool stays unweighted either way — a weighting would be a rule the
config could not show you, and the toggle is the honest version of that choice.

The toggle governs **Random only**. A boss set explicitly on a slot always spawns, which is what
makes "off" mean "don't surprise me" rather than "ban bosses".

## SAIN does nothing out of combat — the gap that cost a raid

Worth stating plainly because it was got wrong once: **SAIN only registers combat layers.**
`BigBrainHandler` adds `CombatSoloLayer` (20), `CombatSquadLayer` (22), `SAINAvoidThreatLayer`
(80), `ExtractLayer` (24) and `DebugLayer` (99) — and `CombatSoloLayer.IsActive()` returns false
unless `_currentDecision != ECombatDecision.None`. Out of combat SAIN has **no opinion at all**
and the bot falls back to its vanilla brain.

That is fine for a scav with a patrol assignment. It is not fine for a *follower*-type role —
`followerBully`, the Gluhar guards — whose vanilla brain follows a boss **bot**. The player is not
one, so the ally has nothing to follow and stands where it spawned. Observed 2026-08-11: a
`followerBully` ally stood still for an entire raid, with `SAIN is driving 'X'` in the log the
whole time. SAIN *was* driving it. SAIN simply had nothing to say.

`SainMoverRedirect` cannot cover this, and that is not a bug in it: it clamps destinations SAIN
has already chosen, so it can shorten a move but never start one.

`AllyFollowLayer` fills exactly that window, and only it. It registers one below SAIN's lowest
combat layer — **read from `SAINPlugin.LoadedPreset.GlobalSettings.General.Layers` rather than
hardcoded**, because those priorities are user-editable and assuming 20 would silently outrank
SAIN for anyone who lowered them. That chain mixes properties and fields (property, property,
field, field, int field), so the walker handles both at every hop; assuming properties throughout
reads as "SAIN not found" and falls back.

The layer does one thing: walk to the player. No combat, no cover, no looting, no stuck recovery.
The moment SAIN wants the bot, BigBrain picks SAIN and this goes dormant.

**Hysteresis matters here.** Starting and stopping on the same threshold makes a follower flicker
between this layer and the vanilla one every few metres, which reads as stuttering — so it follows
until well inside the leash (half of it) rather than until merely inside.

## The leash, and why it does not contradict "SAIN drives"

Referenced from **MiyakoCarryService**, which solves this far more elaborately. Their model is
worth knowing: the ally is always in a commanded state (`ShouldFollowMe`, `ShouldKeepFormation`,
`ShouldHoldPosition`, `ShouldGoToPoint`, `ShouldEscort`, …), combat happens *inside* that state
rather than suspending it, and their own `McsFightLayer` keeps the bot in a 2–20m band **while
fighting**. That last part is exactly where 0.2.0 differed: our watchdog disabled the leash when
`inCombat`, on the reasoning that pulling a bot out of a fight it was winning would be wrong. That
one exemption is the whole difference between "stays with you" and "wanders off".

Their real trick, and what is borrowed here, is that they never out-rank SAIN. They **intercept its
mover** — prefixes on `SAINMoverClass.RunToPoint` / `WalkToPoint` that rewrite the `ref Vector3
point` in place, plus cancels on the `ByWay` variants, `DogFightMove` and
`PlayerMovementController.SetTargetMoveDirection`. SAIN keeps target selection, shooting,
suppression, cover evaluation and pathing. Only the endpoint moves.

`SainMoverRedirect` does the minimum version of that: two prefixes, no cancels, one clamp.

**Where this deliberately diverges from Miyako.** They redirect *every* move command to a point
beside the player while in a follow state, which is what makes their allies tight escorts. Here the
destination is only touched when it falls **outside** the leash — inside it, SAIN's point is used
untouched, so flanking, breaking contact and repositioning to cover all work exactly as SAIN
intends. Overriding a destination that was already acceptable would be fighting SAIN for nothing.
When it is outside, the endpoint is pulled back **along the same bearing** rather than snapped to
the player, because the direction SAIN chose still carries its intent.

Two details that are load-bearing rather than incidental:

- The prefix binds `point` **by parameter name**, which is why one method serves both hooks even
  though `RunToPoint` carries an extra `ESprintUrgency`. Verified against the deployed DLL: both
  have exactly one overload and both name their first parameter `point`. A rename upstream would
  silently unbind it.
- The clamp is **navmesh-sampled**, and falls back to leaving SAIN's original point alone if
  sampling fails. An unreachable clamped point is worse than no clamp — the bot paths to nothing
  and stalls, which is the stuck-ally bug rebuilt from scratch.

Everything resolves by name at runtime because SAIN is a soft dependency with no compile-time
reference. A rename means "no interception", so every failure path logs loudly at startup instead
of leaving you to infer it from allies drifting away.
`scratchpad/verify-mover-hooks.ps1` in the session that built this checks the whole chain against
the deployed DLL; the same job is what `refcheck.ps1` does for a port.

## SainAllyCheck is load-bearing, not a diagnostic nicety

If SAIN declines a bot it destroys its own component for it, and that bot silently reverts to
vanilla brain AI. Under 0.2.0 that was a degradation; under 0.3.0 it means the ally has *no* AI
worth the name, because nothing here fills the gap any more. SAIN does decline in practice —
`IsAssignedBrainAllowed` has been seen live rejecting PlayerScav-side bots whose brain its preset
does not cover ("Bot19 is a PlayerScav but does not have any of these BaseBrains … Destroying
SAIN"). The check runs 5s after spawn, because SAIN attaches from its own spawn controller which
has not necessarily run when the ally is finalised.

Expect one line per ally: `SAIN is driving 'X'.` Anything else is the mod telling you the design's
central assumption did not hold for that role.

**It polls rather than checking once, and that distinction was earned.** Allies spawn sequentially,
so the last of three or four is still being wired up well past five seconds. A single check at 5s
reported "SAIN did NOT attach" for the *last* ally in three consecutive raids — while SAIN's own
log contained no `Destroying SAIN` line for any of them. SAIN had not refused them; the check was
early. It now retries every 2s for 30s.

It also separates the two failures instead of blaming the role for both. An **empty brain name**
means the bot never finished initialising, which is not SAIN refusing it and not something a
different role would fix, so it reports "could not verify" rather than "SAIN did NOT attach". Only
a bot with an assigned brain and no SAIN component gets the change-your-role advice. A false alarm
is worse than no alarm when the message sends you off to fix something that was never broken.

## The `?.` lifetime trap — it crashed EFT, natively

**Never use `?.` on a UnityEngine.Object.** `?.` tests for *real* null. A destroyed Unity object is
not real-null: it is a live C# reference wrapping a freed native pointer, and only
`UnityEngine.Object`'s overloaded `==` reports it as null. So `bot?.Mover` walks straight into a
destroyed bot, and the next native member read hits freed memory.

Cost on 2026-08-11: EFT died on raid end with an access violation (`0xc0000005`) in
`UnityPlayer.dll`. **Nothing appeared in any managed log** — the BepInEx log simply stops
mid-teardown — because a native AV unwinds no C# stack, so a `try/catch` around it catches
nothing either. The Windows Application event log was the only place that named the faulting
module, and `Get-WinEvent` over the last week was what showed it was the first crash of its kind.

The culprit was `AllyFollowLogic.Stop()`, which BigBrain calls at teardown, doing
`BotOwner?.Mover != null && BotOwner.Mover.Sprinting` — `Sprinting` is native-backed. The pattern
had been copied unchanged from the 0.2.0 logic, where it had not yet been unlucky.

Audited and fixed in the three places that run every frame or at teardown: `AllyFollowLogic`
(`Stop` and `Update`), `CompanionHighlight` (its render loop ends in `renderer.isVisible`), and
`CompanionSpawner.ReapDead`. Two `?.` uses survive in `FinalizeCompanion` and `ApplyGroupId`;
those run at spawn, when the bot is provably alive, and reach only *managed* members
(`GroupId`, `Profile.Info`) rather than native ones.

The rule to apply: `== null` for anything deriving from `UnityEngine.Object`, and cache the result
in a local rather than re-dereferencing. `?.` is fine on plain managed types (`Profile`, `Memory`,
`HealthController`) once the Unity object holding them has been checked.

## Traps worth keeping

- **`CompanionTuning` was deleted deliberately.** It overrode aggro range, looting and self-care on
  the spawned bot. Those are precisely the decisions SAIN is now left to make from its own
  settings, and overriding them behind its back was the opposite of "SAIN drives the ally".
- **Reaping dead allies is not optional.** It used to be a side job of the stuck watchdog. The
  watchdog is gone, but `Companions` is iterated every frame by threat sharing and by the indicator
  shim, so `CompanionSpawner.ReapDead()` had to absorb it or the list would fill with corpses.
- **`DissonanceVoip` has zero textual references and is still required.** `Player` implements
  `IDissonancePlayer`, so any path touching a `Player` — `BotsGroup.AddAlly`, the group build —
  needs the interface resolvable. It was removed on a "nothing references it" grep and the build
  broke immediately. A reference assembly's usage is not always a string in your source.
- **The `Brain` column in `CompanionRoles` is documentation now**, not wiring. It is the name to
  compare against SAIN's log when SAIN declines a bot.

## Removed in 0.3.0

Deleted rather than left behind switches, so nothing implies a feature that no longer exists:
`CompanionFollowLayer`, `CompanionSuppression`, `CompanionScavenging`, `CompanionWatchdog`,
`CompanionCallouts`, `SpottedEnemyIndicators`, `FriendlyLane`, `CompanionTuning`,
`CompanionCorpseDiagnostics`, `CompanionFireSafetyPatch`, `CompanionCorpseLootPatch`,
`LootingBotsIntegration`, `SainIntegration`.

`CompanionHighlight` and `DynamicMapsIntegration` were cut alongside them and then restored, once
it was clear that an ally which no longer follows you is an ally you cannot find.

The F12 menu is correspondingly smaller: **Enabled, Ally Count, Ally Difficulty, Ally 1–4 Role,
Random Includes Bosses, Keep Allies Near You, Max Distance From You, Show On Dynamic Maps,
Highlight Allies.** Gone with their features: Recall Distance, Companion Looting, Allies Lootable.
Start Follow Distance returned as Max Distance From You, which is a different quantity — it caps
where SAIN may send an ally rather than deciding when a follow layer takes over.

`SainIntegration` went with the follow layer — most of it computed a layer priority below SAIN's
lowest combat layer, which is meaningless without a layer. Its one durable part, the per-ally SAIN
attachment check, was rewritten as `SainAllyCheck`.
