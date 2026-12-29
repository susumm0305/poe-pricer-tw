// 褻瀆詞綴表發佈前的驗證，並把結果寫進 manifest.json 的「desecration」。
//
//   node check_mods.mjs --out <資料夾> --patch <目前的遊戲版本> [--before <上一版資料夾>] [--failed <產生失敗的原因>] [--accept] [--offline] [--summary <檔案>]
//
// <out> 內有 manifest.json 與（產生成功時）desecration-poe2.json；<before> 是頻道上已發佈的版本。
//   1. 自我檢查：格式、數量、範圍、中英文 # 的數目、已知詞綴。
//   2. 對照兩個獨立來源：PoB2（dev 分支的詞綴原始檔）與 ExileAppraiser（tiers.json）。等級、數值範圍要一致。
//   3. 內容與上一版相同時只更新「已確認的遊戲版本」，使用者不必重新下載。
// 沒有通過時：還原上一版的檔案，manifest 標明目前的遊戲版本還沒有可用的資料，程式就不會再用舊資料顯示階級。
// 結束代碼 0：可以發佈；3：沒有通過（manifest 仍要發佈，讓程式知道）。
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { appendFileSync, copyFileSync, existsSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { parseArgs } from 'node:util';

const FORMAT = 2, FILE = 'desecration-poe2.json';
// 兩個來源至少有一個要覆蓋這麼多、並且這麼一致。目前實測：PoB2 100 %、ExileAppraiser 97 %以上（差異見 docs/tw/DESECRATION.md）。
const LEAST_COVERED = 0.8, LEAST_SAME = 0.95;
const SOURCES = {
  pob2: { repository: 'PathOfBuildingCommunity/PathOfBuilding-PoE2', branch: 'dev' },
  exileAppraiser: { repository: 'Hsiung-Shao/exile-appraiser', branch: 'HEAD' },
};

const { values: args } = parseArgs({ options: { out: { type: 'string', default: 'out' }, patch: { type: 'string' }, before: { type: 'string' }, failed: { type: 'string' }, accept: { type: 'boolean' }, offline: { type: 'boolean' }, summary: { type: 'string' } } });
const report = [], say = line => { report.push(line); console.log(line); };
const hash = file => createHash('sha256').update(readFileSync(file)).digest('hex');
const read = file => (existsSync(file) ? JSON.parse(readFileSync(file, 'utf8')) : null);

// ---------------------------------------------------------------- 自我檢查

function selfCheck(data, before) {
  const wrong = [];
  if (data.format !== FORMAT || data.game !== 'poe2') wrong.push(`格式 ${data.format}`);
  if (data.diagnostics.problems.length) wrong.push(`有 ${data.diagnostics.problems.length} 項無法解析：${data.diagnostics.problems.slice(0, 5).join('；')}`);
  if (data.diagnostics.untranslated.length) wrong.push(`${data.diagnostics.untranslated.length} 條沒有繁中文字：${data.diagnostics.untranslated.slice(0, 5).join('、')}`);
  const count = (d, pool) => d.entries.filter(e => e.pool === pool).length;
  for (const [pool, least] of [['normal', 800], ['desecration_exclusive', 120], ['desecration_exclusive_jewel', 15], ['desecration_unique', 60]]) {
    if (count(data, pool) < least) wrong.push(`${pool} 只有 ${count(data, pool)} 條`);
    if (before && count(data, pool) < count(before, pool) * 0.7) wrong.push(`${pool} 從 ${count(before, pool)} 條減少到 ${count(data, pool)} 條`);
  }
  for (const god of ['ulaman', 'amanamu', 'kurgal']) if (data.entries.filter(e => e.gods?.includes(god)).length < 20) wrong.push(`${god} 的專屬詞綴太少`);
  const seen = new Set();
  for (const e of data.entries) {
    const tiers = Object.entries(e.tiers);
    if (seen.has(e.id) || !tiers.length || tiers.some(([p, t]) => !data.profiles[p] || !(t >= 1))) wrong.push(`${e.id} 的階級不正確`);
    seen.add(e.id);
    for (const f of e.parts.flatMap(p => p.forms)) {
      const slots = t => t.split('#').length - 1;
      if (slots(f.en) !== f.ranges.length || slots(f.zh) !== f.ranges.length || f.ranges.some(([a, b]) => !(a <= b))) wrong.push(`${e.id} 的範圍不正確：${f.zh}`);
    }
  }
  // 遊戲一直都有的詞綴：找不到表示欄位的意義變了。
  const life = data.entries.find(e => e.id === 'IncreasedLife1');
  if (life?.parts[0].forms[0].zh !== '+#最大生命' || life.level !== 1) wrong.push('IncreasedLife1 與預期不同');
  return wrong;
}

// ---------------------------------------------------------------- 對照來源

const fetchText = async url => { const r = await fetch(url, { headers: { 'User-Agent': 'poe-tw-data' } }); if (!r.ok) throw new Error(`${r.status} ${url}`); return r.text(); };
const commitOf = ({ repository, branch }) => execFileSync('git', ['ls-remote', `https://github.com/${repository}`, branch === 'HEAD' ? 'HEAD' : `refs/heads/${branch}`], { encoding: 'utf8', timeout: 60000 }).split(/\s/)[0];
const raw = (source, commit, file) => fetchText(`https://raw.githubusercontent.com/${source.repository}/${commit}/${file}`);

// 一段文字裡的數值範圍，排序後比較：「(41-59)% increased …」→ 41~59。
const ranges = text => [...text.matchAll(/\(\s*([+-]?[\d.]+)\s*-\s*([+-]?[\d.]+)\s*\)|[+-]?\d+(?:\.\d+)?/g)].map(m => (m[1] ? [Math.abs(m[1]), Math.abs(m[2])] : [Math.abs(m[0]), Math.abs(m[0])]).sort((a, b) => a - b).join('~')).sort().join(' ');
const shown = e => ranges(e.parts.map(p => { let i = 0; return p.forms[0].en.replaceAll('#', () => { const [a, b] = p.forms[0].ranges[i++]; return a === b ? `${a}` : `(${a}-${b})`; }); }).join('\n'));

async function comparePob2(entries, commit) {
  const rows = new Map();
  for (const file of ['ModItem', 'ModJewel', 'ModVeiled'])
    for (const m of (await raw(SOURCES.pob2, commit, `src/Data/${file}.lua`)).matchAll(/^\s*\["([^"]+)"\] = \{(.*)\},\s*$/gm)) {
      const hashes = m[2].split('tradeHashes = {')[1] ?? '';
      rows.set(m[1], { level: Number(m[2].match(/\blevel = (\d+)/)?.[1]), text: [...hashes.matchAll(/"((?:\\.|[^"\\])*)"/g)].map(q => q[1]).join('\n') });
    }
  const version = (await raw(SOURCES.pob2, commit, 'manifest.xml').catch(() => '')).match(/<Version [^>]*number="([^"]+)"/)?.[1];
  const different = [];
  let compared = 0;
  for (const e of entries) {
    const r = rows.get(e.id);
    if (!r || !r.text) continue;
    compared++;
    if (r.level !== e.level) different.push(`${e.id}：等級 ${e.level}，PoB2 是 ${r.level}`);
    else if (ranges(r.text) !== shown(e)) different.push(`${e.id}：數值 ${shown(e)}，PoB2 是 ${ranges(r.text)}`);
  }
  return { version, compared, different };
}

async function compareExileAppraiser(data, commit) {
  const theirs = JSON.parse(await raw(SOURCES.exileAppraiser, commit, 'data/poe2/desecration/tiers.json'));
  const bases = JSON.parse(await raw(SOURCES.exileAppraiser, commit, 'data/poe2/desecration/base_profiles.json')).profiles;
  const version = JSON.parse(await raw(SOURCES.exileAppraiser, commit, 'package.json').catch(() => '{}')).version;
  const common = Object.keys(data.bases).filter(b => bases[b]), mine = new Map(data.entries.map(e => [e.id, e]));
  const different = [];
  let compared = 0;
  for (const t of theirs.entries) {
    // 它把文字與等級相同的詞綴併成一條：對照時當成一組。
    const group = t.mod_id.split(';').map(id => mine.get(id)).filter(Boolean);
    if (!group.length) { different.push(`${t.mod_id}：官方資料沒有這條`); continue; }
    compared++;
    if (group.some(e => e.level !== t.required_level)) { different.push(`${t.mod_id}：等級不同`); continue; }
    const wrong = common.filter(b => { const his = t.profile_tiers[bases[b]]; return his !== undefined && group.some(e => e.tiers[data.bases[b]] !== undefined) && !group.some(e => e.tiers[data.bases[b]] === his); });
    if (wrong.length) different.push(`${t.mod_id}：${wrong.length} 種底材的階級不同（例如 ${wrong[0]}）`);
  }
  return { version, pob2Commit: theirs.source?.pob2Commit, compared, different };
}

async function crossCheck(data) {
  const results = {};
  for (const [name, compare] of [['pob2', c => comparePob2(data.entries, c)], ['exileAppraiser', c => compareExileAppraiser(data, c)]]) {
    try {
      if (args.offline) throw new Error('離線');
      const commit = commitOf(SOURCES[name]);
      if (!/^[0-9a-f]{40}$/.test(commit)) throw new Error('查不到 commit');
      const { different, compared, ...rest } = await compare(commit);
      results[name] = { commit, ...rest, compared, same: compared - different.length };
      say(`- ${SOURCES[name].repository}@${commit.slice(0, 9)}（${rest.version ?? '版本不明'}）：對照 ${compared} 條，一致 ${compared - different.length}（${(100 * (compared - different.length) / Math.max(1, compared)).toFixed(1)} %）`);
      for (const d of different.slice(0, 12)) say(`  - ${d}`);
      if (different.length > 12) say(`  - …共 ${different.length} 項`);
    } catch (e) {
      results[name] = { error: e.message };
      say(`- ${SOURCES[name].repository}：無法對照（${e.message}）`);
    }
  }
  return results;
}

// ---------------------------------------------------------------- 結論

const manifestFile = path.join(args.out, 'manifest.json'), file = path.join(args.out, FILE);
const manifest = read(manifestFile), old = manifest.desecration ?? null;
const beforeFile = args.before ? path.join(args.before, FILE) : null, before = beforeFile ? read(beforeFile) : null;
say(`## 褻瀆詞綴資料：遊戲版本 ${args.patch}`);
const data = args.failed ? null : read(file);
const wrong = args.failed ? [`產生失敗：${args.failed}`] : data ? selfCheck(data, before) : ['沒有產生資料'];
let sources = {};
// 頻道上的檔案必須就是 manifest 記錄的那一份：上次若在兩個檔案之間中斷，要當成新內容重新發佈。
const whole = before && hash(beforeFile) === old?.sha256;
const unchanged = !wrong.length && whole && before.content === data.content && old.verified;
if (!wrong.length) {
  say(`- 產生 ${data.entries.length} 條、${data.profiles.length} 類底材；內容與已發佈的版本${unchanged ? '相同' : !before ? '無法比較（第一次發佈）' : whole ? '不同' : '無法比較（上次發佈中斷，檔案與紀錄不符）'}`);
  if (before && !unchanged) {
    const was = new Map(before.entries.map(e => [e.id, JSON.stringify({ ...e, tiers: 0 })])), now = new Map(data.entries.map(e => [e.id, JSON.stringify({ ...e, tiers: 0 })]));
    say(`- 新增 ${[...now.keys()].filter(i => !was.has(i)).length}、刪除 ${[...was.keys()].filter(i => !now.has(i)).length}、文字或數值改變 ${[...now].filter(([i, t]) => was.has(i) && was.get(i) !== t).length}`);
  }
  // map：換界石；breach_desecration：創世樹的飾品。其他的是遊戲新增的，要由人決定是否支援。
  const unknown = Object.entries(data.diagnostics.left ?? {}).filter(([t]) => !['map', 'breach_desecration'].includes(t));
  if (unknown.length) say(`- ⚠️ 有新的褻瀆詞綴類別沒有收錄：${unknown.map(([t, n]) => `${t} ${n} 條`).join('、')}`);
  sources = await crossCheck(data);
  const agrees = s => s.compared >= data.entries.length * LEAST_COVERED && s.same >= s.compared * LEAST_SAME;
  // 內容沒變時，上一版已經驗證過；來源暫時連不上不影響。
  if (!unchanged && !Object.values(sources).some(agrees)) {
    if (args.accept) say('- 沒有來源可以佐證，由維護者手動接受');
    else wrong.push('沒有獨立來源可以佐證（PoB2 與 ExileAppraiser 可能還沒跟上這次改版），下次排程自動重試');
  }
}

if (wrong.length) {
  for (const w of wrong) say(`- ❌ ${w}`);
  // 不發佈沒有通過的資料：頻道上的檔案保持上一版。
  if (beforeFile && existsSync(beforeFile)) copyFileSync(beforeFile, file); else rmSync(file, { force: true });
  // 這個遊戲版本先前已經確認過：這次只是暫時失敗，結論不變。
  const settled = old?.checked === args.patch;
  if (old && !settled) manifest.desecration = { ...old, checked: args.patch, verified: false, reason: wrong[0].slice(0, 200) };
  say(!old ? '- 還沒有任何可用的版本' : settled ? `- 沿用 ${old.patch} 的檔案，先前對 ${args.patch} 的結論不變` : `- 沿用 ${old.patch} 的檔案；程式在新版遊戲中不會用它顯示階級`);
} else if (unchanged) {
  copyFileSync(beforeFile, file);
  // 遊戲版本也沒變就完全不動，頻道不會因為來源多了一個 commit 而一直更新。
  if (old.checked !== args.patch) manifest.desecration = { ...old, checked: args.patch, verified: true, sources: Object.values(sources).some(s => s.compared) ? sources : old.sources };
  say('- ✅ 內容沒有改變，只更新已確認的遊戲版本');
} else {
  manifest.desecration = { format: FORMAT, patch: data.patch, file: FILE, sha256: hash(file), size: readFileSync(file).length, content: data.content, generator: data.generator, entries: data.entries.length, checked: args.patch, verified: true, sources, built: new Date().toISOString() };
  say('- ✅ 通過驗證');
}
writeFileSync(manifestFile, JSON.stringify(manifest, null, 1) + '\n');
if (args.summary) appendFileSync(args.summary, report.join('\n') + '\n');
process.exitCode = wrong.length ? 3 : 0;
