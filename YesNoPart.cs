// DoubleConfirmSkip 1.1.0, yes/no part.
//
// The game shows every Yes/No question through sMhGUI::DisplayYesNoDialog(sMhGUI*, request*) at RVA 0x1AE2050
// (SharpPluginLoader: "Gui:DisplayYesNoDialog"). The request (0x90 bytes, copied by the game) holds the text at +0x08,
// a kind at +0x3C and the answer as an MSVC std::function<void(unsigned, int)>: inline storage +0x48..+0x87 and the
// pointer to the callable at +0x80. The callable's vtable: [0] copy(where), [1] move(where), [2] call(unsigned*, int*),
// [3] target type, [4] delete(bool deallocate), [5] get. Answer 0 = Yes, 1 = No, 2 = Cancel (SharpPluginLoader's
// DialogResult, CMFM's Default answer).
//
// A question is identified by its callable's vtable (the key, an exe offset) AND its full text without digits and white
// space. For each question, in this order (Rules.ClassifyYesNo; the master switch and YesNoEnabled are read first):
//   never-auto key (Keys.NeverAuto: save data, options reset, character / Palico re-creation) -> shown, nothing recorded;
//   AskKeys entry matches                                    -> shown, nothing recorded;
//   text contains a BlockWords entry (tags stripped)          -> shown, nothing recorded;
//   the player answered it No or Cancel once (declined file)  -> shown; with a hold key set (HoldKeyForNormal) it is
//            wrapped like a new one, and a Yes with that key pressed after the prompt appeared takes it out of the declined
//            file and learns it. A key already held when it appeared does not count (sprinting, the quest ticket), except
//            one still held from the prompt just before it, where it counted (1.1.0; see Hold);
//   learned (answered Yes once with this plugin)              -> NOT shown; on a later frame the plugin calls the
//            question's own answer with Yes, using the "unsigned" value the game used when the player answered it;
//   new      -> shown once. The answer is wrapped (like SharpPluginLoader's own dialogs do) so that when the player
//            answers, the plugin records the values the game passes, then passes the answer on unchanged.
// What was learned is kept in DoubleConfirmSkip_learned.json, what was declined in DoubleConfirmSkip_declined.json.
// Mode "log": nothing is changed, questions are only recorded.
//
// Safety: hooked only on build 421810 (PE timestamp 0x66D13CB6) with the known 29 start bytes; every read goes through
// ReadProcessMemory; managed code reached from the game is wrapped in try/catch; the original is always called for
// questions that are shown.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Memory;

namespace DoubleConfirmSkip
{
    internal sealed unsafe class YesNoPart : Part
    {
        internal const long Rva = 0x1AE2050;
        internal const uint Stamp421810 = 0x66D13CB6;
        internal static readonly byte[] Start =
        {
            0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x7C, 0x24, 0x10, 0x55, 0x48, 0x8D, 0xAC, 0x24, 0xE0,
            0xFE, 0xFF, 0xFF, 0x48, 0x81, 0xEC, 0x20, 0x02, 0x00, 0x00, 0x48, 0x8B, 0xF9,
        };

        internal static YesNoPart Instance;   // for the wrapper's entry points

        internal YesNoPart(Plugin owner) : base(owner, "yn") { }

        internal override bool SwitchOn { get { var c = Cfg; return c != null && c.YesNoEnabled; } }

        // ---------- startup check ----------
        internal long RepoAddress;   // what SharpPluginLoader's address list says (log only)

        internal override bool Verify(long exe, StringBuilder sb, out bool reloaded)
        {
            Failed.Clear();
            reloaded = false;
            var head = new byte[Start.Length];
            bool same = exe != 0 && Mem.ReadBytes(exe + Rva, head) && head.AsSpan().SequenceEqual(Start);
            if (!same && (head[0] == 0xE9 || head[0] == 0xFF)) reloaded = true;
            Line(sb, $"\n      DisplayYesNoDialog exe+0x{Rva:X}: {(same ? "ok" : "DIFFERENT " + BitConverter.ToString(head))}", same, "DisplayYesNoDialog start bytes");
            return same;
        }

        // ---------- hook ----------
        private Hook<Plugin.DisplayYesNoDialogFn> _hook;
        private Plugin.DisplayYesNoDialogFn _hookFn;
        private volatile Plugin.DisplayYesNoDialogFn _original;
        [ThreadStatic] private static bool _inHook;

        protected override void CreateHooks()
        {
            Instance = this;
            // the wrapper's functions (static, callable from the game)
            _fnCopy = (nint)(delegate* unmanaged<nint, nint, nint>)&WrapCopy;
            _fnCall = (nint)(delegate* unmanaged<nint, nint, nint, void>)&WrapCall;
            _fnDelete = (nint)(delegate* unmanaged<nint, byte, void>)&WrapDelete;
            _hookFn = OnDialog;
            var h = Plugin.CreateHook(Tag, Env.Exe + Rva, _hookFn);
            _hook = h;
            if (h != null) _original = h.Original;
            Activate(h, "DisplayYesNoDialog hook");
        }

        protected override void DisableHooks() => TryDisable(_hook);

        internal override void LogPending()
        {
            int q, r;
            lock (Owner._lock) { q = _queue.Count; r = _recs.Count; }
            W($"unload (automatic answers still waiting: {q}, questions still open: {r}; they are left as they are)");
        }

        private nint CallOriginal(nint gui, nint request, nint a3, nint a4)
        {
            var o = _original;
            if (o == null)
            {
                var sw = Stopwatch.StartNew();
                while ((o = _original) == null && sw.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                if (o == null) { W("original function not available, question skipped"); return 0; }
            }
            return o(gui, request, a3, a4);
        }

        // ---------- learned and declined questions ----------
        private Dictionary<string, Learned> _learned = new();
        private Dictionary<string, string> _declined = new();
        private string LearnedPath => Env.OwnDir == null ? null : Path.Combine(Env.OwnDir, "DoubleConfirmSkip_learned.json");
        private string DeclinedPath => Env.OwnDir == null ? null : Path.Combine(Env.OwnDir, "DoubleConfirmSkip_declined.json");
        private static readonly JsonSerializerOptions FileJson = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        internal int LearnedCount { get { lock (Owner._lock) return _learned.Count; } }
        internal int DeclinedCount { get { lock (Owner._lock) return _declined.Count; } }

        internal void LoadFiles()
        {
            try
            {
                var p = LearnedPath;
                Dictionary<string, Learned> l = new();
                if (p != null && File.Exists(p))
                    l = JsonSerializer.Deserialize<Dictionary<string, Learned>>(File.ReadAllText(p, Encoding.UTF8)) ?? new();
                var old = l.Keys.Where(k => !k.Contains('|')).ToList();
                foreach (var k in old) { W($"learned entry {k} is in the old form (no text), dropped: it is shown once again"); l.Remove(k); }
                lock (Owner._lock) _learned = l;
                if (old.Count > 0) SaveLearned();
            }
            catch (Exception e) { W($"could not read the learned file, starting empty: {e.Message}"); lock (Owner._lock) _learned = new(); }
            try
            {
                var p = DeclinedPath;
                Dictionary<string, string> d = new();
                if (p != null && File.Exists(p))
                    d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(p, Encoding.UTF8)) ?? new();
                lock (Owner._lock) _declined = d;
            }
            catch (Exception e) { W($"could not read the declined file, starting empty: {e.Message}"); lock (Owner._lock) _declined = new(); }
        }

        private void SaveLearned()
        {
            try
            {
                var p = LearnedPath;
                if (p == null) return;
                string json;
                lock (Owner._lock) json = JsonSerializer.Serialize(_learned, FileJson);
                File.WriteAllText(p + ".tmp", json, new UTF8Encoding(false));
                File.Move(p + ".tmp", p, true);
            }
            catch (Exception e) { W($"could not write the learned file: {e.Message}"); }
        }

        private void SaveDeclined()
        {
            try
            {
                var p = DeclinedPath;
                if (p == null) return;
                string json;
                lock (Owner._lock) json = JsonSerializer.Serialize(_declined, FileJson);
                File.WriteAllText(p + ".tmp", json, new UTF8Encoding(false));
                File.Move(p + ".tmp", p, true);
            }
            catch (Exception e) { W($"could not write the declined file: {e.Message}"); }
        }

        // for the log header
        internal string LearnedSummary()
        {
            lock (Owner._lock)
                return $"learned={_learned.Count} [{string.Join(", ", _learned.Select(kv => $"{kv.Key} u={kv.Value?.U}"))}]; " +
                       $"declined={_declined.Count} [{string.Join(", ", _declined.Keys)}]";
        }

        // learned entries that never apply now because the never list or AskKeys shows them (they are kept)
        internal List<string> LearnedOverridden(IReadOnlyList<AskEntry> ask)
        {
            var list = new List<string>();
            lock (Owner._lock)
            {
                foreach (var k in _learned.Keys)
                {
                    int bar = k.IndexOf('|');
                    if (bar < 0) continue;
                    string key = k.Substring(0, bar), text = k.Substring(bar + 1);
                    var never = Keys.NeverWhat(key);
                    if (never != null) { list.Add($"{k} (never: {never})"); continue; }
                    var e = ask?.FirstOrDefault(a => Rules.AskMatch(a, key, text));
                    if (e != null) list.Add($"{k} (AskKeys entry {e.Raw})");
                }
            }
            return list;
        }

        // ---------- per question ----------
        private int _count;
        private long _lastMs;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly HashSet<string> _dumped = new();
        private int _threadLogged, _answerThreadLogged;

        private nint OnDialog(nint gui, nint request, nint a3, nint a4)
        {
            if (_inHook) return CallOriginal(gui, request, a3, a4);
            var act = YesNoVerdict.Pass;
            Rec rec = null;
            _inHook = true;
            try
            {
                var c = Cfg;
                // step 0: master switch and YesNoEnabled, read live; off = pass through at once, no read, no log line
                if (c != null && c.Enabled && c.YesNoEnabled)
                {
                    if (Interlocked.Exchange(ref _threadLogged, 1) == 0)
                        W($"first DisplayYesNoDialog call on thread {Mem.GetCurrentThreadId()}");
                    act = Decide(gui, request, c, out rec);
                    if (act == YesNoVerdict.Auto)
                    {
                        // the question is answered on a later frame (RunQueue) and not shown now
                        lock (Owner._lock) _queue.Add(rec);
                        // like the "remembered" line, it would come right before the menu or loading screen the Yes starts
                        // (1.0.1: for the reward screen's sell prompt only when it is really answered, see RunQueue)
                        if (c.ChatOnAuto && Mem.P(rec.Copy) != Env.Exe + RewardSellVtRva)
                            Owner.Chat.Defer(Texts.Get("yn.auto", Env.En, "text", ChatText(rec.Text, rec.Key)));
                    }
                }
            }
            catch (Exception e)
            {
                bool queued = false;
                try { if (rec != null) lock (Owner._lock) queued = _queue.Contains(rec); } catch { }
                if (!queued)
                {
                    act = YesNoVerdict.Pass;
                    try { if (rec != null) Release(rec); } catch { }
                    rec = null;
                }
                try { Error($"error while deciding, question {(queued ? "answered automatically" : "shown")}: {e.GetType().Name}: {e.Message}"); } catch { }
            }
            finally { _inHook = false; }

            if (act == YesNoVerdict.Auto) return 0; // the function returns nothing; callers do not read RAX
            if (act == YesNoVerdict.Learn && rec != null)
            {
                bool wrapped = false;
                try { wrapped = Wrap(request, rec); }
                catch (Exception e) { try { Error($"error while wrapping, question shown unchanged: {e.Message}"); } catch { } }
                if (!wrapped) { try { Release(rec); } catch { } }
                var ret = CallOriginal(gui, request, a3, a4);
                if (wrapped)
                {
                    try { Unwrap(request, rec); }
                    catch (Exception e) { try { Error($"error while unwrapping: {e.Message}"); } catch { } }
                }
                return ret;
            }
            return CallOriginal(gui, request, a3, a4);
        }

        private sealed class Rec
        {
            public long Id; public string Key, Full, Text; public int Kind;
            public nint Buf, Copy;     // our own copy of the game's answer callable
            public byte[] Saved;       // the request's std::function bytes, put back after the call
            public bool Done;
            public uint U;             // for automatic answers
            public long Frame;
            public bool Wrapped;       // shown with our wrapper (a new or a declined prompt), not an automatic answer
            public bool WasDeclined;   // a declined prompt, wrapped for a Yes with the hold key
            // the hold key: only a press after the prompt appeared counts (a Shift still held for sprinting or from the quest
            // ticket must not learn a declined prompt), or one carried over from the prompt before. Read when it opens,
            // then every frame (WatchHoldKey). Kept for new prompts too: a press there carries over to the next prompt.
            public bool HeldAtOpen, ReleasedSinceOpen, Carried;
            public long FreshDownMs;   // the last frame the key was down after the prompt appeared (0 = never)
        }

        private YesNoVerdict Decide(long gui, long req, Config c, out Rec rec)
        {
            rec = null;
            long now = _clock.ElapsedMilliseconds;
            long gap = _lastMs == 0 ? -1 : now - _lastMs;
            _lastMs = now;
            int n = Interlocked.Increment(ref _count);

            string text = Mem.ReadText(Mem.P(req + 0x08), 1024);
            Mem.R(req + 0x3C, out int kind);
            long impl = Mem.P(req + 0x80);
            long vt = impl == 0 ? 0 : Mem.P(impl);
            string key = Env.InExe(vt) ? $"exe+0x{vt - Env.Exe:X}" : $"outside exe 0x{vt:X}";
            string full = key + "|" + Rules.Norm(text);
            string flat = text.Replace("\r", "\\r").Replace("\n", "\\n");
            string head = $"QUESTION #{n} key={key} kind={kind} stage={Stage()} thread={Mem.GetCurrentThreadId()} " +
                          $"{(gap < 0 ? "first" : gap + " ms after the previous")}: {flat}";

            bool firstSight;
            lock (Owner._lock) firstSight = _dumped.Add(key);
            if (firstSight)
            {
                var slots = new StringBuilder();
                for (int i = 0; i < 6; i++) slots.Append(i == 0 ? "" : " ").Append($"[{i}]{Env.Where(Mem.P(vt + i * 8))}");
                head += $"\n    gui=0x{gui:X} request=0x{req:X} callback=0x{impl:X}{(impl == req + 0x48 ? " (= request+0x48)" : "")} slots: {slots}" +
                        $"\n    request bytes: {Mem.Hex(req, 0x90)}";
            }

            YesNoDecision d;
            lock (Owner._lock)
                d = Rules.ClassifyYesNo(impl != 0 && Env.InExe(vt), c.Mode, key, text, Owner.Ask, Owner.Words,
                                        _declined, _learned, c.InferUnlearned);
            var act = d.Verdict;
            string why = d.Why;

            if (act == YesNoVerdict.Auto)
            {
                rec = MakeCopy(impl, key, text, kind);
                if (rec == null) { act = YesNoVerdict.Pass; why = "could not copy the answer, shown"; }
                else { rec.Full = full; rec.U = d.Learned.U; rec.Frame = Frame; }
            }
            else if (act == YesNoVerdict.Learn)
            {
                rec = MakeCopy(impl, key, text, kind);
                if (rec == null) { act = YesNoVerdict.Pass; why = "could not copy the answer, shown without learning"; }
                else { rec.Full = full; ReadHoldAtOpen(rec); }
            }
            else if (d.Declined && Env.HoldVk > 0)
            {
                // declined before: shown as always, but wrapped, so that a Yes with the hold key held learns it after all
                var copy = MakeCopy(impl, key, text, kind);
                if (copy != null)
                {
                    rec = copy; rec.Full = full; rec.WasDeclined = true;
                    ReadHoldAtOpen(rec);
                    act = YesNoVerdict.Learn;
                    why += $"; a Yes with {Env.HoldName} pressed after it appeared learns it" +
                           (rec.Carried ? $" ({Env.HoldName} is still held from the prompt before: that counts too)"
                                        : rec.HeldAtOpen ? $" ({Env.HoldName} is held now)" : "");
                }
            }
            W(head + "\n    -> " + why);
            return act;
        }

        private static string FirstLine(string t)
        {
            var s = (t ?? "").Replace("\r", "");
            int i = s.IndexOf('\n');
            s = i >= 0 ? s.Substring(0, i) : s;
            int tag = s.IndexOf('<');
            return tag >= 0 ? s.Substring(0, tag) : s;
        }

        // The prompt in a chat line: the whole text without its style tags, line breaks as spaces (so a warning on a later
        // line, as on the smithy upgrade that cannot be rolled back, is kept as far as it fits), at most ChatWidth wide: an ASCII character
        // counts 1 and any other 2, so about 26 Japanese or 52 English characters (a longer line could not be read before the
        // chat faded). A cut text ends in ASCII dots (the chat font of an English game may lack other marks); the key when
        // no text is left.
        internal const int ChatWidth = 52;

        internal static string ChatText(string text, string key)
        {
            var s = NoticeText(text, key);
            if (Width(s) <= ChatWidth) return s;
            int w = 0, i = 0;
            while (i < s.Length)
            {
                int step = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                int cw = s[i] < 0x80 ? 1 : 2;
                if (w + cw > ChatWidth - 3) break;
                w += cw; i += step;
            }
            return s.Substring(0, i).TrimEnd() + "...";
        }

        private static int Width(string s)
        {
            int w = 0;
            foreach (char ch in s) if (!char.IsLowSurrogate(ch)) w += ch < 0x80 ? 1 : 2;
            return w;
        }

        // the same, not cut (kept in Learned.Notice; StripTags of it gives it back unchanged)
        internal static string NoticeText(string text, string key)
        {
            var s = Rules.StripTags(text ?? "");
            return s.Length == 0 ? key ?? "" : s;
        }

        // the "remembered" lines say "from now on it is answered Yes": only true while the part answers learned prompts
        internal bool LearnedLinesTrue()
        {
            var c = Cfg;
            return c != null && c.Enabled && c.YesNoEnabled && string.Equals(c.Mode, "auto", StringComparison.OrdinalIgnoreCase);
        }

        // ---------- declined prompts: how to have them learned ----------
        private readonly HashSet<string> _hinted = new();

        // the line that tells how to have a declined prompt learned (waits until the hunter walks), once per prompt and
        // session: after the first No or Cancel, or after a later Yes without the hold key
        private void DeclinedHint(Rec r, string full)
        {
            var c = Cfg;
            if (c == null || !c.ChatOnLearn) return;
            lock (Owner._lock) if (_hinted.Contains(full)) return;
            string text = ChatText(r.Text, r.Key);
            string line = Env.HoldVk > 0 ? Texts.Get("yn.declined.key", Env.En, "key", Env.HoldName, "text", text)
                                         : Texts.Get("yn.declined.nokey", Env.En, "text", text);
            // marked only when it was queued, so that a later Yes can try again; ChatOut drops it if the prompt is no
            // longer declined when the line is due
            if (Owner.Chat.Defer(line, null, full)) { lock (Owner._lock) _hinted.Add(full); }
            else W("the line on how to have it learned was not queued (8 lines are already waiting)");
        }

        // ---------- the hold key ----------
        // a press of the hold key released longer ago than this does not count for the Yes
        internal const long FreshPressMs = 300;

        // A hold of the key that counted for the prompt answered Yes last. While it lasts (never let go; see
        // Rules.HoldCarries) it counts for the next prompt too, so one press is enough for prompts that follow each other.
        // Letting go ends it, also while the next prompt is already open.
        private sealed class Hold { internal long Ms; internal double Walked; }
        private volatile Hold _hold;

        private bool HoldAlive(bool down)
        {
            var h = _hold;
            return h != null && Rules.HoldCarries(down, _clock.ElapsedMilliseconds - h.Ms, Owner.Watch.Walked - h.Walked, ControlWatch.WalkUnits);
        }

        private void ReadHoldAtOpen(Rec r)
        {
            r.Wrapped = true;
            r.HeldAtOpen = Env.HoldKeyDown();
            r.Carried = r.HeldAtOpen && HoldAlive(Mem.GameInFront());
        }

        // every frame (OnUpdate): the hold key for the prompts that are open now, and for the hold that carries over. A key
        // down while another window is in front does not count (GetAsyncKeyState reads the keyboard for every window).
        internal void WatchHoldKey()
        {
            if (Env.HoldVk == 0) return;
            List<Rec> open = null;
            lock (Owner._lock)
                foreach (var x in _recs.Values)
                    if (x.Wrapped && !x.Done) (open ??= new List<Rec>()).Add(x);
            if (open == null && _hold == null) return;
            bool down = Env.HoldKeyDown() && Mem.GameInFront();
            if (!down) _hold = null;
            if (open == null) return;
            long now = _clock.ElapsedMilliseconds;
            foreach (var x in open)
            {
                if (!down) { x.ReleasedSinceOpen = true; x.Carried = false; }
                else if (!x.HeldAtOpen || x.ReleasedSinceOpen) x.FreshDownMs = Math.Max(1, now);
            }
        }

        internal bool IsDeclinedNow(string full) => IsDeclined(full);

        // ---------- "remembered" lines that were not shown yet ----------
        // called by ChatOut once the line was shown: the entries no longer wait
        internal void NoticeShown(IEnumerable<string> fulls)
        {
            bool changed = false;
            lock (Owner._lock)
                foreach (var f in fulls)
                    if (f != null && _learned.TryGetValue(f, out var l) && l != null && l.Notice != null) { l.Notice = null; changed = true; }
            if (changed) SaveLearned();
        }

        // at load: the lines of an earlier session that were never shown wait again (only while they are still true: an
        // entry now shown by the never list, AskKeys, BlockWords or the declined file gets no line and stops waiting)
        internal void RequeueNotices()
        {
            var c = Cfg;
            // switched off or in log mode: the lines keep waiting in the file for a session where they are true
            if (c == null || !c.ChatOnLearn || !LearnedLinesTrue()) return;
            var waiting = new List<(string full, string text)>();
            bool changed = false;
            lock (Owner._lock)
            {
                foreach (var kv in _learned)
                {
                    var l = kv.Value;
                    if (l?.Notice == null) continue;
                    int bar = kv.Key.IndexOf('|');
                    string key = bar < 0 ? kv.Key : kv.Key.Substring(0, bar), norm = bar < 0 ? "" : kv.Key.Substring(bar + 1);
                    bool stale = Keys.NeverWhat(key) != null || Owner.Ask.Any(a => Rules.AskMatch(a, key, norm)) ||
                                 Rules.BlockWordHit(l.Notice, Owner.Words) != null || _declined.ContainsKey(kv.Key);
                    if (stale) { l.Notice = null; changed = true; continue; }
                    waiting.Add((kv.Key, l.Notice));
                }
            }
            if (changed) SaveLearned();
            int queued = 0;
            foreach (var (full, text) in waiting)
            {
                int bar = full.IndexOf('|');
                if (Owner.Chat.Defer(Texts.Get("yn.learned", Env.En, "text", ChatText(text, bar < 0 ? full : full.Substring(0, bar))), full)) queued++;
            }
            if (waiting.Count > 0 || changed)
                W($"remembered lines from an earlier session: {queued} wait until the hunter walks" +
                  (waiting.Count > queued ? $", {waiting.Count - queued} later (8 lines at most)" : "") + (changed ? "; lines no longer true dropped" : ""));
        }

        private bool IsDeclined(string full) { lock (Owner._lock) return _declined.ContainsKey(full); }

        // A copy of the game's callable in our own memory, made with its own copy function.
        private Rec MakeCopy(long impl, string key, string text, int kind)
        {
            long vt = Mem.P(impl);
            long fCopy = Mem.P(vt);
            if (!Env.InExe(fCopy) || !Env.InExe(Mem.P(vt + 0x10)) || !Env.InExe(Mem.P(vt + 0x20))) return null;
            nint buf = Marshal.AllocHGlobal(0x60);
            new Span<byte>((void*)buf, 0x60).Clear();
            nint copy = ((delegate* unmanaged<nint, nint, nint>)fCopy)((nint)impl, buf);
            if (copy == 0) { Marshal.FreeHGlobal(buf); return null; }
            var r = new Rec { Key = key, Text = text, Kind = kind, Buf = buf, Copy = copy };
            lock (Owner._lock) { r.Id = ++_nextId; _recs[r.Id] = r; }
            return r;
        }

        private void Release(Rec r)
        {
            if (r.Done) return;
            r.Done = true;
            long vt = Mem.P(r.Copy);
            long fDel = Mem.P(vt + 0x20);
            if (Env.InExe(fDel)) ((delegate* unmanaged<nint, byte, void>)fDel)(r.Copy, (byte)(r.Copy != r.Buf ? 1 : 0));
            Marshal.FreeHGlobal(r.Buf);
            lock (Owner._lock) _recs.Remove(r.Id);
        }

        // ---------- wrapper (learning) ----------
        private static nint _fnCopy, _fnCall, _fnDelete;
        private long _nextId;
        private readonly Dictionary<long, Rec> _recs = new();
        private readonly Dictionary<string, nint> _wrapVt = new();

        private nint WrapVtable(long origVt, string key)
        {
            lock (Owner._lock)
            {
                if (_wrapVt.TryGetValue(key, out var v)) return v;
                v = Marshal.AllocHGlobal(6 * 8);
                Marshal.WriteInt64(v, 0, _fnCopy);
                Marshal.WriteInt64(v, 8, _fnCopy);
                Marshal.WriteInt64(v, 16, _fnCall);
                Marshal.WriteInt64(v, 24, Mem.P(origVt + 24)); // target type: the game's own
                Marshal.WriteInt64(v, 32, _fnDelete);
                Marshal.WriteInt64(v, 40, Mem.P(origVt + 40)); // get: the game's own
                _wrapVt[key] = v;
                return v;
            }
        }

        private bool Wrap(long req, Rec r)
        {
            long impl = Mem.P(req + 0x80);
            long vt = Mem.P(impl);
            var saved = new byte[0x48];
            if (!Mem.ReadBytes(req + 0x48, saved)) return false;
            r.Saved = saved;
            nint wvt = WrapVtable(vt, r.Key);
            byte* p = (byte*)req;
            new Span<byte>(p + 0x48, 0x40).Clear();
            *(long*)(p + 0x48) = wvt;
            *(long*)(p + 0x50) = r.Id;
            *(long*)(p + 0x80) = req + 0x48;
            return true;
        }

        private void Unwrap(long req, Rec r)
        {
            byte* p = (byte*)req;
            for (int i = 0; i < 0x48; i++) p[0x48 + i] = r.Saved[i];
        }

        [UnmanagedCallersOnly]
        private static nint WrapCopy(nint self, nint where)
        {
            try
            {
                if (where == 0) return 0;
                new Span<byte>((void*)where, 0x40).Clear();
                *(long*)where = *(long*)self;
                *(long*)(where + 8) = *(long*)(self + 8);
                return where;
            }
            catch { return where; }
        }

        [UnmanagedCallersOnly]
        private static void WrapDelete(nint self, byte deallocate) { }

        [UnmanagedCallersOnly]
        private static void WrapCall(nint self, nint uPtr, nint answerPtr)
        {
            try { Instance?.Answered(self, uPtr, answerPtr); } catch { }
        }

        private void Answered(nint self, nint uPtr, nint answerPtr)
        {
            if (Interlocked.Exchange(ref _answerThreadLogged, 1) == 0) W($"first answer (wrapper) on thread {Mem.GetCurrentThreadId()}");
            long id = *(long*)(self + 8);
            Rec r;
            lock (Owner._lock) _recs.TryGetValue(id, out r);
            uint u = uPtr != 0 ? *(uint*)uPtr : 0;
            int a = answerPtr != 0 ? *(int*)answerPtr : -1;
            if (r == null || r.Done) { W($"answer for an unknown or finished question (id {id}, u={u}, answer={a}) ignored"); return; }
            W($"ANSWERED by the player: key={r.Key} u={u} answer={a} ({(a == 0 ? "Yes" : a == 1 ? "No" : a == 2 ? "Cancel" : "?")})");
            string full = r.Full ?? r.Key;
            try
            {
                bool relearn = false;
                // the hold key counts when it was pressed after the prompt appeared and held while answering (down now, or
                // down within the last FreshPressMs), or when it is still held from the prompt before
                bool down = Env.HoldKeyDown();
                long nowMs = _clock.ElapsedMilliseconds;
                bool counts = r.Wrapped && Rules.HoldCounts(down, r.HeldAtOpen, r.ReleasedSinceOpen, r.Carried,
                                                            r.FreshDownMs > 0 ? nowMs - r.FreshDownMs : -1, FreshPressMs);
                // set before the answer is passed on: the game may raise the next prompt from inside that call. Only a Yes
                // carries over; a No or Cancel ends the hold.
                _hold = a == 0 && counts && down ? new Hold { Ms = nowMs, Walked = Owner.Watch.Walked } : null;
                if (a != 0)
                {
                    // declined once: never learned, always shown (a Yes with the hold key held learns it later)
                    bool added;
                    lock (Owner._lock) { added = !_declined.ContainsKey(full); if (added) _declined[full] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }
                    if (added)
                    {
                        SaveDeclined();
                        W($"DECLINED {full}: this question will always be shown");
                        DeclinedHint(r, full);
                    }
                }
                else if (uPtr != 0 && IsDeclined(full))
                {
                    // declined before: learned only when the hold key counts
                    if (r.WasDeclined && counts)
                    {
                        lock (Owner._lock) _declined.Remove(full);
                        SaveDeclined();
                        W($"UNDECLINED {full}: Yes with {Env.HoldName} " +
                          (r.Carried ? "still held from the prompt before" : "pressed after the prompt appeared"));
                        relearn = true;
                    }
                    else
                    {
                        W($"Yes to a declined prompt, not learned, still always shown" +
                          (r.WasDeclined && down ? $" ({Env.HoldName} was already held when the prompt appeared)" :
                           r.WasDeclined && r.HeldAtOpen ? $" ({Env.HoldName} was let go)" : $" ({Env.HoldName} not pressed)"));
                        DeclinedHint(r, full);
                    }
                }
                if (a == 0 && uPtr != 0 && (relearn || !IsDeclined(full)))
                {
                    var c = Cfg;
                    // the prompt for the chat line is kept in the file until the line was shown (the game may close first)
                    string note = c != null && c.ChatOnLearn ? NoticeText(r.Text, r.Key) : null;
                    lock (Owner._lock) _learned[full] = new Learned { U = u, Kind = r.Kind, Text = FirstLine(r.Text), When = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Notice = note };
                    SaveLearned();
                    bool waiting = note != null && Owner.Chat.Defer(Texts.Get("yn.learned", Env.En, "text", ChatText(note, r.Key)), full);
                    W($"LEARNED {full} u={u}" + (note == null ? "" : waiting ? " (the chat line waits until the hunter walks)"
                                                                         : " (8 chat lines are already waiting: this one comes in a later session)"));
                }
            }
            catch (Exception e) { Error($"error while recording the answer (it is passed on anyway): {e.GetType().Name}: {e.Message}"); }
            // pass the player's answer on to the game's own callable, unchanged
            long vt = Mem.P(r.Copy);
            long fCall = Mem.P(vt + 0x10);
            if (Env.InExe(fCall)) ((delegate* unmanaged<nint, nint, nint, void>)fCall)(r.Copy, uPtr, answerPtr);
            else W("could not pass the answer on: the copy's call function is not in the exe");
            Release(r);
        }

        // ---------- automatic answers (on a later frame, from OnUpdate) ----------
        // Always delivered, even when the part or the master switch was turned off meanwhile: the question was already
        // suppressed, and dropping the answer would leave the game waiting. One exception (1.0.1): the reward screen's
        // sell prompt is dropped when its item page was left or emptied meanwhile; the game does not wait for it (its
        // sell does nothing for an answer other than 0), so dropping it is the same as "No".
        private readonly List<Rec> _queue = new();

        internal void RunQueue()
        {
            var c = Cfg;
            int delay = Math.Clamp(c?.AutoDelayFrames ?? 2, 1, 60);
            long frame = Frame;
            List<Rec> due;
            lock (Owner._lock)
            {
                if (_queue.Count == 0) return;
                due = _queue.Where(q => frame - q.Frame >= delay).ToList();
                foreach (var q in due) _queue.Remove(q);
            }
            if (due.Count == 0) return;
            uint* u = stackalloc uint[2];
            int* a = stackalloc int[2];
            foreach (var r in due)
            {
                long vt = Mem.P(r.Copy);
                long fCall = Mem.P(vt + 0x10);
                if (!Env.InExe(fCall)) { W($"auto answer skipped for {r.Key}: call function not in the exe"); continue; }
                if (vt == Env.Exe + RewardSellVtRva && !RewardSellStillOpen(r.Copy, out var why))
                {
                    // 1.0.1: the reward screen's sell prompt was answered on a later frame; if the page was left or emptied
                    // meanwhile (by another mod such as QuestEndAuto, or by the game), the game's sell would only move the
                    // reward screen on a second time and skip a page. Not answered, and nothing is waiting for it.
                    W($"auto answer dropped for {r.Key}: {why}");
                    Release(r);
                    continue;
                }
                u[0] = r.U; u[1] = 0; a[0] = 0; a[1] = 0;
                W($"auto answer Yes: {r.Key} u={r.U}");
                if (vt == Env.Exe + RewardSellVtRva && (c?.ChatOnAuto ?? false))
                    Owner.Chat.Defer(Texts.Get("yn.auto", Env.En, "text", ChatText(r.Text, r.Key)));
                ((delegate* unmanaged<nint, nint, nint, void>)fCall)(r.Copy, (nint)u, (nint)a);
                Release(r);
            }
        }

        // The item pages' sell prompt of the reward screen: its callable is {+8 list, +0x10 count, +0x18 reward GUI}.
        private const long RewardSellVtRva = 0x347FF78;

        // Still on the item page this list belongs to (state 2 / 5 / 9 with the matching list) and an item left to sell.
        private static bool RewardSellStillOpen(long copy, out string why)
        {
            long list = Mem.P(copy + 8), gui = Mem.P(copy + 0x18);
            if (!Mem.R(copy + 0x10, out uint count) || count == 0 || count > 1000) { why = $"the list size {count} looks wrong"; return false; }
            if (!Mem.Plausible(gui) || !Mem.R(gui + 0x28F0, out int state)) { why = "the reward screen cannot be read"; return false; }
            long want = state == 2 ? 0x2A70 : state == 5 ? 0xC6B8 : state == 9 ? 0xCCF8 : -1;
            if (want < 0 || list != gui + want) { why = $"the reward screen is in state 0x{state:X2}, no longer on that item page"; return false; }
            var buf = new byte[count * 0x28];
            if (!Mem.ReadBytes(list, buf)) { why = "the list cannot be read"; return false; }
            for (int i = 0; i < count; i++)
                if (BitConverter.ToUInt32(buf, i * 0x28 + 0x10) != 0) { why = null; return true; }
            why = "nothing is left in the list";
            return false;
        }

        private static int Stage() => ControlWatch.StageId();
    }
}
