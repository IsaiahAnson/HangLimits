// Hang Limits: a Gasoline blast set off inside another one waits in line instead of nesting.
// Copied from CompatShield.cs (GasolineChainFix) for the split (CompatShield issue #18). Keep the two copies in step until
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
    /// Gasoline (GlobalEventManager.ProcIgniteOnKill) blasts everything near a kill; a kill by that blast runs
    /// OnCharacterDeath and Gasoline again, nested inside the first. Vanilla spends a handful of frames per link, but
    /// this pack runs ~70 hooks on every TakeDamage and OnCharacterDeath, so each link costs ~250 frames and a dense
    /// Multitudes pack overflows the stack within a few links (StackOverflowException, and "Failed at InvokeHandler,
    /// probably malformed packet!" when it hits inside a network message). Keep the chain, stop the nesting: a Gasoline
    /// proc that starts while another is still running is queued, and when the outermost proc returns the queue is run
    /// one proc at a time (procs those add join the same loop). Same frame as vanilla, so every victim is still there
    /// (Unity destroys objects at the end of the frame), but the stack never holds more than about two links.
    /// </summary>
    public static class GasolineChainFix
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        public const int MaxDepth = 1;      // Gasoline procs allowed on the stack at once
        const int MaxQueued = 2048;
        static int depth, deferredTotal, skippedGone;
        static bool draining;
        static MethodInfo target;
        static readonly List<object[]> queued = new List<object[]>();
        static readonly Dictionary<string, int> failures = new Dictionary<string, int>();

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                var proc = ror2?.GetType("RoR2.GlobalEventManager")?.GetMethods(Any)
                    .FirstOrDefault(m => m.Name == "ProcIgniteOnKill" && m.IsStatic && m.GetParameters().Length == 4);
                var tick = ror2?.GetType("RoR2.RoR2Application")?.GetEvent("onFixedUpdate", Any);
                if (proc == null || tick == null)
                {
                    Patcher.Log.LogWarning("Gasoline chain fix: expected game members not found, not applied");
                    return;
                }
                target = proc;
                h.Patch(proc, prefix: Method(nameof(Prefix)), finalizer: Method(nameof(Finalizer)));
                tick.AddEventHandler(null, new Action(RunDeferred));
                Patcher.Log.LogInfo("Gasoline: chain reactions now run one blast at a time instead of nesting");
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("Gasoline chain fix failed to apply: " + e);
            }
        }

        static HarmonyMethod Method(string name) => new HarmonyMethod(typeof(GasolineChainFix).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        static bool Prefix(object[] __args, out bool __state)
        {
            if (depth >= MaxDepth)
            {
                __state = false;
                if (queued.Count < MaxQueued) queued.Add((object[])__args.Clone());
                if (deferredTotal++ == 0)
                    Patcher.Log.LogInfo("Gasoline: a chain reaction was run one blast at a time (shown once)");
                return false;
            }
            depth++;
            __state = true;
            return true;
        }

        // Harmony runs this on both the normal and the exception path; it must never throw (a throw would run it again).
        // It returns nothing, so Harmony passes any exception on with "rethrow" and its stack trace survives. While a stack
        // overflow unwinds, queued blasts wait for the next physics tick (RunDeferred) instead of running on a full stack.
        static void Finalizer(Exception __exception, bool __state)
        {
            try
            {
                if (__state) depth--;
                if (__state && depth == 0 && !draining && queued.Count > 0 && !(__exception is StackOverflowException)) Drain();
            }
            catch
            {
            }
        }

        static void Drain()
        {
            draining = true;
            try
            {
                for (int i = 0; i < queued.Count && i < MaxQueued; i++)   // procs queued while looping join this loop
                    RunOne(queued[i]);
            }
            finally
            {
                queued.Clear();
                draining = false;
            }
        }

        static void RunOne(object[] args)
        {
            if (args.Length > 2 && IsGone(args[2]))
            {
                skippedGone++;
                return;
            }
            try
            {
                target.Invoke(null, args);   // through the patch: depth 0 -> 1, deeper links queue into the running loop
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                var key = inner.GetType().FullName + " @ " + (inner.TargetSite?.DeclaringType?.FullName ?? "?") + "." + inner.TargetSite?.Name;
                failures.TryGetValue(key, out var n);
                failures[key] = n + 1;
                if (n < 3)
                    Patcher.Log.LogWarning($"Gasoline: a chained blast threw (#{n + 1} of this error; first 3 shown): {inner}");
            }
        }

        // A destroyed Unity object compares equal to null; kept out of line so the test harness (no Unity) can run RunOne.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool IsGone(object body) => body is UnityEngine.Object o && !o;

        /// <summary>Fallback on RoR2Application.onFixedUpdate: runs anything left queued (normally the queue is already empty).</summary>
        public static void RunDeferred()
        {
            if (depth == 0 && !draining && queued.Count > 0) Drain();
        }
    }
}
