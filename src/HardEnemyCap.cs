// Hang Limits: the most hostile characters alive at once, summons that ignore the team limit included.
// Copied from CompatShield.cs (HardEnemyCap) for the split (CompatShield issue #18). Keep the two copies in step until
// CompatShield drops this entry. AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace HangLimits
{
    /// <summary>
    /// The most enemies alive at once, summons included. MonsterLimit only reaches spawns that respect the team limit, and anything setting
    /// ignoreTeamMemberLimit walks past it: on 2026-11-09 a stage went from 16 enemies to 319 in ten game seconds that way and never recovered.
    /// Two of the game's death effects don't go through MasterSummon at all (Void Infestors, Malachite urchins), so they are stopped where they get
    /// their body. Boss characters and scripted boss parts are let through, because a fight waiting on them would never finish. New spawns only:
    /// nothing already alive is removed, and projectiles aren't counted. Host only, since only the host spawns anything.
    /// </summary>
    public static class HardEnemyCap
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int TopNames = 5;
        internal const int MaxNestedRefusals = 3, CallerSample = 8;
        const int TicksPerCheck = 60;
        static readonly string[] HostileTeams = { "Monster", "Lunar", "Void" };

        // A limit-ignoring spawn made from one of these belongs to a fight's script or can't cope with a refusal. DoppelgangerInvasionManager, the two
        // turret placers, Goobo clones and Starstorm 2's Nemesis event all use the result without checking it, and the turret and Nemesis ones would
        // then throw every tick. Turrets and clones are limited by their owner's deployable slots. Directors get no exemption: their bosses pass as
        // boss characters, and the game only hands a boss director boss-flagged cards.
        internal static readonly string[] ScriptedMarkers =
        {
            "ScriptedCombatEncounter", "EntityStates.BrotherMonster", "EntityStates.Missions.", "EntityStates.SolusAmalgamator", "SolusWing",
            "EntityStates.Totem", "ProvidenceController", "WeakPointChildSpawner", "VultureFightOverride", "CompulsionQuests",
            "DoppelgangerInvasionManager", "HandleConstructTurret", "EngiUtilitySpeedispenser", "GummyCloneProjectile", "GenericNemesisEvent",
        };

        // Further up the stack than these, code only caused a hit or a death. A death effect isn't part of whatever scripted thing did the killing.
        internal static readonly string[] DeathFrames = { "RoR2.GlobalEventManager", "RoR2.HealthComponent" };

        // What sits between whoever asked for a spawn and the summon itself: never the one to name in the log.
        internal static readonly HashSet<string> SpawnPlumbing = new HashSet<string> { "RoR2.MasterSummon", "RoR2.CharacterSpawnCard", "RoR2.MasterCopySpawnCard", "RoR2.SpawnCard", "RoR2.DirectorCore" };

        // The game's own death effects that skip MasterSummon: built by hand, then given a body through SpawnBodyHere.
        internal static readonly HashSet<string> DirectDeathSpawns = new HashSet<string> { "VoidInfestorMaster", "UrchinTurretMaster" };

        internal static int Cap;
        static int stopped, peak, ticks, nextReport, lastFrame, lastDepth, nested;
        static object lastDestroyed;
        static bool patched, warned;
        static Harmony patcher;
        static Assembly game;
        static readonly Dictionary<string, int> stoppedPrefabs = new Dictionary<string, int>();
        static readonly Dictionary<string, int> stoppedCallers = new Dictionary<string, int>();
        static readonly Dictionary<string, int> letThrough = new Dictionary<string, int>();

        static Func<object, object> ignoreRead, teamOverrideRead, summonerRead, prefabRead, bodyPrefabRead, masterTeamRead, championRead, bodyMasterRead, teamBodyRead;
        static Type masterType, bodyType;
        static MethodInfo objectTeam, teamMembers;
        static PropertyInfo hostRead;
        static object[] hostileValues;

        // Swappable, because the harness has no Unity objects or running game.
        internal static Func<int> Alive = CountAlive;
        internal static Func<IEnumerable<string>> AliveNames = NamesAlive;
        internal static Func<string> Scene = () => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        internal static Func<object, bool> IgnoresLimit = s => (bool)ignoreRead(s);
        internal static Func<object, bool> SummonHostile = IsSummonHostile;
        internal static Func<object, bool> SummonChampion = IsSummonChampion;
        internal static Func<object, string> PrefabName = s => (prefabRead(s) as UnityEngine.Object)?.name ?? "?";
        internal static Func<List<MethodBase>> Frames = ReadFrames;
        internal static Func<object, string> MasterName = m => (m as Component)?.gameObject.name ?? "";
        internal static Func<object, bool> MasterHostile = m => Array.IndexOf(HostileTeams, masterTeamRead(m)?.ToString()) >= 0;
        internal static Action<object> DestroyMaster = m => UnityEngine.Object.Destroy(((Component)m).gameObject);
        internal static Func<int> Frame = () => UnityEngine.Time.frameCount;
        internal static Func<bool> IsHost = () => hostRead == null || (bool)hostRead.GetValue(null, null);

        public static void Apply(Harmony h, Assembly ror2, int cap)
        {
            Cap = cap;
            if (cap <= 0 || patcher != null) return;
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(HardEnemyCap).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Enemy cap: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try
            {
                Bind(game);
                var perform = game.GetType("RoR2.MasterSummon").GetMethod("Perform", Any);
                if (perform == null) throw new MissingMethodException("RoR2.MasterSummon.Perform not found");
                patcher.Patch(perform, prefix: new HarmonyMethod(typeof(HardEnemyCap).GetMethod(nameof(PerformPrefix), Any)));
                PatchDirectSpawns();
                Subscribe("RoR2.RoR2Application", "onFixedUpdate", nameof(OnTick));
                Subscribe("RoR2.Stage", "onStageStartGlobal", nameof(OnStageEdge));
                Subscribe("RoR2.Run", "onRunDestroyGlobal", nameof(OnStageEdge));
                Patcher.Log.LogInfo($"Enemy cap: at most {Cap} enemies alive at once, summons that ignore the team limit included; boss characters and scripted boss parts still spawn");
            }
            catch (Exception e) { Patcher.Log.LogWarning("Enemy cap: can't patch the summon code, not applied: " + e.Message); }
        }

        // On its own, because a game update that moves this must not read as the whole cap being off.
        static void PatchDirectSpawns()
        {
            try
            {
                var spawnBody = masterType.GetMethod("SpawnBodyHere", Any);
                if (spawnBody == null) throw new MissingMethodException("RoR2.CharacterMaster.SpawnBodyHere not found");
                patcher.Patch(spawnBody, prefix: new HarmonyMethod(typeof(HardEnemyCap).GetMethod(nameof(SpawnBodyPrefix), Any)));
            }
            catch (Exception e) { Patcher.Log.LogWarning("Enemy cap: Void Infestors and urchins from elite deaths aren't covered: " + e.Message); }
        }

        // The log lines and the once-a-second count are only reports, so a missing event costs those and nothing else.
        static void Subscribe(string type, string name, string handler)
        {
            try
            {
                var ev = game.GetType(type)?.GetEvent(name, BindingFlags.Public | BindingFlags.Static);
                if (ev == null) { Patcher.Log.LogWarning($"Enemy cap: {type}.{name} not found, some log lines won't appear"); return; }
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(HardEnemyCap).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e) { Patcher.Log.LogWarning($"Enemy cap: can't watch {type}.{name}, some log lines won't appear: " + e.Message); }
        }

        internal static void Bind(Assembly ror2)
        {
            var summon = Need(ror2, "RoR2.MasterSummon");
            masterType = Need(ror2, "RoR2.CharacterMaster");
            bodyType = Need(ror2, "RoR2.CharacterBody");
            bodyMasterRead = Reader(bodyType, "master");
            var teamComponentType=Need(ror2,"RoR2.TeamComponent"); teamBodyRead=Reader(teamComponentType,"body");
            var teams = Need(ror2, "RoR2.TeamComponent");
            var teamIndex = Need(ror2, "RoR2.TeamIndex");
            ignoreRead = Reader(summon, "ignoreTeamMemberLimit");
            teamOverrideRead = Reader(summon, "teamIndexOverride");
            summonerRead = Reader(summon, "summonerBodyObject");
            prefabRead = Reader(summon, "masterPrefab");
            bodyPrefabRead = Reader(masterType, "bodyPrefab");
            masterTeamRead = Reader(masterType, "teamIndex");
            championRead = Reader(bodyType, "isChampion");
            objectTeam = teams.GetMethod("GetObjectTeam", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameObject) }, null)
                ?? throw new MissingMethodException("RoR2.TeamComponent.GetObjectTeam(GameObject) not found");
            teamMembers = teams.GetMethod("GetTeamMembers", BindingFlags.Public | BindingFlags.Static, null, new[] { teamIndex }, null)
                ?? throw new MissingMethodException("RoR2.TeamComponent.GetTeamMembers(TeamIndex) not found");
            hostileValues = HostileTeams.Select(n => Enum.Parse(teamIndex, n)).ToArray();
            // Only decides whether the count is logged, so a missing property costs nothing worse than a client's log line.
            hostRead = Type.GetType("UnityEngine.Networking.NetworkServer, com.unity.multiplayer-hlapi.Runtime")?.GetProperty("active", BindingFlags.Public | BindingFlags.Static);
        }

        static Type Need(Assembly ror2, string name) => ror2.GetType(name) ?? throw new MissingMemberException(name + " not found");

        static Func<object, object> Reader(Type type, string name)
        {
            var field = type.GetField(name, Any);
            if (field != null) return o => field.GetValue(o);
            var property = type.GetProperty(name, Any);
            if (property != null) return o => property.GetValue(o, null);
            throw new MissingMemberException($"{type.FullName}.{name} not found");
        }

        /// <summary>
        /// Past the cap, a summon stops here unless it is a boss or part of a fight's script. Ordinary summons get no exemption, because the game's
        /// own team limit never gave them one. Any problem lets the spawn through.
        /// </summary>
        internal static bool PerformPrefix(object __instance, ref object __result)
        {
            try
            {
                if (!SummonHostile(__instance) || Alive() < Cap) return true;
                List<MethodBase> frames = null;
                if (IgnoresLimit(__instance))
                {
                    if (SummonChampion(__instance)) { Bump(letThrough, "boss characters"); return true; }
                    frames = Frames();
                    string script = ScriptedBy(frames);
                    if (script != null) { Bump(letThrough, script); return true; }
                    if (AskingAgainInsideItself(frames.Count, Frame())) { Bump(letThrough, "summons that keep retrying when refused"); return true; }
                }
                else if (stopped % CallerSample == 0) frames = Frames();   // the walk is slow and these can come by the hundred, so a sample names them
                Stop(PrefabName(__instance), frames == null ? null : CallerOf(frames));
                __result = null;
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("a summon", e);
                return true;
            }
        }

        // A refusal deeper in the stack than the last one, in the same frame, is a mod asking again from its own failure callback (EnemiesReturns' Lynx
        // Shaman does). Nothing can change while it recurses, so only letting one through ends it before the stack runs out.
        static bool AskingAgainInsideItself(int depth, int frame)
        {
            bool deeper = frame == lastFrame && depth > lastDepth;
            lastFrame = frame;
            lastDepth = depth;
            nested = deeper ? nested + 1 : 0;
            if (nested < MaxNestedRefusals) return false;
            nested = 0;
            return true;
        }

        /// <summary>The death effects that never reach MasterSummon: the master is already built and networked, so past the cap it goes, unspawned.</summary>
        internal static bool SpawnBodyPrefix(object __instance)
        {
            try
            {
                if (ReferenceEquals(__instance, lastDestroyed)) return false;
                string prefab = Tidy(MasterName(__instance));
                if (!DirectDeathSpawns.Contains(prefab) || !MasterHostile(__instance) || Alive() < Cap) return true;
                Stop(prefab, "game:death effects");
                lastDestroyed = __instance;
                DestroyMaster(__instance);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("a body spawn", e);
                return true;
            }
        }

        /// <summary>The script a spawn belongs to, or null. Walks outward from the spawn and gives up at the first frame that is only a hit or a death.</summary>
        internal static string ScriptedBy(IEnumerable<MethodBase> frames)
        {
            foreach (var m in frames)
            {
                if (m == null) continue;
                string text = (m.DeclaringType?.FullName ?? "") + "::" + m.Name;
                foreach (var marker in ScriptedMarkers)
                    if (text.Contains(marker)) return marker;
                foreach (var death in DeathFrames)
                    if (text.Contains(death)) return null;
            }
            return null;
        }

        /// <summary>Who asked for the spawn, with the spawn cards and the director between them and the summon left out.</summary>
        internal static string CallerOf(IEnumerable<MethodBase> frames) =>
            CallerNames.DirtySource(frames.Where(m => m != null && (CallerNames.IsWrapperFrame(m) || !SpawnPlumbing.Contains(m.DeclaringType?.FullName ?? ""))));

        static void Stop(string prefab, string caller)
        {
            stopped++;
            Bump(stoppedPrefabs, prefab);
            if (caller != null) Bump(stoppedCallers, caller);
        }

        static void Bump(Dictionary<string, int> counts, string key)
        {
            counts.TryGetValue(key, out int n);
            counts[key] = n + 1;
        }

        static void WarnOnce(string what, Exception e)
        {
            if (warned) return;
            warned = true;
            Patcher.Log.LogWarning($"Enemy cap: {what} couldn't be checked, so it went ahead (shown once): {e.Message}");
        }

        static string Tidy(string name) => (name ?? "?").Replace("(Clone)", "");

        static int CountAlive()
        {
            int total = 0;
            foreach (var team in hostileValues)
                foreach (var member in (System.Collections.IEnumerable)teamMembers.Invoke(null, new[] { team }))
                {
                    var body = member==null?null:teamBodyRead(member);
                    if (IsUnityAlive(body) && IsUnityAlive(bodyMasterRead(body))) total++;
                }
            return total;
        }

        static IEnumerable<string> NamesAlive()
        {
            var names = new List<string>();
            foreach (var team in hostileValues)
                foreach (var member in (System.Collections.IEnumerable)teamMembers.Invoke(null, new[] { team }))
                {
                    var body = member==null?null:teamBodyRead(member);
                    if (IsUnityAlive(body) && IsUnityAlive(bodyMasterRead(body))) names.Add((member as UnityEngine.Object)?.name);
                }
            return names;
        }

        static bool IsSummonHostile(object summon)
        {
            object team = teamOverrideRead(summon);
            if (team == null)
            {
                var owner = summonerRead(summon) as GameObject;
                if (owner == null) return false;
                team = objectTeam.Invoke(null, new object[] { owner });
            }
            return Array.IndexOf(HostileTeams, team.ToString()) >= 0;
        }

        static bool IsUnityAlive(object value) => value != null && (!(value is UnityEngine.Object unityObject) || unityObject != null);

        static bool IsSummonChampion(object summon)
        {
            var prefab = prefabRead(summon) as GameObject;
            if (prefab == null) return false;
            var master = prefab.GetComponent(masterType);
            if (master == null) return false;
            var bodyPrefab = bodyPrefabRead(master) as GameObject;
            if (bodyPrefab == null) return false;
            var body = bodyPrefab.GetComponent(bodyType);
            return body != null && (bool)championRead(body);
        }

        static List<MethodBase> ReadFrames()
        {
            var frames = new System.Diagnostics.StackTrace(false).GetFrames();
            var methods = new List<MethodBase>(frames?.Length ?? 0);
            if (frames != null)
                foreach (var f in frames) methods.Add(f.GetMethod());
            return methods;
        }

        static void OnTick()
        {
            if (++ticks < TicksPerCheck) return;
            ticks = 0;
            try { CheckNow(); }
            catch (Exception e) { WarnOnce("the once-a-second count", e); }
        }

        /// <summary>Once a second: keeps the peak, and names what is alive the first time a stage reaches the cap and each time the count doubles after that.</summary>
        internal static void CheckNow()
        {
            if (!IsHost()) return;   // refusals only happen on the host, so a client's count would read as a cap that failed
            int alive = Alive();
            if (alive > peak) peak = alive;
            if (alive < Cap || alive < nextReport) return;
            nextReport = alive * 2;
            var names = new Dictionary<string, int>();
            foreach (var name in AliveNames()) Bump(names, Tidy(name));
            Patcher.Log.LogWarning($"Enemy cap: {alive} enemies alive in {Scene()} (cap {Cap}). Most: {Top(names)}");
        }

        static string Top(Dictionary<string, int> counts) =>
            string.Join(", ", counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(TopNames).Select(kv => $"{kv.Key} {kv.Value}"));

        static void OnStageEdge(object source)
        {
            try { EndStage(); }
            catch (Exception e) { Patcher.Log.LogWarning("Enemy cap: couldn't write the stage line: " + e.Message); }
        }

        internal static void EndStage()
        {
            string line = Summary();
            Clear();
            if (line != null) Patcher.Log.LogInfo(line);
        }

        /// <summary>The stage line, or null when the stage never came near the cap.</summary>
        internal static string Summary()
        {
            if (stopped == 0 && peak < Cap && letThrough.Count == 0) return null;
            string line = $"Enemy cap: last stage stopped {stopped} spawn(s), most alive at once {peak} (cap {Cap})";
            if (stoppedPrefabs.Count > 0) line += "; stopped: " + Top(stoppedPrefabs);
            if (stoppedCallers.Count > 0) line += "; asked for by: " + Top(stoppedCallers);
            if (letThrough.Count > 0) line += "; let through: " + Top(letThrough);
            if (stopped == 0 && letThrough.Count == 0 && peak > Cap) line += "; nothing was stopped, so these came by a route the cap doesn't cover";
            return line;
        }

        static void Clear()
        {
            stopped = peak = ticks = nextReport = lastFrame = lastDepth = nested = 0;
            lastDestroyed = null;
            stoppedPrefabs.Clear();
            stoppedCallers.Clear();
            letThrough.Clear();
        }

        internal static void ResetForTest(int cap)
        {
            Cap = cap;
            warned = false;
            Clear();
        }
    }
}
