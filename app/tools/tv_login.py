#!/usr/bin/env python3
"""TV 扫码登录获取 access_key（供大会员「观看剧集」任务使用）。

用法：python3 tv_login.py
流程：申请 auth_code -> 打印二维码 -> 用哔哩哔哩 APP 扫码并确认 -> 轮询获取 access_key
      -> 写入 /workspace/bilitool/build/web/config/bili_access_key.json
"""
import hashlib
import json
import os
import sys
import time
import urllib.parse
import urllib.request

import qrcode

APPKEY = "4409e2ce8ffd12b8"
SECKEY = "59b43e04ad6965f34319062b478f83dd"
OUT_FILE = "/workspace/bilitool/build/web/config/bili_access_key.json"
UA = "Mozilla/5.0 (Linux; Android 12; SM-S9080) BiliApp/7760700 mobi_app/android"


def sign(params: dict) -> str:
    query = urllib.parse.urlencode(sorted(params.items()))
    return hashlib.md5((query + SECKEY).encode()).hexdigest()


def post(url: str, params: dict) -> dict:
    body = urllib.parse.urlencode(params).encode()
    req = urllib.request.Request(url, data=body, method="POST")
    req.add_header("Content-Type", "application/x-www-form-urlencoded")
    req.add_header("User-Agent", UA)
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode())


def main() -> int:
    params = {"appkey": APPKEY, "local_id": "0", "ts": int(time.time())}
    params["sign"] = sign(params)
    resp = post(
        "https://passport.bilibili.com/x/passport-tv-login/qrcode/auth_code", params
    )
    if resp.get("code") != 0:
        print("申请 auth_code 失败:", resp)
        return 1

    auth_code = resp["data"]["auth_code"]
    url = resp["data"]["url"]

    print("请使用哔哩哔哩 APP 扫描下方二维码并确认登录（TV 端登录）：\n")
    qr = qrcode.QRCode(border=1)
    qr.add_data(url)
    qr.print_ascii(invert=True)
    print("\n二维码链接:", url, "\n")

    deadline = time.time() + 180
    while time.time() < deadline:
        poll = {"appkey": APPKEY, "auth_code": auth_code, "local_id": "0", "ts": int(time.time())}
        poll["sign"] = sign(poll)
        result = post(
            "https://passport.bilibili.com/x/passport-tv-login/qrcode/poll", poll
        )
        code = result.get("code")
        if code == 0:
            data = result["data"]
            payload = {
                "access_key": data["access_token"],
                "refresh_token": data.get("refresh_token", ""),
                "mid": data.get("mid"),
                "obtained_at": int(time.time()),
            }
            os.makedirs(os.path.dirname(OUT_FILE), exist_ok=True)
            with open(OUT_FILE, "w") as f:
                json.dump(payload, f, ensure_ascii=False, indent=2)
            os.chmod(OUT_FILE, 0o600)
            print("登录成功，access_key 已写入", OUT_FILE)
            return 0
        if code == 86039:
            print("等待扫码确认...", flush=True)
        elif code == 86038:
            print("二维码已失效，请重新运行脚本")
            return 1
        else:
            print("轮询返回:", result)
        time.sleep(3)

    print("超时未扫码")
    return 1


if __name__ == "__main__":
    sys.exit(main())
