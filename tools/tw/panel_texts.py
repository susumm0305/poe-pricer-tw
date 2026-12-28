"""POE2 面板用的官方繁中文字：換界石與碑牌的詞綴、碑牌種類、島嶼傳聞、探險符文、說明視窗的固定字樣。

  node tools/tw/export_panels.mjs <版本> <工作資料夾>
  python3 tools/tw/panel_texts.py <工作資料夾>

詞綴清單本身是上游的（data/waystones/mods.json、data/tablets/mods.json），這裡只依 stat 代號補上繁中，
寫到獨立的 data/tw/panels-poe2.json，合併上游更新時不會衝突。缺少任何一筆就以錯誤結束。
"""
import json
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import rune_data  # noqa: E402
import waystone_mods as wm  # noqa: E402

CHINESE = "Traditional Chinese"
CSDS = [f"data/statdescriptions/{n}.csd" for n in ("tablet_stat_descriptions", "map_stat_descriptions", "stat_descriptions")]
STRINGS = {
    "revives": "NumberOfPortalsPerWaystone", "itemRarity": "ItemDisplayMapItemRarity", "packSize": "ItemDisplayMapPack", "monsterRarity": "ItemDisplayMapMonsterRarity",
    "effectiveness": "ItemDisplayMapMonsterEffectiveness", "dropChance": "ItemDisplayMapWaystoneDropChance", "monsterLevel": "RitualStoneLevel",
    "corrupted": "ItemPopupCorrupted", "unidentified": "ItemPopupUnidentified", "usedInDevice": "ItemDescriptionMap", "usedInTablet": "ItemDescriptionPrecursorTablet",
    "prefix": "UnifiedCraftingCategoryPrefix", "suffix": "UnifiedCraftingCategorySuffix", "favours": "RitualRewardWindowTitle",
}


def strings_of(raw, column=227):
    """傳聞文字的欄位在公開的表格結構裡沒有名稱；欄位位置以已知的一句核對。"""
    rows = struct.unpack("<I", raw[:4])[0]
    data = raw.index(b"\xbb" * 8, 4)
    width = (data - 4) // rows
    texts = []
    for r in range(rows):
        at = data + struct.unpack("<Q", raw[4 + r * width + column:4 + r * width + column + 8])[0]
        end = at
        while raw[end:end + 2] not in (b"\0\0", b""):
            end += 2
        texts.append(raw[at:end].decode("utf-16le", "replace"))
    return texts


def main():
    work = Path(sys.argv[1])
    table = lambda name, language="English": json.loads((work / "tables" / language / f"{name}.json").read_text(encoding="utf-8"))
    described = [(wm.descriptions(str(work), csd), wm.descriptions(str(work), csd, language=CHINESE)) for csd in CSDS]
    missing = []

    def line(entry, order):
        """同一個 stat、同一個分支的英文與繁中；英文必須與上游清單相同。"""
        values = (entry.get("min", 1), entry.get("max", 1))
        for english, chinese in (described[i] for i in order):
            if entry["stat"] not in english or entry["stat"] not in chinese:
                continue
            for (condition, template, flags), (_, zh, zh_flags) in zip(english[entry["stat"]], chinese[entry["stat"]]):
                for low, high in (values, (-values[1], -values[0])):
                    if wm.render(template, flags, low, high)[0] == entry["text"]:
                        return wm.render(zh, zh_flags, low, high)[0]
        missing.append(entry["text"])

    waystones = json.loads((ROOT / "data/waystones/mods.json").read_text(encoding="utf-8"))
    tablets = json.loads((ROOT / "data/tablets/mods.json").read_text(encoding="utf-8"))
    mods = {l["text"]: line(l, (2, 1, 0)) for m in waystones["mods"] for l in m["lines"]}
    tablet_mods = {l["text"]: line(l, (0, 1, 2)) for m in tablets["mods"] for l in m["lines"]}

    names = {b["Id"]: b["Name"] for b in table("BaseItemTypes", CHINESE)}
    kinds = {k["name"]: names[k["id"]] for k in tablets["kinds"]}
    # 固定屬性沒有代號：以英文原句在官方說明裡找到同一筆。繁中不一定照英文分行，所以記成「繁中一行 → 英文幾行」。
    wanted, implicits = {t for k in tablets["kinds"] for t in k["implicit"]}, {}
    for english, chinese in described:
        for stat, entries in english.items():
            for (conditions, template, flags), (_, zh, zh_flags) in zip(entries, chinese.get(stat, [])):
                parts = [p.strip() for p in wm.render(template, flags, 2, 9)[0].split("\\n")]
                if len(parts) < 2 or not wanted.issuperset(parts):
                    continue
                zh_parts = [p.strip() for p in wm.render(zh, zh_flags, 2, 9)[0].split("\\n")]
                implicits.update(zip(zh_parts, [[p] for p in parts]) if len(zh_parts) == len(parts) else [("".join(zh_parts), parts)])
    missing += wanted - {p for parts in implicits.values() for p in parts}

    texts = [strings_of((work / f"files/data/balance/{folder}endgamemaps.datc64").read_bytes()) for folder in ("", "traditional chinese/")]
    if "Sulphite!" not in texts[0]:
        raise SystemExit("傳聞文字的欄位位置改變了：請更新 strings_of 的 column")
    maps, areas = table("EndgameMaps"), table("WorldAreas", CHINESE)
    rumours = [[en, zh, areas[maps[i]["WorldArea"]]["Name"]] for i, (en, zh) in enumerate(zip(*texts)) if en]

    archnemesis = {i: r["Mod"] for i, r in enumerate(table("ArchnemesisMods"))}
    lines = {i: r["Name"] for i, r in enumerate(table("Mods", CHINESE))}
    runes = {}
    for r in table("Expedition2Runes"):
        if r["Mod"] is not None:
            name, *effect = rune_data.plain(lines[archnemesis[r["ArchnemesisMod"]]])
            runes[r["Id"]] = {"name": name, "effect": effect}

    chinese = {r["Id"]: r["Text"] for r in table("ClientStrings", CHINESE)}
    second = {r["Id"]: r["Text"] for r in table("ClientStrings2", CHINESE)}
    labels = {key: " ".join(rune_data.plain(chinese[name])) for key, name in STRINGS.items()}
    labels["islandRumours"] = second["EndgameExpeditionClueTitle"]
    if missing:
        raise SystemExit("沒有繁中文字：\n" + "\n".join(sorted(set(missing))))
    target = ROOT / "data/tw/panels-poe2.json"
    target.write_text(json.dumps({"source": "Grinding Gear Games, Path of Exile 2（tools/tw/panel_texts.py）", "labels": labels, "waystones": mods, "tablets": tablet_mods,
                                  "kinds": kinds, "implicits": implicits, "rumours": rumours, "runes": runes}, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"換界石詞綴 {len(mods)}、碑牌詞綴 {len(tablet_mods)}、碑牌種類 {len(kinds)}、固定屬性 {len(implicits)}、傳聞 {len(rumours)}、符文 {len(runes)}")


if __name__ == "__main__":
    main()
