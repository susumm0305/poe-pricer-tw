// 資料更新出錯時的行為：沒有通過驗證的資料不會發佈，上一版保持有效，manifest 說明目前的狀態。
//   node --test tools/tw/check_mods.test.mjs
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';

const HERE = import.meta.dirname, FILE = 'desecration-poe2.json', shipped = JSON.parse(readFileSync(path.join(HERE, '../../data/tw', FILE), 'utf8'));
const sha = text => createHash('sha256').update(text).digest('hex');

// 頻道上已發佈的版本與這次產生的結果；change 修改這次的內容。
function channel({ change, published = true, patch = '1.0.1.2.2' } = {}) {
  const root = mkdtempSync(path.join(os.tmpdir(), 'mods-')), out = path.join(root, 'out'), before = path.join(root, 'before');
  mkdirSync(out); mkdirSync(before);
  const old = JSON.stringify(shipped) + '\n', next = structuredClone(shipped);
  next.patch = patch;
  if (change) { change(next); next.content = sha(JSON.stringify([next.profiles, next.bases, next.entries])); }
  if (published) writeFileSync(path.join(before, FILE), old);
  writeFileSync(path.join(out, FILE), JSON.stringify(next) + '\n');
  writeFileSync(path.join(out, 'manifest.json'), JSON.stringify({ format: 1, games: {}, ...(published ? { desecration: { format: 1, patch: shipped.patch, file: FILE, sha256: sha(old), content: shipped.content, checked: shipped.patch, verified: true, sources: { pob2: { commit: 'x' } } } } : {}) }));
  return {
    old, out,
    check(...args) {
      const run = spawnSync(process.execPath, [path.join(HERE, 'check_mods.mjs'), '--out', out, '--before', before, '--patch', patch, '--offline', ...args], { encoding: 'utf8' });
      const file = path.join(out, FILE);
      return { code: run.status, text: run.stdout + run.stderr, file: existsSync(file) ? readFileSync(file, 'utf8') : null, state: JSON.parse(readFileSync(path.join(out, 'manifest.json'), 'utf8')).desecration, clean: () => rmSync(root, { recursive: true, force: true }) };
    },
  };
}

test('內容沒變：只更新已確認的遊戲版本，檔案保持原樣', () => {
  const c = channel({ patch: '1.0.1.3' }), r = c.check();
  assert.equal(r.code, 0, r.text);
  assert.equal(r.file, c.old);
  assert.equal(r.state.checked, '1.0.1.3');
  assert.equal(r.state.verified, true);
  r.clean();
});

test('數值改變而沒有來源可以佐證：不發佈，新版遊戲標示為沒有可用資料', () => {
  const c = channel({ patch: '1.1.0', change: d => { for (const e of d.entries.slice(0, 400)) for (const p of e.parts) for (const f of p.forms) f.ranges = f.ranges.map(([a, b]) => [a + 1, b + 5]); } }), r = c.check();
  assert.equal(r.code, 3);
  assert.equal(r.file, c.old);
  assert.equal(r.state.verified, false);
  assert.equal(r.state.checked, '1.1.0');
  assert.match(r.state.reason, /佐證/);
  assert.match(r.text, /文字或數值改變 \d+/);
  r.clean();
});

test('上次只上傳了資料檔就中斷：不會把舊的紀錄標成新版已驗證，而是重新發佈', () => {
  const newer = d => { d.entries[0].level += 1; };
  const c = channel({ patch: '1.1.0', change: newer });
  writeFileSync(path.join(c.out, '../before', FILE), readFileSync(path.join(c.out, FILE))); // 頻道上已經是新檔，manifest 還是舊的
  const failed = c.check();
  assert.equal(failed.code, 3);
  assert.equal(failed.state.verified, false);
  failed.clean();
  const d = channel({ patch: '1.1.0', change: newer });
  writeFileSync(path.join(d.out, '../before', FILE), readFileSync(path.join(d.out, FILE)));
  const r = d.check('--accept');
  assert.equal(r.code, 0, r.text);
  assert.equal(r.state.patch, '1.1.0');
  assert.equal(r.state.sha256, sha(r.file));
  r.clean();
});

test('維護者確認後可以手動接受', () => {
  const c = channel({ patch: '1.1.0', change: d => { d.entries[0].level += 1; } }), r = c.check('--accept');
  assert.equal(r.code, 0, r.text);
  assert.equal(r.state.patch, '1.1.0');
  assert.equal(r.state.sha256, sha(r.file));
  r.clean();
});

for (const [name, change] of [
  ['沒有繁中文字', d => { d.entries[5].parts[0].forms[0].zh = ''; d.diagnostics.untranslated = [d.entries[5].id]; }],
  ['刪除的詞綴太多', d => { d.entries = d.entries.filter((e, i) => e.pool !== 'desecration_exclusive' || i % 2); }],
  ['範圍與文字的數目不符', d => { d.entries[9].parts[0].forms[0].ranges = []; d.entries[9].parts[0].forms[0].zh = '+#最大生命'; }],
  ['有看不懂的數值格式', d => { d.diagnostics.problems = ['不認得的數值格式 divide_by_seven']; }],
  ['格式改變', d => { d.format = 99; }],
])
  test(`${name}：即使手動接受也不發佈`, () => {
    const c = channel({ patch: '1.1.0', change }), r = c.check('--accept');
    assert.equal(r.code, 3, r.text);
    assert.equal(r.file, c.old);
    assert.equal(r.state.verified, false);
    r.clean();
  });

test('產生失敗：沿用上一版並記錄原因；同一個遊戲版本下次成功就恢復', () => {
  const c = channel({ patch: '1.1.0' }), r = c.check('--failed', '下載中斷');
  assert.equal(r.code, 3);
  assert.equal(r.file, c.old);
  assert.match(r.state.reason, /下載中斷/);
  r.clean();
});

test('已確認過的遊戲版本這次暫時失敗：結論不變', () => {
  const c = channel(), r = c.check('--failed', '下載中斷');
  assert.equal(r.code, 3);
  assert.equal(r.state.verified, true);
  assert.equal(r.state.reason, undefined);
  r.clean();
});

test('第一次發佈而沒有來源可以佐證：不發佈', () => {
  const r = channel({ published: false }).check();
  assert.equal(r.code, 3);
  assert.equal(r.file, null);
  assert.equal(r.state, undefined);
  r.clean();
});
