#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""重置 BiliTool 管理员密码。

哈希算法与上游源码一致（Ray.BiliBiliTool.Infrastructure/Helpers/PasswordHelper.cs）：
PBKDF2-HMAC-SHA256，100000 次迭代，16 字节随机盐，32 字节哈希，均为 Base64 存储。

用法：
    python3 reset_admin_password.py <数据库路径> [新密码] [用户名]
    省略新密码时会安全提示输入。
"""

import base64
import getpass
import hashlib
import os
import sqlite3
import sys


def hash_password(password: str, salt: bytes) -> str:
    digest = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, 100000, 32)
    return base64.b64encode(digest).decode("ascii")


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2

    db_path = sys.argv[1]
    password = sys.argv[2] if len(sys.argv) > 2 else getpass.getpass("New administrator password: ")
    username = sys.argv[3] if len(sys.argv) > 3 else "admin"

    if not password:
        print("A non-empty administrator password is required.")
        return 2

    if not os.path.exists(db_path):
        print(f"数据库不存在：{db_path}")
        return 1

    salt = os.urandom(16)
    salt_b64 = base64.b64encode(salt).decode("ascii")
    hash_b64 = hash_password(password, salt)

    conn = sqlite3.connect(db_path)
    try:
        cur = conn.cursor()
        cur.execute(
            "UPDATE bili_user SET PasswordHash = ?, Salt = ? WHERE Username = ?",
            (hash_b64, salt_b64, username),
        )
        if cur.rowcount == 0:
            print(f"未找到用户：{username}")
            conn.rollback()
            return 1
        conn.commit()
        rows = conn.execute(
            "SELECT Username, Length(PasswordHash), Length(Salt) FROM bili_user"
        ).fetchall()
        print(f"已重置 {username} 的密码；当前用户行：{rows}")
    finally:
        conn.close()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
