# Export bilibili danmaku filter rules (block words / regex) to a txt file.
# Reads cookies from the panel SQLite DB; never prints cookie values.
import json
import sqlite3
import sys

import requests

DB_PATH = "/workspace/bilitool/build/web/config/BiliBiliTool.db"
OUT_PATH = sys.argv[1] if len(sys.argv) > 1 else "/workspace/弹幕屏蔽词.txt"

db = sqlite3.connect(DB_PATH)
row = db.execute(
    'SELECT Value FROM bili_appsettings WHERE Key = "BiliBiliCookies:0" LIMIT 1'
).fetchone()
if not row:
    print("no cookie row found")
    sys.exit(1)
raw = row[0].strip()
if raw.startswith("{"):
    cookies = json.loads(raw)
else:
    cookies = {}
    for pair in raw.split(";"):
        pair = pair.strip()
        if "=" in pair:
            k, _, v = pair.partition("=")
            cookies[k.strip()] = v.strip()

sess = requests.Session()
sess.cookies.update(cookies)
sess.headers.update(
    {
        "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36",
        "Referer": "https://www.bilibili.com/",
        "Origin": "https://www.bilibili.com",
    }
)

resp = sess.get("https://api.bilibili.com/x/dm/filter/user", timeout=15)
data = resp.json()
if data.get("code") != 0:
    print(f"API error: code={data.get('code')} message={data.get('message')}")
    sys.exit(1)

payload = data.get("data") or {}
lines = []
counts = {}

rules = payload.get("rule") or []
if isinstance(rules, list) and rules and isinstance(rules[0], dict) and "filter" in rules[0]:
    type_names = {0: "关键词屏蔽词", 1: "正则屏蔽规则"}
    grouped = {}
    for it in rules:
        grouped.setdefault(it.get("type"), []).append(it)
    for t, items in sorted(grouped.items()):
        name = type_names.get(t, f"类型{t}")
        counts[name] = len(items)
        lines.append(f"===== {name}（{len(items)} 条）=====")
        for it in items:
            lines.append(it.get("filter", ""))
        lines.append("")
else:
    sections = [
        ("关键词屏蔽词", "keyword"),
        ("正则屏蔽规则", "regex"),
        ("屏蔽用户", "user"),
        ("其他规则(gz)", "gz"),
    ]
    for title, key in sections:
        items = payload.get(key) or []
        counts[key] = len(items)
        lines.append(f"===== {title}（{len(items)} 条）=====")
        for it in items:
            if key == "user":
                name = it.get("uname") or it.get("name") or str(it.get("mid"))
                lines.append(name)
            else:
                content = it.get("content", "")
                active = it.get("active", 1)
                mark = "" if active in (1, "1") else "  [已停用]"
                lines.append(f"{content}{mark}")
        lines.append("")

with open(OUT_PATH, "w", encoding="utf-8") as f:
    f.write("\n".join(lines))

print("exported:", OUT_PATH)
print("counts:", json.dumps(counts, ensure_ascii=False))
