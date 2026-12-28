"""產生離線驗收用的合成畫面：以官方繁中名稱與遊戲使用的字型（Noto Sans CJK TC）畫出地面標籤。

    python make_scenes.py --data ../../data/tw --priced ../../tests/fixtures/priced-names.json --font NotoSansCJKtc-Regular.otf --out scenes [--count 6] [--seed 1]

每張畫面附一份真值 JSON：標籤文字、英文名稱（非物品為 null）、數量、外框、字高。
這些畫面只能驗證程式核心，不能代替真實遊戲畫面。
"""
import argparse, json, pathlib, random

import numpy as np
from PIL import Image, ImageDraw, ImageFont

W, H = 2560, 1440
GEAR = {"Body Armour", "Helmet", "Gloves", "Boots", "Bow", "Ring", "Amulet", "Belt", "Shield", "Wand", "Staff"}
STYLES = [  # 文字色、底色、底色不透明度、框線色
    ((170, 158, 130), (0, 0, 0), 200, None), ((255, 255, 255), (240, 90, 35), 255, (255, 255, 255)), ((0, 0, 0), (213, 159, 0), 255, (0, 0, 0)),
    ((255, 0, 0), (255, 255, 255), 255, (255, 0, 0)), ((27, 162, 155), (20, 20, 0), 200, (27, 162, 155)), ((200, 0, 255), (30, 0, 50), 220, (200, 0, 255)),
    ((170, 230, 230), (0, 0, 0), 180, None), ((0, 240, 190), (6, 0, 60), 255, (0, 240, 190)), ((210, 178, 135), (0, 0, 0), 170, None),
    ((136, 136, 255), (0, 0, 0), 190, None), ((255, 255, 119), (0, 0, 0), 190, None), ((175, 96, 37), (0, 0, 0), 210, (175, 96, 37))]
RARE = "暴風黯影鮮血骸骨烈焰寒霜荊棘墓穴狂怒夢魘之握之觸之殼之冠護符斗篷行者纏繞"


def names(data, priced):
    """priced：市場上有價格的英文名稱；只有它們算進涵蓋率的母體。"""
    j = json.loads(data.read_text(encoding="utf-8"))
    shown = {}
    for en, zh, cls in j["items"]:
        shown.setdefault(zh, set()).add(en)
    for en, zh in j["uniques"]:
        shown.setdefault(zh, set()).add(en)
    items = [(zh, en) for en, zh, cls in j["items"] if en in priced and len(shown[zh]) == 1]
    gear = [zh for en, zh, cls in j["items"] if cls in GEAR]
    return items, gear


def ground(rng):
    n = np.random.RandomState(rng.randrange(1 << 30))
    base = Image.fromarray((n.rand(45, 80, 3) * [95, 80, 65]).astype("uint8")).resize((W, H), Image.BICUBIC)
    fine = Image.fromarray((n.rand(360, 640) * 60).astype("uint8")).resize((W, H), Image.BILINEAR).convert("RGB")
    a = np.asarray(base).astype(float) * .8 + np.asarray(fine).astype(float) * .5 + n.normal(0, 5, (H, W, 1))
    return Image.fromarray(a.clip(0, 255).astype("uint8"))


def plate(canvas, x, y, text, px, font, style):
    fg, bg, alpha, border = style
    w, h = int(font.getlength(text) + px * .9), int(px * 1.4)
    area = np.asarray(canvas.crop((x, y, x + w, y + h))).astype(float)
    canvas.paste(Image.fromarray((area * (1 - alpha / 255) + np.array(bg) * (alpha / 255)).astype("uint8")), (x, y))
    d = ImageDraw.Draw(canvas)
    if border:
        d.rectangle((x, y, x + w - 1, y + h - 1), outline=border, width=max(1, px // 16))
    d.text((x + px * .45, y + (h - px * 1.448) / 2), text, font=font, fill=fg)
    return w, h


def pick(rng, items, gear):
    """(文字, 英文名稱或 None, 數量)"""
    r = rng.random()
    if r < .12:
        return "".join(rng.sample(RARE, 4)), None, 1
    if r < .2:
        return "精良的 " + rng.choice(gear) if rng.random() < .5 else rng.choice(gear), None, 1
    if r < .24:
        return f"{rng.randrange(20, 4000)} 金幣", None, 1
    zh, en = rng.choice(items)
    if rng.random() < .25:
        n = rng.choice([2, 3, 5, 7, 10, 12, 20, 40])
        return (f"{n}x {zh}" if rng.random() < .5 else f"{zh} x{n}"), en, n
    return zh, en, 1


def scene(rng, items, gear, fonts, dense):
    canvas, truth = ground(rng), []

    def put(x, y, px, right=W):
        text, en, n = pick(rng, items, gear)
        style = rng.choice(STYLES)
        w, h = int(fonts[px].getlength(text) + px * .9), int(px * 1.4)
        if x + w > right or y + h > H:
            return None
        plate(canvas, x, y, text, px, fonts[px], style)
        truth.append(dict(text=text, english=en, count=n, x=x, y=y, w=w, h=h, px=px))
        return w, h

    if dense:
        px = rng.choice([18, 20, 24, 28, 32])
        for column in range(5):
            y = rng.randrange(20, 200)
            centre = 280 + column * 500
            for _ in range(rng.randrange(8, 20)):
                x = centre - rng.randrange(80, 180)
                size = None
                for _ in range(2 if rng.random() < .25 else 1):
                    # 遊戲會把標籤排開，不會互相覆蓋：一列不超出自己的欄。
                    done = put(x, y, px, centre + 300)
                    if done:
                        x, size = x + done[0], done
                y += size[1] if size else 0
    else:
        for _ in range(38):
            px = rng.choice([18, 20, 22, 24, 28, 32, 36])
            for _ in range(60):
                x, y = rng.randrange(0, W - 500), rng.randrange(0, H - 60)
                if all(x + 480 < t["x"] or t["x"] + t["w"] + 20 < x or y + px * 1.4 + 12 < t["y"] or t["y"] + t["h"] + 12 < y for t in truth):
                    put(x, y, px)
                    break
    return canvas, truth


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--data", type=pathlib.Path, required=True)
    p.add_argument("--priced", type=pathlib.Path, required=True)
    p.add_argument("--font", required=True)
    p.add_argument("--out", type=pathlib.Path, required=True)
    p.add_argument("--count", type=int, default=6)
    p.add_argument("--seed", type=int, default=1)
    a = p.parse_args()
    priced = json.loads(a.priced.read_text(encoding="utf-8"))
    fonts = {px: ImageFont.truetype(a.font, px) for px in (18, 20, 22, 24, 28, 32, 36)}
    for game in ("poe1", "poe2"):
        items, gear = names(a.data / f"names-{game}.json", set(priced[game]))
        for kind in ("sparse", "dense"):
            folder = a.out / f"{game}-{kind}"
            folder.mkdir(parents=True, exist_ok=True)
            for i in range(a.count):
                rng = random.Random(f"{a.seed}/{game}/{kind}/{i}")
                image, truth = scene(rng, items, gear, fonts, kind == "dense")
                image.save(folder / f"{i:02}.png", compress_level=1)
                (folder / f"{i:02}.json").write_text(json.dumps(dict(game=game, labels=truth), ensure_ascii=False), encoding="utf-8")
            print(folder, a.count)


main()
