# THIRD-PARTY-NOTICES

本 repo 含有下列專案的資料（有修改：重新編排成主檔格式）；原授權與著作權聲明照錄。

插件本體（`DeepDungeonLens/`）的程式碼以 NecroLens 為骨架改寫，怪物資訊視窗的斷行與弱點圖示畫法改寫自 MonsterDex；兩者都有修改（改名、拿掉線上下載與遙測、改讀內建資料、加入舊插件停用與設定匯入）。

## NecroLens（MIT）

來源：https://github.com/Jukkales/NecroLens（經 ffxiv-tc-port/NecroLens）。用到：插件程式碼（疊加層、寶箱與陷阱判斷、自動開箱、魔陶器指令、主視窗與設定視窗），以及 `allMobs.json` 與 `deepDungeonMobDatabase.xlsx` 的感知、危險度、巡邏等欄位（`data/master/mobs.yaml` 的 aggro／danger／patrol／boss_or_add／special、`name_en` 與 `dungeon` 的一部分）。

```
MIT License

Copyright (c) 2023 Jukkales

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## HoardFarm（MIT）

來源：https://github.com/Jukkales/HoardFarm（經 ffxiv-tc-port/HoardFarm）。用到：「統計」分頁的寶藏統計（比率、平均每個寶藏花的時間、成就剩餘時間的估計與相關字串），以及主視窗的寶藏提示（魔石選格、本層不能用魔石的理由、準備檢查）；有修改（改為被動統計、成就進度不掛 hook、提示只顯示不動作）。自動進出副本、移動與使用道具的部分沒有搬入。

```
MIT License

Copyright (c) 2023 Jukkales

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## MonsterDex（MIT）

來源：https://github.com/wolfcomp/MonsterDex（經 ffxiv-tc-port/MonsterDex 的 data-tc 分支）。用到：怪物資訊視窗的版面、備註斷行與弱點圖示畫法，以及 `DD/**/*.yml` 的威脅、弱點、感知（`data/master/mobs.yaml` 的 threat／weakness／md_aggro／name_en／floors），以及原樣複製的 `data/master/floors/*.yml`、`data/master/notes/zh-TW/DD/**`。

```
MIT License

Copyright (c) 2022- WildWolf, 2021-2022 Strati

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## BossmodReborn（BSD-3-Clause）

來源：BossmodReborn（ffxiv_bossmod 的分支，經 ffxiv-tc-port/BossmodReborn）。用到：深宮地圖（`DeepDungeonLens/Radar/`）改寫自其深層迷宮小地圖 `BossMod/Modules/Global/DeepDungeon/` 的 `Minimap.cs`、`MinimapGeometry.cs`、`MinimapLayers.cs`、`MinimapTerrain.cs`（照錄）、`LevelData.cs`、`LoadedFloors.cs`（房間座標資料照錄），以及 `AutoClear.cs` 的房間座標校驗、寶箱計數與雷達地形；有修改（拿掉自動化與目標房間，資料改為每幀直接讀遊戲狀態，字串換成繁體中文）。地形圖 `DeepDungeonLens/Radar/terrain.zip` 是 `BossMod/Pathfinding/ObstacleMaps/` 裡深層迷宮的障礙圖原檔，由 `tools/radar_terrain_build.py` 挑出、去重複後打包。

```
BSD 3-Clause License

Copyright (c) 2022-2024, Andrew Gilewsky

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## PalacePal（AGPL-3.0）

來源：PalacePal（經 ffxiv-tc-port/PalacePal）。用到：陷阱與寶藏位置（`DeepDungeonLens/Locations/`）的我方確認庫、確認規則、踩到陷阱偵測（動作效果）、Palantir 下載的退避與帳號處理、每幀記錄流程與 IPC 形狀；有修改（改用 JSON 位置庫取代 sqlite、以 ImGui 畫地面標記取代 Splatoon、加入舊插件停用與設定匯入）。PalacePal 與本插件同為 AGPL-3.0，授權全文見 `LICENSE`。

## Palantir（BSD-3-Clause）

來源：https://github.com/PunishXIV/Palantir（經 PalacePal 轉入）。用到：`DeepDungeonLens/Locations/Palantir/` 的連線與協定（只保留下載）；有修改（命名空間、只下載）。

```
BSD 3-Clause License

Copyright (c) 2026, Puni.sh

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
