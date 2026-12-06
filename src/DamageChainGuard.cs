// Hang Limits: hits nested more than 3 deep wait in line instead of overflowing the stack.
// Copied from CompatShield.cs (DamageChainGuard) for the split (CompatShield issue #18). Keep the two copies in step until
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
    /// A hit nested inside a hit (an on-hit or on-death effect dealing damage from inside the damage it reacts to) runs the whole
    /// TakeDamage chain again, nested. This pack runs 45 hooks on HealthComponent.TakeDamage, 66 on TakeDamageProcess, 34 on
    /// ProcessHitEnemy and 23 on OnHitEnemy: 260 stack frames per hit (measured 2026-10-19). A few links of a kill chain (a blast
    /// kills something whose death blasts...) overflow Mono's 1 MB main-thread stack: StackOverflowException, fail-fast
    /// 0xC0000409, game gone (2026-10-19 20:41 local, right after two player deaths in a row). GasolineChainFix flattens
    /// Gasoline's own chain; this flattens every path: a TakeDamage call nested more than MaxDepth deep is queued, and when the
    /// outermost hit returns the queue runs one hit at a time through TakeDamageProcess (the outer TakeDamage hooks already ran
    /// for it), in the same frame, so every victim is still there and the stack holds about MaxDepth links at most (a replay
    /// starts as link 1 because the outermost hit's outer hooks are still under it). What changes for a hit beyond depth 3: the
    /// outer TakeDamage hooks' after-the-hit logic ran before the damage (a gold-share or shield-break effect tied to that one hit
    /// is skipped) and its on-hit procs fire before the damage lands; nothing is doubled, and only a target destroyed in the
    /// meantime is dropped. Damage is server-side, so the host's copy is the one that matters.
    /// 2026-11-08: a proc storm queued 4096 hits behind one hit and the same-frame drain froze the game for 12-17 s (about 25,000
    /// TakeDamage calls at ~0.5 ms each). The line is now limited by hits still waiting (DamageChainQueueLimit) and by time per
    /// physics tick (DamageChainDrainMs). What doesn't fit runs on later ticks, up to a few seconds late at worst.
    /// </summary>
    public static class DamageChainGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        public const int MaxDepth = 3;       // TakeDamage calls allowed on the stack at once (~260 frames each)
        internal const int DefaultQueueLimit = 256;
        internal const float DefaultDrainMs = 4f;
        internal const int MaxBacklogHits = 1024;   // hits one backlog may take in; ends a chain whose replays keep refilling the line
        const int MaxBacklogLines = 200;     // one log line per backlog; a long run can't flood the log
        internal static int QueueLimit = DefaultQueueLimit;
        internal static double DrainBudgetMs = DefaultDrainMs;   // waiting-hit time allowed per physics tick; 0 = no limit
        static int depth, deferredTotal, dropped, replayFailures;
        static int head;                     // queued[head..] are still waiting; earlier entries already ran
        static int carriedTicks, peakWaiting, droppedThisBacklog, acceptedThisBacklog, backlogLines;
        static double spentMs;               // drain time used this physics tick, plus any overrun carried from the last one
        static bool draining;
        static readonly List<object[]> queued = new List<object[]>();
        internal static Action<object, object> Replay;                                           // (HealthComponent, DamageInfo) -> TakeDamageProcess; the harness swaps in a recorder
        internal static Func<object, bool> IsGone = o => o is UnityEngine.Object u && u == null;  // the harness swaps in a stub
        internal static int Depth => depth;
        internal static int Deferred => deferredTotal;
        internal static int QueuedCount => queued.Count - head;
        internal static Func<double> NowMs = () => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;   // the harness swaps in a hand-driven clock

        /// <summary>Takes the limits from Mentalize.HangLimits.cfg. Runs on the assembly-load path, so it must not touch Unity.</summary>
        internal static void Configure(int queueLimit, float drainMs)
        {
            QueueLimit = Math.Max(1, queueLimit);
            DrainBudgetMs = Math.Max(0f, drainMs);
        }

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                var hc = ror2.GetType("RoR2.HealthComponent");
                var damageInfo = ror2.GetType("RoR2.DamageInfo");
                var take = damageInfo == null ? null : hc?.GetMethod("TakeDamage", Any, null, new[] { damageInfo }, null);
                var process = damageInfo == null ? null : hc?.GetMethod("TakeDamageProcess", Any, null, new[] { damageInfo }, null);
                if (take == null || process == null || take.IsStatic || process.IsStatic)
                {
                    Patcher.Log.LogWarning("Damage chain guard: HealthComponent.TakeDamage / TakeDamageProcess(DamageInfo) not found (game updated?), not applied");
                    return;
                }
                Replay = (self, info) => process.Invoke(self, new[] { info });
                h.Patch(take, prefix: M(nameof(Prefix)), finalizer: M(nameof(Finalizer)));
                // Callers run TakeDamage then OnHitEnemy side by side, so an on-hit proc that fires a blast nests through OnHitEnemy,
                // not through TakeDamage; count those frames too (never deferred, only counted).
                var onHit = damageInfo == null ? null : ror2.GetType("RoR2.GlobalEventManager")?.GetMethod("OnHitEnemy", Any, null, new[] { damageInfo, typeof(GameObject) }, null);
                if (onHit != null) h.Patch(onHit, prefix: M(nameof(CountPrefix)), finalizer: M(nameof(Finalizer)));
                // Each physics tick gets a fresh share of time and runs what is still waiting; TakeDamage is never on the stack there.
                var tick = ror2.GetType("RoR2.RoR2Application")?.GetEvent("onFixedUpdate", BindingFlags.Public | BindingFlags.Static);
                if (tick != null) tick.AddEventHandler(null, new Action(TickDrain));
                else
                {
                    DrainBudgetMs = 0;   // no tick would ever renew the time share, so waiting hits must all run at once
                    Patcher.Log.LogWarning("Damage chain: RoR2Application.onFixedUpdate not found (game updated?), so the per-tick time limit is off");
                }
                Patcher.Log.LogInfo($"Damage chain: hits nested more than {MaxDepth} deep (on-hit and on-death effects damaging from inside the hit they react to) " +
                    $"now run one at a time after the outer hit, so a kill chain can't overflow the stack; at most {QueueLimit} wait at once, " +
                    (DrainBudgetMs > 0 ? $"{DrainBudgetMs} ms of them per physics tick" : "with no time limit"));
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("Damage chain guard failed to apply: " + e);
            }
        }

        static HarmonyMethod M(string name) => new HarmonyMethod(typeof(DamageChainGuard).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        // Harmony binds damageInfo by the original's parameter name. Never throws.
        static bool Prefix(object __instance, object damageInfo, out bool __state)
        {
            if (depth >= MaxDepth)
            {
                __state = false;
                // Only hits still waiting count against the line, because it shrinks as it runs. The backlog total ends a chain whose
                // replays keep refilling the line: once it is reached nothing joins until the line has emptied.
                if (queued.Count - head < QueueLimit && acceptedThisBacklog < MaxBacklogHits)
                {
                    acceptedThisBacklog++;
                    queued.Add(new[] { __instance, damageInfo });
                    if (queued.Count - head > peakWaiting) peakWaiting = queued.Count - head;
                    if (deferredTotal++ == 0)
                        Patcher.Log.LogInfo($"Damage chain: a hit nested {MaxDepth + 1} deep was queued to run after the outer hit instead of deeper on the stack (shown once)");
                }
                else
                {
                    droppedThisBacklog++;
                    if (dropped++ == 0)
                        Patcher.Log.LogWarning($"Damage chain: too many hits waiting behind one hit (limits: {QueueLimit} at once, {MaxBacklogHits} per backlog); the rest of this chain is dropped (shown once)");
                }
                return false;
            }
            depth++;
            __state = true;
            return true;
        }

        static void CountPrefix(out bool __state) { depth++; __state = true; }

        static void TickDrain()
        {
            // A fresh share each tick, minus any overrun: one slow hit can pass the limit, but later ticks pay it back.
            spentMs = Math.Max(0, spentMs - DrainBudgetMs);
            if (draining || queued.Count == 0) return;
            depth = 0;
            Drain();
        }

        // A void finalizer: an exception from the hit keeps its own stack trace (Harmony only rethrows what a finalizer returns).
        static void Finalizer(bool __state)
        {
            if (!__state) return;
            depth--;
            if (depth <= 0)
            {
                depth = 0;
                if (!draining && queued.Count > 0) Drain();
            }
        }

        /// <summary>Runs the waiting hits one at a time until none are left or this tick's time is used up; hits queued while draining join the same loop.</summary>
        internal static void Drain()
        {
            bool limited = DrainBudgetMs > 0;
            if (limited && spentMs >= DrainBudgetMs) return;   // this tick's share is used up; the next physics tick carries on
            double started = NowMs();
            draining = true;
            try
            {
                while (head < queued.Count)
                {
                    if (limited && spentMs + NowMs() - started >= DrainBudgetMs) break;
                    var q = queued[head++];
                    // The outermost hit's outer hooks are still on the stack under us, so a replay counts as link 1, not 0: its own
                    // nested hits get two more links before they queue again.
                    depth = 1;
                    try
                    {
                        if (IsGone(q[0])) continue;
                        Replay?.Invoke(q[0], q[1]);
                    }
                    catch (Exception e)
                    {
                        if (replayFailures++ < 3)
                            Patcher.Log.LogWarning("Damage chain: a queued hit threw (shown 3x): " +
                                (e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
                    }
                    finally { depth = 0; }
                }
            }
            finally
            {
                spentMs += NowMs() - started;
                queued.RemoveRange(0, head);
                head = 0;
                draining = false;
            }
            NoteBacklog();
        }

        // One line per backlog that outlived its tick or lost hits, so the next log shows how big the storms got.
        static void NoteBacklog()
        {
            if (queued.Count > 0) { carriedTicks++; return; }
            if ((carriedTicks > 0 || droppedThisBacklog > 0) && backlogLines++ < MaxBacklogLines)
                Patcher.Log.LogInfo($"Damage chain: a backlog of up to {peakWaiting} waiting hits was spread over {carriedTicks + 1} physics ticks ({droppedThisBacklog} dropped)");
            carriedTicks = peakWaiting = droppedThisBacklog = acceptedThisBacklog = 0;
        }

        internal static void ResetForTest()
        {
            depth = deferredTotal = dropped = replayFailures = head = carriedTicks = peakWaiting = droppedThisBacklog = acceptedThisBacklog = backlogLines = 0;
            spentMs = 0;
            draining = false;
            queued.Clear();
            QueueLimit = DefaultQueueLimit;
            DrainBudgetMs = DefaultDrainMs;
        }
    }
}
