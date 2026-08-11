using System;
using System.Collections.Generic;
using System.Reflection;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace soloSquadmate.BigBrain
{
    /// <summary>
    /// Walks an ally back to you when it is out of combat and too far away. Nothing else.
    ///
    /// This exists because of a gap that only showed up in a raid: SAIN registers combat, threat
    /// and extract layers and nothing else, and <c>CombatSoloLayer.IsActive()</c> requires
    /// <c>_currentDecision != ECombatDecision.None</c>. **Out of combat SAIN has no opinion at
    /// all** - the bot falls back to its vanilla brain. For a follower-type role (followerBully,
    /// the Gluhar guards, …) that vanilla brain follows a boss *bot*, and the player is not one,
    /// so the ally simply stood still for a whole raid.
    ///
    /// <see cref="SainMoverRedirect"/> cannot fix that: it clamps destinations SAIN has already
    /// chosen, so it can shorten a move but never start one.
    ///
    /// This does not compete with SAIN. It registers *below* SAIN's lowest combat layer, so the
    /// moment SAIN wants the bot, BigBrain picks SAIN and this goes dormant. It only ever runs in
    /// the window where SAIN has decided it has nothing to say.
    /// </summary>
    internal sealed class AllyFollowLayer : CustomLayer
    {
        /// <summary>
        /// Used when SAIN's own priority cannot be read. One below SAIN's shipped default for
        /// CombatSoloLayer (20), which is its lowest combat layer.
        /// </summary>
        private const int FallbackPriority = 19;

        private static bool _registered;

        public static void Register()
        {
            if (_registered)
            {
                return;
            }

            _registered = true;

            try
            {
                int priority = ResolvePriority();
                List<string> brains = CompanionRoles.AllBrains();

                BrainManager.AddCustomLayer(typeof(AllyFollowLayer), brains, priority);

                Plugin.Log?.LogInfo(
                    $"[SoloSquadmate] Follow layer registered for {brains.Count} brain(s) at priority {priority}. "
                        + "SAIN's combat layers outrank it, so this only moves an ally when SAIN is not driving.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError("[SoloSquadmate] Failed to register the follow layer; allies will not come back to you.");
                Plugin.Log?.LogError(ex.ToString());
            }
        }

        /// <summary>
        /// One below SAIN's lowest combat layer, read from SAIN's own loaded preset rather than
        /// assumed. Those priorities are user-editable, so hardcoding 19 would silently outrank
        /// SAIN for anyone who lowered them - which is the exact failure 0.2.0 shipped with when
        /// its layer sat at 70.
        /// </summary>
        private static int ResolvePriority()
        {
            try
            {
                object? layers = WalkMemberPath(
                    FindSainType("SAIN.SAINPlugin"),
                    null,
                    "LoadedPreset", "GlobalSettings", "General", "Layers");

                if (layers == null)
                {
                    return FallbackPriority;
                }

                int? solo = ReadInt(layers, "SAINCombatSoloLayerPriority");
                int? squad = ReadInt(layers, "SAINCombatSquadLayerPriority");

                if (solo == null && squad == null)
                {
                    return FallbackPriority;
                }

                int lowest = Mathf.Min(solo ?? int.MaxValue, squad ?? int.MaxValue);
                return lowest - 1;
            }
            catch
            {
                return FallbackPriority;
            }
        }

        /// <summary>Walks a chain of fields or properties by name, starting from a static type.</summary>
        private static object? WalkMemberPath(Type? rootType, object? instance, params string[] names)
        {
            if (rootType == null)
            {
                return null;
            }

            object? current = instance;
            Type? currentType = rootType;

            foreach (string name in names)
            {
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
                    | (current == null ? BindingFlags.Static : BindingFlags.Instance);

                PropertyInfo? property = currentType?.GetProperty(name, flags);
                FieldInfo? field = property == null ? currentType?.GetField(name, flags) : null;

                if (property == null && field == null)
                {
                    return null;
                }

                current = property != null ? property.GetValue(current) : field!.GetValue(current);
                if (current == null)
                {
                    return null;
                }

                currentType = current.GetType();
            }

            return current;
        }

        private static int? ReadInt(object instance, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();

            FieldInfo? field = type.GetField(name, flags);
            if (field != null && field.GetValue(instance) is int fromField)
            {
                return fromField;
            }

            PropertyInfo? property = type.GetProperty(name, flags);
            if (property != null && property.GetValue(instance) is int fromProperty)
            {
                return fromProperty;
            }

            return null;
        }

        private static Type? FindSainType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type? type = assembly.GetType(fullName, throwOnError: false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch
                {
                    // A dynamic assembly that refuses GetType() must not break detection.
                }
            }

            return null;
        }

        private bool _following;

        public AllyFollowLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {
        }

        public override string GetName() => "soloSquadmate.Follow";

        public override bool IsActive()
        {
            if (!Plugin.KeepAlliesNear.Value || BotOwner == null)
            {
                _following = false;
                return false;
            }

            if (!CompanionSpawner.IsCompanionProfile(BotOwner.ProfileId))
            {
                _following = false;
                return false;
            }

            Player? boss = CompanionSpawner.Boss;
            if (boss == null)
            {
                _following = false;
                return false;
            }

            float distance = Vector3.Distance(BotOwner.Position, boss.Position);
            float leash = Mathf.Max(1f, Plugin.MaxDistanceFromYou.Value);

            // Hysteresis. Starting and stopping on the same threshold makes a follower flicker
            // between this layer and the vanilla one every few metres, which reads as stuttering.
            // Once following, keep going until well inside the leash.
            float stopAt = leash * 0.5f;

            _following = _following ? distance > stopAt : distance > leash;
            return _following;
        }

        public override Action GetNextAction()
        {
            return new Action(typeof(AllyFollowLogic), "soloSquadmate.Follow");
        }

        public override bool IsCurrentActionEnding()
        {
            return !IsActive();
        }
    }

    /// <summary>
    /// Moves the bot to the player. Reuses the pacing the 0.2.0 follow logic had settled on,
    /// because those numbers were tuned against real raids and re-deriving them would be
    /// re-learning the same lessons.
    /// </summary>
    internal sealed class AllyFollowLogic : CustomLogic
    {
        /// <summary>
        /// Re-pathing every tick is what makes a follower stutter: each call restarts the bot's
        /// movement before it has made progress along the previous path. A new path is only
        /// requested once the player has actually moved away from the point already headed to.
        /// </summary>
        private const float RetargetDistance = 3f;

        /// <summary>Floor on how often a new path may be requested, for pathing cost.</summary>
        private const float MinRepathInterval = 0.4f;

        /// <summary>
        /// Sprint to close a big gap, then drop to a walk for the last stretch so the ally eases
        /// in rather than stopping dead at full speed.
        /// </summary>
        private const float SprintDistance = 20f;

        private Vector3? _commandedTarget;
        private float _nextRepathAllowedAt;

        public AllyFollowLogic(BotOwner botOwner) : base(botOwner)
        {
        }

        public override void Start()
        {
            base.Start();
            _commandedTarget = null;
            _nextRepathAllowedAt = 0f;
        }

        public override void Stop()
        {
            try
            {
                // NEVER `BotOwner?.Mover` here. C#'s ?. tests for *real* null, while a destroyed
                // Unity object is not real-null - it is a live C# reference wrapping a freed native
                // pointer, and only UnityEngine.Object's overloaded == reports it as null. So ?.
                // sails past a destroyed BotOwner and the following native call reads freed memory.
                //
                // That is not theoretical: this method is what BigBrain calls at raid teardown, and
                // Mover.Sprinting is native-backed. It crashed EFT on raid end with an access
                // violation (0xc0000005) in UnityPlayer.dll on 2026-08-11, with nothing in any
                // managed log - a native AV unwinds no C# stack, so the try/catch below cannot see
                // it either. The == null check is the entire fix.
                if (BotOwner == null)
                {
                    return;
                }

                BotMover mover = BotOwner.Mover;
                if (mover != null && mover.Sprinting)
                {
                    mover.Sprint(false, false);
                }
            }
            catch
            {
                // Bot may already be despawning; nothing useful to do.
            }
            finally
            {
                _commandedTarget = null;
                base.Stop();
            }
        }

        public override void Update(CustomLayer.ActionData data)
        {
            // Same lifetime trap as Stop(): == null is Unity-aware, ?. is not. Both the bot and the
            // player can be destroyed mid-teardown while this action is still the active one.
            Player? boss = CompanionSpawner.Boss;
            if (boss == null || BotOwner == null)
            {
                return;
            }

            BotMover mover = BotOwner.Mover;
            if (mover == null)
            {
                return;
            }

            try
            {
                Vector3 target = boss.Position;
                float distance = Vector3.Distance(BotOwner.Position, target);

                bool shouldSprint = distance > SprintDistance;
                if (mover.Sprinting != shouldSprint)
                {
                    mover.Sprint(shouldSprint, false);
                }

                bool targetMoved = _commandedTarget == null
                    || Vector3.Distance(_commandedTarget.Value, target) > RetargetDistance;

                if (targetMoved && Time.time >= _nextRepathAllowedAt)
                {
                    BotOwner.GoToPoint(target, true, 2f, false, false);
                    _commandedTarget = target;
                    _nextRepathAllowedAt = Time.time + MinRepathInterval;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[SoloSquadmate] Follow update failed: {ex.Message}");
            }
        }
    }
}
