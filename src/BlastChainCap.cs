// Hang Limits: a blast nested too deep inside other blasts deals no damage and sets off nothing.
// Copied from CompatShield.cs (BlastChainCap) for the split (CompatShield issue #18). Keep the two copies in step until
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
    /// A blast set off from inside another blast's hits (Fire Shield reacting to the damage, Marwan's Ash reacting to the hit) runs before the outer blast
    /// finishes, and DamageChainGuard only counts the OnHitEnemy frames those go through, so a loop between two such items has no limit: at 3:54 AM on
    /// 2026-11-08 one hung the game for good, 6-7 blasts inside each other and about 1,970 frames deep. A blast that would sit more than MaxDepth deep, or
    /// that starts once the time allowance is gone, deals no damage and sets off nothing (Fire() still returns its hits). The allowance is shared by every
    /// chain and refills between them, because hits replayed from DamageChainGuard's line (and each hit a client reports) start a new chain with nothing on
    /// the stack. A blast that isn't inside another one always runs, and one directly inside it gets far more room, so ordinary one-level fan-out such as
    /// Brilliant Behemoth isn't cut. Host only: a client just reports its blasts to the host.
    /// Patched at the first run start, because Harmony.Patch on the load path can run a game type's static constructor (two launch crashes so far).
    /// </summary>
    public static class BlastChainCap
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int DefaultMaxDepth = 4;
        internal const float DefaultBudgetMs = 100f;
        const int MaxChainLines = 200;       // one log line per chain that lost blasts; a long run can't flood the log
        internal static int MaxDepth = DefaultMaxDepth;
        internal static double BudgetMs = DefaultBudgetMs;   // the time allowance when full, shared by every chain; 0 = no time limit
        internal const int MaxBlastsPerChain = 32;
        internal const double HardRunawayMs = 2000;
        static int depth, nestedRan, skippedDeep, skippedLate, chainLines;
        static double chainStartMs;
        static string firstSkipped;
        static bool patched;
        static Harmony patcher;
        static Assembly game;
        static FieldInfo attackerField;
        internal static int Depth => depth;
        internal static Func<double> NowMs = () => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;   // the harness swaps in a hand-driven clock
        internal static Func<object, string> AttackerName = blast => attackerField?.GetValue(blast) is UnityEngine.Object o && o != null ? o.name : "no attacker";   // the harness swaps in a stub

        /// <summary>Takes the limits from Mentalize.HangLimits.cfg. Runs on the assembly-load path, so it must not touch Unity.</summary>
        internal static void Configure(int maxDepth, float budgetMs)
        {
            MaxDepth = Math.Max(1, maxDepth);
            BudgetMs = Math.Max(0f, budgetMs);
        }

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(BlastChainCap).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Blast chain cap: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchBlast(patcher, game.GetType("RoR2.BlastAttack")); }
            catch (Exception e) { Patcher.Log.LogWarning("Blast chain cap: can't patch BlastAttack, not applied: " + e.Message); }
        }

        internal static bool PatchBlast(Harmony h, Type blast)
        {
            var hitPoint = blast?.GetNestedType("HitPoint", Any);
            var handleHits = hitPoint == null ? null : blast.GetMethod("HandleHits", Any, null, new[] { hitPoint.MakeArrayType() }, null);
            if (handleHits == null || handleHits.IsStatic || handleHits.ReturnType != typeof(void))
            {
                Patcher.Log.LogWarning("Blast chain cap: BlastAttack.HandleHits(HitPoint[]) not found (game updated?), not applied");
                return false;
            }
            attackerField = blast.GetField("attacker", Any);
            h.Patch(handleHits, prefix: M(nameof(Prefix)), finalizer: M(nameof(Finalizer)));
            Patcher.Log.LogInfo($"Blast chain cap: stops blasts deeper than {MaxDepth}; per-chain count cap {MaxBlastsPerChain}, plus a {HardRunawayMs:0} ms hard ceiling");
            return true;
        }

        static HarmonyMethod M(string name) => new HarmonyMethod(typeof(BlastChainCap).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        // Never throws. __state says this blast went on the count, so its finalizer takes it off again.
        static bool Prefix(object __instance, out bool __state)
        {
            __state = false;
            if (depth == 0)
            {
                chainStartMs = NowMs();
            }
            else
            {
                bool tooDeep = depth >= MaxDepth;
                double elapsed = NowMs() - chainStartMs;
                bool runawayByCount = nestedRan >= MaxBlastsPerChain;
                bool runawayByTime = nestedRan >= MaxBlastsPerChain && BudgetMs > 0 && elapsed >= BudgetMs;
                bool runawayByHardCeiling = elapsed >= HardRunawayMs;
                bool tooLate = !tooDeep && (runawayByCount || runawayByTime || runawayByHardCeiling);
                if (tooDeep || tooLate)
                {
                    if (tooDeep) skippedDeep++; else skippedLate++;
                    if (firstSkipped == null) firstSkipped = AttackerName(__instance);
                    return false;
                }
                nestedRan++;
            }
            depth++;
            __state = true;
            return true;
        }

        // A void finalizer: an exception from the blast keeps its own stack trace (Harmony only rethrows what a finalizer returns).
        static void Finalizer(bool __state)
        {
            if (!__state || --depth > 0) return;
            depth = 0;
            int stopped = skippedDeep + skippedLate;
            if (nestedRan + stopped > 0)   // a blast with nothing inside it isn't what the allowance is for
            {
                double now = NowMs(), took = now - chainStartMs;
                if (stopped > 0 && chainLines++ < MaxChainLines)
                    Patcher.Log.LogInfo($"Blast chain: stopped {stopped} nested {(stopped == 1 ? "blast" : "blasts")} ({skippedDeep} too deep, {skippedLate} too late); " +
                        $"{nestedRan} ran, the chain took {took:0} ms, and the first one stopped came from {firstSkipped}");
            }
            nestedRan = skippedDeep = skippedLate = 0;
            firstSkipped = null;
        }

        internal static void ResetForTest()
        {
            depth = nestedRan = skippedDeep = skippedLate = chainLines = 0;
            chainStartMs = 0;
            firstSkipped = null;
            patched = false;
            MaxDepth = DefaultMaxDepth;
            BudgetMs = DefaultBudgetMs;
        }
    }
}
