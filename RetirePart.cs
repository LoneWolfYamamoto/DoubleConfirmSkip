// DoubleConfirmSkip 1.0.0, retire part.
//
// Retiring (abandoning) a quest from the start menu needs no second press: shortly after the player chooses the retire
// entry, the part chooses the first item of the small second list for the player, with the game's own code.
// [C] = confirmed from the code, [I] = inferred.
//
// How the game retires:
//   [C] Start menu, Quest page, retire entry (option id 0x0C, record exe+0x3FC0C40). The main list calls
//   StartMenu:SelectOption exe+0x1ECC8B0 (hooked by SharpPluginLoader), which sets sm+0x295C = the main index and calls
//   the start menu's "do option" exe+0x1ECDC30(sm, id, obj). Case 0x0C does NOT show a Yes/No dialog: it fills the
//   start menu's own second list (sm+0x2A20[10], filled by exe+0x1ED1880 from the table exe+0x3FC0EE0) and shows it
//   (sm+0x2900). The table holds two items:
//     0x0D: AbandonQuest(sQuest, 5), then the hub is requested (back to the hub);
//     0x0E: AbandonQuest(sQuest, 2), only when free roam of this map is unlocked; the current map is requested
//           ([I] "stay here as an expedition"). The part never chooses 0x0E.
//   [C] Pressing A on the second list: the list's press handler exe+0xB74DA0 first checks the item under the cursor
//   (u32 item+0x628 bit 4 set and bit 2 clear, byte item+0x5B bit 0 set, and a test of the item state item+0x618 that
//   may ask the item's vfunc +0x58 and list+0x17A) and the list (byte list+0x173 == 0). It then either starts the
//   item's press animation (state 10) and runs the decide when that ends, through a std::function at item+0x208, or
//   calls its decide callback [list+0x128] = exe+0x1ECAEB0 directly with (owner [list+0x120] = sm, cursor
//   [list+0x274], item [[list+0x1E8] + cursor*8]); after a decide it marks the press as used (exe+0x1FB5960).
//   The decide returns at once when the menu flags, the GUI busy check (exe+0x1ADFDF0) or IsOptionClickable(id)
//   (exe+0x1ECF4D0) say no; otherwise it calls Quest:AbandonQuest exe+0x1B71570 (its only caller; it checks the quest
//   phase itself), resets sm+0x295C/0x2960 to -1 and closes the menu (exe+0x1FB7CC0 sets menu flag 0x20, after which
//   a second decide returns at once, so a double retire cannot happen).
//
// What the part does:
//   Hook 1, "do option" exe+0x1ECDC30 (not hooked by SharpPluginLoader): it always calls the original first. After
//   the original, if the id was 0x0C, the second list now holds the retire table and is open (sm+0x295C != -1),
//   Enabled and RetireEnabled are on, the key HoldKeyForNormal is not held and (with RetireOnlySolo) nobody else is in
//   the quest, it notes the start menu.
//   Hook 2, the start menu's own per-frame update exe+0x1ED0810 (not hooked by SharpPluginLoader). [C] Its only
//   reference in the exe is the uGUIStartMenu vtable slot +0x260, which the GUI unit update exe+0x1FB6A70 (unit vtable
//   +0x48) calls; [I] once per frame. It always calls the original first. Then, when a choice is noted for this start
//   menu, it counts the updates; from the third update on (at least two frames after the list opened) it checks
//   everything again (the switches, the key, the start menu vtable, the list still open with the same main index, the
//   retire table, the cursor on 0x0D, the quest running and retire allowed, RetireOnlySolo, the menu flags, and the cheap
//   reads of the list's own press gate: list+0x173, item+0x628 bits 4 and 2, item+0x5B bit 0) and calls the game's
//   decide exe+0x1ECAEB0(sm, index of 0x0D, item).
//   Why the press is made from the start menu's update and not from SharpPluginLoader's OnUpdate: [C] OnUpdate runs on
//   the main thread (Main:Update exe+0x1AF2B60), while GUI unit lines are parallel by default in this build (mParallel
//   set by exe+0x2217BE0, 60 µs threshold set by exe+0x2217D00) and may be moved on job worker threads; [I] so the
//   start menu may be updated on a worker thread. The update hook runs the press on whatever thread the game updates
//   the start menu on, inside the game's own update of the same object. Both threads are written to the log.
//   This is the same decide that pressing A on the first item reaches. Every check inside the decide still runs (the
//   menu flags, the GUI busy check exe+0x1ADFDF0, IsOptionClickable exe+0x1ECF4D0, then AbandonQuest's own phase
//   check). The list's press handler exe+0xB74DA0 itself is not run: the part copies its cheap gate reads (above), but
//   not its item-state test (item+0x618, item vfunc +0x58, list+0x17A; a partial copy could wait where the game would
//   accept), not the press animation (state 10 and the later decide) and not the after-press bookkeeping (exe+0x1FB5960,
//   exe+0xB728B0). [C] The greyed bit (item+0x628 bit 2) is set from the same IsOptionClickable by exe+0x1ED1CE0 when
//   the list opens, and the list's shown bit (list+0x58 bit 1) is set by the opener before hook 1 notes the choice.
//   If a check says "not yet" or the decide declines (no change at all), it tries again on the next update, up to 30
//   tries, then leaves the list to the player. The part never calls AbandonQuest itself and never writes game memory.
//
// Safety: hooked only on build 421810 (PE timestamp 0x66D13CB6) with the known start bytes of every function used, the
// call/jump/lea cross references of the chain, the list's press gate, the retire table bytes and the start menu vtable
// slots; every read of game memory goes through ReadProcessMemory; both hooks are wrapped in try/catch; OnUnload only
// disables the hooks.
using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Memory;

namespace DoubleConfirmSkip
{
    internal sealed unsafe class RetirePart : Part
    {
        private const uint Build421810 = 0x66D13CB6;

        // ---------- exe offsets (base 0x140000000) ----------
        private const long DoOptionRva = 0x1ECDC30;     // uGUIStartMenu "do option"(sm, int id, obj): hook 1
        private const long UpdateRva = 0x1ED0810;       // uGUIStartMenu per-frame update(sm) = vtable +0x260: hook 2
        private const long UnitUpdateRva = 0x1FB6A70;   // GUI unit update (vtable +0x48), calls vtable +0x260
        private const long SubDecideRva = 0x1ECAEB0;    // second list decide(sm, int index, item): called by the part
        private const long SubFillRva = 0x1ED1880;      // fills sm+0x2A20 from a table
        private const long SelectOptionRva = 0x1ECC8B0; // SharpPluginLoader hooks it: only its call site is checked
        private const long AbandonRva = 0x1B71570;      // Quest:AbandonQuest, SharpPluginLoader hooks it: only call sites
        private const long RetireTableRva = 0x3FC0EE0;  // .data {0x0D,...},{0x0E,...},{0x4C}
        private const long RetireRecordRva = 0x3FC0C40; // .data Quest page record {0x0C, 0x0C, 0xE7, 0x2DC}
        private const long StartMenuVtRva = 0x3481908;  // uGUIStartMenu vtable
        private const long SQuestPtrRva = 0x500ED30;    // pointer to sQuest
        private const long NetPtrRva = 0x51C46B8;       // pointer to the network object that holds the sessions
        // Text files (GMD), log only. The game's text lookup exe+0x18BBDB0 maps text category 0x0B to [exe+0x5012E18]
        // (cm_start_menu: the labels, read by FormatOptionName at exe+0x1ED1C5F) and category 0x12 to [exe+0x5012E50]
        // (cm_help_text: HoverOption exe+0x1ED2300 queues the help lines with category 0x12).
        private const long MenuGmdPtrRva = 0x5012E18;   // pointer to the start menu labels (cm_start_menu)
        private const long HelpGmdPtrRva = 0x5012E50;   // pointer to the help texts (cm_help_text)

        // ---------- uGUIStartMenu fields and vtable slots ----------
        private const int SmFlags = 0x2298, SmMainList = 0x28F8, SmSubList = 0x2900, SmPage = 0x2958;
        private const int SmMainIdx = 0x295C, SmSubIdx = 0x2960, SmSubRecs = 0x2A20, SmPendingId = 0x2BA8;
        private const int VtUnitUpdate = 0x48, VtUpdate = 0x260;
        // ---------- button list fields ----------
        private const int ListItems = 0x1E8, ListCursor = 0x274, ListOwner = 0x120, ListDecide = 0x128, ListState = 0x58;
        private const int ListInputLock = 0x173;        // byte: the list takes no press while != 0 (exe+0xB750B9)
        // ---------- button list item fields (the list's press gate, exe+0xB74DBB-0xB74DE0) ----------
        private const int ItemFlags = 0x628;            // u32: bit 4 must be set, bit 2 (greyed) must be clear
        private const int ItemShown = 0x5B;             // byte: bit 0 must be set
        // ---------- sQuest fields ----------
        private const int QId = 0x4C, QRank = 0x50, QPhase = 0x38, QState = 0x54, QEndType = 0x58, QFlags = 0x7E;
        private const int QStage = 0x291B0, QReason = 0x291D4, QBusy = 0x293B9, QRetireOk = 0x2A353;
        // ---------- quest session (session 1) ----------
        private const int NetSession1 = 0x260, SessData = 0x10, SessSlots = 0x380;
        private const int DataOnline = 0xBFF0, DataMyIdx = 0xBFEC, DataHostIdx = 0xBFE8, DataMembers = 0x66D0, MemberSize = 0x130;

        private const int IdRetire = 0x0C, IdRetireHub = 0x0D;
        private const int AutoDelayUpdates = 2;         // start menu updates let pass after the choice; the press comes on the next
        private const int MaxTries = 30;                // updates on which a check may say "not yet" or the decide may decline
        private const int StaleFrames = 120;            // OnUpdate frames after which a noted choice is dropped unused

        private static readonly (string name, long rva, byte[] bytes)[] Starts =
        {
            ("do option (hook 1)", DoOptionRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x18, 0x55, 0x56, 0x57, 0x48, 0x8D, 0x6C, 0x24, 0x80, 0x48, 0x81, 0xEC, 0x80, 0x01, 0x00, 0x00, 0x48, 0x63, 0xF2, 0x48, 0x8B, 0xD9, 0xC7, 0x81, 0xA8, 0x2B, 0x00, 0x00, 0x4C, 0x00, 0x00, 0x00, 0x83, 0xFE, 0x4B }),
            // mov r11,rsp; push rbp/rbx/rdi/r12; lea rbp,[r11-0x48]; sub rsp,0x128; eax = [rcx+0x2298] (menu flags); ... test eax,0x80000011
            ("start menu update (hook 2)", UpdateRva, new byte[] { 0x4C, 0x8B, 0xDC, 0x55, 0x53, 0x57, 0x41, 0x54, 0x49, 0x8D, 0x6B, 0xB8, 0x48, 0x81, 0xEC, 0x28, 0x01, 0x00, 0x00, 0x8B, 0x81, 0x98, 0x22, 0x00, 0x00, 0x45, 0x33, 0xE4, 0x48, 0x8B, 0xF9, 0x8B, 0xC8, 0xA9, 0x11, 0x00, 0x00, 0x80 }),
            // the GUI unit update: rax = [rbx]; rcx = rbx; ...; call [rax+0x260]
            ("the GUI unit update calls vtable +0x260", 0x1FB7155, new byte[] { 0x48, 0x8B, 0x03, 0x48, 0x8B, 0xCB, 0x40, 0x88, 0xBB, 0xC2, 0x22, 0x00, 0x00, 0xC6, 0x83, 0xC1, 0x22, 0x00, 0x00, 0x00, 0xFF, 0x90, 0x60, 0x02, 0x00, 0x00 }),
            // the list's press gate: item = [[list+0x1E8]+[list+0x274]*8]; [item+0x628] bit 4; [item+0x5B] bit 0; [item+0x628] bit 2 clear
            ("the list's press gate (item+0x628, item+0x5B)", 0xB74DA6, new byte[] { 0x48, 0x8B, 0x81, 0xE8, 0x01, 0x00, 0x00, 0x48, 0x8B, 0xD9, 0x48, 0x63, 0x91, 0x74, 0x02, 0x00, 0x00, 0x4C, 0x8B, 0x04, 0xD0, 0x41, 0x8B, 0x88, 0x28, 0x06, 0x00, 0x00, 0x8B, 0xC1, 0xC1, 0xE8, 0x04, 0xA8, 0x01, 0x0F, 0x84, 0x5A, 0x03, 0x00, 0x00, 0x41, 0xF6, 0x40, 0x5B, 0x01, 0x0F, 0x84, 0x4F, 0x03, 0x00, 0x00, 0xC1, 0xE9, 0x02, 0xF6, 0xC1, 0x01, 0x0F, 0x85, 0x43, 0x03, 0x00, 0x00 }),
            ("second list decide", SubDecideRva, new byte[] { 0x40, 0x55, 0x53, 0x41, 0x56, 0x48, 0x8D, 0x6C, 0x24, 0xE0, 0x48, 0x81, 0xEC, 0x20, 0x01, 0x00, 0x00, 0x8B, 0x81, 0x98, 0x22, 0x00, 0x00, 0x4C, 0x8B, 0xF1, 0x48, 0x63, 0xDA, 0xA9, 0x11, 0x00, 0x00, 0x80 }),
            ("second list fill", SubFillRva, new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x6C, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x48, 0x89, 0x7C, 0x24, 0x20, 0x41, 0x56, 0x48, 0x83, 0xEC, 0x20, 0x33, 0xF6, 0x48, 0x8D, 0xB9, 0x20, 0x2A, 0x00, 0x00 }),
            // decide, case 0x0D: edx = 5; rcx = [sQuest]; call AbandonQuest; then the menu fields are reset
            ("decide: 0x0D -> AbandonQuest(sQuest, 5), then reset", 0x1ECBE13, new byte[] { 0xBA, 0x05, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x0D, 0x11, 0x2F, 0x14, 0x03, 0xE8, 0x4C, 0x57, 0xCA, 0xFF, 0x33, 0xF6, 0x41, 0xC7, 0x86, 0xA8, 0x2B, 0x00, 0x00, 0x4C, 0x00, 0x00, 0x00, 0x41, 0x89, 0xB6, 0x58, 0x29, 0x00, 0x00, 0x41, 0x88, 0xB6, 0xBC, 0x29, 0x00, 0x00, 0x41, 0x89, 0xB6, 0xB8, 0x29, 0x00, 0x00, 0x49, 0xC7, 0x86, 0x5C, 0x29, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF }),
            // do option, after the fill: show [sm+0x2900]; cursor 0 when sm+0x2960 == -1
            ("do option opens the second list", 0x1ECF0A3, new byte[] { 0x48, 0x8B, 0x93, 0x00, 0x29, 0x00, 0x00, 0x41, 0xB0, 0x01, 0x48, 0x8B, 0xCB, 0xE8, 0xDB, 0x69, 0x0E, 0x00, 0x83, 0xBB, 0x60, 0x29, 0x00, 0x00, 0xFF, 0x75 }),
            // the list: r9 = [list+0x128]; [list+0x173] check; rdx = [list+0x274]; r8 = [list+0x1E8]; rcx = [list+0x120]; r8 = [r8+rdx*8]
            ("list calls decide(owner, cursor, item)", 0xB750AD, new byte[] { 0x4C, 0x8B, 0x8B, 0x28, 0x01, 0x00, 0x00, 0x4D, 0x85, 0xC9, 0x74, 0x28, 0x40, 0x38, 0xAB, 0x73, 0x01, 0x00, 0x00, 0x75, 0x1C, 0x48, 0x63, 0x93, 0x74, 0x02, 0x00, 0x00, 0x4C, 0x8B, 0x83, 0xE8, 0x01, 0x00, 0x00, 0x48, 0x8B, 0x8B, 0x20, 0x01, 0x00, 0x00, 0x4D, 0x8B, 0x04, 0xD0 }),
            // the game's own "quest session online" check (read only by the part, never called)
            ("quest session online check", 0x1B02720, new byte[] { 0x81, 0xFA, 0x80, 0x00, 0x00, 0x00, 0x75, 0x06, 0x8B, 0x91, 0xBC, 0x49, 0x05, 0x00, 0x83, 0xFA, 0x02, 0x73, 0x60, 0x4C, 0x8B, 0x05, 0x7E, 0x1F, 0x6C, 0x03, 0x33, 0xC0, 0x49, 0x8B, 0x88, 0x58, 0x02, 0x00, 0x00, 0x48, 0x85, 0xC9, 0x75, 0x04, 0x8B, 0xC8, 0xEB, 0x04, 0x48, 0x8B, 0x49, 0x10, 0x4D, 0x8B, 0x80, 0x60, 0x02, 0x00, 0x00, 0x4D, 0x85, 0xC0, 0x74, 0x04, 0x49, 0x8B, 0x40, 0x10, 0x83, 0xFA, 0x01, 0x75, 0x0F, 0x48, 0x85, 0xC0, 0x74, 0x29, 0x0F, 0xB6, 0x80, 0xF0, 0xBF, 0x00, 0x00, 0x22, 0xC2, 0xC3 }),
            // the game's own walk over the session member slots: slots [session+0x380], slot i at data+0x66D0+i*0x130, byte 0 = used
            ("session member walk", 0x1AFE0A0, new byte[] { 0x48, 0x83, 0xEC, 0x28, 0x4C, 0x63, 0xCA, 0x85, 0xD2, 0x78, 0x6F, 0x41, 0x81, 0xF8, 0x80, 0x00, 0x00, 0x00, 0x75, 0x07, 0x44, 0x8B, 0x81, 0xBC, 0x49, 0x05, 0x00, 0x48, 0x8B, 0x0D, 0xF6, 0x65, 0x6C, 0x03, 0x41, 0x8B, 0xC0, 0x48, 0x8B, 0x84, 0xC1, 0x58, 0x02, 0x00, 0x00, 0x4C, 0x8B, 0x50, 0x10, 0x41, 0x81, 0xF8, 0x80, 0x00, 0x00, 0x00, 0x75, 0x07, 0x44, 0x8B, 0x81, 0xBC, 0x49, 0x05, 0x00, 0x41, 0x8B, 0xC0, 0x48, 0x8B, 0x8C, 0xC1, 0x58, 0x02, 0x00, 0x00, 0x48, 0x63, 0x91, 0x80, 0x03, 0x00, 0x00, 0x48, 0x85, 0xD2, 0x7E, 0x22, 0x33, 0xC0, 0x49, 0x8D, 0x8A, 0xD0, 0x66, 0x00, 0x00, 0x80, 0x39, 0x00, 0x74, 0x05, 0x49, 0x3B, 0xC1, 0x74, 0x16, 0x48, 0xFF, 0xC0, 0x48, 0x81, 0xC1, 0x30, 0x01, 0x00, 0x00, 0x48, 0x3B, 0xC2, 0x7C, 0xE7 }),
            // the game's own "my member index in a session" (read only)
            ("session member index", 0x1B007F0, new byte[] { 0x81, 0xFA, 0x80, 0x00, 0x00, 0x00, 0x75, 0x06, 0x8B, 0x91, 0xBC, 0x49, 0x05, 0x00, 0x48, 0x8B, 0x05, 0xB3, 0x3E, 0x6C, 0x03, 0x8B, 0xCA, 0x48, 0x8B, 0x84, 0xC8, 0x58, 0x02, 0x00, 0x00, 0x48, 0x85, 0xC0, 0x74, 0x10, 0x48, 0x8B, 0x40, 0x10, 0x48, 0x85, 0xC0, 0x74, 0x07, 0x8B, 0x80, 0xEC, 0xBF, 0x00, 0x00, 0xC3 }),
            // data: the retire second list {id, name, help, greyed help} x2, end 0x4C
            ("retire second list table", RetireTableRva, new byte[] { 0x0D, 0x00, 0x00, 0x00, 0xDB, 0x00, 0x00, 0x00, 0xE9, 0x00, 0x00, 0x00, 0x0A, 0x03, 0x00, 0x00, 0x0E, 0x00, 0x00, 0x00, 0x0D, 0x00, 0x00, 0x00, 0xE8, 0x00, 0x00, 0x00, 0x0B, 0x03, 0x00, 0x00, 0x4C, 0x00, 0x00, 0x00 }),
            ("Quest page record of the retire entry", RetireRecordRva, new byte[] { 0x0C, 0x00, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00, 0xE7, 0x00, 0x00, 0x00, 0xDC, 0x02, 0x00, 0x00 }),
        };

        // E8 / E9 rel32 at site -> target
        private static readonly (string name, long site, byte op, long target)[] Branches =
        {
            ("SelectOption calls do option", 0x1ECC91C, 0xE8, DoOptionRva),
            ("do option 0x0C jumps to the list opener", 0x1ECE0C1, 0xE9, 0x1ECF09B),
            ("the list opener calls the fill", 0x1ECF09E, 0xE8, SubFillRva),
            ("decide 0x0D/0x0E calls AbandonQuest", 0x1ECBE1F, 0xE8, AbandonRva),
        };

        // <rex> <op> <modrm> disp32 (rip relative) at site -> target
        private static readonly (string name, long site, byte rex, byte op, byte modrm, long target)[] RipRefs =
        {
            ("do option 0x0C uses the retire table (lea rdx)", 0x1ECE0BA, 0x48, 0x8D, 0x15, RetireTableRva),
            ("the start menu setup binds the second list decide (lea rdx)", 0x1ECD440, 0x48, 0x8D, 0x15, SubDecideRva),
            ("decide passes sQuest (mov rcx)", 0x1ECBE18, 0x48, 0x8B, 0x0D, SQuestPtrRva),
            ("the uGUIStartMenu constructor uses its vtable (lea r15)", 0x1EC10A1, 0x4C, 0x8D, 0x3D, StartMenuVtRva),
        };

        // uGUIStartMenu vtable slots -> function
        private static readonly (string name, int slot, long target)[] VtSlots =
        {
            ("uGUIStartMenu vtable [0]", 0, 0x1EC69A0),
            ("uGUIStartMenu vtable +0x48 = the GUI unit update", VtUnitUpdate, UnitUpdateRva),
            ("uGUIStartMenu vtable +0x260 = the start menu update (hook 2)", VtUpdate, UpdateRva),
        };

        // Checks for the text logging only. A failure here turns off only the texts in the log, not the hooks.
        private static readonly (string name, long rva, byte[] bytes)[] TextStarts =
        {
            // jump table of exe+0x18BBDB0 at exe+0x18BBEE8: category 0x0B -> exe+0x18BBE65, category 0x12 -> exe+0x18BBEA4
            ("text lookup: category 0x0B entry", 0x18BBF14, new byte[] { 0x65, 0xBE, 0x8B, 0x01 }),
            ("text lookup: category 0x12 entry", 0x18BBF30, new byte[] { 0xA4, 0xBE, 0x8B, 0x01 }),
            // HoverOption queues the help line with category 0x12 (mov r9d, 0x12), both places
            ("HoverOption help category 0x12 (1)", 0x1ED2379, new byte[] { 0x41, 0xB9, 0x12, 0x00, 0x00, 0x00 }),
            ("HoverOption help category 0x12 (2)", 0x1ED27E1, new byte[] { 0x41, 0xB9, 0x12, 0x00, 0x00, 0x00 }),
        };
        private static readonly (string name, long site, byte rex, byte op, byte modrm, long target)[] TextRips =
        {
            ("text lookup: category 0x0B reads the labels file (mov rcx)", 0x18BBE65, 0x48, 0x8B, 0x0D, MenuGmdPtrRva),
            ("text lookup: category 0x12 reads the help file (mov rcx)", 0x18BBEA4, 0x48, 0x8B, 0x0D, HelpGmdPtrRva),
            ("FormatOptionName reads the labels file (mov rcx)", 0x1ED1C5F, 0x48, 0x8B, 0x0D, MenuGmdPtrRva),
        };

        internal static RetirePart Instance;
        internal bool TextChecksOk;
        private delegate* unmanaged<nint, int, nint, void> _fnDecide;

        internal RetirePart(Plugin owner) : base(owner, "retire") { }

        internal override bool SwitchOn { get { var c = Cfg; return c != null && c.RetireEnabled; } }

        private string HoldSetting => Env.HoldSetting;

        // ---------- startup check ----------
        // The 25 checks decide; the 7 text checks run only when they passed and only switch the texts in the log.
        internal override bool Verify(long exe, StringBuilder sb, out bool reloaded)
        {
            Failed.Clear();
            reloaded = false;
            bool ok = CheckStarts(exe, sb, Starts, ref reloaded, true);
            foreach (var (name, site, op, target) in Branches)
            {
                bool same = Mem.R(exe + site, out byte o) && o == op && Mem.R(exe + site + 1, out int rel) && exe + site + 5 + rel == exe + target;
                Line(sb, $"\n      {name} (exe+0x{site:X}): {(same ? "ok" : "DIFFERENT")}", same, name);
                ok &= same;
            }
            ok &= CheckRips(exe, sb, RipRefs, true);
            foreach (var (name, slot, target) in VtSlots)
            {
                long v = Mem.P(exe + StartMenuVtRva + slot);
                bool same = v == exe + target;
                Line(sb, $"\n      {name} = exe+0x{target:X}: {(same ? "ok" : $"DIFFERENT {(v >= exe && v < exe + 0x10000000 ? $"exe+0x{v - exe:X}" : $"0x{v:X}")}")}", same, name);
                ok &= same;
            }
            TextChecksOk = false;
            if (ok)
            {
                sb.Append("\n    text checks (log only):");
                bool dummy = false;
                TextChecksOk = CheckStarts(exe, sb, TextStarts, ref dummy, false) & CheckRips(exe, sb, TextRips, false);
            }
            return ok;
        }

        private bool CheckStarts(long exe, StringBuilder sb, (string name, long rva, byte[] bytes)[] list, ref bool reloaded, bool counts)
        {
            bool ok = true;
            foreach (var (name, rva, bytes) in list)
            {
                var b = new byte[bytes.Length];
                bool same = Mem.ReadBytes(exe + rva, b) && b.AsSpan().SequenceEqual(bytes);
                if (!same && (rva == DoOptionRva || rva == UpdateRva) && (b[0] == 0xE9 || b[0] == 0xFF)) reloaded = true;
                string text = $"\n      {name} exe+0x{rva:X}: {(same ? "ok" : "DIFFERENT " + BitConverter.ToString(b))}";
                if (counts) Line(sb, text, same, name); else sb.Append(text);
                ok &= same;
            }
            return ok;
        }

        private bool CheckRips(long exe, StringBuilder sb, (string name, long site, byte rex, byte op, byte modrm, long target)[] list, bool counts)
        {
            bool ok = true;
            foreach (var (name, site, rex, op, modrm, target) in list)
            {
                bool same = Mem.R(exe + site, out byte rx) && rx == rex && Mem.R(exe + site + 1, out byte opc) && opc == op &&
                            Mem.R(exe + site + 2, out byte m) && m == modrm && Mem.R(exe + site + 3, out int disp) && exe + site + 7 + disp == exe + target;
                string text = $"\n      {name} (exe+0x{site:X}): {(same ? "ok" : "DIFFERENT")}";
                if (counts) Line(sb, text, same, name); else sb.Append(text);
                ok &= same;
            }
            return ok;
        }

        // ---------- hooks ----------
        // Hook 1: four register arguments are passed through unchanged; RAX is passed back (the function returns nothing used).
        private Hook<Plugin.DoOptionFn> _hook;
        private Plugin.DoOptionFn _hookFn;
        private volatile Plugin.DoOptionFn _original;
        // Hook 2: the start menu's per-frame update. [C] It takes the start menu in rcx and reads no float argument; the
        // four register arguments are passed through unchanged and RAX is passed back.
        private Hook<Plugin.UpdateFn> _updHook;
        private Plugin.UpdateFn _updHookFn;
        private volatile Plugin.UpdateFn _updOriginal;
        [ThreadStatic] private static bool _inUpdate;
        private int _updThreadLogged;

        protected override void CreateHooks()
        {
            Instance = this;
            _fnDecide = (delegate* unmanaged<nint, int, nint, void>)(Env.Exe + SubDecideRva);
            // Hook 2 first: it does nothing until hook 1 notes a choice.
            _updHookFn = OnStartMenuUpdate;
            var h2 = Plugin.CreateHook(Tag, Env.Exe + UpdateRva, _updHookFn);
            _updHook = h2;
            if (h2 != null) _updOriginal = h2.Original;
            Activate(h2, "hook 2 (start menu update)");
            _hookFn = OnDoOption;
            var h = Plugin.CreateHook(Tag, Env.Exe + DoOptionRva, _hookFn);
            _hook = h;
            if (h != null) _original = h.Original;
            Activate(h, "hook 1 (do option)");
        }

        protected override void DisableHooks()
        {
            TryDisable(_hook);
            TryDisable(_updHook);
        }

        internal override void LogPending()
        {
            Pend p;
            lock (Owner._lock) { p = _pending; _pending = null; }
            W($"unload ({(p == null ? "nothing waiting" : $"#{p.Id} was still waiting and is dropped; the list stays with the player")})");
        }

        private nint CallOriginal(nint sm, nint id, nint obj, nint a4)
        {
            var o = _original;
            if (o == null)
            {
                var sw = Stopwatch.StartNew();
                while ((o = _original) == null && sw.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                if (o == null) { W("original do option not available, option dropped (this should never happen)"); return 0; }
            }
            return o(sm, id, obj, a4);
        }

        private nint OnDoOption(nint sm, nint id, nint obj, nint a4)
        {
            int opt = unchecked((int)(long)id);
            var ret = CallOriginal(sm, id, obj, a4);
            try { AfterOption(sm, opt, obj); }
            catch (Exception e) { try { Error($"error after do option 0x{opt:X2}, the list is left to the player: {e.GetType().Name}: {e.Message}"); } catch { } }
            return ret;
        }

        private nint CallUpdateOriginal(nint sm, nint a2, nint a3, nint a4)
        {
            var o = _updOriginal;
            if (o == null)
            {
                var sw = Stopwatch.StartNew();
                while ((o = _updOriginal) == null && sw.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                if (o == null) { W("original start menu update not available, update skipped (this should never happen)"); return 0; }
            }
            return o(sm, a2, a3, a4);
        }

        private nint OnStartMenuUpdate(nint sm, nint a2, nint a3, nint a4)
        {
            var ret = CallUpdateOriginal(sm, a2, a3, a4);
            try
            {
                if (Interlocked.Exchange(ref _updThreadLogged, 1) == 0)
                    W($"first start menu update (hook 2) on thread {Mem.GetCurrentThreadId()}, start menu 0x{(long)sm:X}");
                // Cheap when nothing is noted: one field read.
                var p = _pending;
                if (p == null || p.Sm != (long)sm || _inUpdate) return ret;
                _inUpdate = true;
                try { if (Ready && Cfg != null) Step(p); }
                catch (Exception e)
                {
                    try
                    {
                        lock (Owner._lock) { if (_pending == p) _pending = null; }
                        Error($"error in the start menu update, the list is left to the player: {e.GetType().Name}: {e.Message}");
                    }
                    catch { }
                }
                finally { _inUpdate = false; }
            }
            catch (Exception e) { try { Error($"error in the start menu update hook: {e.GetType().Name}: {e.Message}"); } catch { } }
            return ret;
        }

        private sealed class Pend
        {
            public long Id, Sm, Frame, FireFrame = -1;
            public int MainIdx, Tries, Updates;
            public uint Thread, UpdateThread;
            public string LastWait;
        }

        private volatile Pend _pending;
        private long _nextId;
        private long _firingId;
        private int _count;
        private bool _textsLogged;

        internal long FiringId => Interlocked.Read(ref _firingId);

        private void AfterOption(long sm, int opt, long obj)
        {
            int n = Interlocked.Increment(ref _count);
            if (opt != IdRetire)
            {
                W($"start menu option 0x{opt:X2} chosen (#{n}; not the retire entry, nothing done)");
                return;
            }
            long exe = Env.Exe;
            long vt = Mem.P(sm);
            Mem.R(sm + SmFlags, out uint flags);
            Mem.R(sm + SmPage, out int page);
            Mem.R(sm + SmMainIdx, out int mainIdx);
            Mem.R(sm + SmSubIdx, out int subIdx);
            Mem.R(sm + SmPendingId, out int pendingId);
            long rec0 = Mem.P(sm + SmSubRecs), rec1 = Mem.P(sm + SmSubRecs + 8), rec2 = Mem.P(sm + SmSubRecs + 16);
            long list = Mem.P(sm + SmSubList);
            Mem.R(list + ListCursor, out int cursor);
            Mem.R(list + ListState, out uint listState);
            long owner = Mem.P(list + ListOwner), decide = Mem.P(list + ListDecide);
            int idx = IndexOfHub(sm);
            uint thread = Mem.GetCurrentThreadId();
            string head = $"RETIRE ENTRY chosen (#{n}): start menu 0x{sm:X} vtable {Env.Where(vt)} flags 0x{flags:X} page {page} " +
                          $"main index {mainIdx} sub index {subIdx} pending id 0x{pendingId:X}; second list 0x{list:X} owner {Env.Where(owner)} " +
                          $"decide {Env.Where(decide)} cursor {cursor} state 0x{listState:X}; records {Env.Where(rec0)} {Env.Where(rec1)} {Env.Where(rec2)} " +
                          $"(0x0D at index {idx}); obj 0x{obj:X}; {QuestInfo()}; thread {thread}";

            if (!_textsLogged)
            {
                head += "\n    texts:" + MenuTexts(out bool complete);
                if (complete) _textsLogged = true; // otherwise read again the next time
            }

            // read only; logged every time so that a retire with other hunters can be seen in the log
            bool isSolo = Solo(out var solo);
            head += $"\n    session: {(isSolo ? "solo" : "NOT solo")} ({solo})";

            var c = Cfg;
            string why = c == null ? "plugin not ready"
                : Rules.RetireWhyNormal(Ready, c.Enabled, c.RetireEnabled, vt == exe + StartMenuVtRva, rec0 == exe + RetireTableRva && idx >= 0,
                                        mainIdx, list != 0 && decide == exe + SubDecideRva && owner == sm, Env.HoldKeyDown(), HoldSetting,
                                        c.RetireOnlySolo, isSolo);

            if (why != null)
            {
                W(head + "\n    -> NORMAL second list (" + why + ")");
                lock (Owner._lock) _pending = null;
                return;
            }
            var p = new Pend { Sm = sm, Frame = Frame, MainIdx = mainIdx, Thread = thread };
            lock (Owner._lock) { p.Id = ++_nextId; _pending = p; }
            W(head + $"\n    -> AUTO #{p.Id}: after {AutoDelayUpdates} start menu updates, from the start menu update (hook 2), the game's " +
              $"decide exe+0x{SubDecideRva:X} will choose the first item (0x0D, retire and go back), the decide that pressing it reaches");
        }

        private int IndexOfHub(long sm)
        {
            for (int i = 0; i < 10; i++)
            {
                long r = Mem.P(sm + SmSubRecs + i * 8);
                if (r == Env.Exe + RetireTableRva && Mem.R(r, out int id) && id == IdRetireHub) return i;
            }
            return -1;
        }

        internal string QuestInfo()
        {
            long q = Mem.P(Env.Exe + SQuestPtrRva);
            if (q == 0) return "sQuest unreadable";
            Mem.R(q + QId, out int id); Mem.R(q + QRank, out int rank); Mem.R(q + QPhase, out int phase); Mem.R(q + QState, out int state);
            Mem.R(q + QEndType, out int endType); Mem.R(q + QFlags, out byte f7e); Mem.R(q + QStage, out int stage); Mem.R(q + QReason, out int reason);
            Mem.R(q + QBusy, out byte busy); Mem.R(q + QRetireOk, out byte retireOk);
            return $"quest {id} rank {rank} phase {phase} state {state} end type {endType} flags7E 0x{f7e:X} stage 0x{stage:X} " +
                   $"reason {reason} busy {busy} retire allowed {retireOk}";
        }

        internal string SQuestNote()
        {
            string spl;
            if (Plugin.OfflineTest) spl = "not asked (offline test)";
            else
            {
                try { var q = SingletonManager.GetSingleton("sQuest"); spl = q == null ? "none" : $"0x{q.Instance:X}"; }
                catch (Exception e) { spl = "error " + e.GetType().Name; }
            }
            return $"sQuest [exe+0x{SQuestPtrRva:X}]=0x{(Env.Exe == 0 ? 0 : Mem.P(Env.Exe + SQuestPtrRva)):X} (SharpPluginLoader says {spl})";
        }

        internal string FixedNote => $"fixed: press after {AutoDelayUpdates} start menu updates, at most {MaxTries} tries, dropped after {StaleFrames} frames";

        // Session 1 is the quest session (SharpPluginLoader: SessionIndex.Quest). Read the way the game's own functions
        // exe+0x1B02720 (online check) and exe+0x1AFE0A0 (member walk) read it. Any doubt counts as "not solo".
        private bool Solo(out string note)
        {
            long net = Mem.P(Env.Exe + NetPtrRva);
            if (net == 0) { note = "network object unreadable"; return false; }
            if (!Mem.R(net + NetSession1, out long s1)) { note = "quest session pointer unreadable"; return false; }
            if (s1 == 0) { note = "no quest session"; return true; }
            if (!Mem.R(s1 + SessData, out long d1)) { note = "quest session data unreadable"; return false; }
            if (d1 == 0) { note = "quest session has no data (not online)"; return true; }
            if (!Mem.R(d1 + DataOnline, out byte on)) { note = "online flag unreadable"; return false; }
            if ((on & 1) == 0) { note = $"quest session not online (flag 0x{on:X})"; return true; }
            if (!Mem.R(s1 + SessSlots, out int slots) || slots <= 0 || slots > 16) { note = $"member slots {slots} unexpected"; return false; }
            int used = 0;
            for (int i = 0; i < slots; i++)
            {
                if (!Mem.R(d1 + DataMembers + (long)i * MemberSize, out byte b)) { note = $"member slot {i} unreadable"; return false; }
                if (b != 0) used++;
            }
            Mem.R(d1 + DataMyIdx, out int me);
            Mem.R(d1 + DataHostIdx, out int host);
            note = $"online quest session: {used} of {slots} slots used, my index {me}, host index {host}";
            return used <= 1;
        }

        // The start menu texts (read only), to name the two items in the log. Each record is {id, label, help, greyed help}:
        // the label is read from cm_start_menu [exe+0x5012E18], the two help lines from cm_help_text [exe+0x5012E50]
        // (text categories 0x0B and 0x12 of the game's lookup exe+0x18BBDB0; all ids here are below 0x2710, so no remap).
        // complete = nothing more to gain by reading again (both files read, or the text checks failed).
        private string MenuTexts(out bool complete)
        {
            complete = true;
            if (!TextChecksOk) return " (not read: a text check did not match this exe, see the load line)";
            try
            {
                var sb = new StringBuilder();
                bool labels = TextFile(sb, "labels (cm_start_menu)", MenuGmdPtrRva, new[] { ("entry", 0x0C), ("0x0D", 0xDB), ("0x0E", 0x0D) });
                bool help = TextFile(sb, "help (cm_help_text)", HelpGmdPtrRva, new[] { ("entry help", 0xE7), ("entry greyed help", 0x2DC),
                                     ("0x0D help", 0xE9), ("0x0D greyed help", 0x30A), ("0x0E help", 0xE8), ("0x0E greyed help", 0x30B) });
                complete = labels && help;
                return sb.ToString();
            }
            catch (Exception e) { complete = false; return " (error " + e.GetType().Name + ")"; }
        }

        private bool TextFile(StringBuilder sb, string name, long ptrRva, (string what, int id)[] ids)
        {
            sb.Append($"\n      {name} [exe+0x{ptrRva:X}]:");
            long gmd = Mem.P(Env.Exe + ptrRva);
            if (gmd == 0) { sb.Append(" (not loaded)"); return false; }
            if (!Mem.R(gmd + 0xD8, out uint count)) { sb.Append(" (count unreadable)"); return false; }
            long msgs = Mem.P(gmd + 0xF8);
            if (msgs == 0) { sb.Append(" (no text table)"); return false; }
            foreach (var (what, i) in ids)
            {
                string t = (uint)i < count ? Mem.ReadText(Mem.P(msgs + (long)i * 8), 512) : "(out of range)";
                sb.Append($" [{what} {i:X}] \"{t.Replace("\r", "\\r").Replace("\n", "\\n")}\"");
            }
            return true;
        }

        // ---------- choosing the first item (in the start menu update, hook 2) ----------
        private void Stop(Pend p, string why)
        {
            lock (Owner._lock) { if (_pending == p) _pending = null; }
            W($"  #{p.Id} NOT CHOSEN: {why}; the second list is left to the player");
        }

        // "Not yet": counts a try; logged when the kind of reason changes.
        private void Wait(Pend p, string kind, string detail)
        {
            if (++p.Tries >= MaxTries) { Stop(p, $"not taken within {MaxTries} tries (last: {kind}; {detail})"); return; }
            if (kind != p.LastWait) { p.LastWait = kind; W($"  #{p.Id} WAIT (try {p.Tries}): {kind}; {detail}"); }
        }

        private void Step(Pend p)
        {
            if (++p.Updates <= AutoDelayUpdates) return;
            uint thread = Mem.GetCurrentThreadId();
            p.UpdateThread = thread;
            long frame = Frame;
            var c = Cfg;
            if (frame - p.Frame > StaleFrames) { Stop(p, $"too late: {frame - p.Frame} frames after the choice, {p.Updates} start menu updates"); return; }
            if (!c.Enabled) { Stop(p, "Enabled (master) was switched off"); return; }
            if (!c.RetireEnabled) { Stop(p, "RetireEnabled was switched off"); return; }
            if (Env.HoldKeyDown()) { Stop(p, $"{HoldSetting} is held"); return; }
            long sm = p.Sm;
            if (Mem.P(sm) != Env.Exe + StartMenuVtRva) { Stop(p, "the start menu object is gone"); return; }
            if (!Mem.R(sm + SmMainIdx, out int mainIdx)) { Stop(p, "the start menu cannot be read"); return; }
            if (mainIdx == -1) { Stop(p, "the second list was closed (the player cancelled or chose)"); return; }
            if (mainIdx != p.MainIdx) { Stop(p, $"the main index changed ({p.MainIdx} -> {mainIdx})"); return; }
            int idx = IndexOfHub(sm);
            if (idx < 0) { Stop(p, "the second list no longer holds the retire items"); return; }
            long list = Mem.P(sm + SmSubList);
            if (list == 0 || Mem.P(list + ListDecide) != Env.Exe + SubDecideRva || Mem.P(list + ListOwner) != sm) { Stop(p, "the second list's decide is not the known one"); return; }
            if (!Mem.R(list + ListCursor, out int cursor)) { Stop(p, "the cursor cannot be read"); return; }
            if (cursor != idx) { Stop(p, $"the cursor is on item {cursor}, not on 0x0D (item {idx})"); return; }
            long items = Mem.P(list + ListItems);
            long item = items == 0 ? 0 : Mem.P(items + (long)idx * 8);
            if (item == 0) { Stop(p, "the list item cannot be read"); return; }

            long q = Mem.P(Env.Exe + SQuestPtrRva);
            if (q == 0 || !Mem.R(q + QPhase, out int phase) || !Mem.R(q + QState, out int state) || !Mem.R(q + QRetireOk, out byte retireOk))
            { Stop(p, "sQuest cannot be read"); return; }
            if (phase != 2 || state != 2) { Stop(p, $"the quest is not running (phase {phase}, state {state})"); return; }
            if (retireOk == 0) { Stop(p, "retire is not allowed in this quest now (sQuest+0x2A353 = 0)"); return; }
            if (c.RetireOnlySolo && !Solo(out var solo)) { Stop(p, $"OnlySolo is on and the quest is not solo ({solo})"); return; }

            if (!Mem.R(sm + SmFlags, out uint flags)) { Stop(p, "the menu flags cannot be read"); return; }
            Mem.R(list + ListState, out uint listState); // log only: bit 1 is set by the opener before the choice is noted
            if ((flags & 0x80000011) == 0 || (flags & 0x22) != 0)
            { Wait(p, "the menu does not take input yet", $"flags 0x{flags:X}"); return; }

            // The cheap reads of the list's own press gate (exe+0xB74DBB-0xB74DE0 and exe+0xB750B9). The item-state test
            // (item+0x618, item vfunc +0x58, list+0x17A) is not copied: a partial copy could wait where the game accepts.
            if (!Mem.R(list + ListInputLock, out byte inputLock) || !Mem.R(item + ItemFlags, out uint itemFlags) || !Mem.R(item + ItemShown, out byte itemShown))
            { Stop(p, "the list's press gate cannot be read"); return; }
            if (inputLock != 0)
            { Wait(p, "the list takes no press now", $"list+0x173 = {inputLock}"); return; }
            if ((itemFlags & 0x10) == 0 || (itemFlags & 0x4) != 0 || (itemShown & 1) == 0)
            { Wait(p, "the item takes no press now", $"item+0x628 = 0x{itemFlags:X} (bit 4 set and bit 2 clear needed), item+0x5B = 0x{itemShown:X} (bit 0 needed)"); return; }

            p.FireFrame = frame;
            Interlocked.Exchange(ref _firingId, p.Id);
            try { _fnDecide((nint)sm, idx, (nint)item); }
            finally { Interlocked.Exchange(ref _firingId, 0); }

            Mem.R(sm + SmMainIdx, out int after);
            Mem.R(q + QPhase, out int phase2);
            Mem.R(q + QState, out int state2);
            Mem.R(q + QReason, out int reason);
            if (after == -1)
            {
                lock (Owner._lock) { if (_pending == p) _pending = null; }
                W($"  #{p.Id} CHOSEN 0x0D: decide exe+0x{SubDecideRva:X}(start menu, {idx}, item 0x{item:X}) {frame - p.Frame} frames and " +
                  $"{p.Updates} start menu updates after the list opened (flags 0x{flags:X}, list state 0x{listState:X}, item+0x628 0x{itemFlags:X}, " +
                  $"try {p.Tries + 1}); now quest phase {phase2} (4 expected), state {state2} (6 expected), reason {reason} (5 expected); " +
                  $"start menu update on thread {thread}, the retire entry was chosen on thread {p.Thread}" +
                  (thread == p.Thread ? " (same)" : " (DIFFERENT)"));
                return;
            }
            Wait(p, "the game's decide declined (busy or not clickable)", "nothing changed");
        }
    }
}
