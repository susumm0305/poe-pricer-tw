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
# 標籤的左右留白與高度（以字高計）。REAL 量自 POE2 實機畫面（2026-12-28）；WIDE 是量到之前的假設，仍保留一半，
# 因為過濾器與其他遊戲版本可能不同。
REAL, WIDE = (.25, 1.93), (.45, 1.4)
SHAPE = WIDE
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


def english(data, priced):
    """繁中客戶端按住 Alt 或開啟選項時，物品名稱是英文。"""
    j = json.loads(data.read_text(encoding="utf-8"))
    return [(en, en) for en, zh, cls in j["items"] if en in priced], [en for en, zh, cls in j["items"] if cls in GEAR]


RARE_EN = ["Doom", "Blight", "Storm", "Rage", "Frost", "Wrath", "Coil", "Ward", "Spark", "Grip", "Tread", "Pace", "Mark", "Bane", "Shell", "Horn"]


def ground(rng):
    n = np.random.RandomState(rng.randrange(1 << 30))
    base = Image.fromarray((n.rand(45, 80, 3) * [95, 80, 65]).astype("uint8")).resize((W, H), Image.BICUBIC)
    fine = Image.fromarray((n.rand(360, 640) * 60).astype("uint8")).resize((W, H), Image.BILINEAR).convert("RGB")
    a = np.asarray(base).astype(float) * .8 + np.asarray(fine).astype(float) * .5 + n.normal(0, 5, (H, W, 1))
    return Image.fromarray(a.clip(0, 255).astype("uint8"))


def rough(rng):
    """石塊與裂縫：真實遊戲地面有清楚的明暗邊緣，不像 ground 那樣平滑。"""
    canvas = ground(rng)
    d = ImageDraw.Draw(canvas)
    for _ in range(9000):
        x, y, r = rng.randrange(W), rng.randrange(H), rng.randrange(3, 34)
        k, tint = rng.randrange(18, 125), rng.randrange(-8, 14)
        points = [(x + r * rng.uniform(.5, 1.3) * np.cos(a), y + r * .7 * rng.uniform(.5, 1.3) * np.sin(a)) for a in np.linspace(0, 6.28, rng.randrange(5, 9), endpoint=False)]
        d.polygon(points, fill=(k + tint, k, max(0, k - tint - 6)), outline=(k // 3, k // 3, k // 3) if rng.random() < .5 else None)
    return canvas


HUD = ["區域會有多塊感電地面", "怪物有 16% 機率在擊中時引起流血", "增加 49% 此區域找到的物品稀有度", "此區域找到 45% 更多換界石", "地圖目標", "地圖內容", "封閉北側深淵裂傷", "穩定裂痕 (4/5)",
       "完成祭祀並向國王獻上貢禮，以獲得覲見國王的資格", "探索群島以尋找關南", "前往一個腐化聖域", "怪物等級：79", "保護拾取", "剩餘超過 50 隻怪物"]


def hud(rng, canvas, fonts):
    """畫面右側的任務與地圖詞綴：沒有底板的介面文字，四周空白比物品標籤寬得多。"""
    d = ImageDraw.Draw(canvas)
    y = rng.randrange(40, 120)
    for line in rng.sample(HUD, 12):
        px = rng.choice([18, 20, 22])
        d.text((W - 12 - fonts[px].getlength(line), y), line, font=fonts[px], fill=(170, 170, 230), stroke_width=1, stroke_fill=(10, 10, 10))
        y += rng.choice([27, 34, 60])


def loot(rng, items, gear, fonts):
    """過濾器標出的高價物品：字很大、有底色，散落在粗糙的地面上。"""
    canvas, truth = rough(rng), []
    hud(rng, canvas, fonts)
    # 有時地上只有一兩件：沒有其他標籤可以比較留白。
    for _ in range(rng.choice([2, 16, 16])):
        px = rng.choice([28, 32, 36, 40, 45, 50, 56, 64])
        text, en, n = pick(rng, items, gear)
        w, h = int(fonts[px].getlength(text) + px * 2 * SHAPE[0]), int(px * SHAPE[1])
        for _ in range(80):
            x, y = rng.randrange(0, max(1, W - w - 640)), rng.randrange(0, H - h)
            if w < W - 640 and all(x + w + 30 < t["x"] or t["x"] + t["w"] + 30 < x or y + h + 12 < t["y"] or t["y"] + t["h"] + 12 < y for t in truth):
                plate(canvas, x, y, text, px, fonts[px], rng.choice([s for s in STYLES if s[2] >= 200]))
                truth.append(dict(text=text, english=en, count=n, x=x, y=y, w=w, h=h, px=px))
                break
    return canvas, truth


def plate(canvas, x, y, text, px, font, style):
    fg, bg, alpha, border = style
    w, h = int(font.getlength(text) + px * 2 * SHAPE[0]), int(px * SHAPE[1])
    area = np.asarray(canvas.crop((x, y, x + w, y + h))).astype(float)
    canvas.paste(Image.fromarray((area * (1 - alpha / 255) + np.array(bg) * (alpha / 255)).astype("uint8")), (x, y))
    d = ImageDraw.Draw(canvas)
    if border:
        d.rectangle((x, y, x + w - 1, y + h - 1), outline=border, width=max(1, px // 16))
    d.text((x + px * SHAPE[0], y + (h - px * 1.448) / 2), text, font=font, fill=fg)
    return w, h


def pick(rng, items, gear):
    """(文字, 英文名稱或 None, 數量)"""
    r = rng.random()
    if r < .12:
        return " ".join(rng.sample(RARE_EN, 2)) if gear[0].isascii() else "".join(rng.sample(RARE, 4)), None, 1
    if r < .2:
        return ("Superior " if gear[0].isascii() else "精良的 ") + rng.choice(gear) if rng.random() < .5 else rng.choice(gear), None, 1
    if r < .24:
        return f"{rng.randrange(20, 4000)} " + ("Gold" if gear[0].isascii() else "金幣"), None, 1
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
        w, h = int(fonts[px].getlength(text) + px * 2 * SHAPE[0]), int(px * SHAPE[1])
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
                if all(x + 480 < t["x"] or t["x"] + t["w"] + 20 < x or y + px * SHAPE[1] + 12 < t["y"] or t["y"] + t["h"] + 12 < y for t in truth):
                    put(x, y, px)
                    break
    return canvas, truth


def tooltip(rng, names_file, items, fonts):
    """物品說明視窗：置中的名稱、分隔線與說明行；滑鼠指在下方的物品上。背景另有幾行不相干的文字。"""
    j = json.loads(names_file.read_text(encoding="utf-8"))
    word = {k: v[1].rstrip(" :：") for k, v in j["strings"].items()}
    canvas = ground(rng)
    d = ImageDraw.Draw(canvas)
    kind = rng.choice(["stack", "stack", "gem", "unique"])
    count, level, quality, base = 1, None, 0, None
    lines = []
    if kind == "stack":
        zh, en = rng.choice(items)
        count = rng.choice([1, 2, 5, 13, 20, 47, 300, 1250])
        lines = [f"{word['ItemDisplayStackSize']}: {count:,} / {rng.choice([10, 20, 5000]):,}", "改造一件物品，重新賦予隨機詞綴", "右鍵點擊此物品再左鍵點擊一件物品來使用", "按住 Shift 點擊以分開堆疊"]
        colour = (170, 158, 130)
    elif kind == "gem":
        en, zh, _ = rng.choice([i for i in j["items"] if i[2] == "Active Skill Gem" and "[" not in i[1]])
        level, quality = rng.randrange(1, 22), rng.choice([0, 0, 10, 20, 23])
        lines = ["法術, 投射物, 連鎖", f"{word['Level']}: {level}" + (" (最高等級)" if level == 20 else ""), "消耗: 12 魔力", "施放時間: 0.70 秒"] + ([f"{word['GraphicsTabQualitySuffix']}: +{quality}%"] if quality else []) + [f"{word['ItemRequirementsLabel']}: 等級 {level * 3}, 80 智慧"]
        colour = (27, 162, 155)
    else:
        counts = {}
        for _, z in j["uniques"]:
            counts[z] = counts.get(z, 0) + 1
        taken = {i[1] for i in j["items"]}
        en, zh = rng.choice([u for u in j["uniques"] if counts[u[1]] == 1 and u[1] not in taken and len(u[1]) > 2])
        base_en, base_zh, _ = rng.choice([i for i in j["items"] if i[2] in GEAR])
        base = base_en
        lines = ["護甲: 512", f"{word['ItemRequirementsLabel']}: 等級 62, 180 力量", "+75 最大生命", "增加 120% 護甲", "火焰抗性 +38%"]
        colour = (175, 96, 37)
    if rng.random() < .2 and kind != "stack":
        lines.append(word["ItemPopupCorrupted"])
        corrupted = True
    else:
        corrupted = False
    # 按住 Alt 時標題（名稱與底材）是英文，其餘仍是中文。
    if rng.random() < .5:
        zh, base_zh = en, base
    titles = [zh] + ([base_zh] if base else [])
    head, body = fonts[28], fonts[22]
    w = int(max([head.getlength(t) for t in titles] + [body.getlength(t) for t in lines])) + 90
    h = 16 + 38 * len(titles) + 22 + 32 * len(lines) + 14
    x, y = rng.randrange(40, W - w - 40), rng.randrange(40, H - h - 160)
    d.rectangle((x, y, x + w, y + h), fill=(8, 8, 8), outline=colour, width=2)
    at = y + 10
    truth = dict(english=en, count=count, level=level, quality=quality, corrupted=corrupted, base=base, x=x, y=y, w=w, h=h, pointer=[x + w // 2 + rng.randrange(-60, 60), y + h + 45])
    for t in titles:
        d.text((x + (w - head.getlength(t)) / 2, at), t, font=head, fill=colour)
        at += 38
    d.line((x + 20, at + 9, x + w - 20, at + 9), fill=colour, width=1)
    at += 20
    for t in lines:
        d.text((x + (w - body.getlength(t)) / 2, at), t, font=body, fill=(136, 136, 255) if t.startswith("+") else (200, 200, 200))
        at += 32
    for _ in range(4):
        px, py = rng.randrange(0, W - 400), rng.randrange(0, H - 60)
        if px + 400 < x or px > x + w or py + 50 < y or py > y + h:
            plate(canvas, px, py, rng.choice(items)[0], 24, fonts[24], STYLES[0])
    return canvas, truth


# 物品欄或倉庫開著時，面板蓋住一側的地面標籤。名稱被蓋住的標籤不該有價格（english 為 null）；只蓋到留白的仍是完整名稱。
def panel(rng, canvas, truth):
    width, left = rng.randrange(780, 960), rng.random() < .5
    x0 = 0 if left else W - width
    colour = rng.choice([(70, 58, 44), (34, 30, 28), (96, 84, 66)])
    noise = Image.fromarray(np.random.default_rng(rng.randrange(1 << 30)).integers(0, 60, (H // 8, width // 8), np.uint8)).resize((width, H), Image.BICUBIC)
    cover = Image.fromarray(np.clip(np.asarray(noise, int)[..., None] - 30 + np.array(colour), 0, 255).astype(np.uint8))
    ImageDraw.Draw(cover).rectangle((width - 10 if left else 0, 0, width if left else 9, H), fill=(120, 96, 58))
    canvas.paste(cover, (x0, 0))
    seen = []
    for t in truth:
        hidden = x0 + width - t["x"] if left else t["x"] + t["w"] - x0
        if hidden >= t["w"]:
            continue
        seen.append(t if hidden <= t["px"] * SHAPE[0] * .66 else dict(t, english=None))
    return canvas, seen


def main():
    global SHAPE
    p = argparse.ArgumentParser()
    p.add_argument("--data", type=pathlib.Path, required=True)
    p.add_argument("--priced", type=pathlib.Path, required=True)
    p.add_argument("--font", required=True)
    p.add_argument("--out", type=pathlib.Path, required=True)
    p.add_argument("--count", type=int, default=6)
    p.add_argument("--seed", type=int, default=1)
    a = p.parse_args()
    priced = json.loads(a.priced.read_text(encoding="utf-8"))
    fonts = {px: ImageFont.truetype(a.font, px) for px in (18, 20, 22, 24, 28, 32, 36, 40, 45, 50, 56, 64)}
    for game in ("poe1", "poe2"):
        items, gear = names(a.data / f"names-{game}.json", set(priced[game]))
        foreign = english(a.data / f"names-{game}.json", set(priced[game]))
        for kind in ("sparse", "dense", "panel", "english", "loot"):
            folder = a.out / f"{game}-{kind}"
            folder.mkdir(parents=True, exist_ok=True)
            (folder / "market.txt").write_text("\n".join(sorted(priced[game])), encoding="utf-8")
            # 面板蓋掉三成多的標籤，畫面加倍，樣本數才與其他場景相當。
            for i in range(a.count * 2 if kind in ("panel", "loot") else a.count):
                rng = random.Random(f"{a.seed}/{game}/{kind}/{i}")
                SHAPE = REAL if i % 4 < 2 else WIDE
                if kind == "loot":
                    image, truth = loot(rng, *(foreign if i % 2 else (items, gear)), fonts)
                else:
                    image, truth = scene(rng, *(foreign if kind == "english" else (items, gear)), fonts, kind != "sparse")
                if kind == "panel":
                    image, truth = panel(rng, image, truth)
                image.save(folder / f"{i:02}.png", compress_level=1)
                (folder / f"{i:02}.json").write_text(json.dumps(dict(game=game, labels=truth), ensure_ascii=False), encoding="utf-8")
            print(folder, a.count)
        folder = a.out / f"{game}-tooltip"
        folder.mkdir(parents=True, exist_ok=True)
        for i in range(a.count * 3):
            image, truth = tooltip(random.Random(f"{a.seed}/{game}/tooltip/{i}"), a.data / f"names-{game}.json", items, fonts)
            image.save(folder / f"{i:02}.png", compress_level=1)
            (folder / f"{i:02}.json").write_text(json.dumps(dict(game=game, tooltip=truth), ensure_ascii=False), encoding="utf-8")
        print(folder, a.count * 3)


main()
