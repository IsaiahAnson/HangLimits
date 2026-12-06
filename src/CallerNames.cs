// Hang Limits: names the mod behind a spawn, for the HardEnemyCap log line.
// Copied from CompatShield.cs (LagTracer caller helpers) for the split (CompatShield issue #18). Keep the two copies in step until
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
    /// Names the mod behind a change by walking the stack: the first frame outside the game, its runtime and the
    /// patchers, skipping hooks that only pass through to the game's own method. Copied from CompatShield's LagTracer.
    /// </summary>
    internal static class CallerNames
    {
        static readonly string[] gamePrefixes = { "RoR2", "UnityEngine", "Unity.", "com.unity", "mscorlib", "System", "netstandard", "MonoMod", "0Harmony",
            "BepInEx", "HGUnityUtils", "KinematicCharacterController", "Rewired", "Wwise", "Facepunch", "AK.", "Zio", "Mono." };

        internal static bool IsGameAssembly(string asm) => gamePrefixes.Any(p => asm.StartsWith(p, StringComparison.Ordinal));

        /// <summary>
        /// The first frame outside the game and its runtime ("Mod:Type.Method") that is not a hook on a CharacterBody method, else
        /// "game:Type.Method" for the first RoR2 frame that is not the dirtied method itself, else "game". A mod's hook on the dirtied
        /// method, or on any CharacterBody method, sits between the method and its real caller: in the chain, not the cause.
        /// </summary>
        internal static string DirtySource(IEnumerable<MethodBase> frames, string target = null)
        {
            MethodBase firstGame = null;
            string passedThrough = null;
            var walked = new List<string>();
            foreach (var m in frames)
            {
                if (m?.DeclaringType == null) continue;
                if (IsWrapperFrame(m)) { walked.Add(WrappedMethod(m.Name)); continue; }
                string asm = m.DeclaringType.Assembly.GetName().Name;
                if (asm == "CompatShield" || asm == "HangLimits") continue;
                if (IsGameAssembly(asm))
                {
                    if (asm == "RoR2") walked.Add(m.DeclaringType.FullName + "::" + m.Name);
                    if (firstGame == null && asm == "RoR2" && !(target != null && m.Name == target && m.DeclaringType.Name == "CharacterBody")) firstGame = m;
                    continue;
                }
                if (IsChainHook(m, target)) continue;
                string through = PassThroughOf(m, walked);
                if (through != null)
                {
                    if (passedThrough == null) passedThrough = "game:" + through;
                    continue;
                }
                return ModName(m);
            }
            if (passedThrough != null) return passedThrough;
            return firstGame != null ? "game:" + firstGame.DeclaringType.Name + "." + firstGame.Name : "game";
        }

        // The "Type::Method" in a wrapper's name: "DMD<RoR2.BuffWard::BuffTeam>", "Trampoline<RoR2.BuffWard::BuffTeam>?123".
        internal static string WrappedMethod(string name)
        {
            int open = name.IndexOf('<'), close = name.LastIndexOf('>');
            return open >= 0 && close > open ? name.Substring(open + 1, close - open - 1) : name;
        }

        /// <summary>
        /// An On-hook that only called orig on the way to the change: its orig_ parameter names a method the walk already went through, so
        /// the change came from the game's own body of that method and the hook merely wraps it. Returns "Type.Method", or null when the hook's
        /// own code made the change. vanillaVoid's Crystal Lotus hook on BuffWard.BuffTeam got blamed for every ward in the game before this.
        /// </summary>
        internal static string PassThroughOf(MethodBase m, List<string> walked)
        {
            if (walked.Count == 0) return null;
            var ps = m.GetParameters();
            if (ps.Length == 0) return null;
            string orig = ps[0].ParameterType.FullName ?? "";
            int cut = orig.IndexOf("+orig_", StringComparison.Ordinal);
            if (cut < 3 || !orig.StartsWith("On.", StringComparison.Ordinal)) return null;
            string type = orig.Substring(3, cut - 3), method = orig.Substring(cut + 6), prefix = type + "::";
            foreach (var w in walked)
            {
                if (!w.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string name = w.Substring(prefix.Length);
                // MMHOOK adds the parameter types to an overload's delegate: orig_AddTimedBuff_BuffDef_float.
                if (method == name || method.StartsWith(name + "_", StringComparison.Ordinal))
                    return type.Substring(type.LastIndexOf('.') + 1) + "." + name;
            }
            return null;
        }

        /// <summary>MonoMod's generated wrappers: "DMD<T::M>", "Trampoline<T::M>?123", "Hook<T::M>?123" (they show a real declaring type in Mono's traces).</summary>
        internal static bool IsWrapperFrame(MethodBase m) =>
            m.Name.StartsWith("DMD<", StringComparison.Ordinal) || m.Name.StartsWith("Trampoline<", StringComparison.Ordinal) || m.Name.StartsWith("Hook<", StringComparison.Ordinal)
            || m.Name.IndexOf("::", StringComparison.Ordinal) >= 0;

        // A MonoMod On-hook has an orig_ delegate as its first parameter: "On.RoR2.CharacterBody+orig_SetBuffCount". Any hook on a
        // CharacterBody method is chain noise here; so is a method whose own name carries the target's ("CharacterBody_SetBuffCount").
        internal static bool IsChainHook(MethodBase m, string target)
        {
            if (target != null && m.Name.IndexOf(target, StringComparison.Ordinal) >= 0) return true;
            var ps = m.GetParameters();
            if (ps.Length == 0) return false;
            string orig = ps[0].ParameterType.FullName ?? "";
            return orig.StartsWith("On.RoR2.CharacterBody+orig_", StringComparison.Ordinal) || orig.StartsWith("On.RoR2.CharacterBody+hook_", StringComparison.Ordinal);
        }

        static string ModName(MethodBase m)
        {
            var type = m.DeclaringType;
            string typeName = type.Name;
            if (typeName.StartsWith("<") && type.DeclaringType != null) typeName = type.DeclaringType.Name;
            string method = m.Name;
            int close = method.IndexOf('>');
            if (method.StartsWith("<") && close > 1) method = method.Substring(1, close - 1);
            return $"{type.Assembly.GetName().Name}:{typeName}.{method}";
        }
    }
}
