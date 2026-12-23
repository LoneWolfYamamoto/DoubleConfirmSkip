// DoubleConfirmSkip 1.1.0 "Skip Double Confirmations" (SharpPluginLoader 2.0, MHW:IB 15.23 = revision 421810)
//
// One plugin with three independent parts:
//   yes/no prompts (YesNoPart.cs)  remembers a Yes/No prompt the player answered "Yes" once and from then on answers it
//                                  "Yes" without showing it. Prompts about save data, resetting the options and
//                                  re-creating the character or Palico are never answered (Keys.NeverAuto); the prompts in
//                                  AskKeys (selling, giving up an item, the Steamworks fuel) are shown until the player removes them.
//   quest ticket   (AcceptPart.cs) presses "accept" on the quest ticket, the Lucky Voucher always unused.
//   retire         (RetirePart.cs) chooses "retire and go back" in the small second list of the retire entry.
// Holding HoldKeyForNormal (Shift) gives the normal ticket / second list. In the yes/no part it is only used to have a
// prompt remembered that was declined before; it never answers a prompt.
//
// Each part checks the game code it uses at startup, has its own hook(s) and its own switch (YesNoEnabled,
// AcceptEnabled, RetireEnabled), and switches itself off alone when something does not match: a failed check or an
// exception in one part never stops the others. The master switch Enabled switches all three; Enabled=false at load
// means no hook at all for the session. A part whose own switch is off still gets its hooks, which then only pass
// through, so the F5 menu (ModMenu) can turn it on without a restart.
//
// ModMenu reads and writes by reflection: _config (the live Config), _ready, _yesNoReady, _acceptReady, _retireReady,
// _yesNoState, _acceptState, _retireState, Ver.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Configuration;
using SharpPluginLoader.Core.Memory;

namespace DoubleConfirmSkip
{
    public class Config : IConfig, IJsonOnDeserialized
    {
        public string Name { get; set; } = "DoubleConfirmSkip";
        // file format version (0.2.1 wrote "4", 0.2.0 "3"; older files are upgraded at load)
        public string Version { get => _version; set { _version = value; VersionInFile = true; } }
        private string _version = "5";
        // not in the file: read from a file (FromFile) that had no "Version" (VersionInFile false) = an older file
        internal bool VersionInFile, FromFile;
        void IJsonOnDeserialized.OnDeserialized() => FromFile = true;
        // master switch. false at load: no hook at all for the session. Switched off in the F5 menu: every part passes
        // through from its next event.
        public bool Enabled { get; set; } = true;
        // "en" or "ja": chat lines and the summary line of the log (read at load)
        public string Language { get; set; } = "en";
        // own log file <plugin folder>\logs\DoubleConfirmSkip_<date>_<time>.log (read at load)
        public bool WriteLog { get; set; } = false;
        // quest ticket and retire: while this key is held, the normal screen is used; yes/no prompts: a declined prompt is
        // learned by a Yes with this key pressed after the prompt appeared, or still held from the prompt just before it
        // ("Shift", "Ctrl", "Alt", a letter, "F1".."F24", "0x10" style codes, or "None" for no key; read at load)
        public string HoldKeyForNormal { get; set; } = "Shift";

        // ---------- yes/no prompts ----------
        public bool YesNoEnabled { get; set; } = true;
        // "auto": answer learned prompts "Yes" without showing them. "log": change nothing, only record.
        public string Mode { get; set; } = "auto";
        // prompts that are always shown (read at load). "exe+0x..." as written in the log (key=...), optionally
        // "exe+0x...&<part of the text>" or "exe+0x...|<text without digits and spaces>".
        public List<string> AskKeys { get; set; } = new(Keys.AskDefaults);
        // a prompt whose text contains one of these is always shown (read at load)
        public List<string> BlockWords { get; set; } = new(Keys.BlockWordsJa.Concat(Keys.BlockWordsEn));
        // use the values learned from other prompts for a prompt never seen before (off: every prompt is shown once first)
        public bool InferUnlearned { get; set; } = false;
        // frames to wait before the automatic answer (1 - 60)
        public int AutoDelayFrames { get; set; } = 2;
        public bool ChatOnLearn { get; set; } = true;
        public bool ChatOnAuto { get; set; } = false;

        // ---------- quest ticket ----------
        public bool AcceptEnabled { get; set; } = true;
        // own quests (quest board / counter, investigations)
        public bool AcceptOwn { get; set; } = true;
        // joining posted quests and SOS from the join lists (connects to another player's session)
        public bool AcceptJoin { get; set; } = true;
        // frames the open ticket must be ready before "accept" is pressed (1 - 180)
        public int AcceptDelayFrames { get; set; } = 2;
        // chat line after "accept" was pressed (the voucher and hold-key notices are always shown)
        public bool AcceptChat { get; set; } = true;

        // ---------- retire ----------
        public bool RetireEnabled { get; set; } = true;

        // the list of 0.2.x; read once at load (moved into AskKeys) and never written again
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> BlockKeys { get; set; } = null;
    }

    public class Learned
    {
        public uint U { get; set; }
        public long Ret { get; set; }
        public int Kind { get; set; }
        public string Text { get; set; }
        public string When { get; set; }
        // the prompt as the "remembered" chat line shows it, while that line has not been shown yet. Kept in the file so
        // that the line still comes in a later session when the game closed first (the quit prompt, the save right after it).
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Notice { get; set; }
    }

    public unsafe class Plugin : IPlugin
    {
        public string Name => "DoubleConfirmSkip";
        public string Author => "LoneWolfYamamoto";
        private const string Ver = "1.1.0";

        // hook signatures (four register arguments passed through unchanged)
        public delegate nint DisplayYesNoDialogFn(nint gui, nint request, nint a3, nint a4);
        public delegate void PushFn(nint tw, nint req, nint voucherAvail, nint isOwn);
        public delegate nint DoOptionFn(nint sm, nint id, nint obj, nint a4);
        public delegate nint UpdateFn(nint sm, nint a2, nint a3, nint a4);

        private static Plugin _self;
        // SharpPluginLoader loads plugins into a collectible context and reloads them when the DLL changes. The game may
        // still hold pointers to the hooks and wrapper functions then, so this context is kept alive for good.
        private static GCHandle _keepAlive;

        // ---------- read by the F5 menu (ModMenu) ----------
        private Config _config;
        private bool _ready;                                   // Enabled at load and at least one part ready
        private bool _yesNoReady, _acceptReady, _retireReady;  // the part's hooks are created and enabled
        private string _yesNoState = "loading", _acceptState = "loading", _retireState = "loading";

        internal readonly object _lock = new();
        internal readonly Env Env;
        internal readonly LogFile Journal;
        internal readonly ChatOut Chat;
        internal readonly ControlWatch Watch = new();
        internal readonly YesNoPart Yn;
        internal readonly AcceptPart Accept;
        internal readonly RetirePart Retire;
        internal AskEntry[] Ask = Array.Empty<AskEntry>();     // AskKeys, parsed at load
        internal string[] Words = Array.Empty<string>();       // BlockWords at load
        internal Config Cfg => _config;

        public Plugin()
        {
            Env = new Env();
            Journal = new LogFile(_lock, Env);
            Chat = new ChatOut(this);
            Yn = new YesNoPart(this);
            Accept = new AcceptPart(this);
            Retire = new RetirePart(this);
        }

        // ---------- offline test only (all off / null in the game; set by reflection from a test program) ----------
#pragma warning disable CS0649
        internal static bool OfflineTest;                      // no SharpPluginLoader calls at all
        internal static Config TestConfig;                     // instead of ConfigManager
        internal static long TestExeBase, TestExeEnd;          // instead of the main module
        internal static string TestGameDir;                    // the game folder
        internal static string TestFailHookOf;                 // "yn" / "accept" / "retire": Hook.Create throws for that part
        internal static bool TestHoldDown;                     // the hold key as held (offline test only)
#pragma warning restore CS0649
        internal static readonly List<string> TestChat = new(); // chat lines shown in the offline test
        internal static int TestHookCalls;

        // The only place that creates a hook.
        internal static Hook<T> CreateHook<T>(string part, long address, T fn)
        {
            if (OfflineTest)
            {
                Interlocked.Increment(ref TestHookCalls);
                if (TestFailHookOf == part) throw new InvalidOperationException("offline test: Hook.Create fails for the " + part + " part");
                return null;
            }
            return Hook.Create(address, fn);
        }

        private static void SplInfo(string s) { if (OfflineTest) return; try { Log.Info(s); } catch { } }
        private static void SplWarn(string s) { if (OfflineTest) return; try { Log.Warn(s); } catch { } }

        internal static long RepositoryAddress(string name)
        {
            if (OfflineTest) return 0;
            try
            {
                var t = typeof(Gui).Assembly.GetType("SharpPluginLoader.Core.Memory.AddressRepository");
                var m = t?.GetMethod("Get", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);
                if (m != null) return (long)(nint)m.Invoke(null, new object[] { name });
            }
            catch { }
            return 0;
        }

        // ---------- start ----------
        public PluginData Initialize()
        {
            try { return new PluginData(); }
            catch { return new PluginData(); }
        }

        public void OnImGuiFreeRender() => EmbeddedModMenu.EmbeddedMenu.Draw();

        public void OnLoad()
        {
            EmbeddedModMenu.EmbeddedMenu.Attach(this);
            string envError = null, configNote = "", logError = null;
            try
            {
                _self = this;
                if (!_keepAlive.IsAllocated) _keepAlive = GCHandle.Alloc(this, GCHandleType.Normal);

                // where the game runs
                try { ReadEnv(); }
                catch (Exception e) { envError = $"{e.GetType().Name}: {e.Message}"; }

                // settings (the snapshot values need a restart to change)
                configNote = LoadConfig();
                var c = _config;
                Env.En = Rules.ParseLanguage(c.Language) == "en";
                Env.HoldVk = Rules.ParseKey(c.HoldKeyForNormal, out var keyNote);
                Env.HoldNote = keyNote;
                Env.HoldSetting = c.HoldKeyForNormal ?? "";
                Env.HoldName = Env.HoldVk == 0 ? "" : keyNote.StartsWith("UNKNOWN") ? "Shift" : (c.HoldKeyForNormal ?? "").Trim();
                // entries that are not understood are ignored (listed in the log header)
                Ask = (c.AskKeys ?? new List<string>()).Select(Rules.ParseAskEntry).Where(e => e != null).ToArray();
                Words = (c.BlockWords ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).ToArray();

                // own log
                if (c.WriteLog) logError = Journal.Open(Path.Combine(Env.OwnDir, "logs"));

                // learned and declined prompts (always read, for the log)
                Yn.LoadFiles();

                // which parts may start
                if (!c.Enabled)
                {
                    foreach (var p in AllParts) p.State = "off-at-load";
                }
                else if (Env.Exe == 0 || Env.Stamp != YesNoPart.Stamp421810)
                {
                    foreach (var p in AllParts) p.State = "not-421810";
                }
                else
                {
                    if (!OfflineTest) Yn.RepoAddress = RepositoryAddress("Gui:DisplayYesNoDialog");
                    foreach (var p in AllParts)
                    {
                        if (p.State != "loading") continue;
                        try { p.Install(); }
                        catch (Exception e)
                        {
                            p.Ready = false; p.State = "error"; p.Detail = $"{e.GetType().Name}: {e.Message}";
                            try { p.Unload(); } catch { }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                // only parts that did not start yet (an installed part keeps its own state)
                foreach (var p in AllParts)
                    if (p.State == "loading") { try { p.Unload(); } catch { } p.State = "error"; p.Detail = $"{e.GetType().Name}: {e.Message}"; }
                SplWarn($"[DoubleConfirmSkip] load failed, plugin off: {e.GetType().Name}: {e.Message}");
            }
            foreach (var p in AllParts) if (p.State == "loading") { p.State = "error"; p.Ready = false; }
            _yesNoReady = Yn.Ready; _acceptReady = Accept.Ready; _retireReady = Retire.Ready;
            _yesNoState = Yn.State; _acceptState = Accept.State; _retireState = Retire.State;
            _ready = _config != null && _config.Enabled && (_yesNoReady || _acceptReady || _retireReady);
            // "remembered" lines of an earlier session that were never shown wait again until the hunter walks
            try { if (Yn.Ready) Yn.RequeueNotices(); }
            catch (Exception e) { try { Yn.Error($"could not queue the earlier remembered lines: {e.Message}"); } catch { } }

            try { Report(envError, configNote, logError); }
            catch (Exception e) { SplWarn($"[DoubleConfirmSkip] could not write the startup report: {e.Message}"); }
            // if the report failed before its header: stop holding lines back
            try { Journal.Header(Array.Empty<(string, string)>()); } catch { }
        }

        private Part[] AllParts => new Part[] { Yn, Accept, Retire };

        private void ReadEnv()
        {
            if (OfflineTest)
            {
                Env.Exe = TestExeBase; Env.ExeEnd = TestExeEnd;
                Env.GameDir = TestGameDir ?? Environment.CurrentDirectory;
            }
            else
            {
                var m = Process.GetCurrentProcess().MainModule;
                if (m != null) { Env.Exe = m.BaseAddress.ToInt64(); Env.ExeEnd = Env.Exe + m.ModuleMemorySize; }
                Env.GameDir = m?.FileName != null ? Path.GetDirectoryName(m.FileName) : Environment.CurrentDirectory;
            }
            Env.PluginsDir = Path.Combine(Env.GameDir, "nativePC", "plugins", "CSharp");
            Env.OwnDir = Path.Combine(Env.PluginsDir, "DoubleConfirmSkip");
            if (Env.Exe != 0 && Mem.R(Env.Exe + 0x3C, out int lfanew) && lfanew > 0 && lfanew < 0x1000 && Mem.R(Env.Exe + lfanew + 8, out uint ts))
                Env.Stamp = ts;
        }

        // DoubleConfirmSkip.json: read, upgraded, written back once (only when it could be read), then taken out of
        // SharpPluginLoader's cache: when it unloads a plugin it re-saves the cached config typed as IConfig, which would
        // cut the file down to Name and Version.
        private string LoadConfig()
        {
            Config c;
            string readError = null;
            if (OfflineTest) c = TestConfig ?? new Config();
            else
            {
                try { c = ConfigManager.GetConfig<Config>(this) ?? new Config(); }
                catch (Exception e)
                {
                    readError = e.Message;
                    c = new Config();
                    SplWarn($"[DoubleConfirmSkip] could not read DoubleConfirmSkip.json, using the defaults for this session (the file is left as it is): {e.Message}");
                }
            }
            string note;
            try { Rules.UpgradeConfig(c, out note); }
            catch (Exception e) { note = $"upgrade failed ({e.GetType().Name}: {e.Message}), defaults used"; c = new Config(); }
            _config = c;
            if (!OfflineTest)
            {
                if (readError == null)
                {
                    try { ConfigManager.SaveConfig<Config>(this); }
                    catch (Exception e) { note += $"; could not write DoubleConfirmSkip.json: {e.Message}"; }
                }
                try
                {
                    var f = typeof(ConfigManager).GetField("Configs", BindingFlags.NonPublic | BindingFlags.Static);
                    if (f?.GetValue(null) is System.Collections.IDictionary d)
                    {
                        var key = Author + ":" + Name;
                        if (d.Contains(key)) d.Remove(key);
                    }
                }
                catch { }
            }
            if (readError != null) note = $"DoubleConfirmSkip.json could not be read ({readError}): defaults for this session, the file is left as it is; " + note;
            return note;
        }

        private static string Code(Part p) => p.State + (p.State == "on" && !p.SwitchOn ? " (switched off)" : "");

        private void Report(string envError, string configNote, string logError)
        {
            var c = _config ?? new Config();
            bool en = Env.En;
            string Phrase(Part p) => Texts.StatePhrase(p.State, p.SwitchOn, en);
            string summary = Texts.Get("log.summary", en, "ver", Ver, "yn", Phrase(Yn), "accept", Phrase(Accept), "retire", Phrase(Retire));

            var lines = new List<(string, string)>
            {
                ("main", $"loaded DoubleConfirmSkip {Ver} on thread {Mem.GetCurrentThreadId()}: exe=0x{Env.Exe:X}-0x{Env.ExeEnd:X} timestamp=0x{Env.Stamp:X8} " +
                         $"(build 421810: {(Env.Stamp == YesNoPart.Stamp421810 ? "yes" : "no")}); language={(en ? "en" : "ja")}; log file={Journal.Path}" +
                         (envError != null ? $"; could not read the exe: {envError}" : "")),
                ("main", $"settings: Enabled={c.Enabled} WriteLog={c.WriteLog} HoldKeyForNormal=\"{c.HoldKeyForNormal}\" ({Env.HoldNote}) | " +
                         $"yes/no: YesNoEnabled={c.YesNoEnabled} Mode={c.Mode} InferUnlearned={c.InferUnlearned} AutoDelayFrames={c.AutoDelayFrames} " +
                         $"ChatOnLearn={c.ChatOnLearn} ChatOnAuto={c.ChatOnAuto} | ticket: AcceptEnabled={c.AcceptEnabled} AcceptOwn={c.AcceptOwn} " +
                         $"AcceptJoin={c.AcceptJoin} AcceptDelayFrames={c.AcceptDelayFrames} AcceptChat={c.AcceptChat} | retire: RetireEnabled={c.RetireEnabled}; " +
                         $"config: {configNote}"),
                ("main", summary),
            };
            var ignored = (c.AskKeys ?? new List<string>()).Where(s => Rules.ParseAskEntry(s) == null).ToList();
            var overridden = Yn.LearnedOverridden(Ask);
            lines.Add(("yn", $"DisplayYesNoDialog=0x{(Env.Exe == 0 ? 0 : Env.Exe + YesNoPart.Rva):X} (SharpPluginLoader says 0x{Yn.RepoAddress:X}): {StateText(Yn)}; " +
                             $"{Yn.LearnedSummary()}; never-auto keys={Keys.NeverAuto.Length}; AskKeys=[{string.Join(", ", Ask.Select(a => a.Raw))}]; " +
                             $"ignored AskKeys=[{string.Join(", ", ignored)}]; block words=[{string.Join("/", Words)}]; " +
                             $"learned entries overridden by the never list or AskKeys: [{string.Join(", ", overridden)}]" + Checks(Yn)));
            lines.Add(("accept", StateText(Accept) + Checks(Accept)));
            lines.Add(("retire", $"{StateText(Retire)}; {Retire.FixedNote}; texts in the log {(Retire.TextChecksOk ? "on" : "OFF")}; {Retire.SQuestNote()}" + Checks(Retire)));
            if (logError != null) SplWarn($"[DoubleConfirmSkip] could not open its own log file: {logError}");
            Journal.Header(lines);

            // SharpPluginLoader's log (also when WriteLog is off)
            SplInfo($"[DoubleConfirmSkip] loaded {Ver}: yes/no {Code(Yn)}, ticket {Code(Accept)}, retire {Code(Retire)}");
            foreach (var (p, name) in new[] { ((Part)Yn, "yes/no"), (Accept, "ticket"), (Retire, "retire") })
                if (p.State != "on" && p.State != "off-at-load")
                    SplWarn($"[DoubleConfirmSkip] {name} part off: {p.State}: {(string.IsNullOrEmpty(p.Detail) ? (p.State == "not-421810" ? $"timestamp 0x{Env.Stamp:X8}, exe 0x{Env.Exe:X}" : "-") : p.Detail)}");

            // chat notices, shown once the player is in the game
            var reloaded = AllParts.Where(p => p.State == "reloaded").Select(p => p.Tag).ToList();
            if (reloaded.Count > 0) Chat.HoldNotice(Texts.Get("main.reloaded", en, "parts", Texts.Parts(reloaded, en)));
        }

        private static string StateText(Part p) =>
            Code(p) + (p.State != "on" && !string.IsNullOrEmpty(p.Detail) ? $": {p.Detail}" : "");

        private static string Checks(Part p) => p.Checks.Length == 0 ? "" : "\n    checks:" + p.Checks;

        // ---------- unload ----------
        public void OnUnload()
        {
            EmbeddedModMenu.EmbeddedMenu.Detach();
            foreach (var p in AllParts)
            {
                try { if (p.State == "on") p.LogPending(); } catch { }
                try { p.Unload(); } catch { }
            }
            _ready = false; _yesNoReady = false; _acceptReady = false; _retireReady = false;
            try { Journal.Write("main", "unload: hooks disabled (the original functions and the wrappers stay callable)"); } catch { }
            try { Journal.Close(); } catch { }
        }

        // ---------- every frame (main thread) ----------
        private int _updateThreadLogged;
        private volatile bool _saveSlotSeen;
        private long _saveSlotFrame;
        private bool _noticesReleased;

        public void OnUpdate(float deltaTime)
        {
            EmbeddedModMenu.EmbeddedMenu.Update();
            long frame;
            try { frame = Interlocked.Increment(ref Env.Frame); }
            catch { return; }
            try
            {
                if (Interlocked.Exchange(ref _updateThreadLogged, 1) == 0) Journal.Write("main", $"first OnUpdate on thread {Mem.GetCurrentThreadId()}");
            }
            catch { }
            try { Yn.RunQueue(); }
            catch (Exception e) { try { Yn.Error($"error in auto answer: {e.GetType().Name}: {e.Message}"); } catch { } }
            try { Yn.WatchHoldKey(); }
            catch { }
            try { if (Accept.Ready) Accept.Tick(); }
            catch (Exception e) { try { Accept.Error($"error in OnUpdate: {e.GetType().Name}: {e.Message}"); } catch { } }
            try
            {
                // startup notices: in the game (a save slot chosen and 300 frames later), or after 7200 frames at the latest
                if (!_noticesReleased && ((_saveSlotSeen && frame - Interlocked.Read(ref _saveSlotFrame) >= 300) || frame >= 7200))
                {
                    _noticesReleased = true;
                    Chat.ReleaseNotices(frame);
                }
            }
            catch { }
            try { Watch.Sample(frame); }
            catch { }
            try { Chat.Pump(frame); }
            catch (Exception e) { try { Journal.Write("main", $"chat error: {e.GetType().Name}: {e.Message}"); } catch { } }
        }

        // ---------- events (only logged; some arrive on other threads) ----------
        public void OnSelectSaveSlot(int slot)
        {
            try
            {
                if (!_noticesReleased) Interlocked.Exchange(ref _saveSlotFrame, Volatile.Read(ref Env.Frame));
                _saveSlotSeen = true;
                Journal.Write("main", $"save slot {slot} selected");
            }
            catch { }
        }

        public void OnQuestAccept(int questId) { try { Journal.Write("main", $"quest accept {questId} (thread {Mem.GetCurrentThreadId()})"); } catch { } }
        public void OnQuestDepart(int questId) { try { Journal.Write("main", $"quest depart {questId}"); } catch { } }
        public void OnQuestEnter(int questId) { try { Journal.Write("main", $"quest enter {questId}"); } catch { } }
        public void OnQuestLeave(int questId) { try { Journal.Write("main", $"quest leave {questId}"); } catch { } }
        public void OnQuestComplete(int questId) { try { Journal.Write("main", $"quest complete {questId}"); } catch { } }
        public void OnQuestFail(int questId) { try { Journal.Write("main", $"quest fail {questId}"); } catch { } }
        public void OnQuestReturn(int questId) { try { Journal.Write("main", $"quest return {questId}"); } catch { } }

        public void OnQuestAbandon(int questId)
        {
            try
            {
                if (!Journal.IsOpen) return;
                long f = Retire.FiringId;
                string by = f != 0 ? $"by the plugin (#{f})" : "not during a plugin choice";
                string info = Env.Exe != 0 ? Retire.QuestInfo() : "sQuest unreadable";
                Journal.Write("retire", $"quest abandon {questId} ({by}); {info}; thread {Mem.GetCurrentThreadId()}");
            }
            catch { }
        }
    }
}
