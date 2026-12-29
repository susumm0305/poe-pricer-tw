// 從官方遊戲資料產生 POE2 褻瀆（靈魂之井三選一）詞綴表：每條詞綴的詞綴池、階級、數值範圍與中英文顯示文字。
//
//   node build_mods.mjs --out <資料夾> --patch <版本> [--cache <資料夾>]
//
// 規則參考 poenavi 的 build_poetore_poe2_desecration_tiers.py（MIT）與 ExileAppraiser 的 build-desecration-tiers.mjs（MIT）：
// 詞綴池的分法、「權重鍵中第一個符合底材標籤的值」、「同池、同前後綴、同詞綴家族、同底材之內依需求等級由高到低編號」。
// 不同之處：等級、數值、權重、底材標籤與顯示文字全部取自官方遊戲檔，不經過 PoB2 與交易網站的文字，所以遊戲改版後
// 不必等它們更新，也不需要手動修正清單；PoB2 與 ExileAppraiser 的資料改用來對照（check_mods.mjs）。
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { parseArgs } from 'node:util';

export const FORMAT = 3;
const GENERATOR = 3;

const CHINESE = 'Traditional Chinese';
// ModDomains：1 裝備、11 珠寶、28 褻瀆。
const DOMAIN = { item: 1, jewel: 11, desecrated: 28 };
const GODS = ['ulaman', 'amanamu', 'kurgal'];
const SLOTS = [1, 2, 3, 4, 5, 6];

// 物品類別 → 顯示與對照用的分類（與 PoB2／ExileAppraiser 相同的名稱）。沒有列出的類別不能褻瀆。
const CATEGORIES = {
  Amulet: 'amulet', Belt: 'belt', Ring: 'ring', Quiver: 'quiver', Jewel: 'jewel', Focus: 'focus',
  'Body Armour': 'body_armour', Boots: 'boots', Gloves: 'gloves', Helmet: 'helmet',
  TowerShield: 'shield', Targe: 'shield', CrestShield: 'shield', Buckler: 'shield',
  Bow: 'bow', Crossbow: 'crossbow', Claw: 'claw', Dagger: 'dagger', Flail: 'flail', Sceptre: 'sceptre', Spear: 'spear', Staff: 'staff', Warstaff: 'quarterstaff',
  Talisman: 'talisman', TrapTool: 'trap', Wand: 'wand',
  'One Hand Axe': 'one_hand_axe', 'One Hand Mace': 'one_hand_mace', 'One Hand Sword': 'one_hand_sword',
  'Two Hand Axe': 'two_hand_axe', 'Two Hand Mace': 'two_hand_mace', 'Two Hand Sword': 'two_hand_sword',
};
// 官方權重表沒有底材標籤、但 poenavi 與 ExileAppraiser 都手動補上的兩條。文字獨一無二，補上不會影響其他詞綴的判定。
const WITHOUT_WEIGHTS = {
  AbyssModBootsUlamanSuffixReducedMovementPenaltyWhileSkilling: 'boots',
  AbyssModGlovesAmanamuSuffixPercentOfLifeLeechInstant: 'gloves',
};
// 傳奇物品專屬的褻瀆詞綴（庫勒馬克、監視者、井之心、永恆珠寶）：權重鍵是傳奇自己的標籤，不在任何底材上。
// 同一種傳奇的前綴、後綴與編號合成一類。只有一個等級，沒有階級可言。
// 「褻瀆一件稀有項鍊、戒指或腰帶，有機率獲得異界詞綴」：底材不變，那次褻瀆多一個標籤。
const OTHERWORLDLY = 'breach_desecration', JEWELLERY = ['amulet', 'ring', 'belt'];
const uniqueKind = tag => tag.replace(/(_special)?_(prefix|suffix)$|_\d+$/, '');
const UNUSED = /\[?(DNT|DO NOT USE|UNUSED|WIP)\b|^\s*$|^\.\.\.$/i;
const HAN = /\p{Script=Han}/u;

// ---------------------------------------------------------------- 官方檔案

function exportFiles(folder, config) {
  rmSync(folder, { recursive: true, force: true });
  mkdirSync(folder, { recursive: true });
  writeFileSync(path.join(folder, 'config.json'), JSON.stringify(config));
  // 內容伺服器偶爾回 403／逾時：和 build_data.mjs 一樣間隔加長重試。
  for (let attempt = 1; ; attempt++) {
    try { execFileSync(process.execPath, [path.join(import.meta.dirname, 'node_modules/pathofexile-dat/dist/cli/run.js')], { cwd: folder, stdio: ['ignore', 'ignore', 'inherit'] }); break; }
    catch (e) {
      if (attempt >= 5) throw e;
      console.warn(`第 ${attempt} 次匯出失敗，${attempt * 10} 秒後重試`);
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, attempt * 10000);
    }
  }
}

const utf16 = file => readFileSync(file).toString('utf16le').replace(/^\uFEFF/, '').replaceAll('\r', '');

// 底材從上層定義繼承的標籤：Metadata/…/AbstractBoots → extends "…/AbstractArmour" → …
function inheritedTags(roots, patch, work) {
  const files = new Map();
  for (let wanted = [...new Set(roots)]; wanted.length > 0;) {
    const folder = path.join(work, 'mods-bases');
    exportFiles(folder, { patch, tables: [], files: wanted.map(p => `${p.toLowerCase()}.it`) });
    for (const p of wanted) {
      const file = path.join(folder, 'files', `${p.toLowerCase().replaceAll('/', '@')}.it`);
      const text = existsSync(file) ? utf16(file) : null;
      if (text === null) throw new Error(`找不到底材定義 ${p}`);
      const parent = text.match(/^\s*extends\s+"([^"]+)"/m)?.[1];
      files.set(p, { parent: parent && parent !== 'nothing' ? parent : null, tags: [...text.matchAll(/^\s*tag\s*=\s*"([^"]+)"/gm)].map(m => m[1]), removed: [...text.matchAll(/^\s*remove_tag\s*=\s*"([^"]+)"/gm)].map(m => m[1]) });
    }
    wanted = [...new Set([...files.values()].map(f => f.parent).filter(p => p && !files.has(p)))];
  }
  const of = p => {
    if (!p) return new Set();
    const { parent, tags, removed } = files.get(p), all = of(parent);
    for (const t of removed) all.delete(t);
    for (const t of tags) all.add(t);
    return all;
  };
  return new Map(roots.map(p => [p, of(p)]));
}

// ---------------------------------------------------------------- 詞綴說明（.csd）

// 一組 stat → 每種語言的寫法：[{ when: [每個 stat 的條件], text, handlers: [[名稱, 參數…]] }]
function readDescriptions(file) {
  const lines = utf16(file).split('\n'), byStat = new Map();
  const entries = (from, count) => lines.slice(from, from + count).map(line => {
    const m = line.match(/^\s*((?:[#!|\w-]+\s+)*)"((?:[^"\\]|\\.)*)"(.*)$/);
    if (!m) throw new Error(`看不懂的詞綴說明：${line.slice(0, 120)}`);
    return { when: m[1].trim().split(/\s+/).filter(Boolean), text: m[2], handlers: m[3].trim() };
  });
  for (let i = 0; i < lines.length; i++) {
    if (lines[i].trim() !== 'description') continue;
    const head = lines[i + 1].trim().split(/\s+/), stats = head.slice(1, 1 + Number(head[0])), count = Number(lines[i + 2]);
    const block = { stats, en: entries(i + 3, count), zh: null };
    i += 3 + count;
    while (i < lines.length && lines[i].trim().startsWith('lang ')) {
      const n = Number(lines[i + 1]);
      if (lines[i].includes(`"${CHINESE}"`)) block.zh = entries(i + 2, n);
      i += 2 + n;
    }
    i--;
    // 同一個 stat 出現在多組說明時，遊戲使用先出現的那一組。
    for (const s of stats) if (!byStat.has(s)) byStat.set(s, block);
  }
  return byStat;
}

// 數值的顯示方式：[倍率, 小數位數]。小數位數是遊戲顯示時的上限。
const HANDLERS = {
  negate: [-1], double: [2], negate_and_double: [-2], canonical_line: [1], canonical_stat: [1],
  per_minute_to_per_second: [1 / 60, 1], per_minute_to_per_second_0dp: [1 / 60, 0], per_minute_to_per_second_1dp: [1 / 60, 1],
  per_minute_to_per_second_2dp: [1 / 60, 2], per_minute_to_per_second_2dp_if_required: [1 / 60, 2],
  milliseconds_to_seconds: [1 / 1000, 2], milliseconds_to_seconds_0dp: [1 / 1000, 0], milliseconds_to_seconds_1dp: [1 / 1000, 1],
  milliseconds_to_seconds_2dp: [1 / 1000, 2], milliseconds_to_seconds_2dp_if_required: [1 / 1000, 2], deciseconds_to_seconds: [1 / 10, 1],
  divide_by_one_hundred: [1 / 100, 2], divide_by_one_hundred_1dp: [1 / 100, 1], divide_by_one_hundred_2dp: [1 / 100, 2], divide_by_one_hundred_2dp_if_required: [1 / 100, 2],
  divide_by_one_hundred_and_negate: [-1 / 100, 2], divide_by_ten_0dp: [1 / 10, 0], divide_by_ten_1dp: [1 / 10, 1], divide_by_ten_1dp_if_required: [1 / 10, 1],
  divide_by_two_0dp: [1 / 2, 0], divide_by_three: [1 / 3, 2], divide_by_four: [1 / 4, 2], divide_by_five: [1 / 5, 2], divide_by_fifteen_0dp: [1 / 15, 0], divide_by_fifty: [1 / 50, 2],
  times_twenty: [20],
};

const plain = text => text.replaceAll('\\n', '\n').replaceAll('\\"', '"').replace(/\[([^\]|]*)\|([^\]]*)\]/g, '$2').replace(/\[([^\]]*)\]/g, '$1');

// 條件：#（任何值）、5、1|#、#|-1、!0。
function meets(condition, value) {
  if (condition === '#') return true;
  if (condition.startsWith('!')) return !meets(condition.slice(1), value);
  const [from, to] = condition.includes('|') ? condition.split('|') : [condition, condition];
  return (from === '#' || value >= Number(from)) && (to === '#' || value <= Number(to));
}

// 多出一個字的條件（table_only、gem_quality）是角色面板、寶石品質專用的寫法，不會出現在裝備上。
// 遊戲採用第一個符合條件的寫法：把數值範圍依條件的分界切開，回傳每種寫法實際會出現的範圍（不會出現的沒有）。
function reachable(variants, values) {
  const points = values.map(([low, high], s) => {
    const cuts = variants.flatMap(v => (v.when[s] ?? '#').match(/-?\d+/g)?.map(Number) ?? []).flatMap(n => [n - 1, n, n + 1]);
    return [...new Set([low, high, ...cuts.filter(n => n > low && n < high)])];
  });
  const found = variants.map(() => null);
  const walk = (s, chosen) => {
    if (s < points.length) { for (const p of points[s]) walk(s + 1, [...chosen, p]); return; }
    const i = variants.findIndex(v => v.when.length === values.length && chosen.every((value, k) => meets(v.when[k] ?? '#', value)));
    if (i >= 0) found[i] = found[i] ? found[i].map(([a, b], k) => [Math.min(a, chosen[k]), Math.max(b, chosen[k])]) : chosen.map(v => [v, v]);
  };
  walk(0, []);
  return found;
}

// 一條詞綴在畫面上可能出現的寫法：{ en, zh, ranges: 每個 # 的顯示範圍（絕對值） }。
function forms(block, values, problems) {
  const found = [], shownFor = reachable(block.en, block.stats.map((_, s) => values[s] ?? [0, 0]));
  block.en.forEach((english, i) => {
    const chinese = block.zh?.[i], ranges = shownFor[i];
    if (!ranges) return;
    // 中文的條件通常與英文逐行相同；不同時不能用位置對應。
    if (chinese && chinese.when.join(' ') !== english.when.join(' ')) { problems.add(`中英文條件不同：${block.stats.join(' ')}`); return; }
    const one = ({ text, handlers }) => {
      if (/\bpassive_hash\b/.test(handlers)) return null; // 顯示的是天賦名稱，不是數值
      const words = handlers.split(/\s+/).filter(Boolean), shown = ranges.map(r => ({ range: r, digits: 0 }));
      for (let w = 0; w < words.length; w++) {
        const handler = HANDLERS[words[w]];
        if (!handler) { if (/^\d+$/.test(words[w]) || words[w] === 'reminderstring') continue; if (/^\w+$/.test(words[w]) && /^\d+$/.test(words[w + 1] ?? '')) problems.add(`不認得的數值格式 ${words[w]}`); continue; }
        const at = Number(words[w + 1]) - 1;
        if (!(at in shown)) continue;
        const [factor, digits] = handler;
        shown[at] = { range: shown[at].range.map(v => v * factor), digits: digits ?? shown[at].digits };
      }
      const slots = [], order = [];
      const line = plain(text).replace(/\{(\d*)(?::([^}]*))?\}/g, (_, n, format) => { const at = n === '' ? order.length : Number(n); order.push(at); slots.push(shown[at]); return format?.includes('+') ? '+#' : '#'; });
      if (slots.some(s => !s)) { problems.add(`說明的數值位置不存在：${text}`); return null; }
      return { line, ranges: slots.map(({ range, digits }) => range.map(v => Number(Math.abs(v).toFixed(digits))).sort((a, b) => a - b)) };
    };
    const en = one(english), zh = chinese ? one(chinese) : null;
    if (!en || en.line.trim() === '') return;
    if (zh && JSON.stringify([...zh.ranges].sort()) !== JSON.stringify([...en.ranges].sort())) problems.add(`中英文數值不同：${en.line}`);
    found.push({ en: en.line, zh: zh?.line ?? '', ranges: en.ranges, ...(zh && JSON.stringify(zh.ranges) !== JSON.stringify(en.ranges) ? { zhRanges: zh.ranges } : {}) });
  });
  return found;
}

// ---------------------------------------------------------------- 產生

export function build({ patch, work }) {
  const folder = path.join(work, 'mods');
  exportFiles(folder, {
    patch, translations: ['English'], files: ['data/statdescriptions/stat_descriptions.csd'],
    tables: [
      { name: 'Mods', columns: ['Id', 'ModType', 'Level', ...SLOTS.flatMap(n => [`Stat${n}`, `Stat${n}Value`]), 'Domain', 'GenerationType', 'SpawnWeight_Tags', 'SpawnWeight_Values', 'ImplicitTags', 'Tags'] },
      { name: 'ModType', columns: ['Name'] }, { name: 'Tags', columns: ['Id'] }, { name: 'Stats', columns: ['Id'] }, { name: 'ItemClasses', columns: ['Id'] },
      { name: 'BaseItemTypes', columns: ['Id', 'Name', 'Height', 'ItemClass', 'InheritsFrom', 'Tags', 'ModDomain', 'Implicit_Mods'] },
    ],
  });
  const table = name => JSON.parse(readFileSync(path.join(folder, 'tables', 'English', `${name}.json`), 'utf8'));
  const ids = (name, column = 'Id') => table(name).map(r => r[column]);
  const tags = ids('Tags'), stats = ids('Stats'), types = ids('ModType', 'Name'), classes = ids('ItemClasses'), mods = table('Mods'), bases = table('BaseItemTypes');
  const descriptions = readDescriptions(path.join(folder, 'files', 'data@statdescriptions@stat_descriptions.csd'));

  const usable = bases.filter(b => CATEGORIES[classes[b.ItemClass]] && [DOMAIN.item, DOMAIN.jewel].includes(b.ModDomain) && !UNUSED.test(b.Name));
  const inherited = inheritedTags(usable.map(b => b.InheritsFrom), patch, work);

  const weights = m => m.SpawnWeight_Tags.map((t, i) => [tags[t], m.SpawnWeight_Values[i]]);
  const godsOf = (m, w) => {
    const tagged = GODS.filter(g => m.ImplicitTags.some(t => tags[t] === `${g}_mod`));
    // 有些專屬詞綴只在權重鍵標出來源。
    return tagged.length > 0 ? tagged : GODS.filter(g => w.some(([t, v]) => t === `${g}_mod` && v > 0));
  };
  const candidates = [];
  mods.forEach(m => {
    const w = weights(m);
    // 在靈魂之井揭露的詞綴都有 unveiled_mod；map 是換界石，不在本功能的範圍。
    const special = m.Domain === DOMAIN.desecrated && !m.Id.startsWith('AbyssMod') && m.ImplicitTags.some(t => tags[t] === 'unveiled_mod');
    const type = { 1: 'Prefix', 2: 'Suffix', ...(special ? { 3: 'Unique' } : {}) }[m.GenerationType];
    if (!type) return;
    let pool = null, gods = [];
    if (special) pool = w.some(([t, v]) => v > 0 && t !== 'map') ? 'desecration_unique' : null;
    else if (m.Domain === DOMAIN.item || m.Domain === DOMAIN.jewel) pool = 'normal';
    else if (m.Domain === DOMAIN.desecrated && w.some(([t, v]) => t === OTHERWORLDLY && v > 0)) pool = 'desecration_otherworldly';
    else if (m.Domain === DOMAIN.desecrated && m.Id.startsWith('AbyssMod')) {
      gods = godsOf(m, w);
      pool = gods.length > 0 ? 'desecration_exclusive' : m.Id.startsWith('AbyssModJewel') || m.Id.startsWith('AbyssModRadiusJewel') ? 'desecration_exclusive_jewel' : null;
    }
    if (pool && (w.some(([, v]) => v > 0) || WITHOUT_WEIGHTS[m.Id])) candidates.push({ m, type, w, pool, gods });
  });

  // 沒有收錄的褻瀆詞綴類別：遊戲新增一種時要看得到，不能默默漏掉。
  const included = new Set(candidates.map(c => c.m.Id)), left = {};
  for (const m of mods) if (m.Domain === DOMAIN.desecrated && !included.has(m.Id)) for (const [t, v] of weights(m)) if (v > 0) left[t] = (left[t] ?? 0) + 1;

  // 只有出現在權重裡的標籤會影響詞綴；其他標籤（風格、來源）不同的底材可以視為同一種，減少無意義的歧義。
  const relevant = new Set(candidates.flatMap(c => c.w.map(([t]) => t)));
  const kinds = new Map(), baseKind = {};
  for (const b of usable) {
    // 固有詞綴可以再附加標籤，例如「可以骰出戒指詞綴」的胸甲。
    const all = new Set([...inherited.get(b.InheritsFrom), ...b.Tags.map(t => tags[t]), ...b.Implicit_Mods.flatMap(i => mods[i].Tags.map(t => tags[t]))]);
    const category = CATEGORIES[classes[b.ItemClass]], own = [...all].filter(t => relevant.has(t)).sort(), key = `${category}|${own.join(',')}`;
    if (!kinds.has(key)) kinds.set(key, { category, domain: b.ModDomain, tags: own, heights: [] });
    if (!kinds.get(key).heights.includes(b.Height)) kinds.get(key).heights.push(b.Height);
    baseKind[b.Name] ??= key;
  }
  for (const [t, v] of candidates.filter(c => c.pool === 'desecration_unique').flatMap(c => c.w)) {
    if (!(v > 0)) continue;
    const key = `unique|${uniqueKind(t)}`;
    if (!kinds.has(key)) kinds.set(key, { category: 'unique', domain: DOMAIN.desecrated, tags: [], heights: [] });
    if (!kinds.get(key).tags.includes(t)) kinds.get(key).tags = [...kinds.get(key).tags, t].sort();
  }
  const profiles = [...kinds.entries()].sort(([a], [b]) => (a < b ? -1 : 1)).map(([key, k]) => ({ key, ...k }));
  const indexOf = new Map(profiles.map((p, i) => [p.key, i]));

  const problems = new Set(), unseen = new Set(), hidden = [], entries = [];
  for (const { m, type, w, pool, gods } of candidates) {
    const applies = profiles.flatMap((p, i) => {
      // 褻瀆詞綴的權重表同時包含裝備與珠寶；一般詞綴只在自己的網域。
      if (pool === 'normal' && p.domain !== m.Domain) return [];
      if (WITHOUT_WEIGHTS[m.Id]) return p.category === WITHOUT_WEIGHTS[m.Id] ? [i] : [];
      if (pool === 'desecration_otherworldly') return JEWELLERY.includes(p.category) && w.find(([t]) => t === OTHERWORLDLY || p.tags.includes(t))[1] > 0 ? [i] : [];
      return (w.find(([t]) => p.tags.includes(t))?.[1] ?? 0) > 0 ? [i] : [];
    });
    if (applies.length === 0) continue;
    const values = new Map(SLOTS.filter(n => m[`Stat${n}`] != null).map(n => [stats[m[`Stat${n}`]], m[`Stat${n}Value`]]));
    const parts = [], seen = new Set(), silent = [];
    for (const stat of values.keys()) {
      const block = descriptions.get(stat);
      if (!block) { silent.push(stat); continue; }
      if (seen.has(block)) continue;
      seen.add(block);
      const lines = forms(block, block.stats.map(s => values.get(s)), problems);
      if (lines.length > 0) parts.push({ forms: lines }); else silent.push(stat);
    }
    if (parts.length === 0) { hidden.push(m.Id); continue; }
    entries.push({ id: m.Id, pool, ...(gods.length > 0 ? { gods } : {}), type, group: types[m.ModType], level: m.Level, applies, parts });
    for (const s of silent) unseen.add(s);
  }

  // 階級：同池、同前後綴、同家族、同底材之內，依需求等級由高到低。
  const buckets = new Map();
  for (const e of entries) for (const p of e.applies) {
    const key = [e.pool, e.type, e.group, p].join('|');
    if (!buckets.has(key)) buckets.set(key, new Set());
    buckets.get(key).add(e.level);
  }
  for (const e of entries) {
    e.tiers = {};
    for (const p of e.applies) e.tiers[p] = [...buckets.get([e.pool, e.type, e.group, p].join('|'))].sort((a, b) => b - a).indexOf(e.level) + 1;
    delete e.applies;
  }
  entries.sort((a, b) => (a.pool + a.id < b.pool + b.id ? -1 : 1));
  const used = new Set(entries.flatMap(e => Object.keys(e.tiers).map(Number)));
  const content = {
    profiles: profiles.map(({ category, tags, heights }) => ({ category, tags, heights: heights.sort() })),
    bases: Object.fromEntries(Object.entries(baseKind).filter(([, k]) => used.has(indexOf.get(k))).sort(([a], [b]) => (a < b ? -1 : 1)).map(([n, k]) => [n, indexOf.get(k)])),
    entries,
  };
  return {
    format: FORMAT, game: 'poe2', patch, generator: GENERATOR, content: sha256(JSON.stringify(content)), ...content,
    diagnostics: { problems: [...problems].sort(), hidden: hidden.sort(), left, statsWithoutText: [...unseen].sort(), untranslated: entries.filter(e => e.parts.some(p => p.forms.some(f => !HAN.test(f.zh)))).map(e => e.id) },
  };
}

const sha256 = text => createHash('sha256').update(text).digest('hex');

if (process.argv[1] === import.meta.filename) {
  const { values } = parseArgs({ options: { out: { type: 'string', default: 'out' }, patch: { type: 'string' }, cache: { type: 'string', default: '.cache' } } });
  if (!values.patch) throw new Error('需要 --patch <POE2 版本>');
  const data = build({ patch: values.patch, work: path.resolve(values.cache) });
  mkdirSync(values.out, { recursive: true });
  const body = JSON.stringify(data) + '\n';
  writeFileSync(path.join(values.out, 'desecration-poe2.json'), body);
  const by = Object.groupBy(data.entries, e => e.pool);
  console.log(`褻瀆詞綴 ${data.patch}：${data.entries.length} 條（${Object.entries(by).map(([k, v]) => `${k} ${v.length}`).join('、')}），底材 ${Object.keys(data.bases).length}（${data.profiles.length} 類），${Buffer.byteLength(body)} 位元組`);
  console.log(`沒有譯文 ${data.diagnostics.untranslated.length}；沒有顯示文字 ${data.diagnostics.hidden.length}；待查 ${data.diagnostics.problems.length}；沒有收錄的類別 ${JSON.stringify(data.diagnostics.left)}`);
  for (const p of data.diagnostics.problems.slice(0, 20)) console.log(`  ${p}`);
}
