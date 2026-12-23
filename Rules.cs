// DoubleConfirmSkip 1.1.0: pure rules (no game memory, no SharpPluginLoader calls), so they can be tested without the game.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DoubleConfirmSkip
{
    // One AskKeys entry: "K" (every text of key K), "K|T" (key K and the text T without digits and spaces) or
    // "K&S" (key K and a text that contains S).
    internal sealed class AskEntry
    {
        internal string Raw;       // as written in DoubleConfirmSkip.json (trimmed)
        internal string Key;       // exe+0x<HEX>
        internal string Full;      // K|T: T
        internal string Contains;  // K&S: S (trimmed)
        internal string Canonical => Full != null ? Key + "|" + Full : Contains != null ? Key + "&" + Contains : Key;
    }

    internal enum YesNoVerdict { Pass, Learn, Auto }

    internal sealed class YesNoDecision
    {
        internal YesNoVerdict Verdict;
        internal string Why;
        internal Learned Learned;  // for Auto: the values to answer with
        internal bool Declined;    // Pass because the player declined it before (a Yes with the hold key learns it)
    }

    internal static class Rules
    {
        // ---------- texts ----------

        // The text part of a prompt's identity: the whole text without digits (ASCII and full width) and white space.
        internal static string Norm(string t)
        {
            var sb = new StringBuilder(t.Length);
            foreach (var c in t) if (!char.IsWhiteSpace(c) && !char.IsDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        // The text without its style tags ("<STYL ...>", "</STYL>", "<CNTR>": from '<' to the next '>'; a '<' without a
        // later '>' is kept), every run of white space (line breaks too) made one space, trimmed.
        internal static string StripTags(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            var sb = new StringBuilder(t.Length);
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == '<')
                {
                    int end = t.IndexOf('>', i + 1);
                    if (end >= 0) { i = end; continue; }
                }
                sb.Append(t[i]);
            }
            return CollapseSpaces(sb.ToString());
        }

        private static string CollapseSpaces(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (var c in s)
            {
                if (char.IsWhiteSpace(c)) { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------- AskKeys ----------

        // "exe+0x<hex>" (prefix in any case, hex digits) -> "exe+0x" + upper-case hex without leading zeros; else null.
        internal static string NormKey(string s)
        {
            if (s == null) return null;
            var t = s.Trim();
            if (!t.StartsWith("exe+0x", StringComparison.OrdinalIgnoreCase)) return null;
            var hex = t.Substring(6);
            if (hex.Length == 0 || hex.Length > 16 || !hex.All(Uri.IsHexDigit)) return null;
            if (!ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return null;
            return $"exe+0x{v:X}";
        }

        internal static AskEntry ParseAskEntry(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var t = s.Trim();
            int bar = t.IndexOf('|');
            if (bar >= 0)
            {
                var k = NormKey(t.Substring(0, bar));
                var full = t.Substring(bar + 1);
                if (k == null || Norm(full).Length == 0) return null;
                return new AskEntry { Raw = t, Key = k, Full = full };
            }
            int amp = t.IndexOf('&');
            if (amp >= 0)
            {
                var k = NormKey(t.Substring(0, amp));
                var part = t.Substring(amp + 1).Trim();
                if (k == null || part.Length == 0) return null;
                return new AskEntry { Raw = t, Key = k, Contains = part };
            }
            var key = NormKey(t);
            return key == null ? null : new AskEntry { Raw = t, Key = key };
        }

        internal static bool AskMatch(AskEntry e, string key, string text)
        {
            if (e == null || key == null || !string.Equals(e.Key, key, StringComparison.Ordinal)) return false;
            text ??= "";
            if (e.Full != null) return string.Equals(Norm(text), Norm(e.Full), StringComparison.Ordinal);
            if (e.Contains != null)
                return text.Contains(e.Contains, StringComparison.Ordinal) || Norm(text).Contains(Norm(e.Contains), StringComparison.Ordinal);
            return true;
        }

        // ---------- BlockWords ----------

        // The block word found in the text (tags stripped, case ignored), or null.
        internal static string BlockWordHit(string text, IEnumerable<string> words)
        {
            if (words == null) return null;
            var plain = StripTags(text ?? "");
            foreach (var w in words)
            {
                if (w == null) continue;
                var ww = CollapseSpaces(w);
                if (ww.Length == 0) continue;
                if (plain.IndexOf(ww, StringComparison.OrdinalIgnoreCase) >= 0) return ww;
            }
            return null;
        }

        // ---------- the yes/no decision (steps 1-8; the hook does step 0: master or part switch off) ----------

        internal static YesNoDecision ClassifyYesNo(bool gameCallable, string mode, string key, string text,
            IReadOnlyList<AskEntry> ask, IReadOnlyList<string> words,
            IReadOnlyDictionary<string, string> declined, IReadOnlyDictionary<string, Learned> learned, bool inferUnlearned)
        {
            text ??= "";
            if (!gameCallable) return Pass("not a game question (no callable inside the exe)");
            if (!string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase)) return Pass("mode is log");
            var never = Keys.NeverWhat(key);
            if (never != null) return Pass($"NEVER AUTO (built-in: {never})");
            if (ask != null)
                foreach (var e in ask)
                    if (AskMatch(e, key, text)) return Pass($"ASK (AskKeys entry {e.Raw})");
            var w = BlockWordHit(text, words);
            if (w != null) return Pass($"BLOCKED (word: {w})");
            string full = key + "|" + Norm(text);
            if (declined != null && declined.ContainsKey(full))
                return new YesNoDecision { Verdict = YesNoVerdict.Pass, Declined = true, Why = "shown (the player declined it before, never learned)" };
            if (learned != null && learned.TryGetValue(full, out var l) && l != null)
                return new YesNoDecision { Verdict = YesNoVerdict.Auto, Learned = l, Why = $"AUTO YES (learned: u={l.U})" };
            if (inferUnlearned && learned != null && learned.Count >= 3)
            {
                var us = learned.Values.Where(v => v != null).Select(v => v.U).Distinct().ToList();
                if (us.Count == 1)
                    return new YesNoDecision { Verdict = YesNoVerdict.Auto, Learned = new Learned { U = us[0] },
                                               Why = $"AUTO YES (inferred from {learned.Count} learned: u={us[0]})" };
            }
            return new YesNoDecision { Verdict = YesNoVerdict.Learn, Why = "shown once to learn" };
        }

        private static YesNoDecision Pass(string why) => new() { Verdict = YesNoVerdict.Pass, Why = why };

        // ---------- quest ticket: why the normal ticket window is used (null = automatic) ----------

        internal static string TicketWhyNormal(bool ready, bool enabled, bool acceptEnabled, bool own, bool join,
            bool acceptOwn, bool acceptJoin, int type, byte isOwn, bool holdDown, string holdSetting, bool pending,
            bool isTicketWindow, long shownImpl, long ringCount)
        {
            if (!ready) return "plugin not ready";
            if (!enabled) return "Enabled (master) is off";
            if (!acceptEnabled) return "AcceptEnabled is off";
            if (!own && !join) return "not one of the two known keys";
            if (own && !acceptOwn) return "AcceptOwn is off";
            if (join && !acceptJoin) return "AcceptJoin is off (join lists and SOS stay normal)";
            if (type != 9) return $"request type {type}, not 9";
            if (own != (isOwn == 1)) return $"isOwn={isOwn} does not match the key";
            if (holdDown) return $"{holdSetting} is held";
            if (pending) return "another automatic ticket is still in progress";
            if (!isTicketWindow) return "the window is not the ticket window";
            // A ticket still shown (its function is cleared when it answers or is closed) or queued: our voucherAvail 0
            // would also reach that ticket (+0x2AC4 belongs to the window), so this one stays normal.
            if (shownImpl != 0 || ringCount != 0) return $"the window still holds another ticket (shown function 0x{shownImpl:X}, queued {ringCount})";
            return null;
        }

        // ---------- retire: why the normal second list is used (null = automatic) ----------

        internal static string RetireWhyNormal(bool ready, bool enabled, bool retireEnabled, bool isStartMenu, bool holdsRetire,
            int mainIdx, bool decideKnown, bool holdDown, string holdSetting)
        {
            if (!ready) return "plugin not ready";
            if (!enabled) return "Enabled (master) is off";
            if (!retireEnabled) return "RetireEnabled is off";
            if (!isStartMenu) return "not the uGUIStartMenu object";
            if (!holdsRetire) return "the second list does not hold the retire items";
            if (mainIdx == -1) return "the second list is not open (sm+0x295C = -1)";
            if (!decideKnown) return "the second list's decide is not the known one";
            if (holdDown) return $"{holdSetting} is held";
            return null;
        }

        // ---------- the hold key at a declined yes/no prompt ----------

        // Does the hold key count for this Yes? down: held now; heldAtOpen: it was held when the prompt appeared;
        // released: let go at least once since then; carried: when the prompt appeared, the key was still held from the
        // prompt before (HoldCarries); freshAgoMs: how long ago a press made after the prompt appeared was last down
        // (-1 = none), at most graceMs (the game may pass the answer on a little after the click).
        // A carried hold has no such grace: letting go before the Yes is how a player leaves this prompt out.
        internal static bool HoldCounts(bool down, bool heldAtOpen, bool released, bool carried, long freshAgoMs, long graceMs)
        {
            if (down && (!heldAtOpen || released)) return true;
            if (down && carried) return true;
            return freshAgoMs >= 0 && freshAgoMs <= graceMs;
        }

        // Does a hold that counted for one prompt still count for the prompt that opens now? Only while the key was never
        // let go, and only for a prompt that really follows: soon after the answer, and before the hunter walked (the key
        // is often the sprint key).
        internal const long HoldCarryMs = 10000;

        internal static bool HoldCarries(bool down, long sinceAnswerMs, double walkedSince, double walkLimit) =>
            down && sinceAnswerMs >= 0 && sinceAnswerMs <= HoldCarryMs && walkedSince < walkLimit;

        // ---------- settings ----------

        // HoldKeyForNormal -> virtual key code (0 = no key). Unknown names fall back to Shift.
        internal static int ParseKey(string s, out string note)
        {
            note = "";
            if (string.IsNullOrWhiteSpace(s)) { note = "no key"; return 0; }
            var t = s.Trim();
            switch (t.ToLowerInvariant())
            {
                case "none": case "off": note = "no key"; return 0;
                case "shift": note = "VK 0x10"; return 0x10;
                case "lshift": case "leftshift": note = "VK 0xA0"; return 0xA0;
                case "rshift": case "rightshift": note = "VK 0xA1"; return 0xA1;
                case "ctrl": case "control": note = "VK 0x11"; return 0x11;
                case "lctrl": case "leftctrl": note = "VK 0xA2"; return 0xA2;
                case "rctrl": case "rightctrl": note = "VK 0xA3"; return 0xA3;
                case "alt": note = "VK 0x12"; return 0x12;
                case "space": note = "VK 0x20"; return 0x20;
                case "tab": note = "VK 0x09"; return 0x09;
                case "capslock": note = "VK 0x14"; return 0x14;
            }
            if (t.Length == 1 && char.IsAsciiLetterOrDigit(t[0])) { int v = char.ToUpperInvariant(t[0]); note = $"VK 0x{v:X2}"; return v; }
            if (t.Length >= 2 && (t[0] == 'F' || t[0] == 'f') && int.TryParse(t.Substring(1), out var fn) && fn >= 1 && fn <= 24) { note = $"VK 0x{0x6F + fn:X2}"; return 0x6F + fn; }
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(t.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out var hx) && hx > 0 && hx < 256)
            { note = $"VK 0x{hx:X2}"; return hx; }
            note = "UNKNOWN name, Shift (VK 0x10) is used";
            return 0x10;
        }

        internal static string ParseLanguage(string s) =>
            string.Equals(s?.Trim(), "ja", StringComparison.OrdinalIgnoreCase) ? "ja" : "en";

        // Brings a config read from DoubleConfirmSkip.json up to version 5 (what changed is described in note).
        internal static void UpgradeConfig(Config c, out string note)
        {
            var d = new Config();
            // a file without "Version" keeps the class default "5" when read: it counts as an older file
            var v = c.FromFile && !c.VersionInFile ? "" : (c.Version ?? "").Trim();
            var parts = new List<string>();
            if (v == "5")
            {
                parts.Add("version 5");
            }
            else if (v == "4" || v == "3")
            {
                // 0.2.1 ("4") / 0.2.0 ("3"): Enabled becomes the master switch; the yes/no settings are kept.
                c.YesNoEnabled = true;
                c.BlockWords ??= new List<string>(d.BlockWords);
                var added = new List<string>();
                if (v == "3")
                    foreach (var w in Keys.BlockWordsJa) if (!c.BlockWords.Contains(w)) { c.BlockWords.Add(w); added.Add(w); }
                foreach (var w in Keys.BlockWordsEn) if (!c.BlockWords.Contains(w)) { c.BlockWords.Add(w); added.Add(w); }
                // AskKeys did not exist: the defaults, then the old BlockKeys that are not built in already
                c.AskKeys = new List<string>(Keys.AskDefaults);
                var have = new HashSet<string>(c.AskKeys.Select(ParseAskEntry).Where(e => e != null).Select(e => e.Canonical), StringComparer.Ordinal);
                var moved = new List<string>();
                var skipped = new List<string>();
                foreach (var k in c.BlockKeys ?? new List<string>())
                {
                    var e = ParseAskEntry(k);
                    if (e == null) { skipped.Add($"{k} (not understood)"); continue; }
                    if (Keys.NeverWhat(e.Key) != null) { skipped.Add($"{k} (built in: always shown)"); continue; }
                    if (!have.Add(e.Canonical)) continue;
                    c.AskKeys.Add(e.Canonical);
                    moved.Add(e.Canonical);
                }
                // 0.2.x only had Japanese texts and always wrote its log
                c.Language = "ja";
                c.WriteLog = true;
                // the quest ticket and retire settings are this version's defaults
                c.AcceptEnabled = d.AcceptEnabled; c.AcceptOwn = d.AcceptOwn; c.AcceptJoin = d.AcceptJoin;
                c.AcceptDelayFrames = d.AcceptDelayFrames; c.AcceptChat = d.AcceptChat;
                c.RetireEnabled = d.RetireEnabled;
                parts.Add($"upgraded from version {v} ({(v == "4" ? "0.2.1" : "0.2.0")}): Enabled kept as the master switch, YesNoEnabled=true, " +
                          $"Language=ja, WriteLog=true, AskKeys=defaults" + (moved.Count > 0 ? " + BlockKeys [" + string.Join(", ", moved) + "]" : "") +
                          (skipped.Count > 0 ? ", BlockKeys not taken [" + string.Join(", ", skipped) + "]" : "") +
                          (added.Count > 0 ? ", block words added [" + string.Join("/", added) + "]" : "") +
                          ", quest ticket and retire settings = defaults");
            }
            else
            {
                // an older or unknown file: this version's defaults for the yes/no lists, Enabled kept
                c.Mode = d.Mode;
                c.AskKeys = new List<string>(d.AskKeys);
                c.BlockWords = new List<string>(d.BlockWords);
                c.InferUnlearned = d.InferUnlearned;
                parts.Add($"older file ({(v.Length == 0 ? "no Version" : $"version \"{v}\"")}): Mode, AskKeys, BlockWords, InferUnlearned set to the defaults, Enabled kept");
            }
            c.BlockKeys = null;
            if (c.AskKeys == null) { c.AskKeys = new List<string>(d.AskKeys); parts.Add("AskKeys was null: defaults"); }
            if (c.BlockWords == null) { c.BlockWords = new List<string>(d.BlockWords); parts.Add("BlockWords was null: defaults"); }
            if (c.Mode == null) { c.Mode = d.Mode; parts.Add("Mode was null: auto"); }
            c.Language = ParseLanguage(c.Language);
            c.Version = d.Version;
            c.Name ??= d.Name;
            note = string.Join("; ", parts);
        }
    }
}
