"""介面文字：由「鍵 = 文字」清單（⏎ 代表換行）產生或補充 resx，並檢查每個鍵與 {0} 參數都齊全。

  python3 tools/tw/language.py check                    檢查 zh-Hant 與英文是否一致
  python3 tools/tw/language.py merge <清單> <檔名.resx>  寫入（新增或取代）
"""
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from xml.sax.saxutils import escape

FOLDER = Path(__file__).resolve().parents[2] / "src/Poe2Pricer.Core/Languages"


def read(file):
    return {d.get("name"): d.find("value").text or "" for d in ET.parse(file).getroot().findall("data")}


def merge(listing, target):
    texts = {}
    for line in Path(listing).read_text(encoding="utf-8").splitlines():
        if " = " in line:
            key, value = line.split(" = ", 1)
            texts[key] = value.replace("⏎", "\n")
    source = target if target.exists() else FOLDER / "Strings.resx"
    raw = source.read_bytes().decode("utf-8-sig")
    text = raw.replace("\r\n", "\n")
    if not target.exists():
        text = re.sub(r"\s*<data name=.*?</data>", "", text, flags=re.S)
    for key, value in texts.items():
        entry = f'  <data name="{key}" xml:space="preserve">\n    <value>{escape(value)}</value>\n  </data>\n'
        found = re.compile(rf'  <data name="{re.escape(key)}".*?</data>\n', re.S)
        text = found.sub(lambda _: entry, text, count=1) if found.search(text) else text.replace("</root>", entry + "</root>")
    target.write_bytes(text.replace("\n", "\r\n" if "\r\n" in raw else "\n").encode("utf-8"))


def check():
    english, chinese = read(FOLDER / "Strings.resx"), read(FOLDER / "Strings.zh-Hant.resx")
    wrong = [f"缺少：{k}" for k in english.keys() - chinese.keys()] + [f"多餘：{k}" for k in chinese.keys() - english.keys()]
    for key in english.keys() & chinese.keys():
        a, b = (sorted(set(re.findall(r"\{\d", t[key]))) for t in (english, chinese))
        if a != b:
            wrong.append(f"參數不同：{key} {a} {b}")
    print("\n".join(wrong) or f"介面文字 {len(chinese)} 筆，與英文一致")
    return 1 if wrong else 0


if __name__ == "__main__":
    if sys.argv[1:2] == ["merge"]:
        merge(sys.argv[2], FOLDER / sys.argv[3])
    sys.exit(check())
