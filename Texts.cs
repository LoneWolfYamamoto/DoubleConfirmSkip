// DoubleConfirmSkip 1.0.0: chat lines and the localized log summary, in Japanese and English ("Language" in DoubleConfirmSkip.json).
// The English strings are printable ASCII only: the chat font of an English game may lack Japanese glyphs.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DoubleConfirmSkip
{
    internal static class Texts
    {
        internal static readonly Dictionary<string, (string Ja, string En)> All = new(StringComparer.Ordinal)
        {
            // ---------- chat lines ----------
            ["yn.learned"] = ("【確認】次から自動で「はい」：{text}",
                              "[Confirm] Auto-Yes from now on: {text}"),
            ["yn.auto"] = ("【確認】自動で「はい」：{text}",
                           "[Confirm] Auto-Yes: {text}"),
            ["yn.declined.key"] = ("【確認】覚えません。出てから {key} を押しながら「はい」で覚えます：{text}",
                                   "[Confirm] Not remembered. When it opens, hold {key} + Yes: {text}"),
            ["yn.declined.nokey"] = ("【確認】覚えません（覚えさせ方は README）：{text}",
                                     "[Confirm] Not remembered (see the README): {text}"),
            ["main.reloaded"] = ("【確認】DoubleConfirmSkip がゲームの起動中に入れ替えられたので、{parts}を止めました。起動し直してください",
                                 "[Confirm] DoubleConfirmSkip replaced while the game was running: {parts} stopped. Restart the game."),
            ["accept.voucherNotUsed.key"] = ("【受注】券は使っていません。使うときは {key} を押しながらクエストを選びます",
                                             "[Quest] No Lucky Voucher used. To use one, hold {key} when choosing the quest."),
            ["accept.voucherNotUsed.nokey"] = ("【受注】券は使っていません（使い方は README）",
                                               "[Quest] No Lucky Voucher used (see the README)."),
            ["accept.stoppedByKey"] = ("【受注】{key} が押されたので自動の受注を止めました（今回は券を使えません）",
                                       "[Quest] {key} held: auto accept stopped (no Lucky Voucher on this ticket)."),
            ["accept.toggleOn.key"] = ("【受注】今回は券を使えません。使うときは戻って {key} を押しながら選び直します",
                                       "[Quest] Can't use a Lucky Voucher here. To use one, go back and pick again holding {key}."),
            ["accept.toggleOn.nokey"] = ("【受注】今回は券を使えません（使い方は README）",
                                         "[Quest] Can't use a Lucky Voucher here (see the README)."),
            ["accept.chosenOwn"] = ("クエストの受注を自動で選びました",
                                    "[Quest] Chose Accept for you."),
            ["accept.chosenJoin"] = ("クエストへの参加を自動で選びました",
                                     "[Quest] Chose to join the quest for you."),

            // ---------- log summary line and state phrases ----------
            ["log.summary"] = ("二重の確認をなくす 1.0.0：はい・いいえの確認は{yn}。クエストの受注は{accept}。リタイアの 2 回目の選択は{retire}。",
                               "Skip Double Confirmations 1.0.0: yes/no prompts: {yn}; quest ticket: {accept}; retire second choice: {retire}."),
            ["st.on"] = ("動いています", "on"),
            ["st.onSwitchedOff"] = ("切ってあります（DoubleConfirmSkip.json の設定）",
                                    "off (switched off in DoubleConfirmSkip.json)"),
            ["st.offAtLoad"] = ("止めています（設定の Enabled が false です）",
                                "off (Enabled is false in DoubleConfirmSkip.json)"),
            ["st.not421810"] = ("止めています（ゲームの版が 15.23 ではありません）",
                                "off (the game is not version 15.23, build 421810)"),
            ["st.checkFailed"] = ("止めています（起動のときの確かめで、ゲームの中身が知っている形と違いました。下の checks を見てください）",
                                  "off (startup check failed; see the checks below)"),
            ["st.reloaded"] = ("止めています（ゲームの起動中に入れ替えられたため。ゲームを起動し直してください）",
                               "off (replaced while the game was running; restart the game)"),
            ["st.hookFailed"] = ("止めています（割り込みを作れませんでした）",
                                 "off (the hook could not be created)"),
            ["st.error"] = ("止めています（起動のときにエラーが出ました）",
                            "off (error during startup)"),

            // ---------- part names for {parts} ----------
            ["part.yn"] = ("はい・いいえの確認", "yes/no prompts"),
            ["part.accept"] = ("クエストの受注", "quest ticket"),
            ["part.retire"] = ("リタイア", "retire"),
        };

        // The text of an id in the chosen language, with "{name}" placeholders filled from name/value pairs.
        internal static string Get(string id, bool en, params string[] nameValue)
        {
            string t = All.TryGetValue(id, out var p) ? (en ? p.En : p.Ja) : id;
            for (int i = 0; i + 1 < nameValue.Length; i += 2) t = t.Replace("{" + nameValue[i] + "}", nameValue[i + 1] ?? "");
            return t;
        }

        // "{parts}": part names joined by "、" (ja) or ", " (en). tags: "yn", "accept", "retire".
        internal static string Parts(IEnumerable<string> tags, bool en) =>
            string.Join(en ? ", " : "、", tags.Select(t => Get("part." + t, en)));

        // The state phrase of a part for the summary line.
        internal static string StatePhrase(string state, bool switchOn, bool en) => state switch
        {
            "on" => Get(switchOn ? "st.on" : "st.onSwitchedOff", en),
            "off-at-load" => Get("st.offAtLoad", en),
            "not-421810" => Get("st.not421810", en),
            "check-failed" => Get("st.checkFailed", en),
            "reloaded" => Get("st.reloaded", en),
            "hook-failed" => Get("st.hookFailed", en),
            _ => Get("st.error", en),
        };
    }
}
