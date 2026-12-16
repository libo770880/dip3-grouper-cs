#!/usr/bin/env python3
"""Minimal Gitee API v5 helper for release publishing.

Token lookup order: env GITEE_TOKEN, file tools/.gitee-token.local (gitignored).
Never prints the token.

Usage:
  python tools/gitee_release.py whoami
  python tools/gitee_release.py list <tag>
  python tools/gitee_release.py ensure <tag> <title> <notes-file>
  python tools/gitee_release.py upload <tag> <file> [<file> ...]
  python tools/gitee_release.py put-file <branch> <repo-path> <local-file> <commit-message>
"""
import base64
import json
import mimetypes
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid

OWNER = "libo1233212"
REPO = "dip3-grouper-cs"
API = f"https://gitee.com/api/v5/repos/{OWNER}/{REPO}"
HERE = os.path.dirname(os.path.abspath(__file__))


def token():
    t = os.environ.get("GITEE_TOKEN", "").strip()
    if not t:
        p = os.path.join(HERE, ".gitee-token.local")
        if os.path.exists(p):
            t = open(p, encoding="utf-8").read().strip()
    if not t:
        sys.exit("GITEE_TOKEN not configured")
    return t


def request(method, url, data=None, headers=None):
    req = urllib.request.Request(url, data=data, method=method, headers=headers or {})
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            body = r.read()
            return r.status, (json.loads(body) if body else None)
    except urllib.error.HTTPError as e:
        detail = e.read().decode("utf-8", "replace")[:400]
        raise SystemExit(f"HTTP {e.code} {method} {url.split('?')[0]}: {detail}")


def get(path, **params):
    params["access_token"] = token()
    return request("GET", f"{API}{path}?{urllib.parse.urlencode(params)}")[1]


def release_by_tag(tag):
    for r in get("/releases"):
        if r.get("tag_name") == tag:
            return r
    return None


def ensure_release(tag, title, notes_path):
    rel = release_by_tag(tag)
    body = open(notes_path, encoding="utf-8").read().strip()
    form = {"access_token": token(), "tag_name": tag, "name": title,
            "body": body, "target_commitish": "master", "prerelease": "false"}
    if rel is None:
        _, rel = request("POST", f"{API}/releases", urllib.parse.urlencode(form).encode(),
                         {"Content-Type": "application/x-www-form-urlencoded"})
        print(f"created release {rel['id']} {tag}")
    else:
        form["release_id"] = str(rel["id"])
        _, rel = request("PATCH", f"{API}/releases/{rel['id']}", urllib.parse.urlencode(form).encode(),
                         {"Content-Type": "application/x-www-form-urlencoded"})
        print(f"updated release {rel['id']} {tag}")
    return rel


def upload(tag, files):
    rel = release_by_tag(tag)
    if rel is None:
        sys.exit(f"release {tag} not found")
    rid = rel["id"]
    existing = {a.get("name"): a for a in rel.get("assets", [])}
    for path in files:
        name = os.path.basename(path)
        if name in existing and existing[name].get("browser_download_url"):
            print(f"skip (already attached): {name}")
            continue
        boundary = "----dip3" + uuid.uuid4().hex
        payload = open(path, "rb").read()
        ctype = mimetypes.guess_type(name)[0] or "application/octet-stream"
        parts = [
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"access_token\"\r\n\r\n{token()}\r\n".encode(),
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\nContent-Type: {ctype}\r\n\r\n".encode(),
            payload,
            f"\r\n--{boundary}--\r\n".encode(),
        ]
        body = b"".join(parts)
        _, res = request("POST", f"{API}/releases/{rid}/attach_files", body,
                         {"Content-Type": f"multipart/form-data; boundary={boundary}"})
        print(f"uploaded {name} size={len(payload)} -> {json.dumps(res, ensure_ascii=False)[:300]}")


def put_file(branch, repo_path, local, message):
    # Gitee contents API：新增用 POST、更新用 PUT；content 必须是 base64；
    # 更新时必须带当前文件 sha，否则报「文件名已存在」。GET 拿不到（文件不存在）才走 POST。
    content = base64.b64encode(open(local, "rb").read()).decode("ascii")
    form = {"access_token": token(), "content": content, "message": message, "branch": branch}
    cur = None
    try:
        cur = get("/contents/" + urllib.parse.quote(repo_path), ref=branch)
    except SystemExit:
        pass  # new file
    if isinstance(cur, dict) and cur.get("sha"):
        form["sha"] = cur["sha"]
        method = "PUT"
    else:
        method = "POST"
    _, res = request(method, f"{API}/contents/{urllib.parse.quote(repo_path)}",
                     json.dumps(form).encode(), {"Content-Type": "application/json"})
    print("put-file:", method, res.get("commit", {}).get("sha", "")[:10], repo_path)


def main():
    cmd = sys.argv[1] if len(sys.argv) > 1 else ""
    if cmd == "whoami":
        print(get("/user", access_token="") if False else request("GET", f"https://gitee.com/api/v5/user?access_token={token()}")[1].get("login"))
    elif cmd == "list":
        rel = release_by_tag(sys.argv[2])
        if not rel:
            sys.exit("not found")
        print("id", rel["id"], rel["tag_name"])
        for a in rel.get("assets", []):
            print(" ", json.dumps(a, ensure_ascii=False))
    elif cmd == "ensure":
        ensure_release(sys.argv[2], sys.argv[3], sys.argv[4])
    elif cmd == "upload":
        upload(sys.argv[2], sys.argv[3:])
    elif cmd == "put-file":
        put_file(*sys.argv[2:6])
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    main()
