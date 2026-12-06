// Hang Limits: a BepInEx 5 preloader patcher for Risk of Rain 2, split out of CompatShield (CompatShield issue #18).
// Limits that keep very busy fights from closing or freezing the game: nested hits (kill chains), Gasoline blasts inside
// Gasoline blasts, exploding on-hit effects setting each other off, summons past the game's team limit, and EliteReworks'
// Overloading stakes. Every change is made in memory; nothing on disk is touched apart from this piece's settings file.
// It loads as a patcher, not a plugin, so each limit goes in at the moment CompatShield's copy did (the first plugin
// assembly load, before any plugin's Awake). That keeps the tested timing; a plugin version can follow once a round passes.
// AI disclosure: written with Claude (Anthropic) under the author's direction. See README.md.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Mentalize.Shared;
using Mono.Cecil;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("hltest")]

namespace HangLimits
{
    public static class Patcher
    {
        // BepInEx patcher contract. No game DLL is changed at preload, so the target list is empty and Patch never runs.
        public static IEnumerable<string> TargetDLLs { get; } = new string[0];
        public static void Patch(AssemblyDefinition assembly) { }

        public const string HarmonyId = "mentalize.hanglimits";
        public const string StakeModAssembly = "EliteReworks2";

        internal static ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("HangLimits");
        internal static Settings Config = Settings.Defaults();
        static readonly LogOnce warned = new LogOnce();
        static Harmony harmony;
        static int gameDone, stakesDone;
        internal static int GameLimitRuns, StakeLimitRuns;   // how often each dispatch fired (hltest checks the once-only guards)

        // The harness swaps these.
        internal static Func<Assembly, bool> IsPlugin = PluginLoad.IsPlugin;
        internal static Func<Assembly> Game = PluginLoad.Game;
        internal static Func<CompatShieldCheck> ReadCompatShield = CompatShieldCheck.Read;

        /// <summary>One warning per key for the life of the game (the ported entries call this, as they called CompatShield's).</summary>
        internal static void WarnOnce(string key, string message)
        {
            if (warned.First(key)) Log.LogWarning(message + " (logged once)");
        }

        // Runs after the preloader and before any plugin loads.
        public static void Finish()
        {
            try { Config = Settings.Load(Paths.ConfigPath, Log.LogInfo, Log.LogWarning); }
            catch (Exception e) { Log.LogError("The settings file couldn't be read, so every limit uses its default: " + e.Message); }
            Log.LogInfo(Config.Summary());
            if (!Config.AnyOn)
            {
                Log.LogInfo("Every limit is off, so nothing is patched");
                return;
            }
            harmony = new Harmony(HarmonyId);
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => OnAssemblyLoad(e.LoadedAssembly);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                OnAssemblyLoad(asm);
        }

        // Everything from here runs while an assembly loads, which can be inside the engine's own assembly loading: Harmony
        // patches, reflection and event subscriptions only. Nothing on this path may create or call into Unity objects
        // (hltest mode "loadpath" checks the built DLL for that).
        internal static void OnAssemblyLoad(Assembly asm)
        {
            try
            {
                string name = PluginLoad.NameOf(asm);
                if (name == null) return;
                // At the first plugin, the game's code is loaded and no plugin has run yet: the moment CompatShield used.
                if (Volatile.Read(ref gameDone) == 0 && IsPlugin(asm))
                {
                    var ror2 = Game();
                    if (ror2 != null && Interlocked.Exchange(ref gameDone, 1) == 0)
                    {
                        Interlocked.Increment(ref GameLimitRuns);
                        ApplyGameLimits(harmony, ror2, Plan.For(Config, ReadCompatShield()));
                    }
                }
                // EliteReworks' own load, as in CompatShield.
                if (name == StakeModAssembly && Config.StakesOn && Interlocked.Exchange(ref stakesDone, 1) == 0)
                {
                    Interlocked.Increment(ref StakeLimitRuns);
                    ApplyStakeLimit(harmony, Game(), Plan.For(Config, ReadCompatShield()));
                }
            }
            catch (Exception e)
            {
                Log.LogError("Not applied: " + e);
            }
        }

        /// <summary>The four game-wide limits, in CompatShield's order.</summary>
        internal static void ApplyGameLimits(Harmony h, Assembly ror2, Plan plan)
        {
            foreach (var entry in Plan.GameEntries)
                if (plan.SteppedAside.TryGetValue(entry, out var line)) Log.LogInfo(line);
            if (plan.DamageChain)
                Guarded("DamageChainGuard", () =>
                {
                    DamageChainGuard.Configure(Config.DamageChainQueueLimit, Config.DamageChainDrainMs);
                    DamageChainGuard.Apply(h, ror2);
                });
            if (plan.BlastChain)
                Guarded("BlastChainCap", () =>
                {
                    BlastChainCap.Configure(Config.BlastChainMaxDepth, Config.BlastChainBudgetMs);
                    BlastChainCap.Apply(h, ror2);
                });
            if (plan.HardCap) Guarded("HardEnemyCap", () => HardEnemyCap.Apply(h, ror2, Config.HardEnemyCap));
            if (plan.Gasoline) Guarded("GasolineChainFix", () => GasolineChainFix.Apply(h, ror2));
        }

        internal static void ApplyStakeLimit(Harmony h, Assembly ror2, Plan plan)
        {
            if (plan.SteppedAside.TryGetValue("OverloadingStakeLimit", out var line)) Log.LogInfo(line);
            if (plan.Stakes)
                Guarded("OverloadingStakeLimit", () => OverloadingStakeLimit.Apply(h, ror2, Config.OverloadingStakeCap, Config.OverloadingStakeCooldown));
        }

        static void Guarded(string entry, Action apply)
        {
            try { apply(); }
            catch (Exception e) { Log.LogWarning(entry + " not applied: " + e.GetType().Name + ": " + e.Message); }
        }

        internal static void ResetForTest()
        {
            gameDone = stakesDone = GameLimitRuns = StakeLimitRuns = 0;
            warned.Clear();
            Config = Settings.Defaults();
            IsPlugin = PluginLoad.IsPlugin;
            Game = PluginLoad.Game;
            ReadCompatShield = CompatShieldCheck.Read;
        }
    }

    /// <summary>
    /// Which entries run once the settings and CompatShield's own copies are weighed. While CompatShield is installed with its
    /// copy of an entry on, that entry is left to CompatShield (the same rule as the single-mod patchers), so no method is
    /// patched twice. Turning the setting off in CompatShield's file hands the entry over.
    /// </summary>
    internal sealed class Plan
    {
        public static readonly string[] GameEntries = { "DamageChainGuard", "BlastChainCap", "HardEnemyCap", "GasolineChainFix" };

        public bool DamageChain, Gasoline, BlastChain, HardCap, Stakes;
        public readonly Dictionary<string, string> SteppedAside = new Dictionary<string, string>();

        public static Plan For(Settings s, CompatShieldCheck cs)
        {
            var p = new Plan();
            p.DamageChain = p.Decide(cs, s.DamageChainGuard, "DamageChainGuard", "DamageChainGuard = false", c => c.Bool("damageChainGuard"));
            p.BlastChain = p.Decide(cs, s.BlastChainCap, "BlastChainCap", "BlastChainCap = false", c => c.Bool("blastChainCap"));
            p.HardCap = p.Decide(cs, s.HardEnemyCap > 0, "HardEnemyCap", "HardEnemyCap = 0", c => c.Number("hardEnemyCap") > 0);
            // CompatShield ties its Gasoline part to the same DamageChainGuard setting.
            p.Gasoline = p.Decide(cs, s.DamageChainGuard, "GasolineChainFix", "DamageChainGuard = false", c => c.Bool("gasolineFix"));
            p.Stakes = p.Decide(cs, s.StakesOn, "OverloadingStakeLimit", "OverloadingStakeCap = 0 and OverloadingStakeCooldown = 0",
                c => c.Number("overloadingStakeCap") > 0 || c.Number("overloadingStakeCooldown") > 0);
            return p;
        }

        bool Decide(CompatShieldCheck cs, bool wanted, string entry, string handOver, Func<CompatShieldCheck, bool> theirsOn)
        {
            if (!wanted) return false;
            if (cs == null || !cs.EntryOn(entry, theirsOn)) return true;
            SteppedAside[entry] = $"{entry}: CompatShield's copy is on, skipped (set {handOver} in {SettingsImport.OldFileName} to hand it to Hang Limits)";
            return false;
        }
    }
}
