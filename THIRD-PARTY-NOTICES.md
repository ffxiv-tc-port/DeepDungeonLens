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
