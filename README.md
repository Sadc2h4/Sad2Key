# Sad2Key
<!-- .NET 8 / Windows x64 -->
![.NET](https://img.shields.io/badge/language-.NET%208-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D4?style=flat-square&logo=windows&logoColor=white)
![Architecture](https://img.shields.io/badge/arch-x64-gray?style=flat-square)

<img width="730" height="548" alt="Sad2Key" src="DLpage_info/Sad2Key-card-01.png" />


## 概要

Sad2Key is a lightweight Windows tool that turns Nintendo Switch controller input into keyboard input.  
Bluetooth接続した Nintendo Switch Pro Controller / Joy-Con のボタンやスティックをキーボード入力へ変換します.
本アプリケーションは JoyToKey で発生していた接続の不安定さや入力変換の不具合を回避するために作成されました.
Switch系コントローラーを HID で直接読み取る経路を持ち,JoyToKey形式の `.cfg` プロファイルをそのまま読み込み・編集・保存できます.

## ダウンロード

<a href="https://github.com/Sadc2h4/Sad2Key/releases/tag/v1.0">
  <img
    src="https://raw.githubusercontent.com/Sadc2h4/brand-assets/main/button/Download_Button_1.png"
    alt="Download .zip"
    height="48"
  />
</a>

## Features / 主な機能

| Feature | Description |
|--------|-------------|
| Switch HID 直接読み取り / Switch HID | Pro Controller, Joy-Con L, Joy-Con R を `hidapi` で直接読み取ります. Bluetooth接続時の遅延と取りこぼしを抑えます. |
| JoyToKey形式プロファイル / JoyToKey .cfg | JoyToKey の `.cfg` を読み込み,編集して保存できます. 未対応の行は原文のまま保持するため,既存の cfg を壊しません. |
| 同時押し / Simultaneous press | 最大4キーの同時押しに対応します. `Ctrl+Z` と `Ctrl+-` のように修飾キーを共有する入力を同時に押しても,最後の1つを離すまで `Ctrl` は押されたままになります. |
| 短押し・長押し / Short & Long press | 押した長さで割り当てを切り替えます (JoyToKey の種別7・モード3に相当). しきい値未満で短押しキー,到達で長押しキーを保持し,離した後のキーも指定できます. |
| マッピング編集 / Mapping editor | 一覧の行をダブルクリックして編集します. 入力欄をクリックしてキーを押すだけで取り込めます. |
| Joy-Con 横持ち / Sideways stick | Joy-Con 単体使用時のスティック方向を横持ち基準に回転します. ON/OFF をタイルで切替できます. |
| 入力の確認 / Input monitor | 押されている入力の行がアクセント色で光ります. 割り当てのない入力も名前を確認できます. |
| テーマ / Theme | Dark / Light をタイルで切替できます. タイトルバーとスクロールバーも追従します. |
| Switch 2 Pro Controller / USB | Nintendo Switch 2 Pro Controller を USB 有線で,Steam なしで直接読み取ります. R と ZR,GL / GR / C も別々の入力として扱えます. |
| Dolphin 直結 (DSU) / DSU server | `Dolphin (DSU)` タブで,コントローラー入力をキーボードではなく DSU (cemuhook) で Dolphin などのエミュレーターへ渡します. 最大4台を Pad 1～4 として別々に渡せます. スティックはアナログのまま渡ります. |
| ポータブル / Portable | 設定 (`settings.json` / `keymap.json`) は exe と同じフォルダに保存します. レジストリや `%APPDATA%` は使いません. |

## Latest Changes / v1.1

- 上部にタブを追加し,`Keyboard` (従来のキー変換) と `Dolphin (DSU)` を切り替えられるようにしました.
- `Dolphin (DSU)` タブ: 入力を DSU (cemuhook) サーバーとして公開します (既定 `127.0.0.1:26770`). ポートの変更,接続中のクライアント数の表示に対応しています.
- 最大4台を Pad 1～4 として別々に渡せます (`Controller` で `All detected controllers` を選んだとき). どのコントローラーを何番にするかは `Pads` タイルで選べます.
- Nintendo Switch 2 Pro Controller (USB 有線) に対応しました. 複数台つないでも本体ごとに正しく初期化し,プレイヤーランプを 1P～4P で点けます. Steam を使わずに初期化して読み取るため,R と ZR が一緒になる問題が起きません. `Keyboard` タブでも使えます (GL / GR / C は `Button15` / `Button16` / `Button17`).

## v1.0

- 初回リリースです.
- Nintendo Switch Pro Controller / Joy-Con L / Joy-Con R を HID で直接読み取る経路を実装しました.
- JoyToKey形式 `.cfg` の読み込み・新規作成・保存に対応しました. 種別1 (同時押し) と種別7・モード3 (短押し／長押し) を解釈します.
- 修飾キーを共有する同時押しで,途中で修飾キーが離れてしまう問題を解消しました.
- タイル型の UI と Dark / Light テーマを実装しました.
- .NET ランタイム同梱の単一 exe として配布します. インストール不要です.

## Setup

特別なインストールは不要です.  
Place `Sad2Key.exe` in any folder and run it.

```text
Sad2Key.exe
```

初回起動時に `settings.json` と `keymap.json` が exe と同じフォルダに作成されます.  
JoyToKey の `.cfg` を使う場合は,同じフォルダに置くか `Profile > Change folder...` でフォルダを指定してください.

## Usage / 使い方

1. コントローラーを Bluetooth で Windows に接続します. Pro Controller, Joy-Con L, Joy-Con R に対応しています.
2. `Sad2Key.exe` を起動します. Switch HID のコントローラーが見つかると自動で選択されます. 見つからないときは `Controller` タイルから選び直します (`Refresh controllers` で再検出).
3. `Profile` タイルからプロファイルを選びます. JoyToKey の `.cfg` か `keymap.json` を選択できます. 別フォルダの cfg を使うときは `Change folder...` を選びます.
4. 割り当てを変えるときは一覧の行をダブルクリックします. `Hold (while pressed)` か `Short / Long press` を選び,入力欄をクリックしてキーを押すと取り込まれます. `Ctrl` / `Shift` / `Alt` との組み合わせも可能です (最大4キー).
5. 右下の `Save` ボタン (または `Profile > Save profile`) で保存します.
6. 右下の電源ボタンで開始します. 状態ピルが `Running` になります.
7. ゲームやお絵かきソフトなど入力先のウィンドウへフォーカスを移して使います.
8. 止めるときはもう一度電源ボタンを押します. 押下中のキーはすべて解放されます.

### Dolphin (DSU) タブ

1. 上部の `Dolphin (DSU)` タブを選びます. 必要なら `DSU server` タイルからポートを選びます (既定 26770).
2. 複数台を使うときは `Controller` で `All detected controllers` を選び,`Pads` タイルで Pad 1～4 の順番を決めます (Switch 2 Pro Controller (USB) と Switch HID のコントローラーが対象). 1台だけ選んだときはそれが Pad 1 になります.
3. 右下の電源ボタンで開始します. `Connected clients` が `Waiting for Dolphin` になります.
4. Dolphin の `Controllers` > `Alternate Input Sources` で DSU Client を有効にし, `127.0.0.1` と同じポートを追加します.
5. Dolphin のコントローラー設定のデバイス一覧に `DSUClient/0/...` (Pad 1) ～ `DSUClient/3/...` (Pad 4) が出るので,プレイヤーごとにそれを選んでボタンを割り当てます. ボタンは PlayStation 式の名前で出ます (A=Circle, B=Cross, X=Triangle, Y=Square, L/R=L1/R1, ZL/ZR=L2/R2, −=Share, +=Options).

## Controller Notes

- Switch 2 Pro Controller は USB ケーブルでつないでください. Steam が起動していると Steam がコントローラーを使用するため開けません. Steam を完全に終了してから `Controller` > `Refresh controllers` を選んでください.

- 実行中は `Controller` / `Profile` タイルと `Save` ボタン,一覧の編集が無効になります. 送信した矢印キーや Enter で Sad2Key 自身が誤操作されるのを防ぐためです.
- `Controller` の選択肢は `〜 (Switch HID)` の個別コントローラーを推奨します. `All detected controllers` は複数経路を同時に見るため,遅延や重複入力の原因になることがあります.
- `Input event log` は必要なときだけ ON にしてください. OFF の方が入力遅延が小さくなります.
- Joy-Con 単体で縦持ちにしたときスティック方向が合わない場合は,`Joy-Con stick sideways` を OFF にしてください.
- ボタン番号は Bluetooth 接続時に JoyToKey (DirectInput) が見る番号に合わせています. Joy-Con L は 十字左=01, 下=02, 上=03, 右=04, SL=05, SR=06, −=09, スティック押し込み=11, キャプチャ=14, L=15, ZL=16 です.

## Supported .cfg Lines / 対応している cfg の行

| Type | Example | Behavior |
|------|---------|----------|
| 種別1 (同時押し) | `Button01=1, 11:5A:00:00, ...` | 押している間 K1→K4 の順に Down,離すと逆順に Up |
| 種別7 モード3 (短押し／長押し) | `Button03=7, 3, 500, 入力1, 入力2, 入力3, ...` | しきい値未満で入力1をタップ. 到達で入力2を保持し,離すと入力3をタップ |
| それ以外 (マウス割り当てなど) | - | 動作しません. 保存時は原文のまま書き戻します |

連射,マウス操作,アプリ別の自動切替には対応していません.

## Deletion Method / 削除方法

`Sad2Key.exe` が入ったフォルダごと削除してください.  
初回起動時に `%LOCALAPPDATA%\Sad2Key\native\hidapi.dll` が展開されるので,完全に消す場合はこのフォルダも削除してください.  
No registry entries are created by this application.

## Credits

Sad2Key is created by `C2H4`.  
Switch controller HID handling was implemented with reference to [BetterJoy](https://github.com/Davidobot/BetterJoy) (MIT License).  
Switch 2 Pro Controller initialization follows [SDL](https://github.com/libsdl-org/SDL) (`SDL_hidapi_switch2.c`, zlib License) and [switch2_controller_research](https://github.com/ndeadly/switch2_controller_research).  
`hidapi.dll` is from the [hidapi](https://github.com/libusb/hidapi) project.

## Disclaimer / 免責事項

本ソフトウェアの使用によって生じたいかなる損害についても,作者は一切の責任を負いません.  
I assume no responsibility whatsoever for any damages incurred through the use of this software.
