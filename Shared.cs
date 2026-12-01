// DoubleConfirmSkip 1.0.0: what the three parts share: safe memory reads, the environment (exe, folders, hold key, language,
// frame counter), the own log file, the chat queue and the common outline of a part.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SharpPluginLoader.Core;

namespace DoubleConfirmSkip
{
    // ---------- safe memory access (own process) ----------
    // Every read of game memory goes through ReadProcessMemory: an address that cannot be read gives "could not read"
    // instead of an access violation.
    internal static unsafe class Mem
    {
        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, void* buffer, nint size, out nint done);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        // the window in front belongs to this process (the game); always true in the offline test
        internal static bool GameInFront()
        {
            if (Plugin.OfflineTest) return true;
            try
            {
                var w = GetForegroundWindow();
                if (w == IntPtr.Zero) return false;
                GetWindowThreadProcessId(w, out uint pid);
                return pid == (uint)Environment.ProcessId;
            }
            catch { return true; }
        }
        private static readonly IntPtr Self = new(-1); // GetCurrentProcess() pseudo handle

        internal static bool Plausible(long p) => p >= 0x10000 && p < 0x7FFF_FFFF_0000;

        internal static bool R<T>(long address, out T value) where T : unmanaged
        {
            value = default;
            if (!Plausible(address)) return false;
            T v;
            if (!ReadProcessMemory(Self, new IntPtr(address), &v, sizeof(T), out var n) || n != sizeof(T)) return false;
            value = v;
            return true;
        }

        internal static long P(long address) => R(address, out long v) ? v : 0;

        internal static bool ReadBytes(long address, byte[] buf)
        {
            if (!Plausible(address) || buf.Length == 0) return false;
            fixed (byte* p = buf) return ReadProcessMemory(Self, new IntPtr(address), p, buf.Length, out var n) && n == buf.Length;
        }

        // A zero-terminated UTF-8 text (at most max bytes).
        internal static string ReadText(long address, int max)
        {
            if (address == 0) return "(null)";
            var bytes = new List<byte>();
            var chunk = new byte[64];
            while (bytes.Count < max)
            {
                if (ReadBytes(address + bytes.Count, chunk))
                {
                    int z = Array.IndexOf(chunk, (byte)0);
                    if (z >= 0) { for (int i = 0; i < z; i++) bytes.Add(chunk[i]); return Encoding.UTF8.GetString(bytes.ToArray()); }
                    bytes.AddRange(chunk);
                    continue;
                }
                if (!R(address + bytes.Count, out byte one)) return Encoding.UTF8.GetString(bytes.ToArray()) + "(unreadable)";
                if (one == 0) break;
                bytes.Add(one);
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        internal static string Hex(long addr, int size)
        {
            var b = new byte[size];
            if (!ReadBytes(addr, b)) return "(could not read)";
            var sb = new StringBuilder();
            for (int o = 0; o + 8 <= size; o += 8)
            {
                if (o > 0) sb.Append(' ');
                sb.Append($"+{o:X2}:{BitConverter.ToUInt64(b, o):X16}");
            }
            return sb.ToString();
        }
    }

    // ---------- environment (set once in OnLoad; Frame counted in OnUpdate) ----------
    internal sealed class Env
    {
        internal long Exe, ExeEnd;
        internal uint Stamp;
        internal string GameDir, PluginsDir, OwnDir;
        internal bool En = true;              // chat and summary language: true = English, false = Japanese
        internal int HoldVk;                  // HoldKeyForNormal as a virtual key (0 = no key)
        internal string HoldName = "";        // the key's name for chat lines
        internal string HoldSetting = "";     // the setting as written, for the log
        internal string HoldNote = "";
        internal long Frame;                  // OnUpdate frames: Interlocked.Increment in OnUpdate, Volatile.Read elsewhere

        internal Env()
        {
            GameDir = Environment.CurrentDirectory;
            PluginsDir = Path.Combine(GameDir, "nativePC", "plugins", "CSharp");
            OwnDir = Path.Combine(PluginsDir, "DoubleConfirmSkip");
        }

        internal bool InExe(long p) => p >= Exe && p < ExeEnd;
        internal string Where(long p) => InExe(p) ? $"exe+0x{p - Exe:X}" : $"0x{p:X}";
        internal bool HoldKeyDown() => HoldVk > 0 && (Plugin.OfflineTest ? Plugin.TestHoldDown : (Mem.GetAsyncKeyState(HoldVk) & 0x8000) != 0);
    }

    // ---------- own log file ----------
    // Line format: "HH:mm:ss.fff [frame] [part] text". Lines written before the header (OnLoad) are held back and written
    // after it, so the file always starts with the header.
    internal sealed class LogFile
    {
        private readonly object _lock;
        private readonly Env _env;
        private StreamWriter _w;
        private List<string> _held;
        internal string Path;

        internal LogFile(object sync, Env env) { _lock = sync; _env = env; }

        internal bool IsOpen { get { lock (_lock) return _w != null; } }

        internal string Open(string dir)
        {
            lock (_lock)
            {
                if (_w != null) return null;
                try
                {
                    Directory.CreateDirectory(dir);
                    Path = System.IO.Path.Combine(dir, $"DoubleConfirmSkip_{DateTime.Now:yyyy-MM-dd_HHmmss}.log");
                    var fs = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                    _held = new List<string>();
                    return null;
                }
                catch (Exception e) { _w = null; Path = null; return e.Message; }
            }
        }

        private string Line(string part, string text) => $"{DateTime.Now:HH:mm:ss.fff} [{Volatile.Read(ref _env.Frame)}] [{part}] {text}";

        internal void Write(string part, string text)
        {
            lock (_lock)
            {
                try
                {
                    if (_w == null) return;
                    if (_held != null) { _held.Add(Line(part, text)); return; }
                    _w.WriteLine(Line(part, text));
                }
                catch { }
            }
        }

        // Writes the header lines, then the lines held back.
        internal void Header(IEnumerable<(string part, string text)> lines)
        {
            lock (_lock)
            {
                try
                {
                    if (_w == null) return;
                    foreach (var (p, t) in lines) _w.WriteLine(Line(p, t));
                    if (_held != null) foreach (var l in _held) _w.WriteLine(l);
                }
                catch { }
                _held = null;
            }
        }

        internal void Close()
        {
            lock (_lock)
            {
                try
                {
                    if (_w != null && _held != null) foreach (var l in _held) _w.WriteLine(l);
                    _w?.Dispose();
                }
                catch { }
                _w = null;
                _held = null;
            }
        }
    }

    // ---------- chat (UTF-8, the game's own function Gui:DisplayMessage) ----------
    // One queue for the whole plugin (at most 8 lines), one line per frame. Startup notices are held until the player is in
    // the game (Release), and retried every 60 frames (at most 10 tries) when the chat is not ready yet.
    // Lines that would be missed when shown at once (Defer: the "remembered" line and the ChatOnAuto line of the yes/no part,
    // which come right before a menu, a loading screen or fast travel) wait until the hunter has walked (ControlWatch), at
    // most 8 of them; the same line twice in a row is kept once. A "remembered" line carries its learned entries, which are
    // told when it was shown (YesNoPart.NoticeShown).
    internal sealed unsafe class ChatOut
    {
        private sealed class Notice { internal string Text; internal int Tries; internal long Next; }
        private sealed class Waiting { internal string Text, DeclinedFor; internal double WalkedAt; internal readonly List<string> Learned = new(); }

        private readonly Plugin _owner;
        private readonly Queue<string> _q = new();
        private readonly List<string> _held = new();
        private readonly List<Notice> _notices = new();
        private readonly List<Waiting> _waiting = new();
        private static IntPtr _displayMessage = IntPtr.Zero;
        private static bool _searched;
        private readonly List<IntPtr> _texts = new();

        internal ChatOut(Plugin owner) { _owner = owner; }

        internal int Count { get { lock (_owner._lock) return _q.Count; } }
        internal int HeldCount { get { lock (_owner._lock) return _held.Count + _notices.Count; } }
        internal int WaitingCount { get { lock (_owner._lock) return _waiting.Count; } }

        internal void Enqueue(string t)
        {
            if (string.IsNullOrEmpty(t)) return;
            lock (_owner._lock) { if (_q.Count < 8) _q.Enqueue(t); }
        }

        // shown once the hunter has walked ControlWatch.WalkUnits after this call (false: 8 lines are already waiting).
        // learned: the learned entry this "remembered" line is about (null for other lines). declinedFor: the declined
        // prompt a "how to have it learned" line is about; the line is dropped if the prompt was learned meanwhile.
        internal bool Defer(string t, string learned = null, string declinedFor = null)
        {
            if (string.IsNullOrEmpty(t)) return false;
            double at = _owner.Watch.Walked;
            lock (_owner._lock)
            {
                var last = _waiting.Count > 0 ? _waiting[_waiting.Count - 1] : null;
                if (last != null && last.Text == t && last.DeclinedFor == declinedFor)
                {
                    if (learned != null) last.Learned.Add(learned);
                    return true;
                }
                if (_waiting.Count >= 8) return false;
                var w = new Waiting { Text = t, WalkedAt = at, DeclinedFor = declinedFor };
                if (learned != null) w.Learned.Add(learned);
                _waiting.Add(w);
                return true;
            }
        }

        internal void HoldNotice(string t)
        {
            if (string.IsNullOrEmpty(t)) return;
            lock (_owner._lock) _held.Add(t);
        }

        internal void ReleaseNotices(long frame)
        {
            lock (_owner._lock)
            {
                foreach (var t in _held) _notices.Add(new Notice { Text = t, Next = frame });
                _held.Clear();
            }
        }

        internal void Pump(long frame)
        {
            Notice n;
            string t = null;
            Waiting walked = null;
            double now = _owner.Watch.Walked;
            lock (_owner._lock)
            {
                n = _notices.FirstOrDefault(x => x.Next <= frame);
                if (n == null && _q.Count > 0) t = _q.Dequeue();
                if (n == null && t == null && _waiting.Count > 0 && now - _waiting[0].WalkedAt >= ControlWatch.WalkUnits)
                {
                    walked = _waiting[0];
                    _waiting.RemoveAt(0);
                }
            }
            if (walked != null)
            {
                // a "remembered" line while the yes/no part is switched off (F5 menu) or in log mode would not be true:
                // not shown now; its prompt stays in the learned file and the line comes in a later session
                bool learnedLine = walked.Learned.Count > 0;
                if (learnedLine && !_owner.Yn.LearnedLinesTrue())
                {
                    _owner.Journal.Write("main", "remembered line not shown (the yes/no part is off or in log mode now; it comes in a later session): " + walked.Text);
                    return;
                }
                if (walked.DeclinedFor != null && !_owner.Yn.IsDeclinedNow(walked.DeclinedFor))
                {
                    _owner.Journal.Write("main", "line on how to have a prompt learned not shown (it was learned since): " + walked.Text);
                    return;
                }
                bool shown = Show(walked.Text);
                _owner.Journal.Write("main", (shown ? "chat line shown after the hunter walked: " : "chat line could not be shown (a remembered line comes again next session): ") + walked.Text);
                if (shown && walked.Learned.Count > 0)
                {
                    try { _owner.Yn.NoticeShown(walked.Learned); }
                    catch (Exception e) { _owner.Journal.Write("main", "could not mark the line as shown: " + e.Message); }
                }
                return;
            }
            if (n != null)
            {
                bool ok = Show(n.Text);
                bool dropped = false;
                lock (_owner._lock)
                {
                    if (ok) _notices.Remove(n);
                    else if (++n.Tries >= 10) { _notices.Remove(n); dropped = true; }
                    else n.Next = frame + 60;
                }
                if (dropped) _owner.Journal.Write("main", "startup notice could not be shown after 10 tries, dropped: " + n.Text);
                return;
            }
            if (t != null && !Show(t)) _owner.Journal.Write("main", "chat message could not be shown: " + t);
        }

        private bool Show(string text)
        {
            if (Plugin.OfflineTest)
            {
                lock (Plugin.TestChat) Plugin.TestChat.Add(text);
                return true;
            }
            if (!_searched)
            {
                _searched = true;
                _displayMessage = (IntPtr)Plugin.RepositoryAddress("Gui:DisplayMessage");
                _owner.Journal.Write("main", $"Gui:DisplayMessage at 0x{_displayMessage.ToInt64():X}");
            }
            if (_displayMessage == IntPtr.Zero) return false;
            var chat = SingletonManager.GetSingleton("sChat");
            if (chat == null || chat.Instance == 0) return false;
            var bytes = Encoding.UTF8.GetBytes(text + "\0");
            var mem = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, mem, bytes.Length);
            _texts.Add(mem);
            if (_texts.Count > 20) { Marshal.FreeHGlobal(_texts[0]); _texts.RemoveAt(0); }
            var f = (delegate* unmanaged<nint, nint, float, uint, byte, void>)_displayMessage;
            f(chat.Instance, mem, 0f, 0u, 0);
            return true;
        }
    }

    // ---------- has the hunter walked? (for the lines that wait) ----------
    // A chat line shown while a menu is open, the screen is loading or the hunter is being moved to a camp is not seen. So
    // ChatOut.Defer lines wait until the hunter walks under the player's control: the same hunter in the same stage for
    // StableFrames frames without a jump, and from then on every small step counts. Walked only grows; a line waits until
    // Walked has grown by WalkUnits since it was deferred. Read once per frame in OnUpdate (the game's main thread), with
    // SharpPluginLoader's own Player.MainPlayer and its Position.
    internal sealed class ControlWatch
    {
        internal const int StableFrames = 90;      // about 1.5 s at 60 fps
        internal const float JumpUnits = 300f;     // more than 3 m in one frame: loading or a teleport, not walking (100 units = 1 m)
        internal const float WalkUnits = 100f;     // 1 m walked

        private long _player;
        private int _stage;
        private bool _have;
        private float _x, _y, _z;
        private long _stableFrom;
        private double _walked;

        internal double Walked => Volatile.Read(ref _walked);

        // one frame: the main player's address (0 = none), the stage id and the position
        internal void Step(long frame, long player, int stage, float x, float y, float z)
        {
            if (player == 0 || float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z)) { _have = false; return; }
            if (!_have || player != _player || stage != _stage)
            {
                _have = true; _player = player; _stage = stage; _x = x; _y = y; _z = z; _stableFrom = frame;
                return;
            }
            float dx = x - _x, dy = y - _y, dz = z - _z;
            _x = x; _y = y; _z = z;
            float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (float.IsNaN(d) || float.IsInfinity(d) || d > JumpUnits) { _stableFrom = frame; return; }
            if (frame - _stableFrom >= StableFrames) Volatile.Write(ref _walked, _walked + d);
        }

        // from the game (not in the offline test)
        internal void Sample(long frame)
        {
            if (Plugin.OfflineTest) return;
            long p = 0;
            float x = 0, y = 0, z = 0;
            try
            {
                var mp = SharpPluginLoader.Core.Entities.Player.MainPlayer;
                if (mp != null && mp.Instance != 0)
                {
                    var v = mp.Position;
                    p = mp.Instance; x = v.X; y = v.Y; z = v.Z;
                }
            }
            catch { p = 0; }
            Step(frame, p, p == 0 ? 0 : StageId(), x, y, z);
        }

        // sMhArea+0xD328: the current stage id (-1 when it cannot be read)
        internal static int StageId()
        {
            if (Plugin.OfflineTest) return -1;
            try
            {
                var area = SingletonManager.GetSingleton("sMhArea");
                if (area == null || area.Instance == 0) return -1;
                return Mem.R(area.Instance + 0xD328, out int s) ? s : -1;
            }
            catch { return -1; }
        }
    }

    // ---------- the common outline of a part ----------
    // A part checks the game code it uses (Verify), creates its hooks (CreateHooks) and switches itself off alone: a failed
    // check or an exception changes only its own State. Its settings are read from the owner's live config on every use.
    internal abstract class Part
    {
        internal readonly Plugin Owner;
        internal readonly string Tag;             // "yn", "accept", "retire" (log tag)
        internal volatile bool Ready;             // hooks created and enabled
        internal volatile string State = "loading";
        internal string Detail = "";              // why it is off (for SharpPluginLoader's log)
        internal readonly StringBuilder Checks = new();
        protected readonly List<string> Failed = new();
        private int _errors;

        protected Part(Plugin owner, string tag) { Owner = owner; Tag = tag; }

        protected Env Env => Owner.Env;
        protected Config Cfg => Owner.Cfg;
        protected long Frame => Volatile.Read(ref Owner.Env.Frame);

        internal void W(string s) => Owner.Journal.Write(Tag, s);

        // error lines: at most 100 per part and session
        internal void Error(string s)
        {
            int n = Interlocked.Increment(ref _errors);
            if (n <= 100) W(s);
            else if (n == 101) W("further errors of this part are not logged");
        }

        // the part's own switch, read live
        internal abstract bool SwitchOn { get; }

        // the startup check against the exe at base "exe"; reloaded = a hooked function already starts with a jump
        internal abstract bool Verify(long exe, StringBuilder sb, out bool reloaded);

        // creates and enables the hooks; throws when it cannot
        protected abstract void CreateHooks();

        // disables every hook this part created (each in its own try/catch); the objects stay referenced
        protected abstract void DisableHooks();

        internal virtual void LogPending() { }

        internal void Install()
        {
            bool ok, reloaded = false;
            try { ok = Verify(Env.Exe, Checks, out reloaded); }
            catch (Exception e)
            {
                Ready = false; State = "error"; Detail = $"startup check: {e.GetType().Name}: {e.Message}";
                return;
            }
            if (!ok)
            {
                Ready = false;
                State = reloaded ? "reloaded" : "check-failed";
                Detail = (reloaded ? "a hooked function already starts with a jump; " : "") + "checks that differ: " + string.Join("; ", Failed);
                return;
            }
            try
            {
                CreateHooks();
                Ready = true;
                State = "on";
            }
            catch (Exception e)
            {
                DisableHooks();
                Ready = false;
                State = "hook-failed";
                Detail = $"{e.GetType().Name}: {e.Message}";
            }
        }

        internal void Unload()
        {
            Ready = false;
            DisableHooks();
        }

        // after Hook.Create: enabled, or an exception. In the offline test Hook.Create is not called (null).
        protected static void Activate<T>(SharpPluginLoader.Core.Memory.Hook<T> h, string what)
        {
            if (h == null)
            {
                if (Plugin.OfflineTest) return;
                throw new InvalidOperationException(what + ": Hook.Create returned nothing");
            }
            if (!h.IsEnabled) h.Enable();
            if (!h.IsEnabled) throw new InvalidOperationException(what + " created but not enabled");
        }

        protected static void TryDisable<T>(SharpPluginLoader.Core.Memory.Hook<T> h)
        {
            try { h?.Disable(); } catch { }
        }

        // the check helpers shared by the parts; a failing check adds its name to Failed
        protected void Line(StringBuilder sb, string text, bool same, string name)
        {
            sb.Append(text);
            if (!same) Failed.Add(name);
        }
    }
}
