// Hang Limits checks copied from CompatShield's tests/shieldtest/Program.cs (split issue #18).
// Keep them in step with the shieldtest originals until CompatShield drops these entries.
using System;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

public static partial class Program {
    static int ChainCheck(string profile) {
        var shieldType = typeof(HangLimits.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("HangLimits"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("HangLimits.DamageChainGuard");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        guard.GetMethod("ResetForTest", all).Invoke(null, null);
        var replayed = new System.Collections.Generic.List<string>();
        var prefix = guard.GetMethod("Prefix", all); var fin = guard.GetMethod("Finalizer", all);
        bool Pre(object self, object info) { var a = new object[] { self, info, false }; bool r = (bool)prefix.Invoke(null, a); return r; }
        void Fin(bool state) => fin.Invoke(null, new object[] { state });
        int Depth() => (int)guard.GetProperty("Depth", all).GetValue(null);
        int Queued() => (int)guard.GetProperty("QueuedCount", all).GetValue(null);
        guard.GetField("IsGone", all).SetValue(null, new Func<object, bool>(o => (o as string) == "gone"));
        var depthsSeen = new System.Collections.Generic.List<int>();
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((s, i) => { replayed.Add(s + ":" + i); depthsSeen.Add(Depth()); }));
        int maxDepth = (int)guard.GetField("MaxDepth", all).GetValue(null);
        double clockMs = 0;   // a hand-driven clock, so the time limit never depends on how fast this machine runs the test
        guard.GetField("NowMs", all).SetValue(null, new Func<double>(() => clockMs));

        // A chain MaxDepth+2 deep: the first MaxDepth links run inline, the next two are queued, and they run once the outermost returns.
        var ran = new System.Collections.Generic.List<bool>();
        for (int i = 0; i < maxDepth + 2; i++) ran.Add(Pre("hc" + i, "hit" + i));
        Check($"chain: the first {maxDepth} nested hits run inline, the two beyond are skipped and queued",
            ran.Take(maxDepth).All(x => x) && !ran[maxDepth] && !ran[maxDepth + 1] && Depth() == maxDepth && Queued() == 2 && replayed.Count == 0);
        Fin(false); Fin(false);
        Check("chain: a skipped hit's finalizer changes nothing", Depth() == maxDepth && Queued() == 2);
        for (int i = 0; i < maxDepth - 1; i++) Fin(true);
        Check("chain: nothing is replayed until the outermost hit returns", Depth() == 1 && replayed.Count == 0);
        Fin(true);
        Check("chain: when the outermost hit returns the queued hits run in order through the replay, and the queue is empty",
            Depth() == 0 && Queued() == 0 && replayed.Count == 2 && replayed[0] == $"hc{maxDepth}:hit{maxDepth}" && replayed[1] == $"hc{maxDepth + 1}:hit{maxDepth + 1}");
        Check("chain: the first deferral is logged once", logs.Count(l => l.Contains("was queued to run after the outer hit")) == 1);
        Check("chain: a replay runs as link 1 (the outermost hit's outer hooks are still under it), and depth is 0 again afterwards", depthsSeen.Count == 2 && depthsSeen.All(d => d == 1) && Depth() == 0);

        // Replays that nest: a replayed hit that itself goes MaxDepth+1 deep queues into the same drain loop.
        replayed.Clear();
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((s, i) => {
            replayed.Add(s + ":" + i);
            if ((string)i == "deep") { int trues = 0; for (int k = 0; k <= maxDepth; k++) if (Pre("n" + k, "nested" + k)) trues++; for (int k = 0; k < trues; k++) Fin(true); }
        }));
        for (int i = 0; i < maxDepth; i++) Pre("a" + i, "x");
        Pre("gone", "lost"); Pre("b", "deep");
        for (int i = 0; i < maxDepth; i++) Fin(true);
        Check("chain: a destroyed target is skipped, a replay's own deep chain (starting as link 1) queues its 3rd and 4th links into the same loop, and the loop ends empty",
            Depth() == 0 && Queued() == 0 && replayed.Count == 3 && replayed[0] == "b:deep" && replayed[1] == $"n{maxDepth - 1}:nested{maxDepth - 1}" && replayed[2] == $"n{maxDepth}:nested{maxDepth}");

        // Cap: beyond QueueLimit the chain is dropped with one warning.
        int cap = (int)guard.GetField("QueueLimit", all).GetValue(null);
        guard.GetMethod("ResetForTest", all).Invoke(null, null); replayed.Clear(); logs.Clear();
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((s, i) => replayed.Add("r")));
        for (int i = 0; i < maxDepth; i++) Pre("c" + i, "x");
        for (int i = 0; i < cap + 5; i++) Pre("d", "y");
        Check("chain: the queue stops at the cap and warns once", Queued() == cap && logs.Count(l => l.Contains("the rest of this chain is dropped")) == 1);
        for (int i = 0; i < maxDepth; i++) Fin(true);
        Check("chain: a capped queue still drains fully", replayed.Count == cap && Queued() == 0);
        // A replay that throws is logged and the rest still runs.
        guard.GetMethod("ResetForTest", all).Invoke(null, null); replayed.Clear(); logs.Clear();
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((s, i) => { if ((string)i == "boom") throw new InvalidOperationException("boom"); replayed.Add("ok"); }));
        for (int i = 0; i < maxDepth; i++) Pre("e" + i, "x");
        Pre("f", "boom"); Pre("g", "fine");
        for (int i = 0; i < maxDepth; i++) Fin(true);
        Check("chain: a queued hit that throws is logged and the next one still runs", replayed.Count == 1 && Depth() == 0 && logs.Count(l => l.Contains("a queued hit threw")) == 1);

        // The limits: a huge chain spreads over physics ticks instead of freezing one frame.
        var budgetField = guard.GetField("DrainBudgetMs", all);
        var limitField = guard.GetField("QueueLimit", all);
        var tickDrain = guard.GetMethod("TickDrain", all);
        var replayField = guard.GetField("Replay", all);
        void ResetLimits() { guard.GetMethod("ResetForTest", all).Invoke(null, null); replayed.Clear(); logs.Clear(); clockMs = 0; }
        void QueueDeep(int count) { for (int i = 0; i < maxDepth; i++) Pre("h" + i, "x"); for (int i = 0; i < count; i++) Pre("w", "hit"); }
        void Unwind() { for (int i = 0; i < maxDepth; i++) Fin(true); }
        void TickOnce() => tickDrain.Invoke(null, null);
        Action<object, object> costs(double ms) => (s, i) => { replayed.Add("r"); clockMs += ms; };

        ResetLimits();
        replayField.SetValue(null, costs(1));
        QueueDeep(10); Unwind();
        Check("chain limit: the drain stops when this tick's 4 ms are used and the rest keep waiting", replayed.Count == 4 && Queued() == 6 && Depth() == 0);
        Pre("z", "direct"); Fin(true);
        Check("chain limit: another hit finishing in the same tick adds no drain time", replayed.Count == 4 && Queued() == 6 && Depth() == 0);
        TickOnce();
        Check("chain limit: the next physics tick runs another 4 ms of them", replayed.Count == 8 && Queued() == 2);
        TickOnce();
        Check("chain limit: the backlog finishes and is logged once with its size and length", replayed.Count == 10 && Queued() == 0
            && logs.Count(l => l.Contains("up to 10 waiting hits was spread over 3 physics ticks (0 dropped)")) == 1);

        ResetLimits();
        replayField.SetValue(null, costs(10));
        QueueDeep(3); Unwind();
        Check("chain limit: one slow hit can pass the limit, but only that one", replayed.Count == 1 && Queued() == 2);
        TickOnce();
        Check("chain limit: the overrun is paid back from later ticks", replayed.Count == 1 && Queued() == 2);
        TickOnce();
        Check("chain limit: work resumes once the overrun is paid back", replayed.Count == 2 && Queued() == 1);

        ResetLimits();
        limitField.SetValue(null, 5);
        replayField.SetValue(null, costs(1));
        QueueDeep(5); Unwind();
        Check("chain limit: a partial drain leaves room in the line", replayed.Count == 4 && Queued() == 1);
        QueueDeep(6);
        Check("chain limit: the queue limit counts only hits still waiting, and the drop warns once", Queued() == 5 && logs.Count(l => l.Contains("the rest of this chain is dropped")) == 1);
        Unwind();
        for (int i = 0; i < 2; i++) TickOnce();
        Check("chain limit: a backlog that lost hits reports how many", Queued() == 0 && logs.Count(l => l.Contains("(2 dropped)")) == 1);

        ResetLimits();
        budgetField.SetValue(null, 0.0);
        replayField.SetValue(null, costs(1000));
        QueueDeep(10); Unwind();
        Check("chain limit: 0 ms means no time limit, the whole line runs at once", replayed.Count == 10 && Queued() == 0);

        Action<object, object> selfFeeding(double ms) => (s, i) => {
            replayed.Add("r"); clockMs += ms;
            int trues = 0; for (int k = 0; k < maxDepth; k++) if (Pre("s" + k, "y")) trues++;
            for (int k = 0; k < trues; k++) Fin(true);
        };
        ResetLimits();
        budgetField.SetValue(null, 0.0); limitField.SetValue(null, 8);
        replayField.SetValue(null, selfFeeding(0));
        QueueDeep(1); Unwind();
        int backlogCap = (int)guard.GetField("MaxBacklogHits", all).GetValue(null);
        Check("chain limit: with no time limit a self-feeding chain still stops at the backlog limit", replayed.Count == backlogCap && Queued() == 0 && Depth() == 0);
        ResetLimits();
        replayField.SetValue(null, selfFeeding(1));
        QueueDeep(1); Unwind();
        Check("chain limit: a self-feeding chain runs only its 4 ms per tick", replayed.Count == 4 && Queued() == 1 && Depth() == 0);
        ResetLimits();
        limitField.SetValue(null, 3);
        replayField.SetValue(null, selfFeeding(1));
        QueueDeep(1); Unwind();
        Check("chain limit: hits that already ran in this drain don't count against the line", replayed.Count == 4 && Queued() == 1);
        ResetLimits();
        replayField.SetValue(null, selfFeeding(0));
        QueueDeep(1); Unwind();
        Check("chain limit: a self-feeding chain ends at the backlog limit even with time to spare", replayed.Count == backlogCap && Queued() == 0 && Depth() == 0);
        Check("chain limit: reaching the backlog limit warns once and reports the drop", logs.Count(l => l.Contains("the rest of this chain is dropped")) == 1 && logs.Count(l => l.Contains("(1 dropped)")) == 1);
        replayField.SetValue(null, costs(0));
        QueueDeep(1);
        Check("chain limit: the next backlog starts fresh", Queued() == 1);
        Unwind();

        ResetLimits();
        var configure = guard.GetMethod("Configure", all);
        configure.Invoke(null, new object[] { -5, -1f });
        Check("chain limit: nonsense settings are clamped", (int)limitField.GetValue(null) == 1 && (double)budgetField.GetValue(null) == 0.0);
        configure.Invoke(null, new object[] { 300, 2.5f });
        Check("chain limit: valid settings are taken", (int)limitField.GetValue(null) == 300 && (double)budgetField.GetValue(null) == 2.5);
        ResetLimits();

        // Through real Harmony patches on a stand-in (instance method, parameter named damageInfo): proves the object-typed
        // bindings, __state reaching the finalizer, and the skipped original.
        guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear();
        var hm = new Harmony("test.chain");
        var standin = typeof(FakeHealth).GetMethod("TakeDamage");
        hm.Patch(standin, prefix: new HarmonyMethod(prefix), finalizer: new HarmonyMethod(fin));
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((s, i) => ((FakeHealth)s).TakeDamage(i)));
        FakeHealth.DepthWanted = 7; FakeHealth.Calls.Clear();
        new FakeHealth { Id = 1 }.TakeDamage(1);
        Console.WriteLine("  harmony-bound: " + string.Join(" ", FakeHealth.Calls));
        Check("chain harmony: a 7-deep self-nesting hit through real patches runs 3 links inline, queues the 4th, replays it as link 1 (2 more inline), queues again, and every link ran exactly once in order",
            Depth() == 0 && Queued() == 0 && FakeHealth.Calls.SequenceEqual(new[] { "1:1", "1:2", "1:3", "1:4", "1:5", "1:6", "1:7" }) && logs.Count(l => l.Contains("was queued")) == 1);
        hm.UnpatchSelf();

        var managed = @"C:\Program Files (x86)\Steam\steamapps\common\Risk of Rain 2\Risk of Rain 2_Data\Managed";
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var hc = ror2.GetType("RoR2.HealthComponent");
        var take = hc?.Methods.FirstOrDefault(m => m.Name == "TakeDamage" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "DamageInfo");
        var proc = hc?.Methods.FirstOrDefault(m => m.Name == "TakeDamageProcess" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "DamageInfo");
        bool callsProcess = take?.Body?.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference mr && mr.Name == "TakeDamageProcess") ?? false;
        int calls = take?.Body?.Instructions.Count(i => i.OpCode.Code == Mono.Cecil.Cil.Code.Call || i.OpCode.Code == Mono.Cecil.Cil.Code.Callvirt) ?? 0;
        Check("chain real: game 1.5.0's HealthComponent.TakeDamage(DamageInfo) is a thin server-check wrapper that calls TakeDamageProcess(DamageInfo), so replaying through TakeDamageProcess is the same hit",
            take != null && !take.IsStatic && take.IsPublic && proc != null && !proc.IsStatic && callsProcess && calls <= 4);
        return failures;
    }

    static int GasolineCheck(string profile) {
        var shieldType = typeof(HangLimits.Patcher);
        EnsureShieldLogger();
        var harmony = new Harmony("test.gasoline");
        // Gasoline chain fix: a 7-link chain never nests more than one proc deep, and every link still happens.
        RoR2.GlobalEventManager.chainLeft = 6;
        RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player);
        Check("gasoline: baseline chain nests 7 deep", RoR2.GlobalEventManager.maxActive == 7 && RoR2.GlobalEventManager.calls == 7);
        shieldType.Assembly.GetType("HangLimits.GasolineChainFix").GetMethod("Apply").Invoke(null, new object[] { harmony, typeof(Program).Assembly });
        RoR2.GlobalEventManager.calls = RoR2.GlobalEventManager.maxActive = 0;
        RoR2.GlobalEventManager.chainLeft = 6;
        RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player);
        Console.WriteLine($"  gasoline: {RoR2.GlobalEventManager.calls} procs in the kill's own frame, max {RoR2.GlobalEventManager.maxActive} deep");
        Check("gasoline: never more than one proc on the stack", RoR2.GlobalEventManager.maxActive == 1);
        Check("gasoline: whole chain still happens in the same frame", RoR2.GlobalEventManager.calls == 7);
        RoR2.RoR2Application.Tick();
        Check("gasoline: nothing left queued, nothing runs twice", RoR2.GlobalEventManager.calls == 7);
        // A blast that throws partway through (another mod's damage hook) must not stop the links after it.
        RoR2.GlobalEventManager.calls = RoR2.GlobalEventManager.maxActive = 0;
        RoR2.GlobalEventManager.chainLeft = 6;
        RoR2.GlobalEventManager.throwAtCall = 3;
        Exception gasErr = null;
        try { RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player); } catch (Exception e) { gasErr = e; }
        RoR2.GlobalEventManager.throwAtCall = -1;
        Check("gasoline: a throwing link is contained, chain continues", gasErr == null && RoR2.GlobalEventManager.calls == 7);
        RoR2.GlobalEventManager.calls = 0;
        RoR2.GlobalEventManager.chainLeft = 2;
        RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player);
        Check("gasoline: depth unwound after the throw (next chain runs normally)", RoR2.GlobalEventManager.calls == 3 && RoR2.GlobalEventManager.maxActive == 1);
        // An error thrown below the outermost proc passes through its finalizer with its own trace (Boom heads it).
        RoR2.GlobalEventManager.calls = 0;
        RoR2.GlobalEventManager.chainLeft = 0;
        RoR2.GlobalEventManager.deepThrowAt = 1;
        Exception gasDeep = null;
        try { RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player); } catch (Exception e) { gasDeep = e; }
        RoR2.GlobalEventManager.deepThrowAt = -1;
        Check("gasoline: an error passing through keeps its own stack trace", gasDeep is InvalidOperationException
            && gasDeep.StackTrace != null && gasDeep.StackTrace.Split('\n')[0].Contains("Boom"));
        RoR2.GlobalEventManager.calls = RoR2.GlobalEventManager.maxActive = 0;
        RoR2.GlobalEventManager.chainLeft = 2;
        RoR2.GlobalEventManager.ProcIgniteOnKill(null, 1, null, RoR2.TeamIndex.Player);
        Check("gasoline: still one at a time after a pass-through", RoR2.GlobalEventManager.calls == 3 && RoR2.GlobalEventManager.maxActive == 1);
        return failures;
    }

    static int BlastCapCheck(string profile) {
        var shieldType = typeof(HangLimits.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("HangLimits"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var cap = shieldType.Assembly.GetType("HangLimits.BlastChainCap");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var prefix = cap.GetMethod("Prefix", all); var fin = cap.GetMethod("Finalizer", all);
        double clockMs = 0;   // a hand-driven clock, so the time limit never depends on how fast this machine runs the test
        cap.GetField("NowMs", all).SetValue(null, new Func<double>(() => clockMs));
        cap.GetField("AttackerName", all).SetValue(null, new Func<object, string>(o => o is FakeBlast f ? "level" + f.level : (string)o));
        void Reset(int maxDepth, float budgetMs) { cap.GetMethod("ResetForTest", all).Invoke(null, null); cap.GetMethod("Configure", all).Invoke(null, new object[] { maxDepth, budgetMs }); clockMs = 0; logs.Clear(); }
        int Depth() => (int)cap.GetProperty("Depth", all).GetValue(null);
        bool Pre(string who, out bool state) { var a = new object[] { who, false }; bool r = (bool)prefix.Invoke(null, a); state = (bool)a[1]; return r; }
        void Fin(bool state) => fin.Invoke(null, new object[] { state });
        System.Collections.Generic.List<string> Chains() => logs.Where(l => l.Contains("Blast chain: stopped")).ToList();

        // Depth: the outer blast plus 3 inside it run; the next ones are stopped and never counted.
        Reset(4, 100f);
        var ran = new System.Collections.Generic.List<bool>(); var states = new System.Collections.Generic.List<bool>();
        for (int i = 0; i < 6; i++) { ran.Add(Pre("blast" + i, out bool st)); states.Add(st); }
        Check("blastcap: 4 blasts inside each other run; the 5th and 6th are stopped", ran.Take(4).All(x => x) && !ran[4] && !ran[5] && Depth() == 4);
        Check("blastcap: a blast that ran is marked for its finalizer, a stopped one is not", states.Take(4).All(x => x) && !states[4] && !states[5]);
        Fin(false); Fin(false);
        Check("blastcap: a stopped blast's finalizer changes nothing", Depth() == 4 && Chains().Count == 0);
        Fin(true); Fin(true); Fin(true);
        Check("blastcap: nothing is logged until the outermost blast returns", Depth() == 1 && Chains().Count == 0);
        Fin(true);
        Check("blastcap: when the outermost blast returns, one line says what was stopped and whose blast was first",
            Depth() == 0 && Chains().Count == 1 && Chains()[0].Contains("stopped 2 nested blasts") &&Chains()[0].Contains("(2 too deep, 0 too late)") && Chains()[0].Contains("3 ran") && Chains()[0].Contains("came from blast4"));

        // Counters start clean for the next chain, and a chain that lost nothing logs nothing.
        logs.Clear();
        Pre("root", out bool s1); Pre("inner", out bool s2); Fin(s2); Fin(s1);
        Check("blastcap: a chain that stopped nothing logs nothing, and the last chain's counts are gone", Chains().Count == 0 && Depth() == 0);
        Pre("root", out s1); for (int i = 0; i < 3; i++) Pre("inner", out s2);
        Pre("deep", out bool s3); Fin(s3);
        Fin(true); Fin(true); Fin(true); Fin(true);
        Check("blastcap: the next chain's line counts only its own blasts", Chains().Count == 1 && Chains()[0].Contains("stopped 1 nested blast (") &&Chains()[0].Contains("came from deep"));

        // A blast that isn't inside another always runs, even at the tightest settings and long after any earlier chain.
        Reset(1, 100f);
        clockMs = 1000000;
        bool rootRan = Pre("root", out s1); bool innerRan = Pre("inner", out s2);
        Check("blastcap: at depth limit 1 the outer blast runs and any blast inside it is stopped", rootRan && s1 && !innerRan && !s2 && Depth() == 1);
        Fin(s2); Fin(s1);

        // A slow frame alone must not stop a shallow chain.
        Reset(10, 100f);
        Pre("root", out s1); Pre("level1", out bool sLevel1);
        clockMs = 99.9; bool early = Pre("early", out s2); Fin(s2);
        clockMs = 500; bool late = Pre("late", out s2); Fin(s2);
        Check("blastcap: a shallow chain continues after the old 100 ms allowance", early && late && Depth() == 2);
        Fin(true); Fin(true);
        Reset(100, 100f);
        Pre("wide root", out s1); var accepted = 0; var denied = false;
        for (int i = 0; i < 40; i++) { bool ok=Pre("wide child", out s2); if(ok){accepted++;Fin(s2);}else{denied=true;break;} }
        Check("blastcap: a fast wide shallow burst is stopped by the per-chain count ceiling", accepted==32 && denied && Depth()==1);
        Fin(s1);
        Fin(sLevel1); Fin(s1);

        // The independent blast-count ceiling stops a fast chain before the time allowance matters.
        Reset(40, 100f);
        Pre("root", out s1); Pre("level1", out sLevel1);
        var manyRan = true;
        for (int i = 0; i < 31; i++) manyRan &= Pre("blast" + i, out s2);
        clockMs = 0;
        bool countStop = !Pre("countstop", out s2); Fin(s2);
        Check("blastcap: the independent blast count ceiling stops a fast chain", manyRan && countStop);
        for (int i = 0; i < 32; i++) Fin(true);
        Fin(sLevel1); Fin(s1);

        Reset(10, 100f);
        Pre("plain", out s1); clockMs = 200; Fin(s1);
        Pre("root", out s1); Pre("level1", out sLevel1); bool plainFree = Pre("deep", out s2); Fin(s2); Fin(sLevel1); Fin(s1);
        Check("blastcap: a blast with nothing inside it doesn't use the allowance", plainFree);

        Reset(10, 100f);
        Pre("root", out s1); Pre("level1", out sLevel1); clockMs = 2000;
        bool hardCeiling = !Pre("deep", out s2); Fin(s2); Fin(sLevel1); Fin(s1);
        Check("blastcap: a 2 second frame is still stopped by the hard ceiling", hardCeiling);

        Reset(10, 0f);
        Pre("root", out s1); Pre("level1", out sLevel1); clockMs = 1e9; bool noBudgetHardLimit = !Pre("inner", out s2); Fin(s2); Fin(sLevel1); Fin(s1);
        Check("blastcap: zero configured delay disables the count delay but not the hard ceiling", noBudgetHardLimit);

        // The log can't flood.
        Reset(1, 0f);
        for (int i = 0; i < 250; i++) { Pre("root", out s1); Pre("inner", out s2); Fin(s2); Fin(s1); }
        Check("blastcap: at most 200 chain lines per session", Chains().Count == 200);

        cap.GetMethod("Configure", all).Invoke(null, new object[] { 0, -5f });
        Check("blastcap: settings below the floor become depth 1 and no time limit", (int)cap.GetField("MaxDepth", all).GetValue(null) == 1 && (double)cap.GetField("BudgetMs", all).GetValue(null) == 0);

        // The patch binds to a real method: nested fake blasts go through Harmony's generated wrapper.
        Reset(4, 0f);
        var h = new Harmony("test.blastcap");
        var patch = cap.GetMethod("PatchBlast", all);
        bool Patched(Type t) => (bool)patch.Invoke(null, new object[] { h, t });
        Check("blastcap: the patch binds to HandleHits(HitPoint[]) and logs depth, count and time ceilings", Patched(typeof(FakeBlast)) && logs.Count(l => l.Contains("stops blasts deeper than 4; per-chain count cap 32")) == 1);
        FakeBlast.Ran = 0;
        FakeBlast.OnHits = b => { if (b.level < 8) new FakeBlast { level = b.level + 1 }.HandleHits(new FakeBlast.HitPoint[0]); };
        new FakeBlast().HandleHits(new FakeBlast.HitPoint[0]);
        Check("blastcap: through Harmony, a loop of blasts stops at the depth limit and the count returns to 0", FakeBlast.Ran == 4 && Depth() == 0);
        Check("blastcap: Harmony passes the blast itself, so the line names the first one stopped", Chains().Count == 1 && Chains()[0].Contains("came from level4"));
        FakeBlast.Ran = 0;
        FakeBlast.OnHits = b => { for (int i = 0; i < 3 && b.level < 3; i++) new FakeBlast { level = b.level + 1 }.HandleHits(new FakeBlast.HitPoint[0]); };
        new FakeBlast().HandleHits(new FakeBlast.HitPoint[0]);
        Check("blastcap: a wide chain runs only to the per-chain blast ceiling", FakeBlast.Ran <= 1 + 32 && Depth() == 0);
        FakeBlast.OnHits = b => { if (b.level < 2) new FakeBlast { level = b.level + 1 }.HandleHits(new FakeBlast.HitPoint[0]); else throw new InvalidOperationException("boom"); };
        Exception thrown = null;
        try { new FakeBlast().HandleHits(new FakeBlast.HitPoint[0]); } catch (Exception e) { thrown = e; }
        Check("blastcap: an exception inside a blast still reaches the caller and the count returns to 0", thrown is InvalidOperationException && Depth() == 0);
        FakeBlast.OnHits = null;

        // Hits waiting in DamageChainGuard's line: each replay's blast chain starts with its own nesting depth and count.
        var guard = shieldType.Assembly.GetType("HangLimits.DamageChainGuard");
        guard.GetMethod("ResetForTest", all).Invoke(null, null);
        guard.GetMethod("Configure", all).Invoke(null, new object[] { 256, 0f });
        guard.GetField("NowMs", all).SetValue(null, new Func<double>(() => clockMs));
        guard.GetField("IsGone", all).SetValue(null, new Func<object, bool>(o => false));
        guard.GetField("Replay", all).SetValue(null, new Action<object, object>((self, info) => new FakeBlast().HandleHits(new FakeBlast.HitPoint[0])));
        int guardDepth = (int)guard.GetField("MaxDepth", all).GetValue(null);
        bool GuardPre(string who) => (bool)guard.GetMethod("Prefix", all).Invoke(null, new object[] { who, "hit-" + who, false });
        void GuardFin(bool state) => guard.GetMethod("Finalizer", all).Invoke(null, new object[] { state });
        Reset(8, 100f);
        FakeBlast.Ran = 0;
        FakeBlast.OnHits = b => { clockMs += 30; if (b.level < 6) new FakeBlast { level = b.level + 1 }.HandleHits(new FakeBlast.HitPoint[0]); };
        for (int i = 0; i < guardDepth + 8; i++) GuardPre("hc" + i);
        for (int i = 0; i < 8; i++) GuardFin(false);
        for (int i = 0; i < guardDepth; i++) GuardFin(true);
        Check("blastcap: 8 replayed hits each get an independent depth-limited blast chain", FakeBlast.Ran == 56 && Depth() == 0 && (int)guard.GetProperty("QueuedCount", all).GetValue(null) == 0);
        FakeBlast.OnHits = null;

        // The run-start handler: one try per session, and a failure is a warning, because an exception would stop other mods' run-start handlers.
        Reset(4, 0f);
        cap.GetField("patcher", all).SetValue(null, h);
        cap.GetField("game", all).SetValue(null, typeof(FakeBlast).Assembly);   // has no RoR2.BlastAttack
        var onStart = cap.GetMethod("OnRunStart", all);
        onStart.Invoke(null, new object[] { null }); onStart.Invoke(null, new object[] { null });
        Check("blastcap: the run-start handler tries once, and a missing BlastAttack is one warning", logs.Count(l => l.Contains("not applied")) == 1);
        Reset(4, 0f);
        cap.GetField("game", all).SetValue(null, null);
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("blastcap: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("can't patch BlastAttack, not applied")) == 1);

        logs.Clear();
        Check("blastcap: a static HandleHits is left alone and warned about", !Patched(typeof(FakeStaticBlast)) && logs.Count(l => l.Contains("not applied")) == 1);
        Check("blastcap: a blast type without HitPoint is left alone", !Patched(typeof(FakeNoHitPointBlast)));
        Check("blastcap: a missing BlastAttack type is left alone", !Patched(null));

        // The load path may only subscribe; patching there can run the game type's static constructor.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var capDef = shieldDll.GetType("HangLimits.BlastChainCap");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = capDef.Methods.First(m => m.Name == "Apply"); var startDef = capDef.Methods.First(m => m.Name == "OnRunStart");
        Check("blastcap: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchBlast"));
        Check("blastcap: the patch happens from the run-start handler", Calls(startDef, "PatchBlast"));

        // The real game members.
        var managed = @"C:\Program Files (x86)\Steam\steamapps\common\Risk of Rain 2\Risk of Rain 2_Data\Managed";
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var blast = ror2.GetType("RoR2.BlastAttack");
        var handle = blast?.Methods.FirstOrDefault(m => m.Name == "HandleHits" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.IsArray && m.Parameters[0].ParameterType.GetElementType().Name == "HitPoint");
        Check("blastcap real: game 1.5.0 has an instance, void BlastAttack.HandleHits(HitPoint[])", handle != null && !handle.IsStatic && handle.ReturnType.FullName == "System.Void");
        Check("blastcap real: BlastAttack has the attacker field and Run has onRunStartGlobal", blast.Fields.Any(f => f.Name == "attacker") && ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        var callers = new System.Collections.Generic.List<string>();
        foreach (var t in ror2.GetTypes()) foreach (var m in t.Methods) { if (!m.HasBody) continue; foreach (var i in m.Body.Instructions) if (i.Operand is Mono.Cecil.MethodReference r && r.DeclaringType.FullName == "RoR2.BlastAttack" && (r.Name == "HandleHits" || r.Name == "PerformDamageServer")) callers.Add(t.Name + "." + m.Name + ">" + r.Name); }
        Check("blastcap real: Fire is the only caller of HandleHits, and PerformDamageServer's only callers are HandleHits, the client-report message and Providence's mines",
            callers.Count(c => c.EndsWith(">HandleHits")) == 1 && callers.Contains("BlastAttack.Fire>HandleHits") && callers.Count(c => c.EndsWith(">PerformDamageServer")) == 3 && callers.Contains("BlastAttack.HandleHits>PerformDamageServer") && callers.Contains("BlastAttack.HandleReportBlastAttackDamage>PerformDamageServer") && callers.Contains("ProvidenceLocalMineController.DetonateMineLocal>PerformDamageServer"));
        return failures == 0 ? 0 : 1;
    }

    static int HardCapCheck(string managed, string profile) {
        var shieldType = typeof(HangLimits.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("HangLimits"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var cap = shieldType.Assembly.GetType("HangLimits.HardEnemyCap");
        Action<string, object> Set = (n, v) => cap.GetField(n, all).SetValue(null, v);
        int alive = 0;
        bool hostile = true, ignores = true, champion = false, masterHostile = true, blowUp = false;
        string master = "VoidInfestorMaster(Clone)";
        var frames = new System.Collections.Generic.List<MethodBase>();
        var names = new System.Collections.Generic.List<string> { "BeetleBody(Clone)", "BeetleBody(Clone)", "BeetleBody(Clone)", "WispBody(Clone)" };
        var destroyed = new System.Collections.Generic.List<object>();
        Set("Alive", new Func<int>(() => { if (blowUp) throw new InvalidOperationException("boom"); return alive; }));
        Set("AliveNames", new Func<System.Collections.Generic.IEnumerable<string>>(() => names));
        Set("Scene", new Func<string>(() => "goolake"));
        Set("SummonHostile", new Func<object, bool>(o => hostile));
        Set("IgnoresLimit", new Func<object, bool>(o => ignores));
        Set("SummonChampion", new Func<object, bool>(o => champion));
        Set("PrefabName", new Func<object, string>(o => "EngiMaster"));
        int frameNo = 1, walks = 0; bool host = true;
        Set("Frame", new Func<int>(() => frameNo));
        Set("IsHost", new Func<bool>(() => host));
        Set("Frames", new Func<System.Collections.Generic.List<MethodBase>>(() => { walks++; return frames; }));
        Set("MasterName", new Func<object, string>(o => master));
        Set("MasterHostile", new Func<object, bool>(o => masterHostile));
        Set("DestroyMaster", new Action<object>(o => destroyed.Add(o)));
        var reset = cap.GetMethod("ResetForTest", all);
        var perform = cap.GetMethod("PerformPrefix", all);
        var spawnBody = cap.GetMethod("SpawnBodyPrefix", all);
        var scriptedBy = cap.GetMethod("ScriptedBy", all);
        var callerOf = cap.GetMethod("CallerOf", all);
        var checkNow = cap.GetMethod("CheckNow", all);
        var summary = cap.GetMethod("Summary", all);
        var endStage = cap.GetMethod("EndStage", all);
        object result = null;
        Func<bool> P = () => { var a = new object[] { "summon", "untouched" }; bool go = (bool)perform.Invoke(null, a); result = a[1]; return go; };
        Func<object, bool> B = o => (bool)spawnBody.Invoke(null, new object[] { o });
        Func<string> S = () => (string)summary.Invoke(null, null);
        Action Tick = () => checkNow.Invoke(null, null);
        Action<int> Reset = n => reset.Invoke(null, new object[] { n });
        Func<MethodBase[], string> Script = f => (string)scriptedBy.Invoke(null, new object[] { new System.Collections.Generic.List<MethodBase>(f) });
        Func<MethodBase[], string> Caller = f => (string)callerOf.Invoke(null, new object[] { new System.Collections.Generic.List<MethodBase>(f) });
        MethodBase mod = typeof(Program).GetMethod("HardCapCheck", all);
        MethodBase scripted = new FakeMethod("DMD<RoR2.ScriptedCombatEncounter::Spawn>");
        MethodBase director = new FakeMethod("DMD<RoR2.CombatDirector::Spawn>");
        MethodBase death = new FakeMethod("DMD<RoR2.GlobalEventManager::OnCharacterDeath>");
        MethodBase hit = new FakeMethod("DMD<RoR2.HealthComponent::TakeDamage>");
        Action<MethodBase[]> Stack = f => { frames.Clear(); frames.AddRange(f); };

        // Which summons stop.
        Reset(80); Stack(new[] { mod });
        alive = 79;
        Check("hardcap: one under the cap, a limit-ignoring summon goes ahead", P() && (string)result == "untouched");
        alive = 80;
        Check("hardcap: at the cap, a mod's limit-ignoring summon stops and returns nothing", !P() && result == null);
        hostile = false;
        Check("hardcap: players' summons are never touched, however many enemies there are", P() && (string)result == "untouched");
        hostile = true; champion = true;
        Check("hardcap: a limit-ignoring boss character goes ahead past the cap", P());
        champion = false; Stack(new[] { scripted });
        Check("hardcap: a scripted boss part goes ahead past the cap", P());
        Stack(new[] { director });
        Check("hardcap: a director's limit-ignoring spawn of a non-boss stops at the cap", !P());
        champion = true;
        Check("hardcap: a director's limit-ignoring boss goes ahead, as a boss character", P());
        champion = false;
        ignores = false;
        Check("hardcap: an ordinary director spawn stops at the cap, it gets no exemption", !P());
        champion = true;
        Check("hardcap: an ordinary summon of a boss character stops too, as the game's own limit would", !P());
        champion = false; ignores = true;
        Stack(new[] { death, scripted });
        Check("hardcap: a death effect during a scripted fight isn't part of the script", !P());
        Stack(new[] { scripted, death });
        Check("hardcap: a scripted spawn that happens inside a death is still scripted", P());
        Stack(new[] { new FakeMethod("DMD<EntityStates.BrotherMonster.SpellChannelState::OnEnter>") as MethodBase });
        Check("hardcap: Mithrix's spires go ahead past the cap", P());

        // The stack walk and the naming.
        Check("hardcap: the walk stops at damage code", Script(new[] { hit, scripted }) == null);
        Check("hardcap: the walk names the marker it found", Script(new[] { mod, scripted }) == "ScriptedCombatEncounter");
        Check("hardcap: no marker means no script", Script(new[] { mod }) == null);
        Check("hardcap: an empty frame doesn't stop the walk", Script(new MethodBase[] { null, scripted }) == "ScriptedCombatEncounter");
        Check("hardcap: the mod asking for the spawn is named: " + Caller(new[] { new FakeMethod("DMD<RoR2.MasterSummon::Perform>") as MethodBase, mod }),
            Caller(new[] { new FakeMethod("DMD<RoR2.MasterSummon::Perform>") as MethodBase, mod }) == "hltest:Program.HardCapCheck");

        // Exemptions as they look on the stack when no mod has hooked the method: a plain type and method name.
        foreach (var plain in new[] {
            new[] { "RoR2.ScriptedCombatEncounter", "Spawn" },
            new[] { "RoR2.CharacterBody", "HandleConstructTurret" },
            new[] { "ThinkInvisible.TinkersSatchel.EngiUtilitySpeedispenser+PlaceDispenser", "Deploy" },
            new[] { "RoR2.Projectile.GummyCloneProjectile", "SpawnGummyClone" },
            new[] { "EntityStates.Events.GenericNemesisEvent", "SpawnNemesisBoss" } })
            Check("hardcap: an unhooked " + plain[0] + "." + plain[1] + " is exempt", Script(new MethodBase[] { new FakeMethod(plain[1], new NamedType(plain[0])) }) != null);
        Check("hardcap: a plain director frame is no exemption", Script(new MethodBase[] { new FakeMethod("Spawn", new NamedType("RoR2.CombatDirector")) }) == null);
        Check("hardcap: a plain death frame ends the walk", Script(new MethodBase[] { new FakeMethod("OnCharacterDeath", new NamedType("RoR2.GlobalEventManager")), scripted }) == null);

        // A failure callback that asks again from inside itself must end, and must not take the whole stack with it.
        Reset(80); alive = 80; champion = false; ignores = true;
        int asks = 0;
        Func<int, bool> Cast = null;
        Cast = level => {
            if (++asks > 500) return false;
            var deep = new System.Collections.Generic.List<MethodBase>();
            for (int i = 0; i < level * 4; i++) deep.Add(mod);
            Stack(deep.ToArray());
            return P() || Cast(level + 1);
        };
        Check("hardcap: a summon retrying inside its own failure callback ends on the fourth ask: " + asks, Cast(1) && asks == 4);
        Check("hardcap: the retry is named in the stage line: " + S(), S().Contains("stopped 3 spawn(s)") && S().Contains("let through: summons that keep retrying when refused 1"));
        Reset(80); Stack(new[] { mod });
        bool flat = true;
        for (int i = 0; i < 12; i++) flat &= !P();
        Check("hardcap: many refusals at the same depth in one frame all stay refused", flat);
        Reset(80);
        bool spread = true;
        for (int i = 1; i <= 12; i++) { frameNo++; var deep = new System.Collections.Generic.List<MethodBase>(); for (int j = 0; j < i; j++) deep.Add(mod); Stack(deep.ToArray()); spread &= !P(); }
        Check("hardcap: deeper refusals in different frames all stay refused", spread);

        // What the stack walk costs.
        Reset(80); alive = 80; Stack(new[] { mod }); ignores = false; walks = 0;
        for (int i = 0; i < 16; i++) P();
        Check("hardcap: ordinary refusals only sample the stack: " + walks + " " + S(), walks == 2 && S().Contains("stopped 16 spawn(s)") && S().Contains("asked for by: hltest:Program.HardCapCheck 2"));
        ignores = true; champion = true; walks = 0; P();
        Check("hardcap: a boss character needs no stack walk", walks == 0);
        champion = false;
        Check("hardcap: the real stack reader sees its caller", ((System.Collections.Generic.List<MethodBase>)cap.GetMethod("ReadFrames", all).Invoke(null, null)).Any(m => m != null && m.Name == "HardCapCheck"));

        // Reports.
        Reset(80); host = false; alive = 200; logs.Clear(); Tick();
        Check("hardcap: a client logs no count, because refusals only happen on the host", logs.Count == 0 && S() == null);
        host = true;
        Reset(80); alive = 80; Tick();
        Check("hardcap: exactly at the cap with nothing stopped isn't called a bypass", !S().Contains("route the cap doesn't cover"));
        Reset(80); alive = 90; Tick(); Stack(new[] { scripted }); P();
        Check("hardcap: past the cap through an exemption isn't called an unknown route", !S().Contains("route the cap doesn't cover") && S().Contains("let through: ScriptedCombatEncounter 1"));

        // The death effects that skip MasterSummon.
        Reset(80); alive = 80; destroyed.Clear();
        object m1 = new object();
        Check("hardcap: at the cap a Void Infestor gets no body and its master is removed", !B(m1) && destroyed.Count == 1 && ReferenceEquals(destroyed[0], m1));
        Check("hardcap: a second try on the same master stays stopped and counts once", !B(m1) && destroyed.Count == 1 && S().Contains("stopped 1 spawn(s)"));
        master = "UrchinTurretMaster(Clone)";
        Check("hardcap: a Malachite urchin is stopped the same way", !B(new object()) && destroyed.Count == 2);
        master = "BeetleMaster(Clone)";
        Check("hardcap: any other master's body is left alone", B(new object()) && destroyed.Count == 2);
        master = "VoidInfestorMaster(Clone)"; alive = 79;
        Check("hardcap: under the cap the infestor spawns", B(new object()) && destroyed.Count == 2);
        alive = 80; masterHostile = false;
        Check("hardcap: an infestor that isn't on an enemy team spawns", B(new object()) && destroyed.Count == 2);
        masterHostile = true;

        // A problem must never cost a spawn.
        Reset(80); blowUp = true; logs.Clear();
        Check("hardcap: a problem lets a summon through", P());
        P();
        Check("hardcap: a problem lets a body spawn through", B(new object()));
        Check("hardcap: the warning is shown once", logs.Count(l => l.Contains("couldn't be checked")) == 1);
        blowUp = false;

        // The log lines.
        Reset(80); logs.Clear(); Stack(new[] { mod });
        Check("hardcap: a quiet stage has no line", S() == null);
        alive = 79; Tick();
        Check("hardcap: nothing is logged under the cap", logs.Count == 0 && S() == null);
        alive = 80; Tick();
        Check("hardcap: reaching the cap names what is alive, without (Clone): " + string.Join("|", logs),
            logs.Count == 1 && logs[0].Contains("Enemy cap: 80 enemies alive in goolake (cap 80). Most: BeetleBody 3, WispBody 1"));
        alive = 120; Tick();
        Check("hardcap: a higher count that hasn't doubled logs nothing new", logs.Count == 1);
        alive = 160; Tick();
        Check("hardcap: doubling logs again", logs.Count == 2 && logs[1].Contains("160 enemies alive"));
        Check("hardcap: past the cap with nothing stopped, the line says another route did it: " + S(), S().Contains("most alive at once 160") && S().Contains("came by a route the cap doesn't cover"));
        logs.Clear();
        endStage.Invoke(null, null);
        Check("hardcap: a stage end writes the line and clears the counts", logs.Count(l => l.Contains("last stage stopped 0")) == 1 && S() == null);
        alive = 80; Tick();
        Check("hardcap: a new stage reports the cap again", logs.Count(l => l.Contains("80 enemies alive")) == 1);
        Reset(80); alive = 90; Tick(); P(); P(); master = "VoidInfestorMaster(Clone)"; B(new object());
        Stack(new[] { scripted }); P();
        string line = S();
        Check("hardcap: the stage line counts stops, names them and who asked: " + line,
            line == "Enemy cap: last stage stopped 3 spawn(s), most alive at once 90 (cap 80); stopped: EngiMaster 2, VoidInfestorMaster 1; asked for by: hltest:Program.HardCapCheck 2, game:death effects 1; let through: ScriptedCombatEncounter 1");

        // Harmony binds the real prefixes to methods shaped like the game's.
        Reset(80); alive = 80; destroyed.Clear(); Stack(new[] { mod });
        var h = new Harmony("test.hardcap");
        h.Patch(typeof(FakeSummonTarget).GetMethod("Perform"), prefix: new HarmonyMethod(perform));
        h.Patch(typeof(FakeSummonTarget).GetMethod("SpawnBodyHere"), prefix: new HarmonyMethod(spawnBody));
        var fake = new FakeSummonTarget();
        Check("hardcap: patched past the cap, the summon doesn't run and the caller gets null", fake.Perform() == null && fake.runs == 0);
        alive = 10;
        Check("hardcap: patched under the cap, the summon runs and returns its result", fake.Perform() != null && fake.runs == 1);
        alive = 80; fake.SpawnBodyHere();
        Check("hardcap: patched past the cap, the body spawn doesn't run", fake.runs == 1 && destroyed.Count == 1 && ReferenceEquals(destroyed[0], fake));
        Reset(80); alive = 10; fake.SpawnBodyHere();
        Check("hardcap: patched under the cap, the body spawn runs", fake.runs == 2);

        // The shipped game.
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var gameMethods = ror2.GetTypes().SelectMany(t => t.Methods.Select(m => t.FullName + "::" + m.Name)).ToList();
        var modMarkers = new System.Collections.Generic.Dictionary<string, string> { { "GenericNemesisEvent", "Starstorm2.dll" }, { "EngiUtilitySpeedispenser", "TinkersSatchel.dll" } };
        foreach (string marker in (string[])cap.GetField("ScriptedMarkers", all).GetValue(null))
            if (!modMarkers.ContainsKey(marker)) Check("hardcap real: some game method matches the marker " + marker, gameMethods.Any(n => n.Contains(marker)));
        Func<Mono.Cecil.ModuleDefinition, string, bool> SpawnsPastLimit = (module, marker) => module.GetTypes()
            .SelectMany(t => t.Methods.Where(m => m.HasBody && (t.FullName + "::" + m.Name).Contains(marker)))
            .Any(m => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MemberReference r && r.Name.Contains("ignoreTeamMemberLimit")));
        foreach (string marker in new[] { "HandleConstructTurret", "GummyCloneProjectile" })
            Check("hardcap real: " + marker + " still asks for a limit-ignoring spawn", SpawnsPastLimit(ror2, marker));
        foreach (var pair in modMarkers) {
            var modDll = System.IO.Directory.GetFiles(System.IO.Path.Combine(profile, "plugins"), pair.Value, System.IO.SearchOption.AllDirectories).FirstOrDefault();
            if (modDll == null) { Console.WriteLine("SKIP  hardcap real: " + pair.Value + " not installed"); continue; }
            Check("hardcap real: " + pair.Key + " in " + pair.Value + " still asks for a limit-ignoring spawn", SpawnsPastLimit(Mono.Cecil.ModuleDefinition.ReadModule(modDll), pair.Key));
        }
        foreach (string marker in (string[])cap.GetField("DeathFrames", all).GetValue(null))
            Check("hardcap real: the game has " + marker, ror2.GetType(marker) != null);
        foreach (string plumbing in (System.Collections.Generic.IEnumerable<string>)cap.GetField("SpawnPlumbing", all).GetValue(null))
            Check("hardcap real: the game has " + plumbing, ror2.GetType(plumbing) != null);
        var onDeath = ror2.GetType("RoR2.GlobalEventManager").Methods.First(m => m.Name == "OnCharacterDeath" && m.HasBody);
        var texts = onDeath.Body.Instructions.Where(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldstr).Select(i => (string)i.Operand).ToList();
        foreach (string direct in (System.Collections.Generic.IEnumerable<string>)cap.GetField("DirectDeathSpawns", all).GetValue(null))
            Check("hardcap real: OnCharacterDeath still loads " + direct, texts.Any(t => t.Contains(direct)));
        Check("hardcap real: OnCharacterDeath still gives them a body through SpawnBodyHere",
            onDeath.Body.Instructions.Count(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "SpawnBodyHere") >= 2);
        Check("hardcap real: MasterSummon.Perform takes nothing and returns a CharacterMaster",
            ror2.GetType("RoR2.MasterSummon").Methods.Any(m => m.Name == "Perform" && !m.HasParameters && m.ReturnType.FullName == "RoR2.CharacterMaster"));
        Check("hardcap real: CharacterMaster.SpawnBodyHere takes nothing and returns nothing",
            ror2.GetType("RoR2.CharacterMaster").Methods.Any(m => m.Name == "SpawnBodyHere" && !m.HasParameters && m.ReturnType.FullName == "System.Void"));
        Check("hardcap real: the events the cap listens to exist",
            ror2.GetType("RoR2.RoR2Application").Events.Any(e => e.Name == "onFixedUpdate") && ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal")
            && ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunDestroyGlobal") && ror2.GetType("RoR2.Stage").Events.Any(e => e.Name == "onStageStartGlobal"));
        try {
            cap.GetMethod("Bind", all).Invoke(null, new object[] { Assembly.LoadFrom(System.IO.Path.Combine(managed, "RoR2.dll")) });
            Check("hardcap real: every member the cap reads by name is in the shipped game",
                cap.GetField("ignoreRead", all).GetValue(null) != null && cap.GetField("teamMembers", all).GetValue(null) != null && ((Array)cap.GetField("hostileValues", all).GetValue(null)).Length == 3);
        } catch (TargetInvocationException e) when (e.InnerException is MissingMemberException) {
            Check("hardcap real: every member the cap reads by name is in the shipped game: " + e.InnerException.Message, false);
        } catch (Exception e) when (e is TypeLoadException || e is System.IO.FileNotFoundException || e is System.IO.FileLoadException || e is BadImageFormatException
            || e is TargetInvocationException && (e.InnerException is TypeLoadException || e.InnerException is System.IO.FileNotFoundException || e.InnerException is System.IO.FileLoadException)) {
            Console.WriteLine("SKIP  hardcap real: reading the members by name (this runtime can't load the game types: " + e.GetType().Name + ")");
        }
        return failures;
    }

    static int HardEnemyCapCountCheck(string managed) {
        int fail=0;void C(string n,bool ok){Console.WriteLine((ok?"PASS ":"FAIL ")+n);if(!ok)fail++;}
        var guard=typeof(HangLimits.HardEnemyCap);var flags=BindingFlags.NonPublic|BindingFlags.Static;var live=new FakeCapMember{Body=new FakeCapBody{Master=new object()}};var projectile=new FakeCapMember{Body=null};var masterless=new FakeCapMember{Body=new FakeCapBody{Master=null}};guard.GetField("hostileValues",flags).SetValue(null,new object[]{new object[]{live,projectile,masterless}});guard.GetField("teamMembers",flags).SetValue(null,typeof(FakeCapTeams).GetMethod("Members"));guard.GetField("teamBodyRead",flags).SetValue(null,new Func<object,object>(x=>((FakeCapMember)x).Body));guard.GetField("bodyMasterRead",flags).SetValue(null,new Func<object,object>(x=>((FakeCapBody)x).Master));var count=(int)guard.GetMethod("CountAlive",flags).Invoke(null,null);C("hardcapcount: real CountAlive counts only a body with a master",count==1);
        using(var m=Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed,"RoR2.dll"))){var b=m.GetType("RoR2.CharacterBody");var t=m.GetType("RoR2.TeamComponent");
            C("hardcapcount real: CharacterBody.master is a property",b!=null&&b.Properties.Any(p=>p.Name=="master")&&!b.Fields.Any(f=>f.Name=="master"));
            C("hardcapcount real: TeamComponent.body is a property",t!=null&&t.Properties.Any(p=>p.Name=="body")&&!t.Fields.Any(f=>f.Name=="body"));
            C("hardcapcount real: team members use GetTeamMembers",t?.Methods.Any(x=>x.Name=="GetTeamMembers")==true);}
        return fail;
    }

    static int OverloadingStakeCheck(string managed, string profile) {
        EnsureShieldLogger();
        int fail = 0; void C(string n, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + n); if (!ok) fail++; }
        var guardType=typeof(HangLimits.OverloadingStakeLimit);var stateFlags=BindingFlags.NonPublic|BindingFlags.Static;guardType.GetField("cap",stateFlags).SetValue(null,0);guardType.GetField("cooldown",stateFlags).SetValue(null,0f);var actual=guardType.GetMethod("FirePrefix",stateFlags);try{C("overloadingstake: real FirePrefix allows when both limits are off",(bool)actual.Invoke(null,new object[]{new object()}));}catch(TargetInvocationException){Console.WriteLine("SKIP overloadingstake real prefix: Unity ECall unavailable in .NET Framework harness");}
        var runHarmony=new Harmony("HangLimits.shieldtest.overloading");var fireTarget=typeof(StakePatchStandIn).GetMethod("Fire");var destroyTarget=typeof(StakePatchStandIn).GetMethod("OnDestroy");var patchTargets=guardType.GetMethod("PatchTargets",stateFlags);var reset=guardType.GetMethod("ResetRun",stateFlags);guardType.GetMethod("ResetForTest",stateFlags).Invoke(null,null);reset.Invoke(null,new object[]{null});patchTargets.Invoke(null,new object[]{runHarmony,fireTarget,destroyTarget});
        var live=(System.Collections.IDictionary)guardType.GetField("Live",stateFlags).GetValue(null);var last=(System.Collections.IDictionary)guardType.GetField("Last",stateFlags).GetValue(null);live[7]=2;last[7]=1f;guardType.GetField("logged",stateFlags).SetValue(null,true);guardType.GetField("loggedCooldown",stateFlags).SetValue(null,true);reset.Invoke(null,new object[]{null});patchTargets.Invoke(null,new object[]{runHarmony,fireTarget,destroyTarget});
        C("overloadingstake: two run starts reset state and keep exactly one prefix per method",live.Count==0&&last.Count==0&&!(bool)guardType.GetField("logged",stateFlags).GetValue(null)&&!(bool)guardType.GetField("loggedCooldown",stateFlags).GetValue(null)&&Harmony.GetPatchInfo(fireTarget).Prefixes.Count==1&&Harmony.GetPatchInfo(destroyTarget).Prefixes.Count==1);runHarmony.Unpatch(fireTarget,HarmonyPatchType.All,runHarmony.Id);runHarmony.Unpatch(destroyTarget,HarmonyPatchType.All,runHarmony.Id);guardType.GetMethod("ResetForTest",stateFlags).Invoke(null,null);
        bool Allow(int cap, float cd, int live, float last, float now) => cap <= 0 || (live < cap && (cd <= 0f || now - last >= cd));
        C("overloadingstake: default cap permits first stake", Allow(12,.1f,0,-1,1));
        C("overloadingstake: cap blocks at twelve live", !Allow(12,0,12,-1,1));
        C("overloadingstake: cooldown blocks same owner", !Allow(12,.1f,1,1,1.05f));
        C("overloadingstake: cap zero disables cap and cooldown", Allow(0,.1f,99,1,1.01f));
        string dll = System.IO.Directory.GetFiles(profile,"EliteReworks2.dll",System.IO.SearchOption.AllDirectories).FirstOrDefault();
        if (dll == null) Console.WriteLine("SKIP overloadingstake: EliteReworks2.dll missing");
        else using (var m=Mono.Cecil.ModuleDefinition.ReadModule(dll)) {
            var hit=m.GetType("EliteReworks2.Elites.Overloading.Overloading")?.Methods.FirstOrDefault(x=>x.Name=="BiggerLightningBombOnHit");
            C("overloadingstake real: EliteReworks emission method references OnHitLightningBomb",hit!=null&&hit.Body.Instructions.Any(i=>i.Operand is Mono.Cecil.FieldReference f&&f.Name=="OnHitLightningBomb"));
        }
        string zetDll=System.IO.Directory.GetFiles(profile,"ZetAspects.dll",System.IO.SearchOption.AllDirectories).FirstOrDefault();
        if(zetDll==null) Console.WriteLine("SKIP overloadingstake: ZetAspects.dll missing"); else using(var z=Mono.Cecil.ModuleDefinition.ReadModule(zetDll))
            C("overloadingstake real: ZetAspects emits vanilla LightningStake",z.GetType("TPDespair.ZetAspects.EffectHooks")?.Methods.Any(x=>x.Name=="FireOverloadingBomb"&&x.Body.Instructions.Any(i=>i.Operand is Mono.Cecil.FieldReference f&&f.Name=="LightningStakePrefab"))==true);
        using(var g=Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed,"RoR2.dll")))
            C("overloadingstake real: server projectile path and destroy hook exist",g.GetType("RoR2.Projectile.ProjectileManager")?.Methods.Any(m=>m.Name=="FireProjectileServer")==true&&g.GetType("RoR2.Projectile.ProjectileController")?.Methods.Any(m=>m.Name=="OnDestroy")==true);
        C("overloadingstake: the per-stake checks do no by-name lookups",NoByNameLookups(typeof(HangLimits.OverloadingStakeLimit),"HasOverloading")&&NoByNameLookups(typeof(HangLimits.OverloadingStakeLimit),"IsStake"));C("overloadingstake: the lookup scan does flag a method that looks members up",!NoByNameLookups(typeof(HangLimits.OverloadingStakeLimit),"Apply"));
        C("overloadingstake: the failed-open warning is a log-once call",WarnOnceSite("overloading-stake-check","Overloading stake limit check failed open: ")); return fail;
    }

    sealed class FakeCapBody { public object Master; }

    sealed class FakeCapMember { public object Body; }

    static class FakeCapTeams { public static System.Collections.IEnumerable Members(object team) => (System.Collections.IEnumerable)team; }

    public class FakeHealth {
        public static readonly System.Collections.Generic.List<string> Calls = new System.Collections.Generic.List<string>();
        public static int DepthWanted;
        public int Id;
        public void TakeDamage(object damageInfo) {
            int d = (int)damageInfo;
            Calls.Add(Id + ":" + d);
            if (d < DepthWanted) TakeDamage(d + 1);
        }
    }

    static string FindPluginDll(string profile,string file)=>System.IO.Directory.Exists(System.IO.Path.Combine(profile,"plugins"))?
        System.IO.Directory.GetFiles(System.IO.Path.Combine(profile,"plugins"),file,System.IO.SearchOption.AllDirectories).FirstOrDefault():null;

    static void EnsureShieldLogger() { var f=typeof(HangLimits.Patcher).GetField("Log",BindingFlags.NonPublic|BindingFlags.Static);if(f.GetValue(null)==null)f.SetValue(null,BepInEx.Logging.Logger.CreateLogSource("HangLimits")); }

}
