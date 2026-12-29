"""下載參考專案（ExileAppraiser，MIT）公開的真實遊戲截圖，供測試使用；版本與雜湊值固定，不放進 Git。

    python fetch_wells.py <資料夾>
"""
import hashlib, json, pathlib, sys, urllib.request

listed = json.loads((pathlib.Path(__file__).resolve().parents[2] / "tests/fixtures/desecration/real-wells.json").read_text(encoding="utf-8"))
folder = pathlib.Path(sys.argv[1])
folder.mkdir(parents=True, exist_ok=True)
for p in listed["pictures"]:
    data = urllib.request.urlopen(listed["base"] + p["file"], timeout=60).read()
    if hashlib.sha256(data).hexdigest() != p["sha256"]:
        sys.exit(f"{p['file']} 的雜湊值不符")
    (folder / p["file"]).write_bytes(data)
    print(p["file"], len(data))
