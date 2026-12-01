// DoubleConfirmSkip 1.0.0, quest ticket part.
//
// Presses "accept" on the quest ticket (the paper ticket at the quest board / counter) by itself, with the Lucky Voucher
// ALWAYS off.
//
// How the game opens the ticket:
//   uGUIQuestSelect decide -> builder A exe+0x1143E20 (own quests, callable vtable exe+0x32263D0 -> answer handler
//   exe+0x1141C40) or builder B exe+0x1143FB0 (join lists / SOS, exe+0x3226400 -> exe+0x11415E0) -> OpenTicket
//   exe+0x114F4B0 -> exe+0x1140250, which queues a GUI request (sMhGUI+0x8F68, 0xB8 bytes) holding the ticket window,
//   the flag "open" and a 0x68-byte heap command (vtable exe+0x3226A00) that carries its own copy of the 0x50-byte
//   request at command+0x10. The request processor exe+0x1AD9D20 FIRST sets the window's open request (exe+0x1FB7CF0:
//   +0x2298 |= 0x10, owner handle) and THEN runs the command (exe+0x1142AA0), which jumps to
//   uGUITicketWindow::Push exe+0x1EFC350(tw, req = command+0x10, u8 voucherAvail, u8 isOwn). Push copies the request
//   into the window's ring of 4 (exe+0x1EFB4F0 calls the callable's copy slot; it does not take it) and sets
//   +0x2298 |= 0x80000000. The generic GUI update exe+0x1FB6A70, while the window is closed, calls slot 79
//   (exe+0x1EFC600: pops the ring into the shown request +0x2920, impl +0x2968) and then opens the window.
//
// Why the original Push is NOT skipped:
//   the open request is set before Push runs. Without Push the ring stays empty, and the window would still open,
//   showing the previous (stale) ticket with no answer function at all. So the original Push always runs.
//
// What the part does, per ticket (only for the two known keys, only when every check at load passed):
//   own quest (key exe+0x32263D0) and AcceptOwn, or join/SOS (key exe+0x3226400) and AcceptJoin, Enabled and
//   AcceptEnabled on, the key HoldKeyForNormal not held, request type 9, isOwn matching the key, no other automatic ticket
//   in progress, and the window holding no other ticket (none shown, none queued):
//     1. copies the game's answer callable into its own buffer (the callable's own copy slot);
//     2. puts a small wrapper callable in the request for the duration of the original Push call (the window copies the
//        wrapper), then puts the request's bytes back unchanged. The original Push gets voucherAvail = 0 for this ticket.
//        Push only stores it at +0x2AC4 (exe+0x1EFC414), and the voucher toggle (exe+0x1EFB81C), the stamp in decide
//        (exe+0x1EFB86F) and the voucher icons of init (slot 90) all test +0x2AC4. So the automatic ticket offers no
//        voucher at all; init shows the game's own line for a quest where vouchers cannot be used instead.
//     3. on a later OnUpdate, when the window shows THIS ticket, is fully open (phase 2), had input focus in its last
//        update (+0x22C2 != 0), the voucher toggle is off (+0x2AC0 == 1, the window's own default), no button was
//        pressed yet, HoldKeyForNormal is not held, and that has lasted AcceptDelayFrames frames: calls the window's own
//        decide handler exe+0x1EFB850(tw, 0), exactly what pressing "accept" does.
//        +0x22C1 and +0x229C bit 10 only live inside the window's own update (exe+0x1FB6A70 clears both at its end), so
//        from OnUpdate they are normally 0: bit 10 is kept as a harmless extra check, +0x22C1 is only logged.
//        decide sets the button lock ([tw+0x2908]+0x173 = 1, exe+0x1EFB9A8), the same as a manual press. From then on
//        decline, back/cancel and the voucher toggle are ignored. With the voucher off the window's timer is 1.0,
//        counted down by sMain+0x94 (elapsed time in 60-fps frames), so the window answers on its next update or so,
//        and closes itself.
//        The only way to stop the press is HoldKeyForNormal: held when picking the quest (read at Push), or held while
//        the ticket opens and during AcceptDelayFrames (read on every frame before the press).
//     4. the wrapper calls the game's callable with u8 voucher = 0 ALWAYS (whatever the window passed) and the window's
//        answer (0 = Yes, 1 = decline, 2 = cancel; after the press it can only be 0), then destroys the copy.
//        If the window passed voucher 1 (only possible if a later normal Push re-enabled +0x2AC4), the chat says that
//        the voucher was not used.
//   A ticket the part stops pressing (hold key, toggle, give-up, switched off) is left to the player. It offers no
//   voucher (step 2): to use one, go back and pick the quest again with HoldKeyForNormal held.
//   Tickets the window drops without an answer (slot 91 close, or the oldest of a full queue of 4) are noticed and our
//   copy is destroyed without calling it, as the game destroys its own: a pressed ticket is checked on every frame, the
//   others (stopped, or not found after Push) every SweepFrames frames, in the shown request and the live queue entries.
//   The chat line after the press says the accept was CHOSEN, not that the quest was accepted: the game's handler can
//   still stop on its own checks (exe+0x114A860 for investigations, the session checks of join/SOS).
//   Anything else (other key, a failed check, switched off, the hold key held, AcceptJoin off for join/SOS): the
//   original Push runs with nothing changed, i.e. the normal ticket window, where the player may use a voucher.
// There is no setting that passes voucher = 1.
//
// Safety: hooked only on build 421810 (PE timestamp 0x66D13CB6) with the known start bytes of every function used, the
// call/jump/lea cross references of the chain (queue thunk -> Push, OpenTicket -> queue, builders -> OpenTicket and
// their key vtables, key vtable call slots -> the answer handlers, ticket window vtable slots); every read of game
// memory goes through ReadProcessMemory; the hook and the wrapper are wrapped in try/catch; the hook and the wrapper
// functions stay alive for good (a reload while running cannot leave dangling pointers).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SharpPluginLoader.Core.Memory;

namespace DoubleConfirmSkip
{
    internal sealed unsafe class AcceptPart : Part
    {
        private const uint Build421810 = 0x66D13CB6;

        // ---------- exe offsets (base 0x140000000) ----------
        private const long PushRva = 0x1EFC350;        // uGUITicketWindow::Push(tw, req, u8 voucherAvail, u8 isOwn)
        private const long QueueRva = 0x1140250;       // queues the GUI request with the Push command
        private const long OpenTicketRva = 0x114F4B0;  // uGUIQuestSelect::OpenTicket(qs, req)
        private const long BuilderARva = 0x1143E20;    // own quests
        private const long BuilderBRva = 0x1143FB0;    // join lists / SOS
        private const long HandlerARva = 0x1141C40;    // answer handler of key A
        private const long HandlerBRva = 0x11415E0;    // answer handler of key B
        private const long DecideRva = 0x1EFB850;      // ticket window decide(tw, int button)
        private const long SlotCopyRva = 0x1EFB4F0;    // request assign used by Push (copies the callable)
        private const long ThunkRva = 0x1142AA0;       // the command's call slot: jmp Push(tw, cmd+0x10, cmd[0x60], cmd[0x61])
        private const long CmdVtRva = 0x3226A00;       // the command lambda vtable
        private const long KeyOwnRva = 0x32263D0;      // callable vtable of builder A (own quests)
        private const long KeyJoinRva = 0x3226400;     // callable vtable of builder B (join lists / SOS)
        private const long TicketVtRva = 0x3486A10;    // uGUITicketWindow vtable

        // ---------- uGUITicketWindow fields ----------
        private const int OffAlive = 0x0C, OffPhase = 0x1D04, OffFlags = 0x2298, OffInput = 0x229C, OffFocus1 = 0x22C1, OffFocus2 = 0x22C2;
        private const int OffButtons = 0x2908, OffBtnLock = 0x173;
        private const int OffShownMode = 0x2924, OffShownType = 0x292C, OffShownStore = 0x2930, OffShownImpl = 0x2968;
        private const int OffRing = 0x2970, OffRingHead = 0x2AB0, OffRingCount = 0x2AB8;
        private const int OffToggle = 0x2AC0, OffVoucherAvail = 0x2AC4, OffStamp = 0x2AC5, OffIsOwn = 0x2AC6, OffTimer = 0x2AC8;
        // ---------- request (0x50 bytes) ----------
        private const int ReqMode = 0x04, ReqType = 0x0C, ReqStore = 0x10, ReqImpl = 0x48, FnBytes = 0x40;
        // ---------- uGUIQuestSelect fields (only read for the log) ----------
        private const int QsOwnOrJoin = 0x2918, QsMode = 0x2920, QsQuestId = 0x292C;

        private const int GiveUpFrames = 600;          // not pressed within this many frames after Push: left to the player
        private const int AnswerWaitFrames = 900;      // pressed but no answer within this many frames: logged
        private const int SweepFrames = 30;            // tickets that are not stepped any more are checked this often
        private const int MissesToRelease = 2;         // released after this many checks in a row that find it nowhere

        private static readonly (string name, long rva, byte[] start)[] Starts =
        {
            ("ticket Push", PushRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x6C, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x48, 0x89, 0x7C, 0x24, 0x20, 0x41, 0x56, 0x48, 0x83, 0xEC, 0x20 }),
            ("ticket queue", QueueRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10, 0x48, 0x89, 0x7C, 0x24, 0x18, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x8D, 0x6C, 0x24 }),
            ("OpenTicket", OpenTicketRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x6C, 0x24, 0x18, 0x56, 0x57, 0x41, 0x56, 0x48, 0x81, 0xEC, 0x80, 0x00, 0x00, 0x00, 0x8B, 0x02, 0x48 }),
            ("builder A", BuilderARva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x7C, 0x24, 0x10, 0x55, 0x48, 0x8D, 0x6C, 0x24, 0xA9, 0x48, 0x81, 0xEC, 0x00, 0x01, 0x00, 0x00, 0x8B }),
            ("builder B", BuilderBRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x10, 0x55, 0x48, 0x8D, 0x6C, 0x24, 0xA9, 0x48, 0x81, 0xEC, 0x00, 0x01, 0x00, 0x00, 0x83, 0xB9, 0x5C, 0x36, 0x00, 0x00 }),
            ("answer handler A", HandlerARva, new byte[] { 0x48, 0x8B, 0xC4, 0x48, 0x89, 0x58, 0x10, 0x48, 0x89, 0x78, 0x18, 0x55, 0x48, 0x8D, 0xA8, 0x98, 0xFE, 0xFF, 0xFF, 0x48, 0x81, 0xEC, 0x60, 0x02 }),
            ("answer handler B", HandlerBRva, new byte[] { 0x40, 0x55, 0x57, 0x41, 0x57, 0x48, 0x8D, 0x6C, 0x24, 0xB9, 0x48, 0x81, 0xEC, 0xE0, 0x00, 0x00, 0x00, 0x44, 0x0F, 0xB6, 0xFA, 0x48, 0x8B, 0xF9 }),
            ("ticket decide", DecideRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x30, 0x48, 0x8B, 0xD9, 0x85, 0xD2, 0x0F, 0x85, 0xD9, 0x00, 0x00, 0x00, 0xC7, 0x81, 0xC8 }),
            ("request assign", SlotCopyRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x7C, 0x24, 0x10, 0x55, 0x48, 0x8D, 0x6C, 0x24, 0xA9 }),
            // inside the request assign: r8 = [req+0x48] ... call [rax] (the callable's copy slot: the request is copied, not taken)
            ("request assign copies the callable", 0x1EFB526, new byte[] { 0x4C, 0x8B, 0x42, 0x48, 0x48, 0x89, 0x4D, 0x0F, 0x4D, 0x85, 0xC0, 0x74, 0x13, 0x49, 0x8B, 0x00, 0x48, 0x8D, 0x55, 0xD7, 0x49, 0x8B, 0xC8, 0xFF, 0x10 }),
            // the command thunk: r9 = cmd[0x61], r8 = cmd[0x60], rdx = cmd+0x10, rcx = *arg; jmp Push
            ("command thunk", ThunkRva, new byte[] { 0x44, 0x0F, 0xB6, 0x49, 0x61, 0x48, 0x8B, 0xC2, 0x44, 0x0F, 0xB6, 0x41, 0x60, 0x48, 0x8D, 0x51, 0x10, 0x48, 0x8B, 0x08, 0xE9 }),
            // key call slots: r8d = *answer, rcx += 8 (captures), edx = *voucher; jmp handler
            ("own-quest call slot", 0x1142AD0, new byte[] { 0x45, 0x8B, 0x00, 0x48, 0x83, 0xC1, 0x08, 0x0F, 0xB6, 0x12, 0xE9 }),
            ("join call slot", 0x1142930, new byte[] { 0x45, 0x8B, 0x00, 0x48, 0x83, 0xC1, 0x08, 0x0F, 0xB6, 0x12, 0xE9 }),
            ("ticket update (slot 76)", 0x1EFC2A0, new byte[] { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x20, 0xF7, 0x81, 0x98, 0x22, 0x00, 0x00, 0x11, 0x00, 0x00, 0x80 }),
            ("ticket pop (slot 79)", 0x1EFC600, new byte[] { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x83, 0xB9, 0xB8, 0x2A, 0x00, 0x00, 0x00, 0x48, 0x8B }),
            ("ticket init (slot 90)", 0x1EFBA20, new byte[] { 0x48, 0x83, 0xEC, 0x58, 0x8B, 0x91, 0x28, 0x29, 0x00, 0x00, 0x48, 0x8B, 0x81, 0x08, 0x29, 0x00 }),
            // voucherAvail: Push only stores r8b at +0x2AC4 (mov [rbx+0x2AC4], r14b); the toggle and the stamp in decide
            // test it (cmp byte [rcx+0x2AC4], dl). Automatic tickets get 0, so the window offers no voucher.
            ("Push stores voucherAvail at +0x2AC4", 0x1EFC414, new byte[] { 0x44, 0x88, 0xB3, 0xC4, 0x2A, 0x00, 0x00 }),
            ("ticket toggle tests +0x2AC4", 0x1EFB810, new byte[] { 0x85, 0xD2, 0x75, 0x3B, 0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8B, 0xD9, 0x38, 0x91, 0xC4, 0x2A, 0x00, 0x00, 0x74, 0x26 }),
            ("decide tests +0x2AC4 before the stamp", 0x1EFB86F, new byte[] { 0x38, 0x91, 0xC4, 0x2A, 0x00, 0x00, 0x0F, 0x84, 0x21, 0x01, 0x00, 0x00 }),
        };

        // E8 / E9 rel32 at site -> target
        private static readonly (string name, long site, byte op, long target)[] Branches =
        {
            ("command thunk jumps to Push", 0x1142AB4, 0xE9, PushRva),
            ("own-quest call slot jumps to handler A", 0x1142ADA, 0xE9, HandlerARva),
            ("join call slot jumps to handler B", 0x114293A, 0xE9, HandlerBRva),
            ("OpenTicket calls the queue", 0x114F5F7, 0xE8, QueueRva),
            ("builder A calls OpenTicket", 0x1143F73, 0xE8, OpenTicketRva),
            ("builder B calls OpenTicket", 0x1144160, 0xE8, OpenTicketRva),
            ("Push calls the request assign", 0x1EFC3C6, 0xE8, SlotCopyRva),
        };

        // lea r64, [rip+disp32] (48 8D modrm) at site -> target
        private static readonly (string name, long site, byte modrm, long target)[] Leas =
        {
            ("the queue builds the command with vtable exe+0x3226A00", 0x1140336, 0x05, CmdVtRva),
            ("builder A uses key exe+0x32263D0", 0x1143E49, 0x05, KeyOwnRva),
            ("builder B uses key exe+0x3226400", 0x1144020, 0x05, KeyJoinRva),
            ("ticket button setup (slot 74) binds decide", 0x1EFBF88, 0x15, DecideRva),
        };

        // vtable slots
        private static readonly (string name, long vt, int slot, long expect)[] Slots =
        {
            ("command vtable [2] = thunk", CmdVtRva, 2, ThunkRva),
            ("own key [0] copy", KeyOwnRva, 0, 0x11423C0),
            ("own key [1] move", KeyOwnRva, 1, 0x11423C0),
            ("own key [2] call", KeyOwnRva, 2, 0x1142AD0),
            ("own key [3] type", KeyOwnRva, 3, 0x1142ED0),
            ("own key [4] delete", KeyOwnRva, 4, 0x2AA260),
            ("own key [5] get", KeyOwnRva, 5, 0x240700),
            ("join key [0] copy", KeyJoinRva, 0, 0x1142210),
            ("join key [1] move", KeyJoinRva, 1, 0x1142210),
            ("join key [2] call", KeyJoinRva, 2, 0x1142930),
            ("join key [3] type", KeyJoinRva, 3, 0x1142E00),
            ("join key [4] delete", KeyJoinRva, 4, 0x2AA260),
            ("join key [5] get", KeyJoinRva, 5, 0x240700),
            ("ticket window [74] button setup", TicketVtRva, 74, 0x1EFBF40),
            ("ticket window [76] update", TicketVtRva, 76, 0x1EFC2A0),
            ("ticket window [79] pop", TicketVtRva, 79, 0x1EFC600),
            ("ticket window [90] init", TicketVtRva, 90, 0x1EFBA20),
            ("ticket window [91] close", TicketVtRva, 91, 0x1EFB9C0),
        };

        internal static AcceptPart Instance;   // for the wrapper's entry points
        private delegate* unmanaged<nint, int, void> _fnDecide;

        internal AcceptPart(Plugin owner) : base(owner, "accept") { }

        internal override bool SwitchOn { get { var c = Cfg; return c != null && c.AcceptEnabled; } }

        private string HoldSetting => Env.HoldSetting;

        // ---------- startup check ----------
        internal override bool Verify(long exe, StringBuilder sb, out bool reloaded)
        {
            Failed.Clear();
            bool ok = true;
            reloaded = false;
            foreach (var (name, rva, start) in Starts)
            {
                var b = new byte[start.Length];
                bool same = Mem.ReadBytes(exe + rva, b) && b.AsSpan().SequenceEqual(start);
                if (!same && rva == PushRva && (b[0] == 0xE9 || b[0] == 0xFF)) reloaded = true;
                Line(sb, $"\n      {name} exe+0x{rva:X}: {(same ? "ok" : "DIFFERENT " + BitConverter.ToString(b))}", same, name);
                ok &= same;
            }
            foreach (var (name, site, op, target) in Branches)
            {
                bool same = Mem.R(exe + site, out byte o) && o == op && Mem.R(exe + site + 1, out int rel) && exe + site + 5 + rel == exe + target;
                Line(sb, $"\n      {name} (exe+0x{site:X}): {(same ? "ok" : "DIFFERENT")}", same, name);
                ok &= same;
            }
            foreach (var (name, site, modrm, target) in Leas)
            {
                bool same = Mem.R(exe + site, out byte rex) && rex == 0x48 && Mem.R(exe + site + 1, out byte opc) && opc == 0x8D &&
                            Mem.R(exe + site + 2, out byte m) && m == modrm && Mem.R(exe + site + 3, out int disp) && exe + site + 7 + disp == exe + target;
                Line(sb, $"\n      {name} (exe+0x{site:X}): {(same ? "ok" : "DIFFERENT")}", same, name);
                ok &= same;
            }
            foreach (var (name, vt, slot, expect) in Slots)
            {
                long v = Mem.P(exe + vt + slot * 8);
                bool same = v == exe + expect;
                Line(sb, $"\n      {name}: {(same ? "ok" : $"DIFFERENT {(v >= exe && v < exe + 0x10000000 ? $"exe+0x{v - exe:X}" : $"0x{v:X}")}")}", same, name);
                ok &= same;
            }
            return ok;
        }

        // ---------- hook ----------
        // Four register arguments are passed through unchanged (r8 / r9 hold the zero-extended u8 values).
        private Hook<Plugin.PushFn> _hook;
        private Plugin.PushFn _hookFn;
        private volatile Plugin.PushFn _original;
        [ThreadStatic] private static bool _inHook;

        protected override void CreateHooks()
        {
            Instance = this;
            // the wrapper's functions (static, callable from the game)
            _fnCopy = (nint)(delegate* unmanaged<nint, nint, nint>)&WrapCopy;
            _fnCall = (nint)(delegate* unmanaged<nint, nint, nint, void>)&WrapCall;
            _fnDelete = (nint)(delegate* unmanaged<nint, byte, void>)&WrapDelete;
            _fnDecide = (delegate* unmanaged<nint, int, void>)(Env.Exe + DecideRva);
            _hookFn = OnPush;
            var h = Plugin.CreateHook(Tag, Env.Exe + PushRva, _hookFn);
            _hook = h;
            if (h != null) _original = h.Original;
            Activate(h, "ticket Push hook");
        }

        protected override void DisableHooks() => TryDisable(_hook);

        internal override void LogPending()
        {
            int n;
            lock (Owner._lock) n = _recs.Values.Count(r => !r.Done);
            W($"unload (tickets of this part still waiting for an answer: {n}; their wrapper stays usable)");
        }

        private void CallOriginal(nint tw, nint req, nint a3, nint a4)
        {
            var o = _original;
            if (o == null)
            {
                var sw = Stopwatch.StartNew();
                while ((o = _original) == null && sw.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                if (o == null) { W("original Push not available, ticket dropped (this should never happen)"); return; }
            }
            o(tw, req, a3, a4);
        }

        private int _count;
        private readonly HashSet<long> _dumped = new();

        private void OnPush(nint tw, nint req, nint voucherAvail, nint isOwn)
        {
            if (_inHook) { CallOriginal(tw, req, voucherAvail, isOwn); return; }
            Rec rec = null;
            bool wrapped = false;
            _inHook = true;
            try
            {
                try { rec = Decide(tw, req, (byte)voucherAvail, (byte)isOwn); }
                catch (Exception e) { rec = null; try { Error($"error while deciding, normal ticket: {e.GetType().Name}: {e.Message}"); } catch { } }
                if (rec != null)
                {
                    try { wrapped = Wrap(req, rec); }
                    catch (Exception e) { wrapped = false; try { Error($"error while wrapping: {e.GetType().Name}: {e.Message}"); } catch { } }
                    if (!wrapped)
                    {
                        try { W($"  -> could not put the wrapper in, normal ticket (#{rec.Id})"); Release(rec); } catch { }
                        rec = null;
                    }
                }
            }
            catch (Exception e)
            {
                try { Error($"error before Push, normal ticket: {e.GetType().Name}: {e.Message}"); } catch { }
                if (wrapped && rec != null) { try { Unwrap(req, rec); } catch { } }
                if (rec != null) { try { Release(rec); } catch { } }
                rec = null; wrapped = false;
            }
            finally { _inHook = false; }

            // Automatic ticket: voucherAvail 0, so the window offers no voucher toggle and decide plays no stamp
            // (both test +0x2AC4, which only Push writes). The normal ticket gets the game's own value.
            CallOriginal(tw, req, wrapped ? 0 : voucherAvail, isOwn);

            if (wrapped)
            {
                try { Unwrap(req, rec); }
                catch (Exception e) { try { Error($"error while restoring the request: {e.GetType().Name}: {e.Message}"); } catch { } }
                try { AfterPush(tw, rec); }
                catch (Exception e) { try { Error($"error after Push: {e.GetType().Name}: {e.Message}"); } catch { } }
            }
        }

        private sealed class Rec
        {
            public long Id;
            public long KeyVt;
            public string Kind;
            public int Mode, Type, QuestId, ListIndex;
            public long Qs, Tw;
            public nint Buf, Copy;           // our own copy of the game's answer callable
            public byte[] Saved;             // the request's std::function bytes, put back after Push
            public bool Done, Auto, Pressed, Stopped;
            public long PushFrame, ShownFrame = -1, PressFrame;
            public int GateFrames, Misses;
            public string LastWait;
        }

        private readonly Dictionary<long, Rec> _recs = new();
        private long _nextId;

        private Rec Decide(long tw, long req, byte voucherAvail, byte isOwn)
        {
            int n = Interlocked.Increment(ref _count);
            long exe = Env.Exe;
            Mem.R(req + ReqMode, out int mode);
            Mem.R(req + ReqType, out int type);
            long impl = Mem.P(req + ReqImpl);
            long vt = impl == 0 ? 0 : Mem.P(impl);
            string key = vt == 0 ? "none" : Env.Where(vt);
            string kind = vt == exe + KeyOwnRva ? "own quest" : vt == exe + KeyJoinRva ? "join list / SOS" : "unknown";
            long qs = 0; int idx = -1, questId = -1, qsMode = -1, qsJoin = -1;
            if (impl != 0 && Env.InExe(vt))
            {
                qs = Mem.P(impl + 8);
                Mem.R(impl + 0x10, out idx);
                if (Mem.Plausible(qs)) { Mem.R(qs + QsQuestId, out questId); Mem.R(qs + QsMode, out qsMode); Mem.R(qs + QsOwnOrJoin, out qsJoin); }
            }
            Mem.R(tw + OffRingCount, out long ringCount);
            Mem.R(tw + OffPhase, out int phase);
            Mem.R(tw + OffFlags, out uint flags);
            long shownImpl = Mem.P(tw + OffShownImpl);
            string head = $"TICKET #{n} key={key} ({kind}) mode={mode} type={type} voucherAvail={voucherAvail} isOwn={isOwn} " +
                          $"quest={questId} list index={idx} (quest select 0x{qs:X}: mode {qsMode}, list kind {qsJoin}) " +
                          $"window 0x{tw:X} phase {phase} flags 0x{flags:X} queued before {ringCount}; thread {Mem.GetCurrentThreadId()}";
            bool first;
            lock (Owner._lock) first = vt != 0 && _dumped.Add(vt);
            if (first)
            {
                var slots = new StringBuilder();
                for (int i = 0; i < 6; i++) slots.Append(i == 0 ? "" : " ").Append($"[{i}]{Env.Where(Mem.P(vt + i * 8))}");
                var raw = new byte[0x50];
                head += $"\n    callable 0x{impl:X}{(impl == req + ReqStore ? " (inline)" : "")} slots: {slots}" +
                        $"\n    request bytes: {(Mem.ReadBytes(req, raw) ? BitConverter.ToString(raw) : "(could not read)")}";
            }

            bool own = vt != 0 && vt == exe + KeyOwnRva, join = vt != 0 && vt == exe + KeyJoinRva;
            bool pending;
            lock (Owner._lock) pending = _recs.Values.Any(r => r.Auto && !r.Done && !r.Stopped);
            var c = Cfg;
            string why = c == null ? "plugin not ready"
                : Rules.TicketWhyNormal(Ready, c.Enabled, c.AcceptEnabled, own, join, c.AcceptOwn, c.AcceptJoin, type, isOwn,
                                        Env.HoldKeyDown(), HoldSetting, pending, Mem.P(tw) == exe + TicketVtRva, shownImpl, ringCount);

            if (why != null)
            {
                W(head + "\n    -> NORMAL ticket window (" + why + ")");
                return null;
            }
            var rec = MakeCopy(impl);
            if (rec == null)
            {
                W(head + "\n    -> NORMAL ticket window (could not copy the answer callable)");
                return null;
            }
            rec.KeyVt = vt; rec.Kind = kind; rec.Mode = mode; rec.Type = type; rec.QuestId = questId; rec.ListIndex = idx;
            rec.Qs = qs; rec.Tw = tw; rec.PushFrame = Frame; rec.Auto = true;
            W(head + $"\n    -> AUTO #{rec.Id}: wrapper in, original Push called with voucherAvail 0 (the game's value " +
              $"{voucherAvail}; no voucher toggle on this ticket); \"accept\" will be pressed on the window " +
              $"(voucher always 0); copy 0x{rec.Copy:X}");
            return rec;
        }

        private void AfterPush(long tw, Rec r)
        {
            Mem.R(tw + OffRingCount, out long count);
            Mem.R(tw + OffRingHead, out long head);
            Mem.R(tw + OffFlags, out uint flags);
            bool found = false;
            if (count >= 1 && count <= 4 && head >= 0 && head <= 3)
            {
                long slot = tw + OffRing + ((head + count - 1) & 3) * 0x50;
                long impl = Mem.P(slot + ReqImpl);
                found = impl != 0 && Mem.P(impl) == (long)WrapVtable(r.KeyVt) && Mem.P(impl + 8) == r.Id;
            }
            if (found) W($"  #{r.Id}: queued in the window (count {count}, head {head}, flags 0x{flags:X})");
            else
            {
                r.Auto = false;
                W($"  #{r.Id}: WARNING our wrapper is not at the end of the window's queue (count {count}, head {head}); " +
                  "nothing is pressed, the ticket is left to the player (our copy is released once the window holds it " +
                  "nowhere without having answered it)");
            }
        }

        // A copy of the game's callable in our own memory, made with its own copy function.
        private Rec MakeCopy(long impl)
        {
            long vt = Mem.P(impl);
            long fCopy = Mem.P(vt);
            if (!Env.InExe(fCopy) || !Env.InExe(Mem.P(vt + 0x10)) || !Env.InExe(Mem.P(vt + 0x20))) return null;
            nint buf = Marshal.AllocHGlobal(0x60);
            new Span<byte>((void*)buf, 0x60).Clear();
            nint copy = ((delegate* unmanaged<nint, nint, nint>)fCopy)((nint)impl, buf);
            if (copy == 0) { Marshal.FreeHGlobal(buf); return null; }
            var r = new Rec { Buf = buf, Copy = copy };
            lock (Owner._lock) { r.Id = ++_nextId; _recs[r.Id] = r; }
            return r;
        }

        // Destroys our copy with the callable's own delete (the game's callable itself is not called here).
        private void Release(Rec r)
        {
            if (r.Copy != 0)
            {
                long vt = Mem.P(r.Copy);
                long fDel = Mem.P(vt + 0x20);
                if (Env.InExe(fDel)) ((delegate* unmanaged<nint, byte, void>)fDel)(r.Copy, (byte)(r.Copy != r.Buf ? 1 : 0));
                r.Copy = 0;
            }
            if (r.Buf != 0) { Marshal.FreeHGlobal(r.Buf); r.Buf = 0; }
            r.Done = true;
            lock (Owner._lock) _recs.Remove(r.Id);
        }

        // ---------- wrapper ----------
        private static nint _fnCopy, _fnCall, _fnDelete;
        private readonly Dictionary<long, nint> _wrapVt = new();

        private nint WrapVtable(long origVt)
        {
            lock (Owner._lock)
            {
                if (_wrapVt.TryGetValue(origVt, out var v)) return v;
                v = Marshal.AllocHGlobal(6 * 8);
                Marshal.WriteInt64(v, 0, _fnCopy);
                Marshal.WriteInt64(v, 8, _fnCopy);               // move = copy (the wrapper is two plain values)
                Marshal.WriteInt64(v, 16, _fnCall);
                Marshal.WriteInt64(v, 24, Mem.P(origVt + 24));   // target type: the game's own
                Marshal.WriteInt64(v, 32, _fnDelete);
                Marshal.WriteInt64(v, 40, Mem.P(origVt + 40));   // get: the game's own
                _wrapVt[origVt] = v;
                return v;
            }
        }

        private bool Wrap(long req, Rec r)
        {
            var saved = new byte[FnBytes];
            if (!Mem.ReadBytes(req + ReqStore, saved)) return false;
            r.Saved = saved;
            nint wvt = WrapVtable(r.KeyVt);
            byte* p = (byte*)req;
            new Span<byte>(p + ReqStore, FnBytes).Clear();
            *(long*)(p + ReqStore) = wvt;
            *(long*)(p + ReqStore + 8) = r.Id;
            *(long*)(p + ReqImpl) = req + ReqStore;
            return true;
        }

        private void Unwrap(long req, Rec r)
        {
            byte* p = (byte*)req;
            for (int i = 0; i < FnBytes; i++) p[ReqStore + i] = r.Saved[i];
        }

        [UnmanagedCallersOnly]
        private static nint WrapCopy(nint self, nint where)
        {
            try
            {
                if (where == 0) return 0;
                *(long*)where = *(long*)self;
                *(long*)(where + 8) = *(long*)(self + 8);
                return where;
            }
            catch { return where; }
        }

        // Copies of the wrapper are made and dropped by the game (temporaries, the window's queue): nothing to free here.
        // Our copy of the game's callable is destroyed when the window answers.
        [UnmanagedCallersOnly]
        private static void WrapDelete(nint self, byte deallocate) { }

        [UnmanagedCallersOnly]
        private static void WrapCall(nint self, nint voucherPtr, nint answerPtr)
        {
            try { Instance?.Answered(self, voucherPtr, answerPtr); } catch { }
        }

        private void Chat(string id) => Owner.Chat.Enqueue(Texts.Get(id, Env.En, "key", Env.HoldName));

        private void Answered(nint self, nint voucherPtr, nint answerPtr)
        {
            long id = *(long*)(self + 8);
            Rec r;
            lock (Owner._lock) _recs.TryGetValue(id, out r);
            byte v = voucherPtr != 0 ? *(byte*)voucherPtr : (byte)0;
            int a = answerPtr != 0 ? *(int*)answerPtr : -1;
            if (r == null || r.Done || r.Copy == 0) { W($"answer for an unknown or finished ticket (#{id}, voucher {v}, answer {a}) ignored"); return; }
            if (answerPtr == 0) a = 2; // never happens in the game's window; treated as cancel
            string by = r.Pressed ? "after the plugin pressed accept" : "pressed by the player";
            W($"ANSWER #{id} from the ticket window ({by}): voucher flag from the window {v} (ignored: 0 is passed), " +
              $"answer {a} ({(a == 0 ? "Yes / accept" : a == 1 ? "decline" : a == 2 ? "cancel" : "?")}); quest {r.QuestId}; thread {Mem.GetCurrentThreadId()}");
            long vt = Mem.P(r.Copy);
            long fCall = Mem.P(vt + 0x10);
            if (!Env.InExe(fCall)) { W($"  #{id}: could not pass the answer on: the copy's call function is not in the exe"); Release(r); return; }
            r.Done = true; // never call it twice
            byte* vb = stackalloc byte[8];
            int* ab = stackalloc int[2];
            for (int i = 0; i < 8; i++) vb[i] = 0;   // the Lucky Voucher flag: ALWAYS 0
            ab[0] = a; ab[1] = 0;
            ((delegate* unmanaged<nint, nint, nint, void>)fCall)(r.Copy, (nint)vb, (nint)ab);
            Release(r);
            W($"  #{id}: passed on to the game (voucher 0, answer {a})");
            if (v != 0 && a != 0) W($"  #{id}: the window passed voucher {v} with answer {a}; 0 was passed (nothing accepted)");
            if (v != 0 && a == 0)
            {
                // Only possible when something re-enabled the toggle on this ticket (a later normal Push writes +0x2AC4).
                // The window may have played the voucher stamp, but the voucher was not used: tell the player.
                W($"  #{id}: the window passed voucher {v}; the Lucky Voucher was NOT used (0 was passed); chat notice queued");
                Chat(Env.HoldVk > 0 ? "accept.voucherNotUsed.key" : "accept.voucherNotUsed.nokey");
            }
            // Only what is known here: the plugin pressed and the window answered Yes. The game's handler can still stop
            // on its own checks (investigations exe+0x114A860, the session checks of join/SOS), so no "accepted" claim.
            var c = Cfg;
            if (a == 0 && r.Pressed && c != null && c.AcceptChat)
                Chat(r.KeyVt == Env.Exe + KeyJoinRva ? "accept.chosenJoin" : "accept.chosenOwn");
        }

        // ---------- pressing "accept" (on a later frame, from OnUpdate) ----------
        internal void Tick()
        {
            if (!Ready || Cfg == null) return;
            List<Rec> list;
            lock (Owner._lock) list = _recs.Values.Where(r => r.Auto && !r.Done && !r.Stopped).ToList();
            foreach (var r in list) Step(r);
            if (Frame % SweepFrames == 0) Sweep();
        }

        private void Wait(Rec r, string why)
        {
            if (why == r.LastWait) return;
            r.LastWait = why;
            W($"  #{r.Id} WAIT: {why}");
        }

        private void Stop(Rec r, string why)
        {
            r.Stopped = true;
            W($"  #{r.Id} NOT PRESSED: {why}");
        }

        // 1 = the window holds our wrapper (as the shown request or in the live part of its queue), 0 = it does not,
        // -1 = cannot tell. The window copies requests (Push into the queue, slot 79 from the queue into the shown request)
        // and clears the shown function only after calling it (answer) or in slot 91 (closed without an answer). The
        // stale queue entry that slot 79 leaves behind is outside head..head+count-1 and is not counted.
        private int Holds(Rec r)
        {
            long tw = r.Tw;
            if (Mem.P(tw) != Env.Exe + TicketVtRva) return 0; // the window object is gone; its copies went with it
            long wvt = (long)WrapVtable(r.KeyVt);
            long shown = Mem.P(tw + OffShownImpl);
            if (shown != 0 && Mem.P(shown) == wvt && Mem.P(shown + 8) == r.Id) return 1;
            if (!Mem.R(tw + OffRingCount, out long count) || !Mem.R(tw + OffRingHead, out long head)) return -1;
            if (count < 0 || count > 4 || head < 0 || head > 3) return -1;
            for (long i = 0; i < count; i++)
            {
                long impl = Mem.P(tw + OffRing + ((head + i) & 3) * 0x50 + ReqImpl);
                if (impl != 0 && Mem.P(impl) == wvt && Mem.P(impl + 8) == r.Id) return 1;
            }
            return 0;
        }

        // Counts checks in a row that find the ticket nowhere; true when it is time to release it.
        private bool Gone(Rec r)
        {
            int h = Holds(r);
            if (h != 0) { r.Misses = 0; return false; }
            return ++r.Misses >= MissesToRelease;
        }

        // Tickets that are not stepped any more (stopped, or not found after Push) stay in _recs until the window answers
        // them. When the window drops one without an answer, it is released here without calling it, as the game destroys
        // its own copy.
        private void Sweep()
        {
            List<Rec> list;
            lock (Owner._lock) list = _recs.Values.Where(r => !r.Done && (r.Stopped || !r.Auto)).ToList();
            foreach (var r in list)
            {
                if (r.Done || !Gone(r)) continue;
                W($"  #{r.Id}: the window no longer holds this ticket and never answered it (dropped by the window); " +
                  "our copy is destroyed without calling it");
                Release(r);
            }
        }

        private void Step(Rec r)
        {
            long tw = r.Tw;
            long frame = Frame;
            var c = Cfg;
            if (r.Pressed)
            {
                // The window calls the wrapper (Answered: Done, released) before it clears its shown function, so a ticket
                // the window no longer holds here was closed without an answer (slot 91), as the game itself can do.
                if (Gone(r))
                {
                    W($"  #{r.Id}: pressed, but the window closed the ticket without an answer; " +
                      "our copy is destroyed without calling it");
                    Release(r);
                    return;
                }
                if (frame - r.PressFrame > AnswerWaitFrames)
                {
                    r.Stopped = true;
                    W($"  #{r.Id}: pressed {AnswerWaitFrames} frames ago but no answer came yet; still waiting for the window");
                }
                return;
            }
            if (c == null || !(c.Enabled && c.AcceptEnabled))
            {
                Stop(r, $"{(c != null && c.Enabled ? "AcceptEnabled" : "Enabled (master)")} was switched off; the ticket is left to the player (the voucher stays 0)");
                return;
            }
            // Read on every frame before the press: the player can still stop it after a wrong pick. After the press the
            // game locks the ticket's buttons and nothing can stop it any more.
            if (Env.HoldKeyDown())
            {
                Stop(r, $"{HoldSetting} held before the press; the ticket is left to the player " +
                        "(no voucher on this ticket; the voucher stays 0)");
                Chat("accept.stoppedByKey");
                return;
            }
            if (Mem.P(tw) != Env.Exe + TicketVtRva || !Mem.R(tw + OffAlive, out byte alive) || (alive & 0xE) == 0)
            {
                Wait(r, "the ticket window cannot be read or is not alive");
                if (frame - r.PushFrame > GiveUpFrames) Stop(r, $"not ready within {GiveUpFrames} frames; left to the player");
                return;
            }
            long impl = Mem.P(tw + OffShownImpl);
            bool ours = impl != 0 && Mem.P(impl) == (long)WrapVtable(r.KeyVt) && Mem.P(impl + 8) == r.Id;
            if (!ours)
            {
                if (r.ShownFrame >= 0)
                {
                    // The window calls its answer before it destroys it, so this ticket was dropped without an answer
                    // (as the game itself would drop it). Our copy is destroyed the same way, without calling it.
                    Stop(r, "our ticket is no longer shown and was not answered; our copy is destroyed without calling it");
                    Release(r);
                    return;
                }
                Wait(r, "our ticket is not shown yet (the window is closed, opening, or shows another ticket)");
                if (frame - r.PushFrame > GiveUpFrames) Stop(r, $"not shown within {GiveUpFrames} frames; left to the player");
                return;
            }
            Mem.R(tw + OffPhase, out int phase);
            if (r.ShownFrame < 0)
            {
                r.ShownFrame = frame;
                Mem.R(tw + OffShownMode, out int sm);
                Mem.R(tw + OffShownType, out int st);
                Mem.R(tw + OffVoucherAvail, out byte va);
                Mem.R(tw + OffIsOwn, out byte io);
                W($"  #{r.Id}: shown by the window (phase {phase}, mode {sm}, type {st}, voucherAvail {va}, isOwn {io}) " +
                  $"{frame - r.PushFrame} frames after Push");
            }
            Mem.R(tw + OffFlags, out uint flags);
            Mem.R(tw + OffInput, out uint input);
            Mem.R(tw + OffFocus1, out byte f1);
            Mem.R(tw + OffFocus2, out byte f2);
            Mem.R(tw + OffTimer, out float timer);
            Mem.R(tw + OffStamp, out byte stamp);
            Mem.R(tw + OffToggle, out int toggle);
            long buttons = Mem.P(tw + OffButtons);
            bool lockOk = Mem.R(buttons + OffBtnLock, out byte btnLock);
            if (phase != 2)
            {
                r.GateFrames = 0;
                Wait(r, $"window phase {phase} (2 = open)");
                if (frame - r.PushFrame > GiveUpFrames) Stop(r, $"not open within {GiveUpFrames} frames; left to the player");
                return;
            }
            if (toggle != 1)
            {
                // Only possible when something re-enabled the toggle (+0x2AC4 is written by every Push). Tell the player now,
                // before a stamp could play: a voucher chosen here is not used.
                Stop(r, $"the Lucky Voucher toggle is not off (+0x2AC0 = {toggle}, +0x2AC4 = {(Mem.R(tw + OffVoucherAvail, out byte va2) ? va2.ToString() : "?")}); " +
                        "left to the player (the voucher still stays 0); chat notice queued");
                Chat(Env.HoldVk > 0 ? "accept.toggleOn.key" : "accept.toggleOn.nokey");
                return;
            }
            if (timer > 1.1920929e-07f || stamp != 0 || !lockOk || btnLock != 0)
            {
                Stop(r, $"a button on the ticket was already pressed or cannot be checked (timer {timer:0.###}, stamp {stamp}, button lock {(lockOk ? btnLock.ToString() : "unreadable")})");
                return;
            }
            // +0x22C2: the window had input focus in its last update. +0x22C1 and +0x229C bit 10 only live inside the
            // window's own update (exe+0x1FB6A70 copies 22C1 to 22C2, then clears 22C1 and bit 10), so from OnUpdate they
            // are normally 0: bit 10 stays as a harmless extra check, 22C1 is only logged.
            bool gate = f2 != 0 && ((input >> 10) & 1) == 0;
            if (!gate)
            {
                r.GateFrames = 0;
                Wait(r, $"window open but it had no input focus in its last update (22C2={f2}; 229C=0x{input:X}; " +
                        $"for diagnosis 2298=0x{flags:X} 22C1={f1}, normally 0 here)");
                if (frame - r.PushFrame > GiveUpFrames) Stop(r, $"no input focus for the window within {GiveUpFrames} frames; left to the player");
                return;
            }
            if (++r.GateFrames < Math.Clamp(c.AcceptDelayFrames, 1, 180)) return;

            r.Pressed = true;
            r.PressFrame = frame;
            _fnDecide((nint)tw, 0);
            Mem.R(tw + OffTimer, out float t2);
            Mem.R(tw + OffStamp, out byte s2);
            Mem.R(tw + OffToggle, out int g2);
            Mem.R(buttons + OffBtnLock, out byte l2);
            W($"  #{r.Id} PRESSED accept: decide exe+0x{DecideRva:X}(window, 0) {frame - r.PushFrame} frames after Push " +
              $"(22C2={f2}; 2298=0x{flags:X} 22C1={f1}); now timer {t2:0.###}, stamp {s2}, toggle {g2}, button lock {l2} " +
              $"(decline and cancel are ignored from here); thread {Mem.GetCurrentThreadId()}");
        }
    }
}
