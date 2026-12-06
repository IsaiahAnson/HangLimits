// Hang Limits: the most live EliteReworks Overloading stakes per owner, and a gap between them.
// Copied from CompatShield.cs (OverloadingStakeLimit) for the split (CompatShield issue #18). Keep the two copies in step until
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
    public static class OverloadingStakeLimit
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        const string PrefabName = "MoffeinEliteReworks_OverloadingStakeProjectile";
        const string VanillaPrefabName = "LightningStake";
        static readonly Dictionary<int, int> Live = new Dictionary<int, int>();
        static readonly Dictionary<int, float> Last = new Dictionary<int, float>();
        static Harmony harmony;
        static Assembly game;
        static int cap;
        static float cooldown;
        static FieldInfo prefabField, ownerField, controllerOwnerField, affixBlueField;
        static Type infoType, managerType, controllerType, bodyType, buffDefType; static MethodInfo fireMethod, destroyMethod, hasBuffMethod;
        static MethodInfo nameGetter;
        static bool logged, loggedCooldown, tried, patched; static float lastPrune; internal static int lookupCount;

        public static void Apply(Harmony h, Assembly ror2, int liveCap, float attackerCooldown)
        {
                if (tried) return; tried = true;
            try
            {
                harmony = h; game = ror2; cap = Math.Max(0, liveCap); cooldown = Math.Max(0f, attackerCooldown);
                var info = ror2.GetType("RoR2.Projectile.FireProjectileInfo");
                var manager = ror2.GetType("RoR2.Projectile.ProjectileManager");
                var controller = ror2.GetType("RoR2.Projectile.ProjectileController");
                infoType=info; managerType=manager; controllerType=controller; bodyType=ror2.GetType("RoR2.CharacterBody"); buffDefType=ror2.GetType("RoR2.BuffDef"); var buffs=ror2.GetType("RoR2.RoR2Content+Buffs"); affixBlueField=buffs?.GetField("AffixBlue",Any); hasBuffMethod=bodyType?.GetMethod("HasBuff",Any,null,new[]{buffDefType},null);
                if (info == null || manager == null || controller == null) throw new MissingMemberException("projectile types not found");
                prefabField = info.GetField("projectilePrefab", Any); ownerField = info.GetField("owner", Any);
                nameGetter = typeof(UnityEngine.Object).GetProperty("name", Any)?.GetGetMethod();
                var fire = manager.GetMethods(Any).FirstOrDefault(m => m.Name == "FireProjectileServer" && m.ReturnType == typeof(void) && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == info);
                var destroy = controller.GetMethod("OnDestroy", Any);
                fireMethod=fire; destroyMethod=destroy;
                controllerOwnerField = controller.GetField("owner", Any);
                lookupCount++;
                if (prefabField == null || ownerField == null || controllerOwnerField == null || nameGetter == null || fire == null || destroy == null)
                    throw new MissingMemberException("stake projectile members differ from the expected shape");
                var run = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (run == null) throw new MissingMemberException("Run.onRunStartGlobal");
                run.AddEventHandler(null, Delegate.CreateDelegate(run.EventHandlerType, typeof(OverloadingStakeLimit).GetMethod(nameof(ResetRun), Any)));
                run.AddEventHandler(null, Delegate.CreateDelegate(run.EventHandlerType, typeof(OverloadingStakeLimit).GetMethod(nameof(StartRun), Any)));
            }
            catch (Exception e) { Patcher.Log.LogWarning("Overloading stake limit not applied: " + e.Message); }
        }

        static void StartRun(object run)
        {
            if (patched) return;
            try
            {
                var fire=fireMethod; var destroy=destroyMethod;
                if(fire==null||destroy==null)throw new MissingMemberException("projectile emission/destruction methods");
                PatchTargets(harmony, fire, destroy);
                Patcher.Log.LogInfo($"EliteReworks Overloading stakes: per-owner live cap {cap} and cooldown {cooldown:0.###} s (0 cap disables the cap)");
            }catch(Exception e){Patcher.Log.LogWarning("Overloading stake limit: run-start patch not applied: "+e.Message);}
        }

        static void PatchTargets(Harmony h, MethodInfo fire, MethodInfo destroy)
        {
            if (patched) return;
            try
            {
                h.Patch(fire, prefix: new HarmonyMethod(typeof(OverloadingStakeLimit).GetMethod(nameof(FirePrefix), Any)));
                h.Patch(destroy, prefix: new HarmonyMethod(typeof(OverloadingStakeLimit).GetMethod(nameof(ProjectileDestroying), Any)));
                patched = true;
            }
            catch
            {
                try { h.Unpatch(fire, HarmonyPatchType.All, h.Id); } catch { }
                try { h.Unpatch(destroy, HarmonyPatchType.All, h.Id); } catch { }
                throw;
            }
        }

        // Harmony boxes the FireProjectileInfo value type as object. The hook is on the server-only emission method.
        static bool FirePrefix(object __0)
        {
            try
            {
                if ((cap == 0 && cooldown <= 0f) || __0 == null || !IsStake(prefabField.GetValue(__0))) return true;
                var owner = ownerField.GetValue(__0) as UnityEngine.Object;
                if (!owner) return true;
                if (!HasOverloading(owner)) return true;
                int id = owner.GetInstanceID(); float now = UnityEngine.Time.time;
                int current; Live.TryGetValue(id, out current);
                float last;
                if (now-lastPrune>30f){foreach(var stale in Last.Where(x=>now-x.Value>30f).Select(x=>x.Key).ToArray())Last.Remove(stale);lastPrune=now;}
                if (cooldown > 0f && Last.TryGetValue(id, out last) && now - last < cooldown) { if(!loggedCooldown){loggedCooldown=true;Patcher.Log.LogWarning("Overloading stake limit: cooldown blocked a stake (cooldown active)");} return false; }
                if (cap > 0 && current >= cap)
                {
                    if (!logged) { logged = true; Patcher.Log.LogWarning($"Overloading stake limit: blocked a stake (owner live count {current}, cap {cap})"); }
                    return false;
                }
                if (cooldown > 0f) Last[id] = now;
                // Reserve at emission time so a burst in one frame cannot outrun Unity Start callbacks.
                Live[id] = current + 1;
            }
            catch (Exception e) { Patcher.WarnOnce("overloading-stake-check", "Overloading stake limit check failed open: " + e.Message); }
            return true;
        }

        static void ProjectileDestroying(object __instance)
        {
            try
            {
                var go = ((Component)__instance).gameObject;
                if (!IsStake(go)) return;
                var owner = (UnityEngine.Object)controllerOwnerField.GetValue(__instance);
                if (ReferenceEquals(owner,null)) return;
                int id = owner.GetInstanceID(), count;
                if (Live.TryGetValue(id, out count)) { if (count <= 1) Live.Remove(id); else Live[id] = count - 1; }
            }
            catch { }
        }

        static bool IsStake(object prefabOrObject)
        {
            if (prefabOrObject == null) return false;
            var unityObject = prefabOrObject as UnityEngine.Object;
            if (!unityObject) return false;
            var name = (string)nameGetter.Invoke(unityObject, null);
            return name == PrefabName || name == PrefabName + "(Clone)" || name == VanillaPrefabName || name == VanillaPrefabName + "(Clone)";
        }

        static bool HasOverloading(UnityEngine.Object owner)
        {
            var body = (owner as GameObject)?.GetComponent(bodyType) as Component;
            var buff = affixBlueField?.GetValue(null);
            var hasBuff = hasBuffMethod;
            return body != null && buff != null && hasBuff != null && (bool)hasBuff.Invoke(body, new[] { buff });
        }

        static void ResetRun(object run) { Live.Clear(); Last.Clear(); logged = loggedCooldown = false; lastPrune=0f; }
        internal static void ResetForTest() { ResetRun(null); patched = false; }
    }
}
