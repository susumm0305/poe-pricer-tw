// 從官方內容伺服器匯出 POE1／POE2 的英文與繁體中文名稱，產生查價程式用的字典。
//
//   node build_data.mjs --out <資料夾> [--game poe1|poe2] [--patch-poe1 3.x] [--patch-poe2 1.x] [--cache <資料夾>]
//
// 流程：偵測版本 → 下載需要的表格 → 建立字典 → 檢查 → 寫檔與 manifest.json。
// 任何檢查不通過就以錯誤結束，不產生 manifest，舊版資料因此保持有效。
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, rmSync, writeFileSync, existsSync } from 'node:fs';
import net from 'node:net';
import path from 'node:path';

const FORMAT = 1;
const args = Object.fromEntries(process.argv.slice(2).join(' ').split('--').filter(Boolean).map(a => { const [k, ...v] = a.trim().split(' '); return [k, v.join(' ') || true]; }));
const out = path.resolve(args.out ?? 'out');
const work = path.resolve(args.cache ?? '.cache');
const only = args.game;

const GAMES = {
  poe1: { host: 'patch.pathofexile.com', port: 12995, hello: [1, 6], classColumn: 'ItemClassesKey', major: 3, minimumItems: 4000,
    sentinels: { 'Chaos Orb': '混沌石', 'Divine Orb': '神聖石', 'Exalted Orb': '崇高石', "Mirror of Kalandra": '卡蘭德的魔鏡' } },
  poe2: { host: 'patch.pathofexile2.com', port: 13060, hello: [1, 7], classColumn: 'ItemClass', major: undefined, minimumItems: 4000,
    sentinels: { 'Chaos Orb': '混沌石', 'Divine Orb': '神聖石', 'Exalted Orb': '崇高石', "Mirror of Kalandra": '卡蘭德的魔鏡' } },
};

// 遊戲組合標籤文字時使用的格式字串（ClientStrings）。沒有的項目直接略過。
const STRINGS = ['GemOnGroundLevel', 'SupportGemOnGroundTier', 'ItemTierDisplay', 'QualityItem', 'SynthesisedItem', 'ExceptionalItem', 'MutatedUniqueName',
  'InfectedMap', 'UberInfectedMap', 'ShapedMap', 'MapKeyNameAndTierFormat', 'ItemPopupUnidentified', 'ItemPopupCorrupted', 'ItemRequirementsLabel', 'ItemPopupRequirements', 'Level', 'GraphicsTabQualitySuffix', 'ItemDisplayStringItemLevel', 'ItemDisplayStackSize', 'ItemDisplayStringRarity',
  'ItemDisplayStringClass', 'RitualRewardWindowTitle', 'RitualRewardWindowPoints', 'RitualRewardCurrencyName', 'RitualRewardWindowPrepayButton', 'RitualRewardWindowRerollConfirmationTitle', 'RemnantRecipieAutoDescription'];

// 遊戲內通貨交易所買賣的物品種類：官方成交資料以物品代號（Id）標示，需要對照。
const TRADED = /Currency|Stackable|SoulCore|Support Skill Gem|Omen|Key|MapFragment|Incubator|Breachstone|Logbook|DivinationCard|Fragment|Ember|Tattoo|Runegraft|Scarab|Artifact|Resonator|Tincture|Memory|Astrolabe|Wombgift/i;

const UNUSED = /\[?(DNT|DO NOT USE|UNUSED|WIP)\b|^\s*$|^\.\.\.$/i;

// 遊戲自己的更新伺服器告知目前版本（公開、不需登入）；回覆是 UTF-16 的 CDN 網址。
function patchFromServer({ host, port, hello }) {
  return new Promise((resolve, reject) => {
    const socket = net.connect({ host, port, timeout: 15000 }, () => socket.write(Buffer.from(hello)));
    let data = Buffer.alloc(0);
    const stop = (error, value) => { socket.destroy(); error ? reject(error) : resolve(value); };
    socket.on('data', d => {
      data = Buffer.concat([data, d]);
      for (const text of [data.toString('utf16le'), data.subarray(1).toString('utf16le')]) {
        const m = text.match(/poecdn\.com\/([\d.]+)\//);
        if (m) return stop(null, m[1]);
      }
    });
    socket.on('timeout', () => stop(new Error('timeout')));
    socket.on('error', e => stop(e));
    socket.on('close', () => reject(new Error('closed')));
  });
}

async function patchOf(game) {
  if (typeof args[`patch-${game}`] === 'string') return args[`patch-${game}`];
  try { return await patchFromServer(GAMES[game]); } catch (e) { console.warn(`${game}: 更新伺服器沒有回覆（${e.message}）`); }
  if (game === 'poe1') {
    const r = await fetch('https://raw.githubusercontent.com/poe-tool-dev/latest-patch-version/main/latest.txt');
    if (r.ok) return (await r.text()).trim();
  }
  throw new Error(`${game}: 無法得知目前版本，請以 --patch-${game} 指定`);
}

function exportTables(game, patch, tables) {
  const dir = path.join(work, game);
  rmSync(path.join(dir, 'tables'), { recursive: true, force: true });
  mkdirSync(dir, { recursive: true });
  writeFileSync(path.join(dir, 'config.json'), JSON.stringify({ patch, translations: ['English', 'Traditional Chinese'], tables }));
  const cli = path.join(import.meta.dirname, 'node_modules/pathofexile-dat/dist/cli/run.js');
  // 內容伺服器偶爾回 403／逾時：間隔加長重試，已下載的檔案留在快取。
  for (let attempt = 1; ; attempt++) {
    try { execFileSync(process.execPath, [cli], { cwd: dir, stdio: ['ignore', 'ignore', 'pipe'] }); break; }
    catch (e) {
      if (attempt >= 5) throw new Error(`${game}: 匯出失敗：${String(e.stderr).slice(-400)}`);
      console.warn(`${game}: 第 ${attempt} 次匯出失敗，${attempt * 10} 秒後重試`);
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, attempt * 10000);
    }
  }
  const read = (lang, table) => JSON.parse(readFileSync(path.join(dir, 'tables', lang, `${table}.json`), 'utf8'));
  return table => ({ en: read('English', table), zh: read('Traditional Chinese', table) });
}

const clean = s => (s ?? '').replace(/\[[^\]|]*\|([^\]]*)\]/g, '$1').replace(/\[([^\]]*)\]/g, '$1').replace(/<[^>]*>/g, '').replace(/\s+/g, ' ').trim();

async function build(game) {
  const rules = GAMES[game], patch = await patchOf(game);
  console.log(`${game}: 版本 ${patch}`);
  const table = exportTables(game, patch, [
    { name: 'BaseItemTypes', columns: ['Id', 'Name', rules.classColumn, 'ItemVisualIdentity'] },
    { name: 'ItemVisualIdentity', columns: ['Id', 'DDSFile'] },
    { name: 'ItemClasses', columns: ['Id', 'Name'] },
    { name: 'Words', columns: ['Wordlist', 'Text2'] },
    { name: 'ClientStrings', columns: ['Id', 'Text'] },
    { name: 'GemEffects', columns: ['Id', 'Name'] },
  ]);
  const base = table('BaseItemTypes'), classes = table('ItemClasses').en, words = table('Words'), strings = table('ClientStrings');
  const items = new Map(), uniques = new Map(), untranslated = [], ids = {}, looks = table('ItemVisualIdentity').en;
  base.en.forEach((e, i) => {
    const en = clean(e.Name), zh = clean(base.zh[i].Name);
    if (base.zh[i].Id !== e.Id) throw new Error(`${game}: 繁中與英文表格列序不一致`);
    if (UNUSED.test(e.Name ?? '') || UNUSED.test(base.zh[i].Name ?? '')) return;
    const cls = e[rules.classColumn] == null ? '' : classes[e[rules.classColumn]].Id;
    if (cls === 'HiddenItem' || cls === 'RemovedItem') return;
    if (en === zh && /[a-z]/i.test(en)) untranslated.push(en);
    const key = `${en}\t${zh}\t${cls}`;
    if (!items.has(key)) items.set(key, [en, zh, cls]);
    // 代號 → [英文名稱, 圖檔名]（倉庫的自由格靠圖示辨認）。
    if (TRADED.test(cls) && e.Id.startsWith('Metadata/Items/'))
      ids[e.Id.slice('Metadata/Items/'.length)] = [en, (looks[e.ItemVisualIdentity]?.DDSFile ?? '').split('/').pop().replace(/\.dds$/i, '').toLowerCase()];
  });
  // 變異寶石（震盪之電弧）與原寶石共用基底，名稱在 GemEffects。
  const known = new Set([...items.values()].map(([en]) => en)), gems = table('GemEffects');
  gems.en.forEach((e, i) => {
    const en = clean(e.Name), zh = clean(gems.zh[i].Name);
    if (known.has(en) || UNUSED.test(en) || UNUSED.test(zh)) return;
    items.set(`${en}\t${zh}\tgem`, [en, zh, 'Active Skill Gem']);
  });
  // 傳奇物品名稱：Words 的 6 號字表。
  words.en.forEach((e, i) => {
    if (e.Wordlist !== 6) return;
    const en = clean(e.Text2), zh = clean(words.zh[i].Text2);
    if (UNUSED.test(en) || UNUSED.test(zh)) return;
    uniques.set(`${en}\t${zh}`, [en, zh]);
  });
  const texts = {};
  strings.en.forEach((e, i) => { if (STRINGS.includes(e.Id)) texts[e.Id] = [clean(e.Text), clean(strings.zh[i].Text)]; });

  // 檢查：數量、譯文比例、已知名稱。
  const names = new Map([...items.values()].map(([en, zh]) => [en, zh]));
  if (items.size < rules.minimumItems) throw new Error(`${game}: 只有 ${items.size} 個物品，資料不完整`);
  if (uniques.size < 300) throw new Error(`${game}: 只有 ${uniques.size} 個傳奇名稱，資料不完整`);
  if (untranslated.length > items.size * 0.1) throw new Error(`${game}: ${untranslated.length} 個名稱沒有譯文`);
  for (const [en, zh] of Object.entries(rules.sentinels))
    if (names.get(en) !== zh) throw new Error(`${game}: ${en} 應為 ${zh}，實際是 ${names.get(en)}`);
  for (const id of ['Currency/CurrencyRerollRare', 'Currency/CurrencyModValues', 'Currency/CurrencyAddModToRare'])
    if (!ids[id]) throw new Error(`${game}: 缺少通貨代號 ${id}`);
  if (!texts.GemOnGroundLevel || !texts.QualityItem) throw new Error(`${game}: 缺少標籤格式字串`);

  const body = JSON.stringify({ format: FORMAT, game, patch, items: [...items.values()], uniques: [...uniques.values()], strings: texts, ids })
    .replace(/\],\[/g, '],\n[');
  const file = `names-${game}.json`;
  mkdirSync(out, { recursive: true });
  writeFileSync(path.join(out, file), body + '\n');
  console.log(`${game}: 物品 ${items.size}、傳奇 ${uniques.size}、沒有譯文 ${untranslated.length}`);
  return { patch, file, sha256: createHash('sha256').update(body + '\n').digest('hex'), size: Buffer.byteLength(body + '\n'), items: items.size, uniques: uniques.size };
}

const manifestFile = path.join(out, 'manifest.json');
const manifest = existsSync(manifestFile) ? JSON.parse(readFileSync(manifestFile, 'utf8')) : { games: {} };
const failures = [];
for (const game of Object.keys(GAMES)) {
  if (only && only !== game) continue;
  // 一款遊戲失敗不影響另一款：失敗的那款沿用 manifest 裡的舊版。
  try {
    const entry = await build(game), old = manifest.games[game];
    manifest.games[game] = old?.sha256 === entry.sha256 ? old : { ...entry, built: new Date().toISOString() };
  } catch (e) { failures.push(e); console.error(e.message); }
}
if (!Object.keys(manifest.games).length) process.exit(1);
manifest.format = FORMAT;
writeFileSync(manifestFile, JSON.stringify(manifest, null, 1) + '\n');
if (failures.length) process.exitCode = 1;
