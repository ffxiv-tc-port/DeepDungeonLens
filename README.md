# DeepDungeonLens

深層迷宮插件：怪物仇恨範圍、寶箱、陷阱、怪物資訊一次看。目標是把 NecroLens、PalacePal、MonsterDex 三個插件合成一個；資料全部內建（不在執行期連外部網站）。

## 插件功能（第 1 期）

| 編號 | 功能 | 來源 |
|---|---|---|
| — | 內建怪物資料（感知、危險度、威脅、弱點、備註、樓層指南） | NecroLens＋MonsterDex |
| DD-01 | 樓層狀態：陷阱、傳送裝置進度、寶藏有無、魔陶器效果、重生倒數 | NecroLens（加上 PalacePal 用的 4 則系統訊息） |
| DD-02 | 物件掃描 | NecroLens |
| DD-03 | 世界疊加層：怪物仇恨範圍、巡邏方向、寶箱、陷阱、傳送裝置 | NecroLens |
| DD-04 | 資訊面板（主視窗；進入深層迷宮自動開啟） | NecroLens |
| DD-05 | 怪物資訊視窗（選取敵人時）＋樓層指南 | MonsterDex |
| DD-10 | 自動開箱（預設關）＋ `/ddlens openchest` | NecroLens |
| DD-11 | `/ddlens pomander <名稱>` 使用魔陶器 | NecroLens |
| DD-14 | 寶藏統計與提示：有寶藏率、平均每個寶藏花的時間、成就「埋藏的寶藏」進度；主視窗提示用哪一格魔石、準備是否備齊（只顯示、不替你使用） | HoardFarm |
| DD-12 | 對外 IPC（第 1 期只有 MonsterDex 的 2 支） | MonsterDex |

- 指令：`/ddlens`（主視窗）、`/ddlens cfg`（設定）。`/openchest`、`/pomander` 沿用 NecroLens 的名字，只有在沒被其他插件註冊時才會註冊。
- NecroLens 或 MonsterDex 還在載入中時，本插件對應的模組自動停用（避免重複顯示與同時開箱）；停用舊插件後約 5 秒恢復。
- 設定頁「一般」可從 NecroLens、MonsterDex、PalacePal 匯入設定，從 HoardFarm 匯入累計統計（只讀舊設定檔、不改動它們）。
- IPC：`DeepDungeonLens.GetMobVulnerabilities`、`DeepDungeonLens.GetMobThreat`（都是 `Func<uint, int>`，參數＝BNpcName id，語意同 MonsterDex 的同名端點）。

## 資料與工具

## 內容

| 路徑 | 說明 |
|---|---|
| `data/master/mobs.yaml` | 怪物主檔，鍵＝BNpcName id（遊戲的 NameId，不是 OID）。可以手改。 |
| `data/master/overrides.yaml` | 實機確認（pinned）與校正（overrides）。 |
| `data/master/floors/*.yml` | MonsterDex 的樓層說明，原樣複製。 |
| `data/master/notes/zh-TW/DD/**` | MonsterDex 的繁中怪物備註，原樣複製。 |
| `generated/ids.yaml` | 從台服 EXD 重建的常數表（陷阱、寶箱、訊息列號、深宮區域等），不要手改。 |
| `generated/bmr/*.g.cs` | 給 BossmodReborn 的靜態表，不要手改。 |
| `DeepDungeonLens/Data/DdData.g.cs` | 插件內建的資料表，不要手改。 |
| `tools/dd_data_build.py` | 主檔 → 產生檔的 parser，含閘門 G1～G12。 |

## 用法

需要 Python 3.10 以上與 PyYAML；`import` 另需 openpyxl。

```bash
# 主檔 → 產生檔（給 --exd 才會跑 G7／G10 並重建 ids.yaml）
python tools/dd_data_build.py build --exd <exd-tc>/7.30 [--bmr-dir <BossmodReborn>/BossMod/Modules/Global/DeepDungeon]

# 只檢查：閘門＋產生檔與主檔一致（不寫檔）
python tools/dd_data_build.py check [--exd <exd-tc>/7.30]

# 閘門的合成正反校準
python tools/dd_data_build.py selftest
```

閘門沒過時 exit 2，而且不寫任何檔。

## 授權

本 repo 新寫的程式碼與資料編排以 **AGPL-3.0-or-later** 授權（見 `LICENSE`）。
來自其他專案的程式碼與資料保留原授權，見 `THIRD-PARTY-NOTICES.md`。
產生到 BossmodReborn 裡的檔案隨 BossmodReborn 的授權（BSD-3-Clause）散布。
