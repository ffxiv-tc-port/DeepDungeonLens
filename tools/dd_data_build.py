# SPDX-License-Identifier: AGPL-3.0-or-later
# -*- coding: utf-8 -*-
"""DeepDungeonLens 深層迷宮資料 parser：主檔（data/master/）→ 產生檔（generated/）。

子命令
  import   從 NecroLens（allMobs.json＋xlsx）與 MonsterDex data-tc 匯出目錄建立主檔；
           主檔已存在時拒絕（--force 才覆寫）。MonsterDex 的 Floors 與繁中備註原樣複製。
  build    主檔＋exd-tc → generated/ids.yaml、generated/bmr/*.g.cs、插件的 DeepDungeonLens/Data/DdData.g.cs；
           --bmr-dir 另寫 BMR 用的 MobAggroData.g.cs／MobThreatData.g.cs／MobTraitsData.g.cs。--g8-against 驗 MobAggroData 與既有檔逐位元組相同。
  check    跑同樣的閘門但不寫檔，比對 generated/ 是否與主檔一致（CI 用；沒給 --exd 時 G7／G10 略過並印出）。
  selftest 用合成來源跑各閘門的正反校準（G12）。

閘門
  G1 筆數 > 0、無重複 id（YAML 重複鍵也算）；G2 aggro 只有 Sight／Sound／Proximity；
  G3 正校準（七隻 Sight＋威脅校準）；G4 負校準（999999 查不到）；G5 OVERRIDES 必須與主檔值不同；
  G6 PINNED 相符；G7 每個 id 在 BNpcName 且有名字（朝聖者之路例外，見 G7_EMPTY_OK）；
  G8 MobAggroData 逐位元組相同；G9 弱點轉 IPC 位元；G10 ids.yaml 每列存在且有名字（白名單附理由）；
  G11 priority／avoid_pull 的 id 必須在 MonsterDex 涵蓋該樓層區間的檔裡（只在 DD/Special.yml 的怪：區間在該迷宮樓層內即可）；
      priority 的 kind 只有 Ranged／Lethal。
離開碼：0 成功／1 check 發現產生檔過期／2 閘門沒過（不寫任何檔）。收工行 `DD_DATA_BUILD_DONE exit=<碼>`。
路徑一律由參數給，檔內不寫機器路徑。
"""
import argparse
import csv
import hashlib
import io
import json
import os
import re
import shutil
import sys
import tempfile

import yaml

KIND = {0: 'Sight', 1: 'Sound', 2: 'Proximity'}
KIND_NUM = {v: k for k, v in KIND.items()}
DANGER = {0: 'Easy', 1: 'Caution', 2: 'Danger'}
THREAT_NUM = {'Easy': 1, 'Caution': 2, 'Dangerous': 3, 'Vicious': 4}
THREATS = ('Undefined',) + tuple(THREAT_NUM)
MD_AGGRO = ('Undefined', 'Sight', 'Sound', 'Proximity', 'Boss', 'Bloodlust', 'Magic')
MD_KEYS = {'Threat', 'Aggro', 'Weakness', 'InstanceContentType'}
DUNGEONS = ('PotD', 'HoH', 'EO', 'PT')

# MonsterDex Storage.Weakness（內部列舉）的位元值；IPC 位元刻意用另一套順序（G9）。
WEAKNESS_INTERNAL = {
    'None': 0x00, 'Stun': 0x01, 'Heavy': 0x02, 'Slow': 0x04, 'Sleep': 0x08, 'Bind': 0x10, 'Undead': 0x20,
    'StunUnknown': 0x41, 'HeavyUnknown': 0x82, 'SlowUnknown': 0x104, 'SleepUnknown': 0x208,
    'BindUnknown': 0x410, 'UndeadUnknown': 0x820,
}
WEAKNESS_INTERNAL['All'] = 0x1F
WEAKNESS_INTERNAL['AllUnknown'] = 0x41 | 0x82 | 0x104 | 0x208 | 0x410
IPC_BITS = (('Stun', 0x01, 1 << 0), ('Heavy', 0x02, 1 << 1), ('Sleep', 0x08, 1 << 2),
            ('Bind', 0x10, 1 << 3), ('Slow', 0x04, 1 << 4))

# 實機在天之御柱真的擋住使用者的七隻，全部是 Sight（正校準）
CALIB_SIGHT = [7301, 7303, 7304, 7305, 7307, 7308, 7310]
CALIB_THREAT = {5479: 'Easy'}
NEG_ID = 999999

G7_EMPTY_OK = {'PT': '朝聖者之路在台服 7.30 未開放，BNpcName 為空列'}
MOB_FIELDS = ('name_en', 'dungeon', 'floors', 'aggro', 'danger', 'patrol', 'boss_or_add', 'special',
              'threat', 'weakness', 'md_aggro', 'md_src', 'priority', 'avoid_pull')

# ids.yaml 的規格：(類別, 表, 名稱欄, id 清單)。名稱一律從 exd-tc 重建。
_R = lambda a, b: list(range(a, b + 1))  # noqa: E731
IDS_SPEC = [
    ('trap_actions', 'Action', 'Name', _R(6275, 6279) + [11287, 32375, 44038]),
    ('trap_bnpcname', 'BNpcName', 'Singular', [5042, 7395]),
    ('coffer_eobj', 'EObjName', 'Singular', [2007357, 2007358, 2006020]),
    ('hoard_eobj', 'EObjName', 'Singular', [2007542, 2007543]),
    ('trap_eobj', 'EObjName', 'Singular', _R(2007182, 2007186) + [2009504, 2013284, 2014939]),
    ('passage_eobj', 'EObjName', 'Singular', [2007188, 2009507, 2013287, 2014756]),
    ('return_eobj', 'EObjName', 'Singular', [2007187, 2009506, 2013286, 2014755]),
    ('coffer_legend_addon', 'Addon', 'Text', [10420, 10421, 10422]),
    ('log_messages', 'LogMessage', 'Text', [7222, 7255, 7256, 7270, 7272, 7273, 7274, 7275, 7276, 9208, 9218]),
    ('status', 'Status', 'Name', _R(1088, 1097) + [1496, 1549]),
    ('achievement', 'Achievement', 'Name', [3184]),
]
# 全表收錄（名稱非空的列），各附一個一定要在的校準列。
IDS_SHEETS = [
    ('deep_dungeon_item', 'DeepDungeonItem', 'Name', [1, 21]),
    ('magic_stone', 'DeepDungeonMagicStone', 'Name', [1]),
    ('demiclone', 'DeepDungeonDemiclone', 'TitleCase', [1]),
]
DD_INTENDED_USE = '31'
_PT_SLOT = '台服 7.30 朝聖者之路的佔位列（整列歸零）'
_NAMELESS_EOBJ = '陷阱／未現形寶藏的事件物件在 EObjName 本來就沒有名字（NecroLens／PalacePal 都用 DataId 判）'
IDS_KNOWN_EMPTY = {
    ('Action', 44038): _PT_SLOT,
    ('EObjName', 2014939): _PT_SLOT,
    ('EObjName', 2014756): _PT_SLOT,
    ('EObjName', 2014755): _PT_SLOT,
    ('EObjName', 2007542): _NAMELESS_EOBJ,
    **{('EObjName', i): _NAMELESS_EOBJ for i in _R(2007182, 2007186) + [2009504, 2013284]},
}


class GateError(Exception):
    pass


# ---------------------------------------------------------------- YAML

class _UniqueLoader(yaml.SafeLoader):
    pass


def _unique_mapping(loader, node, deep=False):
    seen = set()
    for k_node, _ in node.value:
        k = loader.construct_object(k_node, deep=deep)
        if k in seen:
            raise GateError('G1 YAML 重複鍵 %r（第 %d 行）' % (k, k_node.start_mark.line + 1))
        seen.add(k)
    return yaml.SafeLoader.construct_mapping(loader, node, deep)


_UniqueLoader.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, _unique_mapping)


def load_yaml_text(text):
    return yaml.load(text, Loader=_UniqueLoader)


def load_yaml(path):
    with io.open(path, 'rb') as f:
        return load_yaml_text(f.read().decode('utf-8-sig'))


def _q(s):
    return json.dumps(s, ensure_ascii=False)


def _scalar(v):
    if isinstance(v, bool):
        return 'true' if v else 'false'
    if isinstance(v, int):
        return str(v)
    if isinstance(v, str) and re.fullmatch(r'[A-Z][A-Za-z]*', v):
        return v
    return _q(v)


def _flow(seq):
    return '[' + ', '.join(_scalar(x) for x in seq) + ']'


def render_mobs_yaml(mobs, header_lines, notes=None):
    notes = notes or {}
    L = ['# ' + h if h else '#' for h in header_lines]
    for i in sorted(mobs):
        m = mobs[i]
        L.append('')
        L.append('%d:' % i)
        for k in MOB_FIELDS:
            if k not in m:
                continue
            v = m[k]
            if k in ('priority', 'avoid_pull'):
                L.append('  %s:' % k)
                for e in v:
                    L.append('    - {%s}' % ', '.join('%s: %s' % (ek, _flow(ev) if isinstance(ev, list) else _scalar(ev))
                                                    for ek, ev in e.items()))
            elif isinstance(v, list):
                L.append('  %s: %s' % (k, _flow(v)))
            else:
                L.append('  %s: %s' % (k, _scalar(v)))
        for n in notes.get(i, []):
            L.append('  # ' + n)
    L.append('')
    return '\n'.join(L)


def render_overrides_yaml(pinned, overrides):
    L = ['# 實機確認（pinned）與校正（overrides）；鍵＝BNpcName id。',
         '# pinned：主檔已是這個值；主檔或上游被改回別的值時 build 拒絕寫檔（G6）。',
         '# overrides：主檔有錯、還沒修時才用；值必須與主檔不同（G5），主檔修正後就刪掉。',
         '# why 會原樣寫進 BMR MobAggroData.g.cs 的行尾。', '']
    for name, d in (('pinned', pinned), ('overrides', overrides)):
        if not d:
            L.append('%s: {}' % name)
            continue
        L.append('%s:' % name)
        for i in sorted(d):
            kind, why = d[i]
            L.append('  %d:' % i)
            L.append('    aggro: %s' % KIND[kind])
            L.append('    why: %s' % _q(why))
    L.append('')
    return '\n'.join(L)


def load_overrides(path):
    d = load_yaml(path) or {}
    out = {}
    for name in ('pinned', 'overrides'):
        sec = d.get(name) or {}
        out[name] = {}
        for i, e in sec.items():
            if not isinstance(i, int) or set(e) != {'aggro', 'why'} or e['aggro'] not in KIND_NUM:
                raise GateError('G2 overrides.yaml 的 %s.%r 格式不對（要 aggro＋why）' % (name, i))
            out[name][i] = (KIND_NUM[e['aggro']], e['why'])
    return out['pinned'], out['overrides']


# ---------------------------------------------------------------- 來源（import 用）

def load_nl_json(path):
    rows = json.load(io.open(path, encoding='utf-8-sig'))
    out, errs = {}, []
    for r in rows:
        i = r['Id']
        if i in out:
            errs.append('G1 NecroLens allMobs.json 的 Id %d 重複' % i)
        if r['AggroType'] not in KIND or r['DangerLevel'] not in DANGER:
            errs.append('G2 NecroLens Id %d 的 AggroType／DangerLevel 不認得：%r' % (i, r))
            continue
        out[i] = r
    return out, errs


def load_nl_xlsx(path):
    """回 {id: (英文名, [所屬深宮…])}；沒裝 openpyxl 或沒給檔就回空表。"""
    if not path:
        return {}
    import openpyxl
    ws = openpyxl.load_workbook(path, read_only=True).worksheets[0]
    out = {}
    for r in list(ws.iter_rows(values_only=True))[1:]:
        if r[5] is None:
            continue
        out[int(r[5])] = (r[0] or '', [d for d, v in zip(DUNGEONS, r[1:5]) if v])
    return out


_SECTION = re.compile(r'^#\s*(?:(PotD|HoH|EO|PT)\b)?(.*)$')
_TOPKEY = re.compile(r'^([^\s#][^:]*):\s*$')


def _section_info(comment, path_dungeon):
    m = _SECTION.match(comment)
    dungeon = m.group(1) or path_dungeon
    rest = m.group(2)
    if not re.search(r'(?i)floor|^\s*\d', rest):
        return dungeon, None
    nums = [int(x) for x in re.findall(r'\d+', rest)[:2]]
    if not nums:
        return dungeon, None
    return dungeon, [nums[0], nums[-1]]


def load_md(root):
    """回 (files, entries, errs)；entries＝[(檔, 鍵, id, 英文名, 值, 深宮, 樓層)…]，照 index.json 順序。"""
    root = root.rstrip('/') + '/'
    idx = json.load(io.open(root + 'index.json', encoding='utf-8-sig'))
    files = list(idx['MobData'])
    entries, errs = [], []
    for fn in files:
        text = io.open(root + fn, 'rb').read().decode('utf-8-sig')
        data = load_yaml_text(text) or {}
        parts = fn.split('/')
        path_dungeon = parts[1] if len(parts) > 2 and parts[1] in DUNGEONS else None
        section = {}
        cur = (path_dungeon, None)
        for line in text.splitlines():
            if line.startswith('#'):
                cur = _section_info(line, path_dungeon)
            else:
                m = _TOPKEY.match(line)
                if m:
                    section[m.group(1).strip().strip('"\'')] = cur
        if set(map(str, data)) != set(section):
            errs.append('G1 MonsterDex %s：逐行找到的鍵與 YAML 解析結果不一致' % fn)
        for key, v in data.items():
            key = str(key)
            if '-' not in key or not key.split('-', 1)[0].isdigit():
                errs.append('G1 MonsterDex %s 的鍵 %r 不是「id-名稱」' % (fn, key))
                continue
            v = v or {}
            extra = set(v) - MD_KEYS
            if extra:
                errs.append('G1 MonsterDex %s 的 %s 有主檔不收的欄位 %s' % (fn, key, sorted(extra)))
            if 'Threat' in v and v['Threat'] not in THREATS:
                errs.append('G2 MonsterDex %s 的 %s Threat 不認得：%r' % (fn, key, v['Threat']))
            if 'Aggro' in v and v['Aggro'] not in MD_AGGRO:
                errs.append('G2 MonsterDex %s 的 %s Aggro 不認得：%r' % (fn, key, v['Aggro']))
            d, fl = section.get(key, (path_dungeon, None))
            i, name = key.split('-', 1)
            entries.append((fn, key, int(i), name, v, d, fl))
    return files, entries, errs


def _weak_list(w):
    if w is None:
        return None
    return [w] if isinstance(w, str) else list(w)


def build_master(nl, xl, md_entries):
    mobs, notes = {}, {}
    for fn, key, i, name, v, d, fl in md_entries:
        m = mobs.setdefault(i, {})
        if 'md_src' in m:
            m['md_src'].append(fn)
            shadow = (v.get('Threat'), _weak_list(v.get('Weakness')))
            if shadow != (m.get('threat'), m.get('weakness')):
                notes.setdefault(i, []).append(
                    'MonsterDex 另一筆（%s）threat=%s weakness=%s 被前一筆遮蔽（MonsterDex 取 index.json 順序第一筆）'
                    % (fn, shadow[0], shadow[1]))
            continue
        m['name_en'] = name
        if d:
            m['dungeon'] = d
        if fl:
            m['floors'] = fl
        if 'Threat' in v:
            m['threat'] = v['Threat']
        if 'Weakness' in v:
            m['weakness'] = _weak_list(v['Weakness'])
        if 'Aggro' in v:
            m['md_aggro'] = v['Aggro']
        m['md_src'] = [fn]
    for i, r in nl.items():
        m = mobs.setdefault(i, {})
        x = xl.get(i)
        if 'name_en' not in m and x and x[0]:
            m['name_en'] = x[0]
        if 'dungeon' not in m and x and x[1]:
            m['dungeon'] = x[1][0]
        m['aggro'] = KIND[r['AggroType']]
        m['danger'] = DANGER[r['DangerLevel']]
        m['patrol'] = bool(r['Patrol'])
        m['boss_or_add'] = bool(r['BossOrAdd'])
        m['special'] = bool(r['Special'])
    for i in mobs:
        mobs[i] = {k: mobs[i][k] for k in MOB_FIELDS if k in mobs[i]}
    return mobs, notes


def validate_master(mobs):
    errs = []
    if not isinstance(mobs, dict) or not mobs:
        return ['G1 mobs.yaml 0 筆']
    for i, m in mobs.items():
        if not isinstance(i, int) or not isinstance(m, dict):
            errs.append('G1 mobs.yaml 的鍵 %r 不是整數或值不是對照表' % (i,))
            continue
        extra = set(m) - set(MOB_FIELDS)
        if extra:
            errs.append('G1 mobs.yaml %d 有不認得的欄位 %s' % (i, sorted(extra)))
        if 'aggro' in m and m['aggro'] not in KIND_NUM:
            errs.append('G2 未知 aggro %r (Id %d)' % (m['aggro'], i))
        if 'threat' in m and m['threat'] not in THREATS:
            errs.append('G2 未知 threat %r (Id %d)' % (m['threat'], i))
        if 'md_aggro' in m and m['md_aggro'] not in MD_AGGRO:
            errs.append('G2 未知 md_aggro %r (Id %d)' % (m['md_aggro'], i))
    return errs


# ---------------------------------------------------------------- 閘門 G1～G6（照搬 bmr_import_necrolens_aggro.py）

def check_pinned(rows, pinned):
    """G6：每個 PINNED id 必須在表裡且型別相符；不符＝來源被改回去了，不寫檔。"""
    byid = {r['Id']: r for r in rows}
    errs = []
    for i, (kind, why) in pinned.items():
        r = byid.get(i)
        if r is None:
            errs.append('G6 實機確認 id %d 不在表裡' % i)
        elif r['AggroType'] != kind:
            errs.append('G6 實機確認 id %d 應為 %s，來源是 %s（%s）' % (
                i, KIND[kind], KIND.get(r['AggroType'], r['AggroType']), why))
    return errs


def apply_overrides(rows, overrides):
    """回傳 (套用後的 rows, 每筆校正的說明 {id: 說明})；校正的 id 不在來源裡＝G5（不會靜默新增）。"""
    byid = {r['Id']: r for r in rows}
    notes, errs = {}, []
    for i, (kind, why) in overrides.items():
        r = byid.get(i)
        if r is None:
            errs.append('G5 校正 id %d 不在來源裡' % i)
            continue
        if r['AggroType'] == kind:
            errs.append('G5 校正 id %d 與來源相同（來源已修正，請刪掉這筆校正）' % i)
            continue
        notes[i] = '%s（來源原值 %s）' % (why, KIND.get(r['AggroType'], r['AggroType']))
    out = [dict(r, AggroType=overrides[r['Id']][0]) if r['Id'] in notes else r for r in rows]
    return out, notes, errs


def gate(rows):
    ids = [r['Id'] for r in rows]
    errs = []
    if not rows:
        errs.append('G1 來源 0 筆')
    if len(set(ids)) != len(ids):
        errs.append('G1 Id 有重複')
    for r in rows:
        if r['AggroType'] not in KIND:
            errs.append('G2 未知 AggroType %r (Id %s)' % (r['AggroType'], r['Id']))
    byid = {r['Id']: r for r in rows}
    for i in CALIB_SIGHT:
        r = byid.get(i)
        if r is None:
            errs.append('G3 校準 id %d 不在表裡' % i)
        elif r['AggroType'] != 0:
            errs.append('G3 校準 id %d 不是 Sight（是 %s）' % (i, KIND.get(r['AggroType'], r['AggroType'])))
    if NEG_ID in byid:
        errs.append('G4 負校準 id 竟然存在')
    return errs


def threat_table(mobs):
    return {i: THREAT_NUM[m['threat']] for i, m in mobs.items() if m.get('threat') in THREAT_NUM}


def gate_threat(mobs, calib=None):
    calib = CALIB_THREAT if calib is None else calib
    t = threat_table(mobs)
    errs = []
    if not t:
        errs.append('G1 威脅表 0 筆')
    for i, want in calib.items():
        if t.get(i) != THREAT_NUM[want]:
            errs.append('G3 威脅校準 id %d 應為 %s，表裡是 %r' % (i, want, t.get(i)))
    if NEG_ID in t:
        errs.append('G4 威脅表負校準 id 竟然存在')
    return errs


# ---------------------------------------------------------------- G7／G9／G10／G11

def load_sheet(exd, name):
    path = os.path.join(exd, name + '.csv')
    with io.open(path, encoding='utf-8-sig', newline='') as f:
        r = csv.reader(f)
        head = next(r)
        return head, {int(x[0]): x for x in r if x and x[0].lstrip('-').isdigit()}


def gate_g7(mobs, bnpc):
    errs, exempt = [], 0
    for i, m in sorted(mobs.items()):
        row = bnpc.get(i)
        if row is None:
            errs.append('G7 id %d 不在 BNpcName' % i)
        elif not row[1]:
            if m.get('dungeon') in G7_EMPTY_OK:
                exempt += 1
            else:
                errs.append('G7 id %d 的 BNpcName 是空字串（深宮 %s）' % (i, m.get('dungeon')))
    return errs, exempt


def weakness_bits(names):
    """MonsterDex.GetMobVulnerabilities 的位元：bit0 眩暈、bit1 加重、bit2 睡眠、bit3 束縛、bit4 減速。
    「不確定」（*Unknown）含基礎位元，照 MonsterDex 用 HasFlag 算成有。"""
    w = 0
    for n in names:
        if n not in WEAKNESS_INTERNAL:
            raise GateError('G9 不認得的弱點 %r' % n)
        w |= WEAKNESS_INTERNAL[n]
    return sum(bit for _, internal, bit in IPC_BITS if w & internal == internal)


def gate_g9(mobs):
    errs = []
    for i, m in sorted(mobs.items()):
        if 'weakness' not in m:
            continue
        if not isinstance(m['weakness'], list) or not m['weakness']:
            errs.append('G9 id %d 的 weakness 必須是非空清單（MonsterDex 讀不了空清單）' % i)
            continue
        try:
            weakness_bits(m['weakness'])
        except GateError as e:
            errs.append('%s（id %d）' % (e, i))
    return errs


def build_ids(exd):
    out, errs, cache = {}, [], {}

    def sheet(name):
        if name not in cache:
            cache[name] = load_sheet(exd, name)
        return cache[name]

    def col(name, colname):
        head, rows = sheet(name)
        if colname not in head:
            raise GateError('G10 %s.csv 沒有欄位 %s' % (name, colname))
        return head.index(colname), rows

    for cat, name, colname, ids in IDS_SPEC:
        c, rows = col(name, colname)
        sec = {}
        for i in ids:
            row = rows.get(i)
            if row is None:
                errs.append('G10 %s：%s 沒有第 %d 列' % (cat, name, i))
                continue
            sec[i] = row[c]
            known = IDS_KNOWN_EMPTY.get((name, i))
            if not row[c] and not known:
                errs.append('G10 %s：%s 第 %d 列是空的，不在已知空列白名單' % (cat, name, i))
            elif row[c] and known:
                errs.append('G10 %s：%s 第 %d 列在白名單但其實有名字 %r，請刪白名單' % (cat, name, i, row[c]))
        out[cat] = (name, sec)
    tc, terr = col('TerritoryType', 'TerritoryIntendedUse')
    tn, _ = col('TerritoryType', 'Name')
    tcf, _ = col('TerritoryType', 'ContentFinderCondition')
    terr_sec = {i: r[tn] for i, r in sorted(terr.items()) if r[tc] == DD_INTENDED_USE}
    if not terr_sec:
        errs.append('G10 territory：TerritoryIntendedUse=%s 0 列' % DD_INTENDED_USE)
    out['territory'] = ('TerritoryType', terr_sec)
    cn, cfc = col('ContentFinderCondition', 'Name')
    cfc_sec = {}
    for i in sorted({int(terr[t][tcf]) for t in terr_sec} - {0}):
        row = cfc.get(i)
        if row is None or not row[cn]:
            errs.append('G10 content_finder_condition：第 %d 列不存在或沒有名字' % i)
            continue
        cfc_sec[i] = row[cn]
    out['content_finder_condition'] = ('ContentFinderCondition', cfc_sec)
    for cat, name, colname, must in IDS_SHEETS:
        c, rows = col(name, colname)
        sec = {i: r[c] for i, r in sorted(rows.items()) if r[c]}
        for i in must:
            if i not in sec:
                errs.append('G10 %s：校準列 %d 不存在或沒有名字' % (cat, i))
        out[cat] = (name, sec)
    return out, errs


def render_ids_yaml(ids, exd_version):
    L = ['# 產生檔，不要手改：tools/dd_data_build.py 從 exd-tc/%s 重建。' % exd_version,
         '# 每列＝id: 台服表內名稱；空字串列都在已知空列白名單，行尾註明理由。',
         '', 'exd_version: %s' % _q(exd_version)]
    for cat, (sheet, sec) in ids.items():
        L.append('')
        L.append('%s:' % cat)
        L.append('  sheet: %s' % sheet)
        L.append('  rows:')
        for i, name in sec.items():
            why = IDS_KNOWN_EMPTY.get((sheet, i))
            L.append('    %d: %s%s' % (i, _q(name), '  # 已知空列：' + why if why else ''))
    L.append('')
    return '\n'.join(L)


_RANGE_FILE = re.compile(r'^DD/(PotD|HoH|EO|PT)/(\d+)-(\d+)\.yml$')
LAST_FLOOR = {'PotD': 200, 'HoH': 100, 'EO': 100, 'PT': 99}
PRIORITY_KINDS = ('Ranged', 'Lethal')


def gate_g11(mobs):
    errs, n = [], 0
    for i, m in sorted(mobs.items()):
        for field in ('priority', 'avoid_pull'):
            for e in m.get(field) or []:
                n += 1
                if not isinstance(e, dict) or not e.get('src'):
                    errs.append('G11 id %d 的 %s 缺 src' % (i, field))
                    continue
                fl = e.get('floors')
                if not (isinstance(fl, list) and len(fl) == 2 and fl[0] <= fl[1]):
                    errs.append('G11 id %d 的 %s floors 格式不對：%r' % (i, field, fl))
                    continue
                if field == 'priority' and e.get('kind') not in PRIORITY_KINDS:
                    errs.append('G11 id %d 的 priority kind 不認得：%r' % (i, e.get('kind')))
                    continue
                dg = e.get('dungeon') or m.get('dungeon')
                ok = False
                for fn in m.get('md_src', []):
                    mm = _RANGE_FILE.match(fn)
                    if mm and dg == mm.group(1) and int(mm.group(2)) <= fl[0] and fl[1] <= int(mm.group(3)):
                        ok = True
                    # 特殊怪（MonsterDex 不分樓層段）不出現在任何區間檔，只能驗區間在該迷宮內
                    if fn == 'DD/Special.yml' and dg in LAST_FLOOR and 1 <= fl[0] and fl[1] <= LAST_FLOOR[dg]:
                        ok = True
                if not ok:
                    errs.append('G11 id %d 的 %s 樓層 %s 不在 MonsterDex 涵蓋該區間的檔裡（md_src=%s）'
                                % (i, field, fl, m.get('md_src')))
    return errs, n


# ---------------------------------------------------------------- 輸出

_LEGACY_HEAD = [
    '// 產生工具：~/.claude/tools/bmr_import_necrolens_aggro.py',
    '// 資料來源：NecroLens 的 NecroLens/Data/allMobs.json（%d 筆），',
    '//           而那個檔本身是 NecroLensDataTools（xlsx → json）的產出物。',
]
_NEW_HEAD = [
    '// 產生工具：DeepDungeonLens 的 tools/dd_data_build.py',
    '// 資料來源：DeepDungeonLens 的 data/master/mobs.yaml 的 aggro 欄（%d 筆），',
    '//           該欄匯入自 NecroLens 的 allMobs.json（NecroLensDataTools 由 xlsx 產生）。',
]


def render_aggro(rows, notes=None, pinned=None, legacy=False):
    notes = notes or {}
    pinned = pinned or {}
    counts = {k: 0 for k in KIND.values()}
    for r in rows:
        counts[KIND[r['AggroType']]] += 1
    head = _LEGACY_HEAD if legacy else _NEW_HEAD
    L = []
    L.append('// <auto-generated />')
    L.append('// 🔴 這個檔是產生出來的，不要手改。')
    L.append(head[0])
    L.append(head[1] % len(rows))
    L.append(head[2])
    L.append('// 🔑 鍵是 BNpcName id（＝BMR 的 Actor.NameID），**不是** OID／BNpcBase。')
    L.append('//    用 OID 去查會全數 miss，而且是靜默的（表查不到就退回統一圓）。')
    L.append('// 分布：%s' % counts)
    if notes:
        L.append('// 校正 %d 筆（產生工具的 OVERRIDES），見各行尾註解。' % len(notes))
    if pinned:
        L.append('// 實機確認 %d 筆（產生工具的 PINNED；來源值與實機相符，來源被改回去時產生工具會拒絕寫檔），見各行尾註解。' % len(pinned))
    L.append('')
    L.append('using System.Collections.Frozen;')
    L.append('using System.Collections.Generic;')
    L.append('')
    L.append('namespace BossMod.Global.DeepDungeon;')
    L.append('')
    L.append('/// <summary>怪的仇恨偵測型別（值與 NecroLens 的 ESPAggroType 相同）。</summary>')
    L.append('public enum MobAggroKind : byte')
    L.append('{')
    L.append('    /// <summary>視覺：只看得到面前的扇形。</summary>')
    L.append('    Sight = 0,')
    L.append('    /// <summary>聽覺：整個圓，但只對移動有反應。</summary>')
    L.append('    Sound = 1,')
    L.append('    /// <summary>接近：整個圓。</summary>')
    L.append('    Proximity = 2,')
    L.append('}')
    L.append('')
    L.append('internal static class MobAggroData')
    L.append('{')
    L.append('    private static readonly FrozenDictionary<uint, MobAggroKind> Data =')
    L.append('        new Dictionary<uint, MobAggroKind>(%d)' % len(rows))
    L.append('        {')
    for r in sorted(rows, key=lambda x: x['Id']):
        tail = ''
        if r['Id'] in notes:
            tail = ' // 校正：%s' % notes[r['Id']]
        elif r['Id'] in pinned:
            tail = ' // %s' % pinned[r['Id']][1]
        L.append('            [%du] = MobAggroKind.%s,%s' % (r['Id'], KIND[r['AggroType']], tail))
    L.append('        }.ToFrozenDictionary();')
    L.append('')
    L.append('    /// <summary>用 <c>Actor.NameID</c> 查仇恨型別；表裡沒有就回 <see langword="null"/>。</summary>')
    L.append('    public static MobAggroKind? Lookup(uint nameId)')
    L.append('        => Data.TryGetValue(nameId, out var v) ? v : null;')
    L.append('}')
    L.append('')
    return '\r\n'.join(L)


def render_threat(mobs):
    t = threat_table(mobs)
    counts = {k: sum(1 for v in t.values() if v == n) for k, n in THREAT_NUM.items()}
    L = [
        '// <auto-generated />',
        '// 🔴 這個檔是產生出來的，不要手改。產生工具：DeepDungeonLens 的 tools/dd_data_build.py',
        '// 資料來源：data/master/mobs.yaml 的 threat 欄（%d 筆，匯入自 MonsterDex data-tc；同一 id 多筆時取 index.json 順序第一筆，與 GetMobThreat 相同）。' % len(t),
        '// 鍵是 BNpcName id（＝Actor.NameID）；值與 MonsterDex.GetMobThreat 相同：1 容易、2 注意、3 危險、4 極度危險。',
        '// 分布：%s' % counts,
        '',
        'using System.Collections.Frozen;',
        'using System.Collections.Generic;',
        '',
        'namespace BossMod.Global.DeepDungeon;',
        '',
        'internal static class MobThreatData',
        '{',
        '    private static readonly FrozenDictionary<uint, byte> Data =',
        '        new Dictionary<uint, byte>(%d)' % len(t),
        '        {',
    ]
    for i in sorted(t):
        L.append('            [%du] = %d,' % (i, t[i]))
    L += [
        '        }.ToFrozenDictionary();',
        '',
        '    /// <summary>用 <c>Actor.NameID</c> 查威脅程度 1～4；表裡沒有回 <see cref="ThreatAvoidRules.Unknown"/>。</summary>',
        '    public static int Lookup(uint nameId)',
        '        => Data.TryGetValue(nameId, out var v) ? v : ThreatAvoidRules.Unknown;',
        '}',
        '',
    ]
    return '\r\n'.join(L)


def _ranges(mobs, field):
    out = {}
    for i in sorted(mobs):
        es = mobs[i].get(field) or []
        if es:
            out[i] = es
    return out


def render_traits(mobs):
    patrol = sorted(i for i, m in mobs.items() if m.get('patrol'))
    prio = _ranges(mobs, 'priority')
    avoid = _ranges(mobs, 'avoid_pull')
    srcs = sorted({e['src'] for es in list(prio.values()) + list(avoid.values()) for e in es})
    L = [
        '// <auto-generated />',
        '// 🔴 這個檔是產生出來的，不要手改。產生工具：DeepDungeonLens 的 tools/dd_data_build.py',
        '// 資料來源：DeepDungeonLens 的 data/master/mobs.yaml 的 patrol 欄（%d 筆，匯入自 NecroLens）、' % len(patrol),
        '//           priority 欄（%d 個 id、%d 段）、avoid_pull 欄（%d 個 id、%d 段）；後兩欄出處：%s。' % (
            len(prio), sum(map(len, prio.values())), len(avoid), sum(map(len, avoid.values())), '、'.join(srcs) or '無'),
        '// 鍵是 BNpcName id（＝Actor.NameID）；樓層區間含兩端，同一 id 多段時取第一個命中的。',
        '',
        'using System.Collections.Frozen;',
        '',
        'namespace BossMod.Global.DeepDungeon;',
        '',
        '/// <summary>仇恨中的優先序：數字越大越先打。</summary>',
        'public enum MobAggroPriority : byte',
        '{',
        '    Normal = 0,',
        '    /// <summary>遠程攻擊或範圍技，拖著不打會一直挨打。</summary>',
        '    Ranged = 1,',
        '    /// <summary>即死或條件即死。</summary>',
        '    Lethal = 2,',
        '}',
        '',
        'internal static class MobTraitsData',
        '{',
        '    private readonly record struct FloorRange(int From, int To, MobAggroPriority Kind);',
        '',
        '    private static readonly FrozenSet<uint> Patrol = new uint[]',
        '    {',
    ]
    for i in patrol:
        L.append('        %du,' % i)
    L += ['    }.ToFrozenSet();', '']
    for name, d, kinded in (('Priority', prio, True), ('AvoidPull', avoid, False)):
        L.append('    private static readonly FrozenDictionary<uint, FloorRange[]> %sRanges = new Dictionary<uint, FloorRange[]>' % name)
        L.append('    {')
        for i, es in d.items():
            parts = ', '.join('new(%d, %d, MobAggroPriority.%s)' % (e['floors'][0], e['floors'][1],
                                                                  e['kind'] if kinded else 'Normal') for e in es)
            L.append('        [%du] = [%s],' % (i, parts))
        L += ['    }.ToFrozenDictionary();', '']
    L += [
        '    /// <summary>用 <c>Actor.NameID</c> 查是不是巡邏怪。</summary>',
        '    public static bool IsPatrol(uint nameId) => Patrol.Contains(nameId);',
        '',
        '    /// <summary>這一層這隻怪在仇恨中的優先序；表裡沒有＝<see cref="MobAggroPriority.Normal"/>。</summary>',
        '    public static MobAggroPriority Priority(uint nameId, int floor)',
        '    {',
        '        if (PriorityRanges.TryGetValue(nameId, out var rs))',
        '            foreach (var r in rs)',
        '                if (floor >= r.From && floor <= r.To)',
        '                    return r.Kind;',
        '        return MobAggroPriority.Normal;',
        '    }',
        '',
        '    /// <summary>這一層不主動開打這隻怪（主檔 avoid_pull）。</summary>',
        '    public static bool AvoidPull(uint nameId, int floor)',
        '    {',
        '        if (AvoidPullRanges.TryGetValue(nameId, out var rs))',
        '            foreach (var r in rs)',
        '                if (floor >= r.From && floor <= r.To)',
        '                    return true;',
        '        return false;',
        '    }',
        '}',
        '',
    ]
    return '\r\n'.join(L)


DUNGEON_NUM = {d: n for n, d in enumerate(DUNGEONS, 1)}
PLUGIN_OUT = 'DeepDungeonLens/Data/DdData.g.cs'
# 插件資料的校準：有備註目錄時這兩筆一定要在（否則是讀錯檔或讀錯鍵）。
CALIB_NOTE_ID = 5479
CALIB_FLOOR_KEY = 'PotD1'


def _note_text(v):
    """與 MonsterDex 讀備註的轉換相同：%% → %、字面 \\n → 換行；另把行尾空白與 CRLF 正規化。"""
    s = re.sub('%%', '%', str(v)).replace('\\n', '\n').replace('\r\n', '\n')
    return '\n'.join(ln.rstrip() for ln in s.strip('\n').split('\n')).strip()


def load_plugin_texts(master):
    """回 (notes, floor_guides, floor_remap, errs)。notes 依 md_src 第一個檔取（與 MonsterDex 查法相同）。"""
    root = os.path.join(master, 'notes', 'zh-TW')
    files, guides, remap, errs = {}, {}, {}, []
    if not os.path.isdir(root):
        return files, guides, remap, errs
    for dp, _, fns in os.walk(root):
        for fn in fns:
            p = os.path.join(dp, fn)
            rel = os.path.relpath(p, root).replace('\\', '/')
            data = load_yaml(p) or {}
            if rel.endswith('/Floors.yml'):
                for k, v in data.items():
                    guides[str(k)] = _note_text(v)
            else:
                files[rel] = {int(k): _note_text(v) for k, v in data.items()}
    for d in DUNGEONS:
        p = os.path.join(master, 'floors', d + '.yml')
        if os.path.exists(p):
            for f, base in (load_yaml(p) or {}).items():
                remap[DUNGEON_NUM[d] * 1000 + int(f)] = int(base)
    if CALIB_FLOOR_KEY not in guides:
        errs.append('G3 樓層指南校準鍵 %s 不在 Floors.yml' % CALIB_FLOOR_KEY)
    return files, guides, remap, errs


def plugin_notes(mobs, note_files):
    out = {}
    for i, m in mobs.items():
        src = (m.get('md_src') or [None])[0]
        text = note_files.get(src, {}).get(i) if src else None
        if text:
            out[i] = text
    return out


def mob_vulnerabilities(m):
    """與 MonsterDex.GetMobVulnerabilities 相同：沒有 MonsterDex 資料、或非頭目沒寫弱點＝-1；頭目沒寫＝0。"""
    if 'md_src' not in m:
        return -1
    if 'weakness' not in m:
        return 0 if m.get('md_aggro') == 'Boss' else -1
    return weakness_bits(m['weakness'])


def _cs(s):
    out = []
    for ch in s:
        if ch == '\\':
            out.append('\\\\')
        elif ch == '"':
            out.append('\\"')
        elif ch == '\n':
            out.append('\\n')
        elif ord(ch) < 0x20 or ch in '  ':
            out.append('\\u%04x' % ord(ch))
        else:
            out.append(ch)
    return '"' + ''.join(out) + '"'


def render_plugin(mobs, rows, notes, guides, remap):
    aggro = {r['Id']: r['AggroType'] for r in rows}
    md_aggro_num = {k: n for n, k in enumerate(MD_AGGRO)}
    danger_num = {v: k for k, v in DANGER.items()}
    L = [
        '// <auto-generated />',
        '// 🔴 這個檔是產生出來的，不要手改。產生工具：tools/dd_data_build.py（來源 data/master/）。',
        '// 怪物 %d 筆、備註 %d 筆、樓層指南 %d 筆、樓層對照 %d 筆。' % (len(mobs), len(notes), len(guides), len(remap)),
        '// MobEntry 欄位順序：Aggro, Danger, Flags, Threat, MdAggro, Weakness, Vulnerabilities, Dungeon（見 MobEntry.cs）。',
        '',
        'using System.Collections.Frozen;',
        'using System.Collections.Generic;',
        '',
        'namespace DeepDungeonLens.Data;',
        '',
        'internal static partial class DdData',
        '{',
        '    private static FrozenDictionary<uint, MobEntry> BuildMobs() => new Dictionary<uint, MobEntry>(%d)' % len(mobs),
        '    {',
    ]
    for i in sorted(mobs):
        m = mobs[i]
        flags = (1 if m.get('patrol') else 0) | (2 if m.get('boss_or_add') else 0) | (4 if m.get('special') else 0) \
            | (8 if 'weakness' in m else 0) | (16 if 'md_src' in m else 0)
        w = 0
        for n in m.get('weakness') or []:
            w |= WEAKNESS_INTERNAL[n]
        L.append('        [%du] = new(%d, %d, (MobFlags)%d, %d, %d, 0x%04X, %d, %d),' % (
            i, aggro.get(i, -1), danger_num.get(m['danger'], -1) if 'danger' in m else -1, flags,
            THREAT_NUM.get(m.get('threat'), -1), md_aggro_num.get(m['md_aggro'], -1) if 'md_aggro' in m else -1,
            w, mob_vulnerabilities(m), DUNGEON_NUM.get(m.get('dungeon'), 0)))
    L += [
        '    }.ToFrozenDictionary();',
        '',
        '    private static FrozenDictionary<uint, string> BuildNotes() => new Dictionary<uint, string>(%d)' % len(notes),
        '    {',
    ]
    for i in sorted(notes):
        L.append('        [%du] = %s,' % (i, _cs(notes[i])))
    L += [
        '    }.ToFrozenDictionary();',
        '',
        '    private static FrozenDictionary<string, string> BuildFloorGuides() => new Dictionary<string, string>(%d)' % len(guides),
        '    {',
    ]
    for k in sorted(guides):
        L.append('        [%s] = %s,' % (_cs(k), _cs(guides[k])))
    L += [
        '    }.ToFrozenDictionary();',
        '',
        '    /// <summary>鍵＝深宮編號 × 1000 ＋ 樓層；值＝該樓層沿用的指南起始樓層。</summary>',
        '    private static FrozenDictionary<int, int> BuildFloorRemap() => new Dictionary<int, int>(%d)' % len(remap),
        '    {',
    ]
    for k in sorted(remap):
        L.append('        [%d] = %d,' % (k, remap[k]))
    L += ['    }.ToFrozenDictionary();', '}', '']
    return '\r\n'.join(L)


def sha256(b):
    return hashlib.sha256(b).hexdigest()


def write_atomic(path, blob):
    """先寫暫存檔再取代：寫入途中失敗時目標檔保持原樣。"""
    os.makedirs(os.path.dirname(path) or '.', exist_ok=True)
    tmp = path + '.tmp'
    with io.open(tmp, 'wb') as f:
        f.write(blob)
    os.replace(tmp, path)


# ---------------------------------------------------------------- 子命令

def _repo_root():
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\', '/')


def cmd_import(a):
    master = a.master
    mobs_path = os.path.join(master, 'mobs.yaml')
    if os.path.exists(mobs_path) and not a.force:
        print('主檔已存在：%s（要重新匯入請加 --force；手改的內容會被蓋掉）' % mobs_path)
        return 2
    nl, errs = load_nl_json(a.nl_json)
    xl = load_nl_xlsx(a.nl_xlsx)
    files, md_entries, merrs = load_md(a.md_dir)
    errs += merrs
    mobs, notes = build_master(nl, xl, md_entries)
    errs += validate_master(mobs)
    if errs:
        print('匯入閘門未通過：')
        for e in errs:
            print('  ' + e)
        return 2
    header = [
        '深層迷宮怪物主檔：鍵＝BNpcName id（＝遊戲的 NameId／BMR 的 Actor.NameID），不是 OID。',
        'aggro／danger／patrol／boss_or_add／special 來自 NecroLens（BMR 的感知型別以 aggro 為準）。',
        'threat／weakness／md_aggro／md_src 來自 MonsterDex；同一 id 有多筆時 threat／weakness 取 md_src 第一個檔，',
        '  與 MonsterDex 的查法相同，被遮蔽的那筆寫在該 id 底下的註解。',
        'name_en、dungeon、floors 取自 MonsterDex 的鍵與段落標題，沒有的再取 NecroLens xlsx。缺欄＝來源沒有這項資料。',
        '可以手改；實機確認與校正寫在 overrides.yaml（aggro 被改回與 pinned 不同的值時 build 會拒絕）。',
        '',
        '匯入來源：NecroLens %s；MonsterDex %s。' % (a.nl_label, a.md_label),
    ]
    text = render_mobs_yaml(mobs, header, notes)
    if load_yaml_text(text) != mobs:
        print('G1 主檔寫出後重讀與記憶體內容不同（YAML 跳脫有問題）')
        return 2
    write_atomic(mobs_path, text.encode('utf-8'))
    root = a.md_dir.rstrip('/') + '/'
    for d in DUNGEONS:
        src = root + 'DD/%s/Floors.yml' % d
        if os.path.exists(src):
            write_atomic(os.path.join(master, 'floors', d + '.yml'), io.open(src, 'rb').read())
    loc = root + 'Localization/zh-TW/DD/'
    notes_dir = os.path.join(master, 'notes', 'zh-TW', 'DD')
    if os.path.isdir(notes_dir):
        shutil.rmtree(notes_dir)
    n_notes = 0
    for dp, _, fns in os.walk(loc):
        for fn in fns:
            src = os.path.join(dp, fn)
            rel = os.path.relpath(src, loc)
            write_atomic(os.path.join(notes_dir, rel), io.open(src, 'rb').read())
            n_notes += 1
    print('匯入 %d 筆（NecroLens %d、MonsterDex 條目 %d、遮蔽註解 %d）；Floors %d 檔、繁中備註 %d 檔'
          % (len(mobs), len(nl), len(md_entries), sum(len(v) for v in notes.values()),
             len([d for d in DUNGEONS if os.path.exists(root + 'DD/%s/Floors.yml' % d)]), n_notes))
    return 0


def run_gates(master, exd):
    """回 (errs, ctx)；ctx 帶 render 需要的東西。"""
    errs, ctx = [], {}
    try:
        mobs = load_yaml(os.path.join(master, 'mobs.yaml')) or {}
        pinned, overrides = load_overrides(os.path.join(master, 'overrides.yaml'))
    except GateError as e:
        return [str(e)], ctx
    errs += validate_master(mobs)
    if errs:
        return errs, ctx
    rows = [{'Id': i, 'AggroType': KIND_NUM[m['aggro']]} for i, m in sorted(mobs.items()) if 'aggro' in m]
    errs += gate(rows)
    rows, notes, oerrs = apply_overrides(rows, overrides)
    errs += oerrs + check_pinned(rows, pinned)
    errs += gate_threat(mobs)
    errs += gate_g9(mobs)
    g11, n11 = gate_g11(mobs)
    errs += g11
    note_files, guides, remap, perrs = load_plugin_texts(master)
    errs += perrs
    pnotes = plugin_notes(mobs, note_files)
    if note_files and CALIB_NOTE_ID not in pnotes:
        errs.append('G3 備註校準 id %d 查不到（md_src 第一個檔沒有它的備註）' % CALIB_NOTE_ID)
    ctx.update(mobs=mobs, rows=rows, notes=notes, pinned=pinned, n11=n11,
               pnotes=pnotes, guides=guides, remap=remap)
    if exd:
        try:
            _, bnpc = load_sheet(exd, 'BNpcName')
            g7, exempt = gate_g7(mobs, bnpc)
            ids, g10 = build_ids(exd)
        except (OSError, GateError) as e:
            return errs + ['G10 讀 exd-tc 失敗：%s' % e], ctx
        errs += g7 + g10
        ctx.update(exempt=exempt, ids=ids, exd_version=os.path.basename(os.path.normpath(exd)))
    return errs, ctx


def render_all(ctx):
    out = {
        'bmr/MobAggroData.g.cs': render_aggro(ctx['rows'], ctx['notes'], ctx['pinned']).encode('utf-8'),
        'bmr/MobThreatData.g.cs': render_threat(ctx['mobs']).encode('utf-8'),
        'bmr/MobTraitsData.g.cs': render_traits(ctx['mobs']).encode('utf-8'),
    }
    if 'ids' in ctx:
        out['ids.yaml'] = render_ids_yaml(ctx['ids'], ctx['exd_version']).encode('utf-8')
    return out


BMR_FILES = ('MobAggroData.g.cs', 'MobThreatData.g.cs', 'MobTraitsData.g.cs')


def cmd_build(a, check=False):
    errs, ctx = run_gates(a.master, a.exd)
    g8 = None
    if not errs and a.g8_against:
        cur = io.open(a.g8_against, 'rb').read()
        legacy = render_aggro(ctx['rows'], ctx['notes'], ctx['pinned'], legacy=True).encode('utf-8')
        new = render_aggro(ctx['rows'], ctx['notes'], ctx['pinned']).encode('utf-8')
        strip = lambda b: b.split(b'\r\n', 5)[5]  # noqa: E731  檔頭前 5 行含產生工具名
        print('G8 現行檔   sha256 %s（%d bytes）' % (sha256(cur), len(cur)))
        print('G8 舊檔頭重現 sha256 %s（%d bytes）' % (sha256(legacy), len(legacy)))
        print('G8 新檔頭輸出 sha256 %s（%d bytes）；剝檔頭 5 行後 %s' % (
            sha256(new), len(new), '相同' if strip(new) == strip(cur) else '不同'))
        if cur == legacy or cur == new:
            g8 = 'legacy' if cur == legacy else 'new'
        else:
            errs.append('G8 MobAggroData.g.cs 與 %s 不是逐位元組相同' % a.g8_against)
    if errs:
        print('閘門未通過：')
        for e in errs:
            print('  ' + e)
        return 2
    t = threat_table(ctx['mobs'])
    print('閘門全過：aggro %d 筆（校正 %d、實機確認 %d）、threat %d 筆、G11 %d 筆%s%s' % (
        len(ctx['rows']), len(ctx['notes']), len(ctx['pinned']), len(t), ctx['n11'],
        '' if a.exd else '；G7／G10 SKIPPED（沒給 --exd）',
        '；G7 朝聖者之路空名豁免 %d 筆' % ctx['exempt'] if 'exempt' in ctx else ''))
    if g8:
        print('G8 PASS：與現行檔逐位元組相同（%s檔頭）' % ('舊' if g8 == 'legacy' else '新'))
    out = render_all(ctx)
    targets = {os.path.join(a.generated, k): v for k, v in out.items()}
    if a.bmr_dir:
        for fn in BMR_FILES:
            targets[os.path.join(a.bmr_dir, fn)] = out['bmr/' + fn]
    if getattr(a, 'plugin_out', None):
        targets[a.plugin_out] = render_plugin(ctx['mobs'], ctx['rows'], ctx['pnotes'], ctx['guides'],
                                              ctx['remap']).encode('utf-8')
    if check:
        stale = []
        for p, blob in sorted(targets.items()):
            cur = io.open(p, 'rb').read() if os.path.exists(p) else None
            if cur != blob:
                stale.append(p)
        for p in stale:
            print('過期：%s' % p.replace('\\', '/'))
        print('check：%d 檔比對、%d 檔過期' % (len(targets), len(stale)))
        return 1 if stale else 0
    for p, blob in sorted(targets.items()):
        write_atomic(p, blob)
        print('寫出 %s  sha256 %s' % (p.replace('\\', '/'), sha256(blob)))
    return 0


# ---------------------------------------------------------------- G12 selftest

def selftest():
    res = []

    def check(label, got, want):
        res.append((label, got == want, 'got=%r want=%r' % (got, want)))

    def tags(errs):
        return sorted({e[:3].strip() for e in errs})

    rows_ok = [{'Id': i, 'AggroType': 0} for i in CALIB_SIGHT] + [
        {'Id': 9001, 'AggroType': 1}, {'Id': 42, 'AggroType': 2}]
    check('G1-G4 正樣本全過', gate(rows_ok), [])
    for tag, rows in {
        'G1': rows_ok + [{'Id': 42, 'AggroType': 2}],
        'G2': rows_ok + [{'Id': 5, 'AggroType': 3}],
        'G3': [r for r in rows_ok if r['Id'] != 7305],
        'G4': rows_ok + [{'Id': NEG_ID, 'AggroType': 0}],
    }.items():
        check('反例 %s 必須被擋' % tag, tags(gate(rows)), [tag])
    check('反例：0 筆', tags(gate([]))[:1], ['G1'])
    try:
        load_yaml_text('1:\n  aggro: Sight\n1:\n  aggro: Sound\n')
        check('G1 YAML 重複鍵被擋', False, True)
    except GateError as e:
        check('G1 YAML 重複鍵被擋', str(e)[:2], 'G1')
    ov_rows, ov_notes, ov_errs = apply_overrides(rows_ok, {9001: (2, 'x'), 42: (2, 'same'), 5: (0, 'missing')})
    check('G5 只改不同的那筆、相同與不存在都擋',
          ({r['Id']: r['AggroType'] for r in ov_rows}[9001], sorted(ov_notes), tags(ov_errs), len(ov_errs)),
          (2, [9001], ['G5'], 2))
    check('G6 相符通過', check_pinned(rows_ok, {9001: (1, 'p')}), [])
    check('G6 型別不符／不在表裡都擋', len(check_pinned(rows_ok, {9001: (2, 'p'), 5: (0, 'm')})), 2)
    text = render_aggro(rows_ok, None, {9001: (1, 'p')})
    body = [ln.strip() for ln in text.split('\r\n') if ln.strip().startswith('[')]
    check('aggro 表依 Id 排序、PINNED 行尾註解', body,
          ['[42u] = MobAggroKind.Proximity,'] + ['[%du] = MobAggroKind.Sight,' % i for i in CALIB_SIGHT]
          + ['[9001u] = MobAggroKind.Sound, // p'])
    check('行尾 CRLF、沒有裸 LF', text.replace('\r\n', '').count('\n'), 0)
    legacy = render_aggro(rows_ok, legacy=True)
    check('G8 新舊檔頭只差前 5 行', (legacy != text, legacy.split('\r\n')[5:] == render_aggro(rows_ok).split('\r\n')[5:]),
          (True, True))

    mobs_ok = {5479: {'threat': 'Easy'}, 7: {'threat': 'Vicious'}, 8: {'threat': 'Undefined'}}
    check('威脅表略過 Undefined', threat_table(mobs_ok), {5479: 1, 7: 4})
    check('威脅校準正樣本', gate_threat(mobs_ok), [])
    check('威脅校準反例：值不同', tags(gate_threat({5479: {'threat': 'Caution'}})), ['G3'])
    check('威脅負校準反例', tags(gate_threat({**mobs_ok, NEG_ID: {'threat': 'Easy'}})), ['G4'])
    check('threat 值不認得被擋', tags(validate_master({1: {'threat': 'Scary'}})), ['G2'])

    check('G9 位元順序：Stun+Sleep', weakness_bits(['Stun', 'Sleep']), 1 | 4)
    check('G9 Slow 是 bit4、不是內部值 4', (weakness_bits(['Slow']), weakness_bits(['Slow']) != WEAKNESS_INTERNAL['Slow']),
          (16, True))
    check('G9 Bind／Heavy', (weakness_bits(['Bind']), weakness_bits(['Heavy'])), (8, 2))
    check('G9 不確定算有、Undead 不出位元', (weakness_bits(['StunUnknown']), weakness_bits(['Undead'])), (1, 0))
    check('G9 All＝五位元全開', weakness_bits(['All']), 31)
    check('G9 反例：不認得的名字', tags(gate_g9({1: {'weakness': ['Petrify']}})), ['G9'])
    check('G9 反例：空清單', tags(gate_g9({1: {'weakness': []}})), ['G9'])

    bnpc = {1: ['1', 'a'], 2: ['2', ''], 3: ['3', '']}
    check('G7 正樣本（朝聖者之路空名豁免）', gate_g7({1: {}, 3: {'dungeon': 'PT'}}, bnpc), ([], 1))
    check('G7 反例：不在表／非豁免空名', tags(gate_g7({4: {}, 2: {'dungeon': 'HoH'}}, bnpc)[0]), ['G7'])

    m11 = {1: {'dungeon': 'HoH', 'md_src': ['DD/HoH/1-50.yml'],
               'priority': [{'floors': [21, 29], 'kind': 'Ranged', 'src': 's'}]}}
    check('G11 正樣本', gate_g11(m11), ([], 1))
    bad11 = {1: dict(m11[1], priority=[{'floors': [51, 59], 'src': 's'}])}
    check('G11 反例：樓層不在檔的區間', tags(gate_g11(bad11)[0]), ['G11'])
    bad11b = {1: dict(m11[1], avoid_pull=[{'floors': [1, 9]}])}
    check('G11 反例：缺 src', tags(gate_g11(bad11b)[0]), ['G11'])
    bad11c = {1: dict(m11[1], priority=[{'floors': [21, 29], 'kind': 'Mimic', 'src': 's'}])}
    check('G11 反例：kind 不認得', tags(gate_g11(bad11c)[0]), ['G11'])
    sp11 = {2: {'dungeon': 'EO', 'md_src': ['DD/Special.yml'], 'avoid_pull': [{'floors': [1, 99], 'src': 's'}]}}
    check('G11 正樣本：特殊怪區間在迷宮內', gate_g11(sp11), ([], 1))
    sp11b = {2: dict(sp11[2], avoid_pull=[{'floors': [1, 101], 'src': 's'}])}
    check('G11 反例：特殊怪區間超出迷宮', tags(gate_g11(sp11b)[0]), ['G11'])
    tr = render_traits({7: {'patrol': True, 'priority': [{'floors': [3, 5], 'kind': 'Lethal', 'src': 's'}],
                            'avoid_pull': [{'floors': [1, 9], 'src': 's'}]}})
    check('MobTraitsData 產生三張表', ('[7u] = [new(3, 5, MobAggroPriority.Lethal)]' in tr,
                                     '[7u] = [new(1, 9, MobAggroPriority.Normal)]' in tr, '        7u,' in tr), (True, True, True))

    tmp = tempfile.mkdtemp(prefix='dd_data_build_selftest_')
    try:
        exd = os.path.join(tmp, '7.30')
        os.makedirs(exd)

        def csvw(name, head, rows):
            with io.open(os.path.join(exd, name + '.csv'), 'w', encoding='utf-8', newline='') as f:
                w = csv.writer(f)
                w.writerow(head)
                w.writerows(rows)

        named = {sheet: {} for _, sheet, _, _ in IDS_SPEC}
        for _, sheet, _, ids in IDS_SPEC:
            for i in ids:
                named[sheet][i] = '' if (sheet, i) in IDS_KNOWN_EMPTY else 'n%d' % i
        bn = {**named['BNpcName'], **{i: 'm' for i in CALIB_SIGHT + [9001, 42, 5479]}}
        csvw('BNpcName', ['#', 'Singular'], sorted(bn.items()))
        for sheet, colname in (('Action', 'Name'), ('EObjName', 'Singular'), ('Addon', 'Text'),
                               ('LogMessage', 'Text'), ('Status', 'Name'), ('Achievement', 'Name')):
            csvw(sheet, ['#', colname], sorted(named[sheet].items()))
        csvw('TerritoryType', ['#', 'Name', 'ContentFinderCondition', 'TerritoryIntendedUse'],
             [(561, 'dd1', 174, 31), (562, 'town', 0, 1)])
        csvw('ContentFinderCondition', ['#', 'Name'], [(174, 'cfc')])
        csvw('DeepDungeonItem', ['#', 'Name'], [(0, ''), (1, 'i1'), (21, 'i21')])
        csvw('DeepDungeonMagicStone', ['#', 'Name'], [(1, 's1')])
        csvw('DeepDungeonDemiclone', ['#', 'TitleCase'], [(1, 'd1')])
        ids, g10 = build_ids(exd)
        check('G10 正樣本全過、白名單空列保留', (g10, ids['trap_actions'][1].get(44038), list(ids['territory'][1])),
              ([], '', [561]))
        named['Action'][6275] = ''
        csvw('Action', ['#', 'Name'], sorted(named['Action'].items()))
        check('G10 反例：非白名單空列', tags(build_ids(exd)[1]), ['G10'])
        named['Action'][6275] = 'n'
        named['Action'][44038] = 'has name now'
        csvw('Action', ['#', 'Name'], sorted(named['Action'].items()))
        check('G10 反例：白名單列其實有名字', tags(build_ids(exd)[1]), ['G10'])
        del named['Action'][44038]
        csvw('Action', ['#', 'Name'], sorted(named['Action'].items()))
        check('G10 反例：缺列', tags(build_ids(exd)[1]), ['G10'])
        named['Action'][44038] = ''
        csvw('Action', ['#', 'Name'], sorted(named['Action'].items()))

        master = os.path.join(tmp, 'master')
        gen = os.path.join(tmp, 'gen')
        mobs = {i: {'aggro': 'Sight', 'threat': 'Easy'} for i in CALIB_SIGHT}
        mobs.update({9001: {'aggro': 'Sound', 'threat': 'Vicious', 'patrol': True}, 42: {'aggro': 'Proximity'},
                     5479: {'threat': 'Easy', 'weakness': ['Stun']}})
        write_atomic(os.path.join(master, 'mobs.yaml'), render_mobs_yaml(mobs, ['t']).encode('utf-8'))
        write_atomic(os.path.join(master, 'overrides.yaml'),
                     render_overrides_yaml({9001: (1, '實機')}, {}).encode('utf-8'))
        check('主檔寫出重讀一致', load_yaml(os.path.join(master, 'mobs.yaml')), mobs)
        ns = argparse.Namespace(master=master, exd=exd, generated=gen, bmr_dir=None, g8_against=None, plugin_out=None)
        import contextlib
        with contextlib.redirect_stdout(io.StringIO()):
            rc = cmd_build(ns)
        aggro_path = os.path.join(gen, 'bmr', 'MobAggroData.g.cs')
        check('build 寫出四個檔', (rc, sorted(os.listdir(os.path.join(gen, 'bmr'))), os.path.exists(os.path.join(gen, 'ids.yaml'))),
              (0, ['MobAggroData.g.cs', 'MobThreatData.g.cs', 'MobTraitsData.g.cs'], True))
        with contextlib.redirect_stdout(io.StringIO()):
            check('check：剛寫出＝不過期', cmd_build(ns, check=True), 0)
        ns.g8_against = aggro_path
        with contextlib.redirect_stdout(io.StringIO()):
            check('G8 正樣本：與自己的輸出相同', cmd_build(ns, check=True), 0)
        g8bad = os.path.join(tmp, 'g8bad.cs')
        blob = io.open(aggro_path, 'rb').read()
        write_atomic(g8bad, blob.replace(b'[42u] = MobAggroKind.Proximity', b'[42u] = MobAggroKind.Sight'))
        ns.g8_against = g8bad
        with contextlib.redirect_stdout(io.StringIO()):
            check('G8 反例：差一個值 ⇒ exit 2', cmd_build(ns, check=True), 2)
        ns.g8_against = None
        write_atomic(os.path.join(master, 'overrides.yaml'),
                     render_overrides_yaml({9001: (2, '實機')}, {}).encode('utf-8'))
        write_atomic(aggro_path, b'OLD')
        with contextlib.redirect_stdout(io.StringIO()):
            rc = cmd_build(ns)
        check('閘門沒過 ⇒ exit 2 且不動輸出檔', (rc, io.open(aggro_path, 'rb').read()), (2, b'OLD'))
        pl = render_plugin(mobs, [{'Id': 9001, 'AggroType': 1}], {9001: 'a"b\nc'}, {'PotD1': 'g'}, {1002: 1})
        check('插件表：Aggro 取 rows、威脅、弱點與 IPC 值', [ln.strip() for ln in pl.split('\r\n') if ln.strip().startswith('[5479u]') or ln.strip().startswith('[9001u]')],
              ['[5479u] = new(-1, -1, (MobFlags)8, 1, -1, 0x0001, -1, 0),', '[9001u] = new(1, -1, (MobFlags)1, 4, -1, 0x0000, -1, 0),',
               '[9001u] = "a\\"b\\nc",'])
        check('插件表：沒有 MonsterDex＝-1、頭目沒寫弱點＝0、有寫＝位元',
              (mob_vulnerabilities({}), mob_vulnerabilities({'md_src': ['x'], 'md_aggro': 'Boss'}),
               mob_vulnerabilities({'md_src': ['x'], 'md_aggro': 'Sight'}),
               mob_vulnerabilities({'md_src': ['x'], 'weakness': ['Slow']})), (-1, 0, -1, 16))
        check('備註轉換：%% 與字面 \\n', _note_text('a%%b\\nc  \n'), 'a%b\nc')
        thr = render_threat(mobs)
        check('威脅表內容', [ln.strip() for ln in thr.split('\r\n') if ln.strip().startswith('[')],
              ['[5479u] = 1,'] + ['[%du] = 1,' % i for i in CALIB_SIGHT] + ['[9001u] = 4,'])
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    ok = True
    for label, good, det in res:
        print('  [%s] %s  %s' % ('PASS' if good else 'FAIL', label, '' if good else det))
        ok = ok and good
    print('selftest %s（%d 組）' % ('PASS' if ok else 'FAIL', len(res)))
    return 0 if ok else 2


def main(argv=None):
    root = _repo_root()
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    sub = ap.add_subparsers(dest='cmd', required=True)
    p = sub.add_parser('import')
    p.add_argument('--master', default=root + '/data/master')
    p.add_argument('--nl-json', required=True)
    p.add_argument('--nl-xlsx')
    p.add_argument('--md-dir', required=True, help='MonsterDex data-tc 的 git archive 匯出目錄')
    p.add_argument('--nl-label', default='(未標)')
    p.add_argument('--md-label', default='(未標)')
    p.add_argument('--force', action='store_true')
    for name in ('build', 'check'):
        p = sub.add_parser(name)
        p.add_argument('--master', default=root + '/data/master')
        p.add_argument('--generated', default=root + '/generated')
        p.add_argument('--exd', help='exd-tc/<版本> 目錄；不給則 G7／G10 略過')
        p.add_argument('--bmr-dir', help='BMR 的 Modules/Global/DeepDungeon 目錄')
        p.add_argument('--g8-against', help='現行 MobAggroData.g.cs；給了就驗逐位元組相同')
        p.add_argument('--plugin-out', default=root + '/' + PLUGIN_OUT,
                       help='插件用的 DdData.g.cs；給空字串＝不寫')
    sub.add_parser('selftest')
    a = ap.parse_args(argv)
    if a.cmd == 'import':
        return cmd_import(a)
    if a.cmd == 'selftest':
        return selftest()
    return cmd_build(a, check=(a.cmd == 'check'))


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    try:
        code = main()
    except GateError as e:
        print('閘門未通過：\n  %s' % e)
        code = 2
    print('DD_DATA_BUILD_DONE exit=%d' % code)
    sys.exit(code)
