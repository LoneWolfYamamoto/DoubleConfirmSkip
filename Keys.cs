// DoubleConfirmSkip 1.0.0: the fixed lists of the yes/no part.
//
// A "key" is the answer handler a Yes/No request carries: the vtable of the std::function callable at request+0x80,
// written as an offset from the exe base ("exe+0x..." exactly as the log prints it). One key = one answer handler in the
// game code. It does not depend on the game language (the text does), so these lists work in every language.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DoubleConfirmSkip
{
    internal static class Keys
    {
        // Never answered automatically, whatever was learned and whatever AskKeys / BlockWords say: no learning, no
        // automatic answer, no "declined" record. Not configurable. "What" is the description used in the log.
        internal static readonly (string Key, string What)[] NeverAuto =
        {
            // title screen, choosing the save data (delete, overwrite, new game and similar)
            ("exe+0x3487BA8", "title screen save data"),
            ("exe+0x3487B48", "title screen save data"),
            ("exe+0x3487B78", "title screen save data"),
            ("exe+0x3487BD8", "title screen save data"),
            // one-button notices with an answer handler on the same screen
            ("exe+0x3487C08", "title screen save data (notice)"),
            ("exe+0x3487A28", "title screen save data (notice)"),
            ("exe+0x3487AB8", "title screen save data (notice)"),
            ("exe+0x3487A88", "title screen save data (notice)"),
            ("exe+0x3487B18", "title screen save data (notice)"),
            // saving and loading the save data (overwrite, damaged data)
            ("exe+0x3119820", "save / load"),
            ("exe+0x3119880", "save / load"),
            ("exe+0x3119970", "save / load"),
            ("exe+0x31198E0", "save / load (notice)"),
            ("exe+0x3119850", "save / load (notice)"),
            ("exe+0x31198B0", "save / load (notice)"),
            ("exe+0x3119910", "save / load (notice)"),
            ("exe+0x3119940", "save / load (notice)"),
            // options: put every setting back to its default
            ("exe+0x347DF98", "options: reset to default"),
            // character edit (re-creating the hunter, discarding the changes)
            ("exe+0x320B868", "character edit"),
            ("exe+0x320B838", "character edit"),
            ("exe+0x3463298", "character edit"),
            ("exe+0x3463358", "character edit"),
            ("exe+0x3463328", "character edit"),
            ("exe+0x3463598", "character edit"),
            ("exe+0x34635C8", "character edit"),
            ("exe+0x3463388", "character edit"),
            ("exe+0x34634A8", "character edit"),
            ("exe+0x34632C8", "character edit (notice)"),
            ("exe+0x34632F8", "character edit (notice)"),
            ("exe+0x34634D8", "character edit (notice)"),
            // Palico edit (re-creating the Palico, discarding the changes)
            ("exe+0x320B8C8", "Palico edit"),
            ("exe+0x320B898", "Palico edit"),
            ("exe+0x3222F00", "Palico edit"),
            ("exe+0x3222EA0", "Palico edit"),
            ("exe+0x3222FC0", "Palico edit"),
            ("exe+0x3222F30", "Palico edit"),
            ("exe+0x3222ED0", "Palico edit (notice)"),
            ("exe+0x3222F60", "Palico edit (notice)"),
        };

        private static readonly Dictionary<string, string> NeverByKey =
            NeverAuto.GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.First().What, StringComparer.Ordinal);

        // null when the key is not in the never list
        internal static string NeverWhat(string key) => key != null && NeverByKey.TryGetValue(key, out var w) ? w : null;

        // The default AskKeys: shown at first; a player who wants one of them answered automatically removes it from AskKeys
        // in DoubleConfirmSkip.json, and from BlockWords any word its text contains (then it is shown once more and learned like
        // any other prompt). Only the prompts that spend or give away something are in it: selling, giving up an item, the
        // Steamworks fuel. Everything else that used to be here (send an SOS, quit and return to the title screen, the saves,
        // the limited voucher, the smithy upgrade that cannot be rolled back, the join prompt with the red warning) is shown
        // once and learned when the player answers "Yes", like any other prompt. Their keys, for players who want them back:
        //   exe+0x33B5A80 send an SOS, exe+0x3481FA0 start menu quit, exe+0x3481F70 start menu return to the title screen,
        //   exe+0x3481F40 start menu save (also right after quit), exe+0x34874A0 title screen quit, exe+0x2FAF338 save,
        //   exe+0x347FF18 save (quest reward screen), exe+0x348AFD0 limited voucher,
        //   exe+0x346CB68&<STYL MOJI_YELLOW_DEFAULT> smithy upgrade that cannot be rolled back,
        //   exe+0x348B420&<STYL MOJI_RED_DEFAULT> join a quest with the red warning (an assignment does not progress).
        // Entry forms: "exe+0x..." (every text of that answer handler), "exe+0x...&<part of the text>" (only texts that contain
        // it), "exe+0x...|<text without digits and spaces>" (one exact prompt, as in DoubleConfirmSkip_learned.json).
        internal static readonly string[] AskDefaults =
        {
            "exe+0x32209D8",                            // sell for zenny
            "exe+0x3461570",                            // sell from the item box
            "exe+0x347B180",                            // give up obtaining an item
            "exe+0x2FCD590",                            // Steamworks: the fuel used is not given back
        };

        // A prompt whose text contains one of these is always shown (a help for languages; the key lists above do not
        // depend on the language). Not a bare "セーブ" / "save": the Guiding Lands lure and the melder prompt say that the
        // data is saved and are harmless. The two lists say the same things: default settings, reset, save data, delete.
        internal static readonly string[] BlockWordsJa = { "初期", "リセット", "セーブデータ", "削除" };
        internal static readonly string[] BlockWordsEn = { "default", "reset", "initialize", "delete", "save data" };
    }
}
