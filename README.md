# DeepDungeonLens

深層迷宮顯示插件（NecroLens＋PalacePal＋MonsterDex 三合一）的資料與工具。插件本體還沒有放進來；目前這個 repo 只有資料主檔與產生工具，不在插件庫裡。

## 內容

| 路徑 | 說明 |
|---|---|
| `data/master/mobs.yaml` | 怪物主檔，鍵＝BNpcName id（遊戲的 NameId，不是 OID）。可以手改。 |
| `data/master/overrides.yaml` | 實機確認（pinned）與校正（overrides）。 |
| `data/master/floors/*.yml` | MonsterDex 的樓層說明，原樣複製。 |
| `data/master/notes/zh-TW/DD/**` | MonsterDex 的繁中怪物備註，原樣複製。 |
| `generated/ids.yaml` | 從台服 EXD 重建的常數表（陷阱、寶箱、訊息列號、深宮區域等），不要手改。 |
| `generated/bmr/*.g.cs` | 給 BossmodReborn 的靜態表，不要手改。 |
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
來自其他專案的資料保留原授權，見 `THIRD-PARTY-NOTICES.md`。
產生到 BossmodReborn 裡的檔案隨 BossmodReborn 的授權（BSD-3-Clause）散布。
