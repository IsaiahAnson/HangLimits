// Hang Limits settings: BepInEx\config\Mentalize.HangLimits.cfg. AI disclosure: written with Claude (Anthropic) under the
// author's direction.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using Mentalize.Shared;

namespace HangLimits
{
    /// <summary>
    /// The piece's settings. Keys match CompatShield's, so its first launch can copy them from local.compatshield.cfg. Sections
    /// are numbered because BepInEx sorts them by name. Only the host needs any of these: damage, blasts and spawns run there.
    /// </summary>
    public sealed class Settings
    {
        public const string FileName = "Mentalize.HangLimits.cfg";
        public const string Chains = "1. Kill chains", Blasts = "2. Blast chains", Enemies = "3. Enemy count", Stakes = "4. Overloading stakes";

        public bool DamageChainGuard = true;
        public int DamageChainQueueLimit = global::HangLimits.DamageChainGuard.DefaultQueueLimit;
        public float DamageChainDrainMs = global::HangLimits.DamageChainGuard.DefaultDrainMs;
        public bool BlastChainCap = true;
        public int BlastChainMaxDepth = global::HangLimits.BlastChainCap.DefaultMaxDepth;
        public float BlastChainBudgetMs = global::HangLimits.BlastChainCap.DefaultBudgetMs;
        public int HardEnemyCap = 80;
        public int OverloadingStakeCap = 12;
        public float OverloadingStakeCooldown = 0.1f;

        public sealed class Entry
        {
            public string Section, Key, Description;
            public object Default;
        }

        static Entry E(string section, string key, object value, string description) =>
            new Entry { Section = section, Key = key, Default = value, Description = description };

        /// <summary>Every setting, in file order. The harness checks the file, the import and the summary against this list.</summary>
        public static readonly Entry[] All =
        {
            E(Chains, "DamageChainGuard", true,
                "Stops kill chains overflowing the stack and closing the game. Hits nested more than 3 deep, and Gasoline blasts set off " +
                "inside another Gasoline blast, wait in line and run after the outer hit. A huge chain is spread over later physics ticks " +
                "instead of freezing the game. Host only."),
            E(Chains, "DamageChainQueueLimit", global::HangLimits.DamageChainGuard.DefaultQueueLimit,
                "Goes with DamageChainGuard. How many hits from a chain may wait in line at once. Past this, hits nested more than 3 deep " +
                "are dropped; direct hits and the first 3 links always land. Host only."),
            E(Chains, "DamageChainDrainMs", global::HangLimits.DamageChainGuard.DefaultDrainMs,
                "Goes with DamageChainGuard. Milliseconds of waiting hits that may run per physics tick, so a huge chain lands over a few " +
                "seconds instead of freezing the game. 0 = no limit, the whole line runs in one frame. Host only."),
            E(Blasts, "BlastChainCap", true,
                "Stops item combos with exploding on-hit effects (such as Marwan's Ash and Fire Shield) from hanging the game. A blast set " +
                "off inside other blasts stops firing at BlastChainMaxDepth, at 32 nested blasts per chain, or past a 2 second hard ceiling. " +
                "A blast that isn't inside another one always fires. Host only."),
            E(Blasts, "BlastChainMaxDepth", global::HangLimits.BlastChainCap.DefaultMaxDepth,
                "Goes with BlastChainCap. How many blasts may run inside each other at once. A deeper one deals no damage and sets off " +
                "nothing. Minimum 1. Host only."),
            E(Blasts, "BlastChainBudgetMs", global::HangLimits.BlastChainCap.DefaultBudgetMs,
                "Goes with BlastChainCap. Kept for config compatibility; currently superseded by the 32-blast per-chain count cap, " +
                "which triggers before this timer is checked. A 2 second hard ceiling still applies. Host only."),
            E(Enemies, "HardEnemyCap", 80,
                "The most hostile characters alive at once (a body with a live master). Unlike the game's own team limit, this also stops " +
                "summons that skip that limit, such as death effects, clones and other mods' minions, which can otherwise multiply until " +
                "the game hangs. Projectiles don't count. Bosses and scripted boss parts still spawn. It only stops new spawns; nothing " +
                "already alive is removed. 0 = off. Host only."),
            E(Stakes, "OverloadingStakeCap", 12,
                "Most live Overloading stakes (EliteReworks) per owner at once. 0 = no cap. Does nothing without EliteReworks. Host only."),
            E(Stakes, "OverloadingStakeCooldown", 0.1f,
                "Shortest time between Overloading stakes from one owner, in seconds. 0 = no gap. Does nothing without EliteReworks. Host only."),
        };

        public static Settings Defaults() => new Settings();

        public bool StakesOn => OverloadingStakeCap > 0 || OverloadingStakeCooldown > 0f;
        public bool AnyOn => DamageChainGuard || BlastChainCap || HardEnemyCap > 0 || StakesOn;

        /// <summary>
        /// Reads the settings file, creating it with the defaults if it's missing. On that first launch the values come from
        /// CompatShield's local.compatshield.cfg where it has them; later launches never read that file again. Says what happened
        /// through <paramref name="log"/>, and anything the player should look at through <paramref name="warn"/> (default: log).
        /// </summary>
        public static Settings Load(string configDir, Action<string> log, Action<string> warn = null)
        {
            warn = warn ?? log;
            var path = Path.Combine(configDir, FileName);
            bool firstLaunch = !File.Exists(path);
            var oldPath = Path.Combine(configDir, SettingsImport.OldFileName);
            var imported = new Dictionary<string, string>();
            if (firstLaunch)
            {
                imported = SettingsImport.Read(oldPath, All.Select(e => e.Key), out bool oldUnreadable);
                if (oldUnreadable)
                {
                    // Write nothing, so the next launch is a first launch again and tries the copy again.
                    warn($"First launch: {SettingsImport.OldFileName} is there but couldn't be read, so every limit uses its default " +
                         $"this time. {FileName} isn't written yet; the copy is tried again next launch");
                    return Defaults();
                }
            }

            var file = new ConfigFile(path, true);
            var s = new Settings();
            var copied = new Dictionary<string, string>();
            var unreadable = new List<string>();
            foreach (var e in All)
            {
                var entry = Bind(file, e);
                if (imported.TryGetValue(e.Key, out var raw))
                {
                    object value = null;
                    try { value = TomlTypeConverter.ConvertToValue(raw, entry.SettingType); }
                    catch (Exception) { }
                    if (value != null)
                    {
                        entry.BoxedValue = value;
                        copied[e.Key] = entry.GetSerializedValue();
                    }
                    else unreadable.Add(e.Key + " = " + raw);
                }
                typeof(Settings).GetField(e.Key).SetValue(s, entry.BoxedValue);
            }
            file.Save();

            if (firstLaunch)
            {
                if (copied.Count > 0)
                    log($"First launch: copied {copied.Count} of {All.Length} settings from {SettingsImport.OldFileName}: " +
                        SettingsImport.Describe(copied, All.Select(e => e.Key)));
                else if (!File.Exists(oldPath))
                    log($"First launch: no {SettingsImport.OldFileName} to copy from, so every limit starts at its default");
                else if (unreadable.Count == 0)
                    log($"First launch: {SettingsImport.OldFileName} has none of these settings, so every limit starts at its default");
                if (unreadable.Count > 0)
                    warn($"First launch: {unreadable.Count} value(s) in {SettingsImport.OldFileName} couldn't be read and kept their default: " +
                         string.Join(", ", unreadable));
                // Every limit is on by default, so one that is off now came over off. Turning a limit off in CompatShield's file
                // before this first launch, to hand it over, would leave it off in both.
                var off = s.OffLimits();
                if (off.Count > 0)
                    warn($"First launch: {string.Join(", ", off)} came over off from {SettingsImport.OldFileName}. If that was to hand " +
                         $"{(off.Count == 1 ? "it" : "them")} to Hang Limits, turn {(off.Count == 1 ? "it" : "them")} back on in {FileName}");
            }
            return s;
        }

        /// <summary>The limits that are off, by the setting that turns each one on.</summary>
        public List<string> OffLimits()
        {
            var off = new List<string>();
            if (!DamageChainGuard) off.Add("DamageChainGuard");
            if (!BlastChainCap) off.Add("BlastChainCap");
            if (HardEnemyCap <= 0) off.Add("HardEnemyCap");
            if (!StakesOn) off.Add("OverloadingStakeCap/OverloadingStakeCooldown");
            return off;
        }

        static ConfigEntryBase Bind(ConfigFile file, Entry e)
        {
            switch (e.Default)
            {
                case bool b: return file.Bind(e.Section, e.Key, b, e.Description);
                case int i: return file.Bind(e.Section, e.Key, i, e.Description);
                case float f: return file.Bind(e.Section, e.Key, f, e.Description);
                default: throw new NotSupportedException(e.Key + " has a default of type " + e.Default?.GetType().Name);
            }
        }

        /// <summary>The one line the log gets at launch.</summary>
        public string Summary()
        {
            var c = CultureInfo.InvariantCulture;
            var parts = new List<string>
            {
                "DamageChainGuard " + (DamageChainGuard
                    ? string.Format(c, "on (at most {0} hits waiting, {1} ms of them per physics tick)", DamageChainQueueLimit, DamageChainDrainMs)
                    : "off"),
                "BlastChainCap " + (BlastChainCap ? string.Format(c, "on (depth {0}, {1} ms)", BlastChainMaxDepth, BlastChainBudgetMs) : "off"),
                "HardEnemyCap " + (HardEnemyCap > 0 ? HardEnemyCap.ToString(c) : "off"),
                "Overloading stakes " + (StakesOn
                    ? string.Format(c, "{0} per owner, {1} s apart", OverloadingStakeCap > 0 ? OverloadingStakeCap.ToString(c) : "no cap", OverloadingStakeCooldown)
                    : "off"),
            };
            return "Settings: " + string.Join(", ", parts) + ". Only the host needs these.";
        }
    }
}
