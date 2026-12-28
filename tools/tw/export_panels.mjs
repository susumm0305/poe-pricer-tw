// 匯出 POE2 面板需要的官方表格與詞綴說明（供 panel_texts.py 使用）。
//   node export_panels.mjs <版本> <資料夾>
import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdirSync, readdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
const [, , patch, folder] = process.argv;
mkdirSync(folder, { recursive: true });
writeFileSync(path.join(folder, 'config.json'), JSON.stringify({
  patch, translations: ['English', 'Traditional Chinese'],
  files: [...['stat_descriptions', 'tablet_stat_descriptions', 'map_stat_descriptions'].map(n => `data/statdescriptions/${n}.csd`),
    // 傳聞文字在一個還沒有命名的欄位，直接讀原始表格。
    'data/balance/endgamemaps.datc64', 'data/balance/traditional chinese/endgamemaps.datc64'],
  tables: [
    { name: 'EndgameMaps', columns: ['WorldArea', 'SpecialMapText', 'SpecialMapFlavourText', 'SpecialMapHelpText', 'FlavourText'] },
    { name: 'WorldAreas', columns: ['Id', 'Name'] },
    { name: 'BaseItemTypes', columns: ['Id', 'Name'] },
    { name: 'Expedition2Runes', columns: ['Id', 'ArchnemesisMod', 'Mod'] },
    { name: 'ArchnemesisMods', columns: ['Mod', 'Name'] },
    { name: 'Mods', columns: ['Id', 'Name'] },
    { name: 'ClientStrings', columns: ['Id', 'Text'] },
    { name: 'ClientStrings2', columns: ['Id', 'Text'] },
  ],
}));
execFileSync(process.execPath, [path.join(import.meta.dirname, 'node_modules/pathofexile-dat/dist/cli/run.js')], { cwd: folder, stdio: 'inherit' });
// 上游的詞綴工具以原始路徑讀檔。
for (const name of readdirSync(path.join(folder, 'files')).filter(n => n.includes('@'))) {
  const target = path.join(folder, 'files', name.replaceAll('@', '/'));
  mkdirSync(path.dirname(target), { recursive: true });
  copyFileSync(path.join(folder, 'files', name), target);
}
