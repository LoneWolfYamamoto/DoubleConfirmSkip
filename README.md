# Skip Double Confirmations (DoubleConfirmSkip) 1.1.0

Once you answer a Yes/No prompt Yes, the mod remembers it and from then on answers Yes for you without showing it (prompts about save data and re-creating your character or Palico are never answered automatically). It also presses the accept button on quest tickets and makes the follow-up choice after Abandon Quest for you.

## What it does

- When you answer a Yes/No prompt with Yes once, the mod remembers that prompt. From then on it answers Yes for you without showing the prompt.
- On a quest ticket, it presses the accept button for you. After you choose Abandon Quest in the start menu, it makes the follow-up choice for you: the option that takes you back to your base.
- Prompts about save data (deleting, overwriting and similar on the title screen, and overwriting or damaged data when saving and loading), resetting the options to their defaults, and re-creating your character or Palico are never answered automatically, whatever the settings. Prompts such as selling at a shop or from the item box, giving up on obtaining an item and using Steamworks fuel are always shown with the default settings. The sell prompt on the quest reward screen is not one of them (see Compatibility).
- If you answer a new prompt with No or Cancel, it is not remembered and is shown every time. To have it remembered later, wait until it appears again, then press `Shift` and keep holding it while you choose Yes. If another prompt follows, keep holding `Shift` and it counts for that one too; to leave that one out, let go of `Shift` before you choose Yes. Holding `Shift` from before the first prompt appeared (while running, for example) does not count. `Shift` never answers a prompt for you.

## Requirements

- Monster Hunter: World: Iceborne (PC / Steam), game version 15.23 (build 421810).
- SharpPluginLoader 2.0.0 (https://github.com/Fexty12573/SharpPluginLoader) and the .NET 8 runtime. With another version of SharpPluginLoader some features may switch themselves off.

## Installation

1. Install SharpPluginLoader 2.0.0 first.
2. Extract the zip into the game folder (the folder that contains `MonsterHunterWorld.exe`), so that `nativePC\plugins\CSharp\DoubleConfirmSkip\DoubleConfirmSkip.dll` exists.
3. The config file `nativePC\plugins\CSharp\DoubleConfirmSkip\DoubleConfirmSkip.json` is created on the first start. Edit it while the game is closed.

## Usage

Install it and it works.

- Yes/No prompts: when a prompt is remembered, a chat line names it once menus and loading screens have closed and your hunter starts walking. If you close the game before then, the line is shown the next time you play. Remembered prompts are kept in `DoubleConfirmSkip_learned.json`, and prompts answered No or Cancel in `DoubleConfirmSkip_declined.json` (both in the same folder as the config file). If you delete both files while the game is closed, every prompt is new again.
- Quest ticket: the automatic accept never uses a Lucky Voucher. To use one, hold `Shift` while you choose the quest, and the usual ticket appears.
- Abandon Quest: to pick the option that takes you back to camp, or to see the list before you decide, hold `Shift` while you choose Abandon Quest, and the usual list appears.
- `F5` opens the settings menu: switch the Yes/No, quest ticket and Abandon Quest parts on or off during play. One box switches `AcceptEnabled`, `AcceptOwn` and `AcceptJoin` together; `AcceptDelayFrames` is under Advanced. If `Enabled` was `false` at game start, it cannot be turned on until the next game start.

## Settings

| Setting | Default | Description |
|---|---|---|
| `Name` | `"DoubleConfirmSkip"` | Plugin name used by SharpPluginLoader. Do not change. |
| `Version` | `"5"` | Format version of this config file, not the mod version. Do not change. |
| `Enabled` | `true` | Master switch. `false`: the whole mod does nothing. |
| `Language` | `"en"` | Language of the chat lines: `"en"` English, `"ja"` Japanese. |
| `WriteLog` | `false` | `true`: write a detailed log to `nativePC\plugins\CSharp\DoubleConfirmSkip\logs\`. A new file is made at every game start; old files are not deleted. |
| `HoldKeyForNormal` | `"Shift"` | Hold this key while you choose a quest or Abandon Quest to get the usual quest ticket or Abandon Quest list. To have a declined prompt remembered, press this key after the prompt appears and hold it while you choose Yes. While you keep holding it, it also counts for the prompts that follow (each within 10 seconds of the Yes before it, and before you walk on). Key names (case is ignored): `Shift`, `LShift`, `RShift`, `Ctrl`, `LCtrl`, `RCtrl`, `Alt`, `Space`, `Tab`, `CapsLock`, `F1` to `F24`, a single letter or digit, or a virtual-key code such as `0x10`. `"None"` means no key. An unknown name uses `Shift`. With no key (`"None"`): to have a declined prompt remembered, delete `DoubleConfirmSkip_declined.json` while the game is closed (every declined prompt becomes new again). To use a Lucky Voucher, set `AcceptEnabled` to `false`. |
| `YesNoEnabled` | `true` | The Yes/No part. `false`: every prompt is left to you. |
| `Mode` | `"auto"` | `"auto"`: remembered prompts are answered Yes without being shown. `"log"`: nothing is answered or remembered; prompts are only written to the log (with `WriteLog`). |
| `AskKeys` | `["exe+0x32209D8", "exe+0x3461570", "exe+0x347B180", "exe+0x2FCD590"]` | Prompts that are always shown (see the numbers below the table). An entry can be `"exe+0x..."` (every prompt with that number), `"exe+0x...&<text>"` (only prompts whose text contains `<text>`) or a whole entry name copied from `DoubleConfirmSkip_learned.json`, the quoted text before the colon (only that one prompt). An entry here wins over a remembered prompt. |
| `BlockWords` | `["初期", "リセット", "セーブデータ", "削除", "default", "reset", "initialize", "delete", "save data"]` | A prompt whose text contains one of these words (case is ignored) is always shown. To make such a prompt automatic, remove the word here too. |
| `InferUnlearned` | `false` | `true`: a prompt never seen before is answered Yes without being shown even once, when at least 3 prompts are remembered and all of them have the same `U` value in `DoubleConfirmSkip_learned.json`. `false`: every new prompt is shown once first. |
| `AutoDelayFrames` | `2` | Frames to wait before the automatic answer. Allowed: 1-60; a value outside is set to the nearest limit. |
| `ChatOnLearn` | `true` | Chat line when a prompt is remembered, and when a prompt is not remembered because you answered No or Cancel. It is shown once your hunter starts walking after menus and loading screens. |
| `ChatOnAuto` | `false` | `true`: a chat line each time a prompt is answered automatically. |
| `AcceptEnabled` | `true` | The quest ticket part. `false`: every ticket is left to you. |
| `AcceptOwn` | `true` | Press the accept button for quests you take yourself (quest board, quest counter, investigations). |
| `AcceptJoin` | `true` | Press the accept button when you join a posted quest or an SOS from the join lists. |
| `AcceptDelayFrames` | `2` | Frames the open ticket must be ready before the accept button is pressed. Allowed: 1-180; a value outside is set to the nearest limit. |
| `AcceptChat` | `true` | Chat line after the accept button is pressed. The notices about the Lucky Voucher and the hold key are always shown. |
| `RetireEnabled` | `true` | The Abandon Quest part. `false`: the follow-up list is left to you. |

Numbers for `AskKeys`: write each entry in quotes exactly as shown, including any `&<...>` part. The number of any other prompt is the part before `|` in its entry name (the quoted text before the colon) in `DoubleConfirmSkip_learned.json` or `DoubleConfirmSkip_declined.json`.

- Shown by default: `exe+0x32209D8` selling for zenny, `exe+0x3461570` selling from the item box, `exe+0x347B180` giving up on obtaining an item, `exe+0x2FCD590` Steamworks (using fuel and similar).
- Remembered after one Yes, like any other prompt: `exe+0x347FF78` selling on the quest reward screen, `exe+0x33B5A80` sending an SOS, `exe+0x3481FA0` quitting the game (start menu), `exe+0x3481F70` returning to the title screen (start menu), `exe+0x3481F40` saving (start menu, also right after quitting), `exe+0x34874A0` quitting the game (title screen), `exe+0x2FAF338` saving, `exe+0x347FF18` saving (quest reward screen), `exe+0x348AFD0` using a Gourmet Voucher, `exe+0x346CB68&<STYL MOJI_YELLOW_DEFAULT>` making a smithy upgrade that cannot be rolled back, `exe+0x348B420&<STYL MOJI_RED_DEFAULT>` joining a quest with a red warning.

## Settings menu (F5)

- Press `F5` in the game to open the settings menu. It is built into this mod, so there is nothing else to download.
- The menu lists all SharpPluginLoader mods you have installed. Most mods by LoneWolfYamamoto can be switched on and off and set up there while you play.
- With several of these mods installed, there is still only one menu.
- The menu starts in English and can be switched to Japanese. The language also applies to the settings screens of the mods. Its key (`MenuKey`), its language and the values you change are kept in `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json`. Mods with a settings screen of their own keep their settings in their own json file.
- A value you changed in the menu is used again at the next start, even if you edit the mod's config file. To change it, use the menu again, or delete `ModMenuSettings.json` while the game is closed.

## Multiplayer

- It works online and also makes the follow-up choice after Abandon Quest in multiplayer quests. It gives no gameplay advantage.
- To see the ticket yourself when you join, set `AcceptJoin` to `false`.

## Known issues

- If you choose Abandon Quest in the start menu without holding `Shift`, the option that takes you back to your base is chosen at once and cannot be cancelled.
- Prompts are remembered by their text (numbers in the text are ignored). Prompts that differ in an item name or similar are each shown once.
- If you remove a sell prompt from `AskKeys` and answer it Yes once, items are sold without that prompt from then on, even for a different amount.
- Prompts such as sending an SOS, quitting the game or returning to the title screen, saving, using a Gourmet Voucher, making a smithy upgrade that cannot be rolled back, and joining a quest with a red warning are answered Yes automatically after you answer Yes once, like any other prompt. For example, once the quit prompt is remembered, choosing to quit in the start menu ends the game at once. To have one shown every time, add its number to `AskKeys`. The numbers are listed under Settings.

## Compatibility

- **QuestEndAuto** (moves through the screens after a quest automatically): the reward screen's sell prompt (`exe+0x347FF78`) is not in the default `AskKeys`. Once you answer it Yes, the items on a page left to you because the item box is full are sold without a prompt from then on. To be asked every time, add `exe+0x347FF78` to `AskKeys`. From 1.0.1, an automatic Yes to that prompt is dropped when its reward page was already left or emptied in the meantime (for example by `SellOverflow` in QuestEndAuto 1.1.0 or later), so the reward screen never moves on twice; dropping it is the same as answering No.

## Uninstallation

Close the game and delete the folder `nativePC\plugins\CSharp\DoubleConfirmSkip`. When you have removed all mods by LoneWolfYamamoto, you can delete the folder `ModMenuSettings` too.

## Disclaimer

- This is an unofficial mod. It is not affiliated with Capcom or Nexus Mods. Monster Hunter is a trademark of Capcom Co., Ltd.
- The mod reads and writes values in the game's memory while the game runs. Back up your save data and use it at your own risk.
- The software is provided "as is", without warranty of any kind (see `LICENSE`). The author is not responsible for any damage resulting from its use.

## Credits

- SharpPluginLoader by Fexty (MIT License): https://github.com/Fexty12573/SharpPluginLoader

## Building from source

1. Install the .NET 8 SDK.
2. Copy `SharpPluginLoader.Core.dll` from `<game>\nativePC\plugins\CSharp\Loader\` into a folder named `ref` next to `DoubleConfirmSkip.csproj` (or pass the folder with `-p:SplRefDir=<folder>/`).
3. Run `dotnet build -c Release`. The plugin is written to `bin\Release\net8.0\DoubleConfirmSkip.dll`.

## License

MIT License, Copyright (c) 2026 LoneWolfYamamoto. See `LICENSE` (`LICENSE.txt` in the zip).

Source: https://github.com/LoneWolfYamamoto/DoubleConfirmSkip

## 日本語

**二重の確認をなくす**

はい/いいえの確認で一度はいを選ぶと覚え、次からは出さずにはいと答えます（セーブデータやキャラクター・オトモの作り直しの確認は除く）。クエストの受注と、クエストリセットの 2 回目の選択も自動で進めます。

### 概要

- はい/いいえの確認で一度はいを選ぶと、その確認を覚えます。次からは確認を出さずに、はいと答えます。
- クエストの受注のチケットで、受注するボタンを自動で押します。スタートメニューでクエストリセットを選んだあとに出る 2 回目の選択では、拠点から再開の項目を自動で選びます。
- セーブデータの確認（タイトル画面での削除や上書きなど、セーブと読み込みでの上書きや壊れたデータ）、オプションを初期設定に戻す確認、キャラクターとオトモの作り直しの確認は、どの設定でも自動にしません。店とアイテムボックスでの売却、アイテムの入手をあきらめる、蒸気機関の燃料を使う、といった確認は、初期設定ではいつも出します。クエストの報酬画面での売却の確認は、これに入りません（他の MOD との併用を見てください）。
- 初めての確認でいいえかキャンセルを選ぶと、その確認は覚えず、毎回出します。あとで覚えさせたいときは、次にその確認が出てから `Shift` を押し、押したままはいを選びます。続けて次の確認が出たら、押したままにすれば、その確認も覚えます。次の確認は覚えさせたくないときは、はいを選ぶ前に `Shift` を離します。最初の確認が出る前から押していた `Shift`（走っているときなど）は数えません。`Shift` を押していても、勝手にはいを選ぶことはありません。

### 使い方

導入するだけで動きます。

- はい/いいえの確認：確認を覚えると、メニューや読み込みが終わってハンターが歩き出したときに、どの確認を覚えたかをチャットに知らせます。知らせる前にゲームを閉じたときは、次に遊ぶときに知らせます。覚えた確認は `DoubleConfirmSkip_learned.json`、いいえかキャンセルを選んだ確認は `DoubleConfirmSkip_declined.json` に書かれます（設定ファイルと同じフォルダ）。ゲームを閉じてから 2 つのファイルを消すと、すべての確認が初めての確認に戻ります。
- クエストの受注：自動の受注では、券（Lucky Voucher）は使いません。券を使うときは、`Shift` を押しながらクエストを選ぶと、いつものチケットが出ます。
- クエストリセット：キャンプから再開の項目を選ぶときや、一覧を見てから決めたいときは、`Shift` を押しながらクエストリセットを選ぶと、いつもの一覧が出ます。
- `F5` の設定メニュー：はい/いいえの確認、クエストの受注、クエストリセットの 2 回目の選択を、ゲームの途中でそれぞれオン/オフできます。`AcceptEnabled`、`AcceptOwn`、`AcceptJoin` は 1 つのチェックでまとめて切り替わり、`AcceptDelayFrames` は くわしい設定（Advanced）の中にあります。起動時に `Enabled` が `false` だった場合は、次の起動までオンにできません。

### 主な設定

- `AskKeys`（初期値 4 個）：いつも出す確認の一覧で、外して一度はいを選ぶと、その確認は自動になります。戻すと、また毎回出ます。初期値は、売却（2 か所）と、アイテムの入手をあきらめる確認、蒸気機関の燃料を使う確認の 4 つです。番号の一覧は上の英語の Settings にあります。
- `BlockWords`（初期値は日本語 4 語、英語 5 語）：文にこの言葉が入った確認も、いつも出します。`AskKeys` から外しても、文にこの言葉が入っている確認は出し続けるので、自動にするときは、その言葉も `BlockWords` から外します。
- `YesNoEnabled`、`AcceptEnabled`、`RetireEnabled`（初期値はすべて `true`）：はい/いいえの確認、クエストの受注、クエストリセットの 2 回目の選択の、それぞれのオン/オフです。全体のオン/オフは `Enabled`（初期値 `true`）です。
- `AcceptOwn`、`AcceptJoin`（初期値はどちらも `true`）：自分で受けるクエストと、参加の一覧や救難信号からの参加の、それぞれで受注するボタンを自動で押すかどうか。
- `HoldKeyForNormal`（初期値 `"Shift"`）：押している間、受注とクエストリセットをいつもの画面にするキーボードのキーです。いいえを選んだ確認を覚え直すときにも使います（押したままなら、続けて出る確認にも効きます。前のはいから 10 秒以内で、歩き出す前まで）。`"None"` でキーなしです。使えるキー名は上の英語の Settings の表にあります。
  - キーなしのとき：いいえを選んだ確認を覚え直すには、ゲームを閉じてから `DoubleConfirmSkip_declined.json` を消します（いいえを選んだ確認が、すべて初めての確認に戻ります）。券を使うときは、`AcceptEnabled` を `false` にします。
- `Language`（初期値 `"en"`）：チャットに出す言語。`"ja"` で日本語になります。

全設定は上の英語の Settings の表にあります。

### マルチプレイ

- オンラインでも動き、マルチプレイのクエストでも、クエストリセットの 2 回目の選択を自動で進めます。有利になる機能はありません。
- 参加のときにチケットを自分で見たいときは、`AcceptJoin` を `false` にします。

### 注意点

- `Shift` を押さずにスタートメニューでクエストリセットを選ぶと、そのまま拠点から再開の項目が選ばれ、取り消せません。
- 確認は文ごとに覚えます（数字の違いは見ません）。品名などが違う確認は、それぞれ一度ずつ出ます。
- 売却の確認を `AskKeys` から外して一度はいを選ぶと、そのあとは金額が違っても、確認なしで売却されます。
- 救難信号を出す、ゲームの終了やタイトルへ戻る、セーブ、高級お食事券を使う、強化の巻き戻しができなくなる、赤い字の注意が付いたクエストに参加する、といった確認も、ほかの確認と同じく、一度はいを選ぶと次から自動ではいになります。たとえば、ゲームの終了を覚えると、スタートメニューで選ぶだけでゲームが終わります。いつも出したいときは、その確認の番号を `AskKeys` に足します。番号の一覧は上の英語の Settings にあります。

### 他の MOD との併用

- QuestEndAuto（クエスト終了後の画面を自動で進める MOD）：報酬画面の売却の確認は、初期設定の `AskKeys` に入っていません。一度はいと答えると、それからは、ボックスが満杯で手動に任されたページの品が確認なしで売られます。毎回確認したいときは、その確認の番号を `AskKeys` に足してください。番号の一覧は上の英語の Settings にあります。1.0.1 から、その確認への自動のはいは、待つ間に報酬のページが進んだり空になったりしていたら（QuestEndAuto 1.1.0 以降の `SellOverflow` など）、答えずに捨てます。報酬画面が 2 回進むことはありません。捨てるのはいいえと答えるのと同じです。

### クレジット

- SharpPluginLoader（Fexty、MIT License）：https://github.com/Fexty12573/SharpPluginLoader

### 必要なもの

- Monster Hunter: World: Iceborne（PC / Steam）ver. 15.23（build 421810）
- SharpPluginLoader 2.0.0（https://github.com/Fexty12573/SharpPluginLoader）と .NET 8 ランタイム。ほかの版では一部の機能が止まることがあります。

### 導入

- SharpPluginLoader 2.0.0 を先に導入します。
- zip をゲームフォルダ（`MonsterHunterWorld.exe` のある場所）に展開し、`nativePC\plugins\CSharp\DoubleConfirmSkip\DoubleConfirmSkip.dll` の位置に置かれるようにします。
- 設定ファイル `nativePC\plugins\CSharp\DoubleConfirmSkip\DoubleConfirmSkip.json` は初回起動時に作られます。編集はゲームを閉じてから行ってください。

### 設定メニュー（F5）

- ゲーム中に `F5` を押すと、設定メニューが開きます。この MOD に入っているので、ほかに導入するものはありません。
- メニューには、導入している SharpPluginLoader の MOD がすべて並びます。LoneWolfYamamoto の MOD は、ほとんどがゲーム中にオン/オフと設定を変えられます。
- この作者の MOD を複数入れていても、メニューは 1 つだけです。
- 初めは英語で、画面の上で日本語に切り替えられます。各 MOD の設定画面も同じ言語になります。メニューのキー（`MenuKey`）、言語、変えた値は `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json` に残ります。自分の設定画面を持つ MOD の設定は、その MOD の json に残ります。
- メニューで変えた値は、MOD の設定ファイルを書き換えても、次の起動でまた使われます。変えるときはメニューで変え直すか、ゲームを閉じて `ModMenuSettings.json` を削除してください。

### 削除

- ゲームを閉じて `nativePC\plugins\CSharp\DoubleConfirmSkip` フォルダを削除します。
- この作者の MOD をすべて削除したら、`ModMenuSettings` フォルダも削除できます。

### 注意

- 非公式の MOD です。Capcom および Nexus Mods とは関係ありません。Monster Hunter は株式会社カプコンの商標です。
- ゲームの実行中にメモリ上の値を読み書きします。セーブデータのバックアップを取り、自己責任でお使いください。
- 無保証です。使用によって生じた損害について、作者は責任を負いません。

### ライセンス

- MIT License（Copyright (c) 2026 LoneWolfYamamoto）。ソース：https://github.com/LoneWolfYamamoto/DoubleConfirmSkip
