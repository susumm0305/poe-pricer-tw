// 移植來源（ExileAppraiser 的褻瀆辨識）有沒有改動：比對每個檔案的 git blob 雜湊與移植時的版本。
//   node watch_desecration.mjs            有改動時結束代碼 2，並列出檔案
//   node watch_desecration.mjs --update   人工看過並同步之後，把目前版本記為新的基準
// 只回報，不會修改辨識程式：資料每次改版都能自動更新，演算法的改動要先確認並補上對照測試。
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const file = path.join(import.meta.dirname, 'upstream-desecration.json'), known = JSON.parse(readFileSync(file, 'utf8'));
const commit = execFileSync('git', ['ls-remote', `https://github.com/${known.repository}`, 'HEAD'], { encoding: 'utf8', timeout: 60000 }).split(/\s/)[0];
const raw = async p => { const r = await fetch(`https://raw.githubusercontent.com/${known.repository}/${commit}/${p}`, { headers: { 'User-Agent': 'poe-tw-data' } }); if (!r.ok && r.status !== 404) throw new Error(`${p}：HTTP ${r.status}`); return r.ok ? Buffer.from(await r.arrayBuffer()) : null; };
const blob = b => (b ? createHash('sha1').update(`blob ${b.length}\0`).update(b).digest('hex') : null);
const now = {}, changed = [];
for (const [p, was] of Object.entries(known.files)) {
  now[p] = blob(await raw(p));
  if (now[p] !== was) changed.push(`${p}${now[p] ? '' : '（已移除或改名）'}`);
}
const version = JSON.parse((await raw('package.json'))?.toString() ?? '{}').version;
if (process.argv.includes('--update')) {
  writeFileSync(file, JSON.stringify({ ...known, commit, version, files: now }, null, 2) + '\n');
  console.log(`基準更新為 ${version}（${commit.slice(0, 9)}）`);
} else if (changed.length) {
  console.log(`ExileAppraiser ${known.version} → ${version}（${commit}）：褻瀆辨識有 ${changed.length} 個檔案改動，移植版可能需要同步。\n`);
  for (const p of changed) console.log(`- ${p}`);
  console.log(`\n比較：https://github.com/${known.repository}/compare/${known.commit}...${commit}`);
  process.exitCode = 2;
} else console.log(`ExileAppraiser ${version}（${commit.slice(0, 9)}）：褻瀆辨識沒有改動`);
