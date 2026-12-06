// hltest: offline checks for the Hang Limits piece. Run tools\run_tests.ps1.
// The chain, gasoline, blastcap, hardcap, hardcapcount and overloadingstake modes are CompatShield's shieldtest checks for the
// same entries (Ported.cs). settings, stepaside, dispatch and loadpath cover what is new in this piece. .NET Framework can't run
// Unity or RoR2 code, so checks that need the real game print SKIP.
// AI disclosure: written with Claude (Anthropic) under the author's direction.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using HarmonyLib;
using HangLimits;
using Mentalize.Shared;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

public static partial class Program {
    static readonly string[] Modes = { "chain", "gasoline", "blastcap", "hardcap", "hardcapcount", "overloadingstake", "settings", "stepaside", "dispatch", "loadpath" };
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static int failures;
    static void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) failures++; }
    static void Skip(string name) => Console.WriteLine("SKIP  " + name);

    static int Main(string[] argv) {
        var profile = Environment.GetEnvironmentVariable("HLTEST_PROFILE") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Thunderstore Mod Manager\DataFolder\RiskOfRain2\profiles\Default\BepInEx");
        var core = Path.Combine(profile, "core");
        var managed = Environment.GetEnvironmentVariable("HLTEST_MANAGED") ?? @"C:\Program Files (x86)\Steam\steamapps\common\Risk of Rain 2\Risk of Rain 2_Data\Managed";
        // Like BepInEx: serve BepInEx's own Mono.Cecil for any version MonoMod/Harmony ask for.
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            var name = new AssemblyName(e.Name).Name;
            if (name == "Mono.Cecil") return Assembly.LoadFrom(Path.Combine(core, "Mono.Cecil.dll"));
            foreach (var dir in new[] { managed, core, Path.Combine(profile, "plugins") }) {
                if (!Directory.Exists(dir)) continue;
                var hit = Directory.GetFiles(dir, name + ".dll", SearchOption.AllDirectories);
                if (hit.Length > 0) return Assembly.LoadFrom(hit[0]);
            }
            return null;
        };
        var mode = argv.Length > 0 ? argv[0] : Environment.GetEnvironmentVariable("HLTEST_MODE");
        if (mode == "modes") { Console.WriteLine(string.Join(" ", Modes)); return 0; }   // tools\run_tests.ps1 reads this
        Console.WriteLine("== " + mode);
        try {
            switch (mode) {
                case "chain": ChainCheck(profile); break;
                case "gasoline": GasolineCheck(profile); break;
                case "blastcap": BlastCapCheck(profile); break;
                case "hardcap": HardCapCheck(managed, profile); break;
                case "hardcapcount": failures += HardEnemyCapCountCheck(managed); break;
                case "overloadingstake": failures += OverloadingStakeCheck(managed, profile); break;
                case "settings": SettingsCheck(profile); break;
                case "stepaside": StepAsideCheck(); break;
                case "dispatch": DispatchCheck(); break;
                case "loadpath": LoadPathCheck(); break;
                default: Console.WriteLine("unknown mode; pick one of: " + string.Join(" ", Modes)); return 2;
            }
        } catch (Exception e) {
            Check("mode finished without an unexpected exception: " + e, false);
        }
        Console.WriteLine($"RESULT {mode}: {failures} failed");
        return failures == 0 ? 0 : 1;
    }

    class Listener : ILogListener {
        readonly List<string> sink;
        public Listener(List<string> s) { sink = s; }
        public void LogEvent(object sender, LogEventArgs e) { sink.Add($"[{e.Level}:{e.Source.SourceName}] {e.Data}"); }
        public void Dispose() { }
    }

    static string RepoRoot() => Environment.GetEnvironmentVariable("HLTEST_REPO")
        ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\.."));

    // CompatShield, the patcher these came from, for the checks that compare with it. A checkout next to this one
    // is used when there is one; without it those checks are skipped.
    static string CompatShieldRepo() => Environment.GetEnvironmentVariable("HLTEST_COMPATSHIELD_REPO")
        ?? Path.GetFullPath(Path.Combine(RepoRoot(), "..", "CompatShield"));

    // ---------- settings: the file, the first-launch copy from local.compatshield.cfg, the summary ----------

    static void SettingsCheck(string profile) {
        var keys = Settings.All.Select(e => e.Key).ToArray();
        var fields = typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.Name).ToArray();
        Check("settings: every setting has a field of the same name and every field is a setting", keys.OrderBy(k => k).SequenceEqual(fields.OrderBy(f => f)));
        var d = Settings.Defaults();
        Check("settings: each listed default matches the field's default",
            Settings.All.All(e => Equals(typeof(Settings).GetField(e.Key).GetValue(d), e.Default)));
        Check("settings: the defaults are CompatShield's (256 waiting, 4 ms, depth 4, 100 ms, cap 80, 12 stakes, 0.1 s)",
            d.DamageChainGuard && d.DamageChainQueueLimit == 256 && d.DamageChainDrainMs == 4f && d.BlastChainCap && d.BlastChainMaxDepth == 4
            && d.BlastChainBudgetMs == 100f && d.HardEnemyCap == 80 && d.OverloadingStakeCap == 12 && d.OverloadingStakeCooldown == 0.1f);
        Check("settings: each description says who needs it", Settings.All.All(e => e.Description.EndsWith("Host only.")));

        var root = Path.Combine(Path.GetTempPath(), "hltest-settings-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        // ConfigFile's static constructor opens BepInEx.cfg, so point BepInEx there first.
        typeof(BepInEx.Paths).GetProperty("BepInExConfigPath").SetValue(null, Path.Combine(root, "BepInEx.cfg"));
        try {
            // First launch with an old file: every key copied, from any section, comments and other keys ignored.
            var a = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
            var old = Path.Combine(a, SettingsImport.OldFileName);
            File.WriteAllText(old, string.Join("\n", new[] {
                "[1. Spawns and Enemies]", "MonsterLimit = 20", "# HardEnemyCap = 999", "HardEnemyCap = 40", "",
                "[4. Lag and Hang Protection]", "DamageChainGuard = false", "DamageChainQueueLimit = 300", "DamageChainDrainMs = 2.5",
                "BlastChainCap = true", "BlastChainMaxDepth = 6", "BlastChainBudgetMs = 50", "StatUpdateInterval = 0.2",
                "[7. Enemy and Survivor Mod Fixes]", "OverloadingStakeCap = 0", "OverloadingStakeCooldown = 0.25", "" }));
            var oldBefore = File.ReadAllText(old);
            var log = new List<string>();
            var s = Settings.Load(a, log.Add);
            Check("settings import: the nine values come from local.compatshield.cfg",
                !s.DamageChainGuard && s.DamageChainQueueLimit == 300 && s.DamageChainDrainMs == 2.5f && s.BlastChainCap && s.BlastChainMaxDepth == 6
                && s.BlastChainBudgetMs == 50f && s.HardEnemyCap == 40 && s.OverloadingStakeCap == 0 && s.OverloadingStakeCooldown == 0.25f);
            Console.WriteLine("  " + string.Join(" | ", log));
            Check("settings import: one line says what was copied", log.Count == 2 && log[0].StartsWith("First launch: copied 9 of 9 settings from local.compatshield.cfg:")
                && log[0].Contains("HardEnemyCap = 40") && log[0].Contains("DamageChainGuard = false"));
            Check("settings import: a second line names the limit that came over off and says to turn it back on (a hand-over made too early)",
                log.Count == 2 && log[1].StartsWith("First launch: DamageChainGuard came over off from local.compatshield.cfg.")
                && log[1].Contains("turn it back on in Mentalize.HangLimits.cfg") && !log[1].Contains("Overloading"));
            Check("settings import: the old file is left as it was", File.ReadAllText(old) == oldBefore);
            var written = File.ReadAllText(Path.Combine(a, Settings.FileName));
            Check("settings import: the new file has the four sections and the copied values",
                new[] { "[1. Kill chains]", "[2. Blast chains]", "[3. Enemy count]", "[4. Overloading stakes]" }.All(written.Contains)
                && Regex.IsMatch(written, @"^HardEnemyCap = 40\s*$", RegexOptions.Multiline) && Regex.IsMatch(written, @"^DamageChainGuard = false\s*$", RegexOptions.Multiline));
            Check("settings import: other CompatShield keys are not copied", !written.Contains("MonsterLimit") && !written.Contains("StatUpdateInterval"));

            // Second launch: the piece's own file wins; the old file is not read again.
            File.WriteAllText(old, oldBefore.Replace("HardEnemyCap = 40", "HardEnemyCap = 10"));
            log.Clear();
            var again = Settings.Load(a, log.Add);
            Check("settings import: later launches keep the piece's own values and log nothing", again.HardEnemyCap == 40 && log.Count == 0);

            // No old file: defaults, said once.
            var b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
            log.Clear();
            var fresh = Settings.Load(b, log.Add);
            Check("settings import: no old file means the defaults, said once",
                fresh.HardEnemyCap == 80 && fresh.DamageChainGuard && log.Count == 1 && log[0].Contains("no local.compatshield.cfg to copy from"));

            // Old file with none of the keys.
            var c = Directory.CreateDirectory(Path.Combine(root, "c")).FullName;
            File.WriteAllText(Path.Combine(c, SettingsImport.OldFileName), "[1. Spawns and Enemies]\nMonsterLimit = 20\n");
            log.Clear();
            Settings.Load(c, log.Add);
            Check("settings import: an old file without these keys is said once", log.Count == 1 && log[0].Contains("has none of these settings"));

            // A value BepInEx can't read keeps the default; the rest still come across.
            var e2 = Directory.CreateDirectory(Path.Combine(root, "e")).FullName;
            File.WriteAllText(Path.Combine(e2, SettingsImport.OldFileName), "[x]\nHardEnemyCap = lots\nBlastChainMaxDepth = 5\n");
            log.Clear();
            var bad = Settings.Load(e2, log.Add);
            Check("settings import: an unreadable value keeps its default and the others are still copied", bad.HardEnemyCap == 80 && bad.BlastChainMaxDepth == 5);
            Console.WriteLine("  " + string.Join(" | ", log));
            Check("settings import: the unreadable value is named in a warning and not counted as copied",
                log.Any(l => l.Contains("1 value(s) in local.compatshield.cfg couldn't be read and kept their default: HardEnemyCap = lots"))
                && log.Any(l => l.StartsWith("First launch: copied 1 of 9 settings")));

            // A locked old file: the defaults this launch, one warning, no new file, and the copy is tried again next launch.
            var f2 = Directory.CreateDirectory(Path.Combine(root, "f")).FullName;
            var lockedOld = Path.Combine(f2, SettingsImport.OldFileName);
            File.WriteAllText(lockedOld, "[x]\nHardEnemyCap = 25\n");
            log.Clear();
            Settings locked;
            using (new FileStream(lockedOld, FileMode.Open, FileAccess.Read, FileShare.None))
                locked = Settings.Load(f2, log.Add);
            Console.WriteLine("  " + string.Join(" | ", log));
            Check("settings import: a locked old file gives the defaults, one warning, and no new file yet",
                locked.HardEnemyCap == 80 && log.Count == 1 && log[0].Contains("is there but couldn't be read") && !File.Exists(Path.Combine(f2, Settings.FileName)));
            log.Clear();
            var retried = Settings.Load(f2, log.Add);
            Check("settings import: ... and the next launch copies it", retried.HardEnemyCap == 25 && log.Count == 1 && log[0].StartsWith("First launch: copied 1 of 9"));

            // The summary names every limit, and all-off means nothing to patch.
            var sum = Settings.Defaults().Summary();
            Console.WriteLine("  " + sum);
            Check("settings summary: names each limit and its numbers", sum.Contains("DamageChainGuard on (at most 256 hits waiting, 4 ms") && sum.Contains("BlastChainCap on (depth 4, 100 ms)")
                && sum.Contains("HardEnemyCap 80") && sum.Contains("Overloading stakes 12 per owner, 0.1 s apart") && sum.EndsWith("Only the host needs these."));
            var off = new Settings { DamageChainGuard = false, BlastChainCap = false, HardEnemyCap = 0, OverloadingStakeCap = 0, OverloadingStakeCooldown = 0f };
            Check("settings summary: all off reads off and AnyOn is false", !off.AnyOn && off.Summary().Contains("HardEnemyCap off") && off.Summary().Contains("Overloading stakes off"));
            Check("settings: OffLimits names each limit that is off, and none by default",
                string.Join("|", off.OffLimits()) == "DamageChainGuard|BlastChainCap|HardEnemyCap|OverloadingStakeCap/OverloadingStakeCooldown"
                && Settings.Defaults().OffLimits().Count == 0);
            Check("settings: a cooldown alone keeps the stake limit on", new Settings { OverloadingStakeCap = 0, OverloadingStakeCooldown = 0.1f }.StakesOn);
        } finally {
            try { Directory.Delete(root, true); } catch { }
        }

        // His profile: the first launch there should find all nine keys. Read only.
        var real = Path.Combine(profile, "config", SettingsImport.OldFileName);
        if (!File.Exists(real)) { Skip("settings real: no local.compatshield.cfg in the profile"); return; }
        var found = SettingsImport.Read(real, keys);
        Console.WriteLine("  profile values: " + SettingsImport.Describe(found, keys));
        Check("settings real: the profile's local.compatshield.cfg has all nine keys to copy", keys.All(found.ContainsKey));
    }

    // ---------- stepaside: leave an entry to CompatShield while its copy is on ----------

    static void SetShield(bool chain, bool gasoline, bool blast, int cap, int stakes, float cooldown) {
        CompatShield.CompatShieldPatcher.damageChainGuard = chain;
        CompatShield.CompatShieldPatcher.gasolineFix = gasoline;
        CompatShield.CompatShieldPatcher.blastChainCap = blast;
        CompatShield.CompatShieldPatcher.hardEnemyCap = cap;
        CompatShield.CompatShieldPatcher.overloadingStakeCap = stakes;
        CompatShield.CompatShieldPatcher.overloadingStakeCooldown = cooldown;
    }

    static void StepAsideCheck() {
        var on = Settings.Defaults();
        var none = Plan.For(on, CompatShieldCheck.From(null));
        Check("stepaside: without CompatShield every entry runs and nothing is logged",
            none.DamageChain && none.Gasoline && none.BlastChain && none.HardCap && none.Stakes && none.SteppedAside.Count == 0);
        Check("stepaside: no CompatShield check at all (null) means every entry runs", Plan.For(on, null).DamageChain && Plan.For(on, null).Stakes);

        var shield = CompatShieldCheck.From(typeof(Program).Assembly);   // this harness carries a CompatShield stand-in
        Check("stepaside: the stand-in is seen as CompatShield", shield.Present);
        SetShield(true, true, true, 40, 12, 0.1f);
        var all = Plan.For(on, shield);
        Check("stepaside: with CompatShield's copies on, every entry is skipped",
            !all.DamageChain && !all.Gasoline && !all.BlastChain && !all.HardCap && !all.Stakes && all.SteppedAside.Count == 5);
        foreach (var line in all.SteppedAside.Values) Console.WriteLine("  " + line);
        Check("stepaside: each skip line names the setting that hands it over",
            all.SteppedAside["DamageChainGuard"].Contains("set DamageChainGuard = false in local.compatshield.cfg")
            && all.SteppedAside["GasolineChainFix"].Contains("set DamageChainGuard = false")
            && all.SteppedAside["HardEnemyCap"].Contains("set HardEnemyCap = 0")
            && all.SteppedAside["OverloadingStakeLimit"].Contains("OverloadingStakeCap = 0 and OverloadingStakeCooldown = 0")
            && all.SteppedAside.All(kv => kv.Value.StartsWith(kv.Key + ": CompatShield's copy is on, skipped")));

        SetShield(false, false, false, 0, 0, 0f);
        var offs = Plan.For(on, shield);
        Check("stepaside: with CompatShield's copies off, every entry runs here",
            offs.DamageChain && offs.Gasoline && offs.BlastChain && offs.HardCap && offs.Stakes && offs.SteppedAside.Count == 0);

        SetShield(true, true, true, 0, 0, 0.1f);
        var mixed = Plan.For(on, shield);
        Check("stepaside: entries are weighed one by one (CompatShield's cap off: the cap runs here; its stake cooldown on: stakes stay there)",
            !mixed.DamageChain && !mixed.BlastChain && mixed.HardCap && !mixed.Stakes);

        SetShield(true, true, true, 40, 12, 0.1f);
        var mineOff = Plan.For(new Settings { DamageChainGuard = false, BlastChainCap = false, HardEnemyCap = 0, OverloadingStakeCap = 0, OverloadingStakeCooldown = 0f }, shield);
        Check("stepaside: an entry that is off here logs nothing, whatever CompatShield does",
            !mineOff.DamageChain && !mineOff.HardCap && !mineOff.Stakes && mineOff.SteppedAside.Count == 0);

        Check("stepaside: a CompatShield build without the entry's class (already dropped) doesn't count", !shield.EntryOn("NoSuchEntry", c => true));
        Check("stepaside: a setting that can't be read counts as on (patching twice is worse)", shield.Bool("noSuchField") && shield.Number("noSuchField") > 0);
        Check("stepaside: numbers are read as numbers (int and float fields)", shield.Number("hardEnemyCap") == 40 && Math.Abs(shield.Number("overloadingStakeCooldown") - 0.1) < 1e-6);

        // The real CompatShield, as built: the classes and setting fields this piece looks for are still there, with these types.
        var dll = Environment.GetEnvironmentVariable("HLTEST_COMPATSHIELD") ?? Path.Combine(CompatShieldRepo(), "bin", "Release", "netstandard2.1", "CompatShield.dll");
        if (!File.Exists(dll)) Skip("stepaside real: no built CompatShield.dll at " + dll);
        else using (var md = Cecil.ModuleDefinition.ReadModule(dll)) {
            var patcherType = md.GetType("CompatShield.CompatShieldPatcher");
            Check("stepaside real: the built CompatShield.dll has CompatShield.CompatShieldPatcher", patcherType != null);
            Check("stepaside real: ... and the five entry classes, in namespace CompatShield where CompatShieldCheck looks",
                new[] { "DamageChainGuard", "GasolineChainFix", "BlastChainCap", "HardEnemyCap", "OverloadingStakeLimit" }.All(c => md.GetType("CompatShield." + c) != null));
            bool Field(string type, string name) {
                var f = patcherType?.Fields.FirstOrDefault(x => x.Name == name);
                return f != null && f.IsStatic && f.FieldType.FullName == type;
            }
            Check("stepaside real: CompatShieldPatcher's setting fields are static, with the names and types read here",
                Field("System.Boolean", "damageChainGuard") && Field("System.Boolean", "gasolineFix") && Field("System.Boolean", "blastChainCap")
                && Field("System.Int32", "hardEnemyCap") && Field("System.Int32", "overloadingStakeCap") && Field("System.Single", "overloadingStakeCooldown"));
        }
        var src = Path.Combine(CompatShieldRepo(), "CompatShield.cs");
        if (!File.Exists(src)) { Skip("stepaside real: CompatShield.cs not found at " + src); return; }
        Check("stepaside real: CompatShield ties the Gasoline part to the DamageChainGuard setting", File.ReadAllText(src).Contains("gasolineFix = damageChainGuard = cfg.Bind("));
    }

    // ---------- dispatch: when each limit goes in ----------

    static void DispatchCheck() {
        var logs = new List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var me = typeof(Program).Assembly;
        Patcher.ResetForTest();
        Patcher.Config = new Settings { DamageChainQueueLimit = 77, BlastChainMaxDepth = 9, HardEnemyCap = 33, OverloadingStakeCap = 5, OverloadingStakeCooldown = 0.3f };
        Patcher.ReadCompatShield = () => CompatShieldCheck.From(null);
        Assembly game = null;
        Patcher.Game = () => game;
        Patcher.IsPlugin = a => a == me;
        typeof(HangLimits.Patcher).GetField("harmony", All).SetValue(null, new Harmony("test.dispatch"));

        Patcher.OnAssemblyLoad(typeof(object).Assembly);
        Check("dispatch: a non-plugin load changes nothing", HangLimits.DamageChainGuard.QueueLimit == 256 && logs.Count == 0 && Patcher.GameLimitRuns == 0);
        Patcher.OnAssemblyLoad(me);
        Check("dispatch: a plugin load before the game is loaded changes nothing (and doesn't use up the first-plugin turn)", HangLimits.DamageChainGuard.QueueLimit == 256 && logs.Count == 0
            && Patcher.GameLimitRuns == 0);

        game = me;   // the stand-ins play RoR2 here
        Patcher.OnAssemblyLoad(me);
        foreach (var l in logs) Console.WriteLine("  " + l);
        Check("dispatch: the first plugin load with the game loaded configures and applies the chain guard", HangLimits.DamageChainGuard.QueueLimit == 77
            && logs.Any(l => l.Contains("Damage chain")));
        Check("dispatch: the game limits were dispatched once, and the stake limit not yet", Patcher.GameLimitRuns == 1 && Patcher.StakeLimitRuns == 0);
        Check("dispatch: ... the blast cap", HangLimits.BlastChainCap.MaxDepth == 9);
        Check("dispatch: ... the enemy cap", HangLimits.HardEnemyCap.Cap == 33);
        Check("dispatch: ... and the Gasoline part, last, as in CompatShield", logs.Any(l => l.Contains("Gasoline: chain reactions now run one blast at a time"))
            && logs.FindIndex(l => l.Contains("Gasoline")) > logs.FindIndex(l => l.Contains("Damage chain")));
        Check("dispatch: a failed entry is logged, not thrown", logs.Any(l => l.Contains("Blast chain cap: can't watch run starts, not applied")));
        Check("dispatch: the stake limit waits for EliteReworks", (int)typeof(OverloadingStakeLimit).GetField("cap", All).GetValue(null) == 0);

        HangLimits.DamageChainGuard.ResetForTest();
        int before = logs.Count;
        Patcher.OnAssemblyLoad(me);
        Check("dispatch: later plugin loads don't apply anything again", HangLimits.DamageChainGuard.QueueLimit == 256 && logs.Count == before
            && Patcher.GameLimitRuns == 1);

        var elite = AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName(Patcher.StakeModAssembly), AssemblyBuilderAccess.Run);
        Patcher.OnAssemblyLoad(elite);
        Check("dispatch: EliteReworks' load applies the stake limit with these settings", Patcher.StakeLimitRuns == 1
            && (int)typeof(OverloadingStakeLimit).GetField("cap", All).GetValue(null) == 5
            && Math.Abs((float)typeof(OverloadingStakeLimit).GetField("cooldown", All).GetValue(null) - 0.3f) < 1e-6);
        typeof(OverloadingStakeLimit).GetField("cap", All).SetValue(null, 0);
        Patcher.OnAssemblyLoad(elite);
        Check("dispatch: a second EliteReworks load doesn't dispatch the stake limit again", Patcher.StakeLimitRuns == 1
            && (int)typeof(OverloadingStakeLimit).GetField("cap", All).GetValue(null) == 0);
        Patcher.ResetForTest();
        Patcher.Config = new Settings { OverloadingStakeCap = 0, OverloadingStakeCooldown = 0f };
        Patcher.IsPlugin = a => false;
        Patcher.OnAssemblyLoad(elite);
        Check("dispatch: with both stake settings 0, EliteReworks' load dispatches nothing", Patcher.StakeLimitRuns == 0);

        // With CompatShield's copies on, the first plugin load only says what it left to CompatShield, in order.
        Patcher.ResetForTest();
        HangLimits.DamageChainGuard.ResetForTest();
        Patcher.Game = () => me;
        Patcher.IsPlugin = a => a == me;
        Patcher.ReadCompatShield = () => CompatShieldCheck.From(me);
        SetShield(true, true, true, 40, 12, 0.1f);
        logs.Clear();
        Patcher.OnAssemblyLoad(me);
        foreach (var l in logs) Console.WriteLine("  " + l);
        var order = logs.Select(l => Plan.GameEntries.FirstOrDefault(e => l.Contains("] " + e + ": CompatShield's copy is on"))).Where(e => e != null).ToList();
        Check("dispatch: with CompatShield's copies on, the four skip lines come in order and nothing is applied",
            order.SequenceEqual(Plan.GameEntries) && logs.Count == 4 && HangLimits.DamageChainGuard.QueueLimit == 256);
    }

    // ---------- loadpath: nothing on the assembly-load path touches Unity ----------

    static string Shipped() => Environment.GetEnvironmentVariable("HLTEST_SHIPPED")
        ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\..\bin\Release\netstandard2.1\HangLimits.dll"));

    static IEnumerable<Cil.Instruction> Body(Cecil.MethodDefinition md) => md?.HasBody == true ? md.Body.Instructions : Enumerable.Empty<Cil.Instruction>();

    static bool IsUnity(Cecil.TypeReference t) {
        var ns = t?.Namespace ?? "";
        if (t?.DeclaringType != null) ns = t.DeclaringType.Namespace ?? ns;
        return ns == "UnityEngine" || ns.StartsWith("UnityEngine.");
    }

    // Direct calls only, like CompatShield's check: a delegate made with ldftn (an event handler, a swappable Func) runs later,
    // off the load path. Touching a type's static field runs its static constructor, so those are followed too.
    static List<string> UnityCalls(Cecil.ModuleDefinition m, IEnumerable<Cecil.MethodDefinition> roots, HashSet<Cecil.MethodDefinition> reached) {
        var hits = new List<string>();
        var queue = new Queue<Cecil.MethodDefinition>(roots);
        var typesSeen = new HashSet<Cecil.TypeDefinition>();
        void TypeUsed(Cecil.TypeReference tr) {
            var td = tr as Cecil.TypeDefinition ?? (tr?.Scope == m ? tr.Resolve() : null);
            if (td == null || !typesSeen.Add(td)) return;
            foreach (var c in td.Methods.Where(x => x.IsConstructor && x.IsStatic)) queue.Enqueue(c);
        }
        var codes = new HashSet<Cil.Code> { Cil.Code.Call, Cil.Code.Callvirt, Cil.Code.Newobj,
            Cil.Code.Ldfld, Cil.Code.Ldsfld, Cil.Code.Stfld, Cil.Code.Stsfld, Cil.Code.Ldflda, Cil.Code.Ldsflda };
        while (queue.Count > 0) {
            var md = queue.Dequeue();
            if (md == null || !reached.Add(md)) continue;
            TypeUsed(md.DeclaringType);
            foreach (var ins in Body(md)) {
                if (!codes.Contains(ins.OpCode.Code) || !(ins.Operand is Cecil.MemberReference mr)) continue;
                if (IsUnity(mr.DeclaringType)) hits.Add($"{md.DeclaringType.Name}.{md.Name}: {ins.OpCode} {mr.FullName}");
                var def = ins.Operand as Cecil.MethodDefinition ?? (ins.Operand as Cecil.GenericInstanceMethod)?.ElementMethod as Cecil.MethodDefinition;
                if (def != null) queue.Enqueue(def);
                if (ins.Operand is Cecil.FieldReference fr) TypeUsed(fr.DeclaringType);
            }
        }
        return hits;
    }

    static IEnumerable<Cecil.TypeDefinition> WithNested(Cecil.TypeDefinition t) =>
        t == null ? Enumerable.Empty<Cecil.TypeDefinition>() : new[] { t }.Concat(t.NestedTypes.SelectMany(WithNested));

    static void LoadPathCheck() {
        var path = Shipped();
        if (!File.Exists(path)) { Skip("loadpath: the shipped build is missing at " + path); return; }
        using (var m = Cecil.ModuleDefinition.ReadModule(path)) {
            Cecil.TypeDefinition T(string n) => m.GetType(n);
            // Everything the patcher runs while an assembly loads: its own methods and lambdas, the plan, the settings, the shared helpers.
            var roots = new[] { "HangLimits.Patcher", "HangLimits.Plan", "HangLimits.Settings", "Mentalize.Shared.PluginLoad", "Mentalize.Shared.CompatShieldCheck",
                "Mentalize.Shared.SettingsImport", "Mentalize.Shared.LogOnce" }.SelectMany(n => WithNested(T(n))).SelectMany(t => t.Methods).ToList();
            var reached = new HashSet<Cecil.MethodDefinition>();
            var hits = UnityCalls(m, roots, reached);
            bool Reached(string type, string method) => reached.Any(r => r.DeclaringType.FullName == "HangLimits." + type && r.Name == method);
            Check("loadpath: the walk reaches every entry's Apply and Configure",
                new[] { "DamageChainGuard", "BlastChainCap", "HardEnemyCap", "GasolineChainFix", "OverloadingStakeLimit" }.All(t => Reached(t, "Apply"))
                && Reached("DamageChainGuard", "Configure") && Reached("BlastChainCap", "Configure"));
            foreach (var hit in hits) Console.WriteLine("      unity on the load path: " + hit);
            Check("loadpath: nothing reachable from loading calls into Unity", hits.Count == 0);
            Check("loadpath: run-time code (run start, drains, spawn checks) isn't on the load path",
                !Reached("BlastChainCap", "OnRunStart") && !Reached("HardEnemyCap", "OnRunStart") && !Reached("DamageChainGuard", "Drain") && !Reached("DamageChainGuard", "TickDrain"));
            // The blast cap, enemy cap and stake limit only subscribe at load and patch at the first run start: Harmony.Patch on the load
            // path can run a game type's static constructor, which crashed CompatShield twice. The chain guard and Gasoline part patch
            // HealthComponent and GlobalEventManager at load, as CompatShield always has.
            bool Patches(string type) => Body(T("HangLimits." + type)?.Methods.FirstOrDefault(x => x.Name == "Apply"))
                .Any(i => i.Operand is Cecil.MethodReference r && r.DeclaringType.FullName == "HarmonyLib.Harmony" && r.Name == "Patch");
            Check("loadpath: the blast cap, enemy cap and stake limit don't patch at load", !Patches("BlastChainCap") && !Patches("HardEnemyCap") && !Patches("OverloadingStakeLimit"));
            Check("loadpath: the chain guard and Gasoline part do (the control for that check)", Patches("DamageChainGuard") && Patches("GasolineChainFix"));
            var control = UnityCalls(m, m.Types.SelectMany(WithNested).SelectMany(t => t.Methods), new HashSet<Cecil.MethodDefinition>());
            Check("loadpath: the walk does find Unity calls in run-time code (control)", control.Count > 0);
            Check("loadpath: the build carries the AI disclosure", m.Assembly.CustomAttributes.Any(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value == "AI_Assisted_Creation"));
            Check("loadpath: the patcher contract is there (TargetDLLs, Patch, Finish)", T("HangLimits.Patcher").Properties.Any(p => p.Name == "TargetDLLs")
                && T("HangLimits.Patcher").Methods.Any(x => x.Name == "Patch" && x.IsPublic) && T("HangLimits.Patcher").Methods.Any(x => x.Name == "Finish" && x.IsPublic));
            Check("loadpath: no local folder paths in the build", !File.ReadAllText(path, System.Text.Encoding.ASCII).Contains(@"C:\Users"));
        }
    }
}

// A stand-in for CompatShield's patcher and entry classes, for the step-aside checks.
namespace CompatShield {
    public static class CompatShieldPatcher {
        public static bool damageChainGuard, gasolineFix, blastChainCap;
        public static int hardEnemyCap, overloadingStakeCap;
        public static float overloadingStakeCooldown;
    }
    public static class DamageChainGuard { }
    public static class GasolineChainFix { }
    public static class BlastChainCap { }
    public static class HardEnemyCap { }
    public static class OverloadingStakeLimit { }
}
