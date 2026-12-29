"""靈魂之井（褻瀆三選一）的合成畫面：從詞綴表隨機抽三條同一種底材骰得出、同為前綴或同為後綴的詞綴，依真實截圖量到的比例畫出面板。

    python make_wells.py --data ../../data/tw --font NotoSansCJKtc-Regular.otf --out scenes [--count 20] [--seed 1]

  poe2-well、poe2-well-en  面板（繁中、英文）：不同解析度與介面縮放、折行、混合詞綴，旁邊可能有背包文字與物品說明視窗
  poe2-notwell             沒有面板，但有長得很像的東西：物品說明視窗的詞綴、對話框的「確認」
比例（以選項文字的字高計）量自真實截圖：標題到按鈕 30.1，三個選項的中心距按鈕是它的 .428、.278、.126，行距 1.5，內框寬 28。
"""
import argparse, json, pathlib, random, re

import numpy as np
from PIL import Image, ImageDraw, ImageFont

SIZES = [(2560, 1440), (1920, 1080), (3440, 1440), (2560, 1600), (3840, 2160), (1600, 900)]


def value(rng, low, high):
    if low % 1 == 0 and high % 1 == 0:
        return str(rng.randint(int(low), int(high)))
    return f"{rng.uniform(low, high):.2f}".rstrip("0").rstrip(".")


def written(rng, part, chinese):
    """遊戲顯示的文字；英文客戶端用小型大寫字，看起來全是大寫。"""
    form = part["forms"][0]
    numbers = iter([value(rng, *r) for r in form.get("zhRanges", form["ranges"])] if chinese else [value(rng, *r) for r in form["ranges"]])
    text = re.sub("#", lambda _: next(numbers), form["zh" if chinese else "en"])
    return text if chinese else text.upper()


def wrap(text, font, width, chinese):
    lines = []
    for paragraph in text.split("\n"):
        pieces = list(paragraph) if chinese else re.findall(r"\S+\s*", paragraph)
        line = ""
        for piece in pieces:
            if line and font.getlength(line + piece.rstrip()) > width:
                lines.append(line.rstrip())
                line = ""
            line += piece
        lines.append(line.rstrip())
    return lines


class Canvas:
    def __init__(self, rng, fontfile):
        self.rng, self.fontfile = rng, fontfile
        self.w, self.h = rng.choice(SIZES)
        n = np.random.RandomState(rng.randrange(1 << 30))
        tint = rng.choice([(18, 38, 10), (40, 34, 28), (12, 14, 22)])
        noise = Image.fromarray((n.rand(self.h // 40, self.w // 40) * 255).astype("uint8")).resize((self.w, self.h), Image.BICUBIC)
        a = np.asarray(noise).astype(float)[..., None] / 255 * np.array(tint) * 2.6 + n.normal(0, 3, (self.h, self.w, 1))
        self.image = Image.fromarray(a.clip(0, 255).astype("uint8"))
        self.draw = ImageDraw.Draw(self.image)
        self.n = n

    def font(self, px):
        return ImageFont.truetype(self.fontfile, max(8, round(px)))

    def box(self, x0, y0, x1, y1, colour, edge=None):
        """深色、有紋理的底。"""
        x0, y0, x1, y1 = (int(v) for v in (x0, y0, x1, y1))
        shade = self.n.rand(max(1, (y1 - y0) // 6), max(1, (x1 - x0) // 30)) * 14
        part = np.asarray(Image.fromarray(shade.astype("uint8")).resize((max(1, x1 - x0), max(1, y1 - y0)), Image.BICUBIC)).astype(float)[..., None] + np.array(colour)
        self.image.paste(Image.fromarray(part.clip(0, 255).astype("uint8")), (x0, y0))
        if edge:
            self.draw.rectangle((x0, y0, x1, y1), outline=edge, width=max(1, (y1 - y0) // 120))

    def text(self, x, y, text, px, colour, underline=False):
        font = self.font(px)
        self.draw.text((x, y), text, font=font, fill=colour, anchor="mm")
        # 遊戲在關鍵字下面畫底線。
        if underline and len(text) > 5:
            width = font.getlength(text)
            a, b = sorted(self.rng.sample(range(1, len(text) + 1), 2))
            left = x - width / 2
            self.draw.line((left + font.getlength(text[:a]), y + px * .62, left + font.getlength(text[:b]), y + px * .62), fill=colour, width=max(1, round(px / 16)))


def tooltip(c, table, x, y, em, chinese, headers):
    """物品說明視窗：名稱、屬性、需求與四到六條詞綴，進階格式每條上方有標頭。"""
    rng = c.rng
    rows = [("荊棘 之握" if chinese else "DOOM GRIP", (255, 255, 119)), ("護甲值: 103" if chinese else "ARMOUR: 103", (150, 150, 150)), ("需求: 等級 70" if chinese else "REQUIRES: LEVEL 70", (150, 150, 150))]
    for e in rng.sample(table["entries"], rng.randint(4, 6)):
        if headers:
            rows.append(("後綴詞綴（階級：3）" if chinese else "SUFFIX MODIFIER (TIER: 3)", (110, 110, 110)))
        rows += [(written(rng, p, chinese).replace("\n", " "), (136, 136, 255)) for p in e["parts"]]
    width = max(c.font(em * .9).getlength(t) for t, _ in rows) + em * 2
    x = min(max(x, 0), max(0, c.w - width))
    c.box(x, y, x + width, y + em * 1.4 * (len(rows) + 1), (6, 6, 8), (120, 96, 58))
    for i, (t, colour) in enumerate(rows):
        c.text(x + width / 2, y + em * 1.4 * (i + 1), t, em * .9, colour)
    return y + em * 1.4 * (len(rows) + 1), x + width / 2


def item(c, rng, x, middle, cell, heights):
    """物品格與裡面的物品：高度依官方物品圖量到的比例（1 格 .75–.96、2 格 1.3–1.95、3 格 2.51–2.96、4 格 3.76–3.97）。"""
    red = rng.random() < .15
    # 格子外圍是不透明的金屬框，內側一圈黃綠色的光。
    c.box(x - cell * 1.42, middle - cell * 2.38, x + cell * 1.42, middle + cell * 2.38, (52, 50, 44))
    c.draw.rectangle((x - cell * 1.08, middle - cell * 2.08, x + cell * 1.08, middle + cell * 2.08), fill=(14, 15, 13), outline=(150, 190, 30), width=max(1, round(cell / 16)))
    c.box(x - cell, middle - cell * 2, x + cell, middle + cell * 2, (50, 10, 12) if red else (12, 12, 50))
    if not heights:
        return
    h = rng.choice(heights)
    tall = {1: (.75, .96), 2: (1.3, 1.95), 3: (2.51, 2.96), 4: (3.76, 3.97)}[h]
    tall, wide = rng.uniform(*tall) * cell, (rng.uniform(.5, .85) if h in (1, 4) and rng.random() < .5 else rng.uniform(1.2, 1.8)) * cell
    tone = rng.choice([(120, 118, 112), (92, 66, 44), (60, 120, 70), (150, 120, 60), (40, 38, 36)])
    for k in range(9):
        y0 = middle - tall / 2 + tall * k / 9
        w = wide * rng.uniform(.55, 1) / 2
        c.draw.rectangle((x - w, y0, x + w, y0 + tall / 9), fill=tuple(max(0, v + rng.randint(-25, 25)) for v in tone))


def well(rng, table, by_profile, fontfile, chinese):
    c = Canvas(rng, fontfile)
    em = c.h / 62 * rng.uniform(.88, 1.15)
    # 遊戲的三個選項同為前綴或同為後綴。
    profile, kind = rng.choice([(p, k) for p, es in by_profile.items() for k in ("Prefix", "Suffix", "Unique") if sum(e["type"] == k for e in es) >= 3])
    options, truth = [], []
    for e in rng.sample([e for e in by_profile[profile] if e["type"] == kind], 3):
        texts = [written(rng, p, chinese) for p in e["parts"]]
        options.append([line for t in texts for line in wrap(t, c.font(em), em * 27, chinese)])
        truth.append(dict(id=e["id"], tier=e["tiers"][str(profile)], texts=texts))
    x = c.w * rng.uniform(.3, .42) if c.w / c.h < 2 else c.w * rng.uniform(.36, .46)
    # 三行以內每格一樣高；更多行時面板跟著變高（這種情形沒有真實截圖）。
    heights = [(4.55 + max(0, len(o) - 3) * 1.5) * em for o in options]
    top = min(c.h * rng.uniform(.2, .24), c.h - em * 24 - sum(heights))
    gold = (222, 196, 128)
    c.box(x - em * 6, top - em * 1.4, x + em * 6, top + em * 1.4, gold)
    c.text(x, top, "靈魂之井" if chinese else "THE WELL OF SOULS", em * (1.9 if chinese else 1.25), (30, 22, 12))
    item(c, rng, x, top + em * 30.1 * .261, em * 30.1 * .39 / 4, table["profiles"][profile].get("heights"))
    first = top + em * (17.2 - 4.55 / 2)
    c.box(x - em * 14.5, first, x + em * 14.5, first + sum(heights), (14, 16, 12), (70, 66, 54))
    colour = tuple(v + rng.randint(-14, 14) for v in (160, 176, 134))
    y = first
    for option, height in zip(options, heights):
        for i, line in enumerate(option):
            c.text(x, y + height / 2 + (i - (len(option) - 1) / 2) * em * 1.5, line, em, colour, underline=True)
        y += height
    y += em * (3.8 - 4.55 / 2)
    c.box(x - em * 4.6, y - em, x + em * 4.6, y + em, (30, 30, 30), (110, 110, 110))
    c.text(x, y, "確認" if chinese else "CONFIRM", em, (225, 225, 225))
    if rng.random() < .5:
        for i, t in enumerate(["背包", "6,836", "商城道具", "地圖目標", "01:16"]):
            c.text(c.w * .86 + rng.uniform(-60, 60), c.h * (.05 + .18 * i), t, em * rng.uniform(.8, 1.2), (190, 180, 150))
    if rng.random() < .35:
        tooltip(c, table, x + em * rng.uniform(19, 26), c.h * rng.uniform(.1, .35), em, chinese, rng.random() < .5)
    return c.image, dict(chinese=chinese, profile=profile, options=truth)


def notwell(rng, table, fontfile, chinese):
    c = Canvas(rng, fontfile)
    em = c.h / 62 * rng.uniform(.88, 1.15)
    bottom, x = tooltip(c, table, c.w * rng.uniform(.2, .6), c.h * rng.uniform(.05, .3), em, chinese, rng.random() < .5)
    # 對話框的按鈕剛好在說明視窗正下方。
    if rng.random() < .7:
        y = min(bottom + em * rng.uniform(1.5, 4), c.h - em)
        c.box(x - em * 4.6, y - em, x + em * 4.6, y + em, (30, 30, 30), (110, 110, 110))
        c.text(x, y, "確認" if chinese else "CONFIRM", em, (225, 225, 225))
    if rng.random() < .3:
        tooltip(c, table, c.w * .02, c.h * .1, em, chinese, True)
    return c.image, dict(chinese=chinese, options=[])


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--data", type=pathlib.Path, required=True)
    p.add_argument("--font", required=True)
    p.add_argument("--out", type=pathlib.Path, required=True)
    p.add_argument("--count", type=int, default=20)
    p.add_argument("--seed", type=int, default=1)
    a = p.parse_args()
    table = json.loads((a.data / "desecration-poe2.json").read_text(encoding="utf-8"))
    by_profile = {}
    for e in table["entries"]:
        for profile in e["tiers"]:
            by_profile.setdefault(int(profile), []).append(e)
    for name in ("poe2-well", "poe2-well-en", "poe2-notwell"):
        folder = a.out / name
        folder.mkdir(parents=True, exist_ok=True)
        for i in range(a.count):
            rng = random.Random(f"{a.seed}/{name}/{i}")
            image, truth = notwell(rng, table, a.font, i % 3 != 2) if name.endswith("notwell") else well(rng, table, by_profile, a.font, not name.endswith("-en"))
            image.save(folder / f"{i:02}.png", compress_level=1)
            (folder / f"{i:02}.json").write_text(json.dumps(dict(game="poe2", well=truth), ensure_ascii=False), encoding="utf-8")
        print(folder, a.count)


if __name__ == "__main__":
    main()
