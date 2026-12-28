"""取得繁中 OCR 模型（PP-OCRv6 small，Apache-2.0），放到 data/ocr。

模型隨 PyPI 套件 rapidocr 發布；版本與雜湊值固定，不符就失敗。模型不放進 Git。
"""
import hashlib, io, json, pathlib, sys, urllib.request, zipfile

VERSION = "3.10.1"
WHEEL_SHA256 = "2ee479ab844a802aaffb22b8dd3ae05b5a5f73094578cfdd533c16bf8431a31d"
FILES = {
    "rapidocr/models/PP-OCRv6_det_small.onnx": "090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f",
    "rapidocr/models/PP-OCRv6_rec_small.onnx": "6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884",
}

root = pathlib.Path(__file__).resolve().parents[2] / "data" / "ocr"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    if all((root / pathlib.PurePosixPath(n).name).exists() and sha((root / pathlib.PurePosixPath(n).name).read_bytes()) == h for n, h in FILES.items()):
        print("模型已存在且雜湊值正確")
        return
    meta = json.load(urllib.request.urlopen(f"https://pypi.org/pypi/rapidocr/{VERSION}/json"))
    url = next(u["url"] for u in meta["urls"] if u["filename"].endswith("-py3-none-any.whl"))
    wheel = urllib.request.urlopen(url).read()
    if sha(wheel) != WHEEL_SHA256:
        sys.exit(f"rapidocr {VERSION} 的雜湊值不符：{sha(wheel)}")
    root.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(io.BytesIO(wheel)) as z:
        for name, expected in FILES.items():
            data = z.read(name)
            if sha(data) != expected:
                sys.exit(f"{name} 的雜湊值不符：{sha(data)}")
            (root / pathlib.PurePosixPath(name).name).write_bytes(data)
            print(name, len(data))


main()
