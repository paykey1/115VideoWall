"""Exercise the debug build with a local H.264 MP4 and a fake 115 file page."""
import argparse
import json
import os
import re
import subprocess
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import gettempdir
from threading import Thread
from time import sleep
from urllib.parse import parse_qs, urlsplit


def serve(sample, large_cleanup=False):
    torrent_hash = "0123456789abcdef0123456789abcdef01234567"
    preview_hash = "1123456789abcdef0123456789abcdef01234567"
    multi_hash = "3123456789abcdef0123456789abcdef01234567"
    multi_video = "9007199254740993123"
    submitted_multi = False
    recycle_checks = 0
    recycle_attempts = []
    submitted_magnets = 0
    submitted_preview = False
    submitted_rename_only = False
    submitted_unchanged = False
    submitted_ed2k = False
    ed2k_task_hash = "ea" * 20
    ed2k_checks = 0
    task_lookups_after_ed2k = 0
    recycled = []
    moved = []
    renamed = {}

    class Fixture(BaseHTTPRequestHandler):
        def do_GET(self):
            nonlocal ed2k_checks, task_lookups_after_ed2k, recycle_checks
            path = self.path.split("?", 1)[0]
            if path in {"/files", "/natsort/files.php"}:
                query = parse_qs(urlsplit(self.path).query)
                folder = query.get("cid", ["0"])[0]
                recent = query.get("o") == ["user_utime"] and query.get("asc") == ["0"] and query.get("fc_mix") == ["1"]
                if recent and query.get("offset") != ["0"]:
                    self.send_error(400)
                    return
                if large_cleanup and folder == "200" and path == "/files":
                    self.send_json({"state": False, "errNo": 20130827, "order": "file_name", "is_asc": 1, "fc_mix": 0})
                    return
                if path == "/natsort/files.php" and not recent and (
                    query.get("o") != ["file_name"] or query.get("asc") != ["1"] or query.get("fc_mix") != ["0"]
                ):
                    self.send_error(400)
                    return
                rows = {
                    "0": [{"cid": "200", "pid": "0", "n": "云下载"}],
                    "200": [{"cid": "201", "pid": "200", "n": "Existing"}] +
                           ([{"cid": "202", "pid": "200", "n": "Instant transfer"}] if submitted_magnets else []) +
                           ([{"cid": "204", "pid": "200", "n": "Preview without status"}] if submitted_preview else []),
                    "201": [{"fid": "401", "cid": "201", "n": "Old file.txt", "s": "100"}],
                    "202": [{"fid": "302", "cid": "202", "n": "Ad.mp4", "s": "14000000", "pc": "advert123"},
                            {"fid": "301", "cid": "202", "n": "Feature.mp4", "s": "5000000000", "pc": "feature123"},
                            {"fid": "303", "cid": "202", "n": "Link.html", "s": "120"},
                            {"fid": "304", "cid": "202", "n": "Subtitle.srt", "s": "90"}],
                    "204": [{"fid": "501", "cid": "204", "n": "Second feature.mp4", "s": "6000000000"},
                            {"fid": "502", "cid": "204", "n": "Second ad.mp4", "s": "13000000"}],
                    "205": [{"fid": "503", "cid": "205", "n": "Full.mkv", "s": "6100000000", "pc": "nested123"},
                            {"fid": "504", "cid": "205", "n": "Archive.zip", "s": "6200000000", "pc": "archive123"}],
                    "206": [{"fid": multi_video, "cid": "206", "n": "Main.mp4", "s": "5000000000", "pc": "main12345"},
                            {"fid": "601", "cid": "206", "n": "Ad.mp4", "s": str(19 * 1024 * 1024)},
                            {"fid": "602", "cid": "206", "n": "Link.txt", "s": "120"}],
                    "208": [{"fid": "702", "cid": "208", "n": "Still here.txt", "s": "120"}],
                }.get(folder, [])
                if large_cleanup and folder == "202":
                    rows.append({"fid": "0", "cid": "205", "pid": "202", "n": "Full version"})
                if large_cleanup and folder == "200":
                    if submitted_unchanged:
                        rows.insert(0, {"fid": "902", "cid": "200", "n": "Keep.name.mp4", "s": "75000000", "pc": "keep902"})
                    if submitted_multi:
                        rows.insert(0, {"cid": "206", "pid": "200", "n": "Three files"})
                    if submitted_rename_only:
                        rows.insert(0, {"fid": "901", "cid": "200", "n": "Rename only.mp4", "s": "75000000", "pc": "rename901"})
                    rows.insert(0, {"fid": "801", "cid": "200", "n": "Old.bin", "s": "unknown"})
                    rows.insert(0, {"fid": "803", "cid": "200", "n": "Existing.mp4", "s": "1234567890", "pc": "oldvideo123"})
                    rows.extend({"cid": i, "pid": "200", "n": "Large ID"} for i in (2**54, 2**54 + 1))
                    if submitted_ed2k:
                        if recent:
                            ed2k_checks += 1
                        if ed2k_checks > 1:
                            rows.insert(0, {"fid": "804", "cid": "200", "n": "Other.mp4", "s": "9999999999",
                                            "pc": "other123"})
                            rows.insert(0, {"fid": "802", "cid": "200", "n": "Single.mkv",
                                            "file_size": 1234567890, "pick_code": "single123"})
                            rows.insert(0, {"fid": "805", "cid": "200", "n": "Skip.txt", "s": "12"})
                    rows += [{"cid": str(i), "pid": "200", "n": f"Existing {i}"} for i in range(1000, 4001)]
                files = [row for row in rows if row.get("fid") not in recycled]
                if folder == "206" and "601" in recycled:
                    recycle_checks += 1
                    if recycle_checks == 1:
                        files = rows  # A successful recycle response can precede the directory update.
                for row in files:
                    if row.get("fid") in renamed:
                        row["n"] = renamed[row["fid"]]
                        if row["fid"] == multi_video:
                            row["pc"] = "refreshed123"
                offset = int(query.get("offset", ["0"])[0])
                limit = int(query.get("limit", ["200"])[0])
                self.send_json({"state": True, "count": len(files), "data": files[offset:offset + limit]})
            elif path == "/fixture-tasks":
                query = parse_qs(urlsplit(self.path).query)
                page = int(query.get("page", ["1"])[0])
                pending_only = query.get("pending") == ["1"]
                tasks = []
                if large_cleanup:
                    # 115 orders unfinished and failed tasks ahead of the newest completed task.
                    tasks = [{"status": -1, "move": 0, "info_hash": f"{i:032x}"} for i in range(276)]
                if submitted_ed2k:
                    task_lookups_after_ed2k += 1
                if submitted_magnets:
                    tasks.append({"info_hash": torrent_hash, "file_id": "202", "status": 2, "move": 1})
                if submitted_preview:
                    tasks.append({"info_hash": preview_hash, "file_id": "204"})
                if submitted_multi:
                    tasks.append({"info_hash": multi_hash, "file_id": "206", "status": 2, "move": 1})
                if pending_only:
                    tasks = [task for task in tasks if task.get("status") != 2]
                self.send_json({"state": True, "count": len(tasks), "page_count": (len(tasks) + 29) // 30,
                                "page": page, "tasks": tasks[(page - 1) * 30:page * 30]})
            elif path == "/fixture-ed2k-lookups":
                self.send_json(task_lookups_after_ed2k)
            elif path == "/fixture-recycled":
                self.send_json(recycled)
            elif path == "/fixture-recycle-attempts":
                self.send_json(recycle_attempts)
            elif path == "/fixture-moved":
                self.send_json(moved)
            elif path == "/fixture-renamed":
                self.send_json(renamed)
            elif path == "/":
                links = """
                  <a id="one" target="_blank" href="/watch/1">First video</a>
                  <button id="two" onclick="const w=window.open('about:blank');w.location='/watch/2'">Second video</button>
                  <a id="v3" href="/watch/3">Same-tab video</a>
                """
                links += "\n".join(
                    f'<a id="v{i}" target="_blank" href="/watch/{i}">Video {i}</a>'
                    for i in range(4, 7)
                )
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Set-Cookie", "shared_profile=yes; Path=/; HttpOnly; SameSite=Lax")
                self.end_headers()
                self.wfile.write(("<!doctype html><meta charset='utf-8'>" + links + """
                    <style>
                    .ex-popoup-hint { position:fixed; top:95px; left:100px; width:180px; height:125px; color:white; z-index:10; }
                    .exph-suc { background:rgb(54,183,75) }
                    .exph-err { background:rgb(253,156,7) }
                    </style>
                    <button id="upload">上传</button>
                    <div class="offline-box" hidden>
                    <div class="dialog-handle"><button btn="close">关闭</button></div>
                    <textarea id="js_offline_new_add"></textarea>
                    <button data-btn="start">开始下载</button>
                    </div>
                    <div class="ex-popoup-hint" hidden><span rel="con"></span></div>
                    <script>
                    window.USER_ID = 418;
                    document.body.dataset.submissions='0';
                    const offline = {};
                    window.Core = { OFFL5Plug: {
                      GetGlobals: () => offline,
                      GetDataCtl: () => ({ list: (callback, page, pending) =>
                        fetch('/fixture-tasks?page=' + page + '&pending=' + pending).then(r => r.json()).then(callback) })
                    } };
                    window.$ = node => ({attr: name => node.getAttribute(name)});
                    window.UA$ = { ajax: ({url, type, data, success, error}) =>
                      fetch(url, {method: type, body: new URLSearchParams(data), headers: {'X-Fixture': 'native'}})
                        .then(response => response.json()).then(success, error) };
                    window.Core.FileReNameDG = { Show: (id, name, callback, shareId, seniorData) => {
                      const dialog = document.createElement('div');
                      dialog.className = 'dialog-box';
                      dialog.dataset.target = id;
                      dialog.style.cssText = 'width:460px;height:200px;background:white;';
                      dialog.innerHTML = '<h3>重命名</h3><button btn="close">关闭</button>' +
                        '<div class="file-rename"><input rel="file_name"><span rel="ext_name"></span></div>' +
                        '<button btn="confirm">确定</button><button btn="cancel">取消</button>';
                      const dot = name.lastIndexOf('.');
                      const suffix = dot > 0 ? name.slice(dot) : '';
                      const input = dialog.querySelector('[rel=file_name]');
                      input.value = dot > 0 ? name.slice(0, dot) : name;
                      dialog.querySelector('[rel=ext_name]').textContent = suffix;
                      dialog.querySelector('[btn=close]').onclick =
                        dialog.querySelector('[btn=cancel]').onclick = () => {
                          dialog.remove();
                          callback({data: {}});
                        };
                      dialog.querySelector('[btn=confirm]').onclick = async () => {
                        const newName = input.value.trim() + suffix;
                        dialog.remove();
                        const result = await fetch('/fixture-rename', {
                          method: 'POST', body: JSON.stringify({id: String(id), name: newName})
                        });
                        if (name !== 'Main.mp4') callback(await result.json());
                      };
                      document.body.appendChild(dialog);
                    } };
                    window.Core.TreeDG = { Show: ({list, win, type, has_dir, callback}) => {
                      if (type !== 'move' || win !== window || list.length !== 1 || has_dir ||
                          list[0].attr('file_type') !== '1') throw Error('Expected one video');
                      const id = list[0].attr('file_id');
                      const dialog = document.createElement('div');
                      dialog.className = 'dialog-box';
                      dialog.dataset.target = id;
                      dialog.style.cssText = 'width:700px;height:560px;background:white;';
                      dialog.innerHTML = '<h3>打开要移动的目标文件夹</h3><input placeholder="搜索文件夹">' +
                        '<button btn="close">关闭</button><button btn="confirm">移动到这里</button>';
                      dialog.querySelector('[btn=close]').onclick = () => dialog.remove();
                      dialog.querySelector('[btn=confirm]').onclick = async () => {
                        dialog.remove();
                        await fetch('/fixture-moved', {method:'POST', body:id});
                        callback();
                      };
                      document.body.appendChild(dialog);
                    } };
                    document.getElementById('upload').addEventListener('mouseover', () => {
                      if (document.getElementById('cloud-action')) return;
                      const entry = document.createElement('button');
                      entry.id = 'cloud-action';
                      entry.textContent = '添加云下载';
                      entry.onclick = () => {
                        document.querySelector('.offline-box').hidden = false;
                        if (!offline.KEY_OBJ) setTimeout(() => { offline.KEY_OBJ = {}; }, 1400);
                      };
                      document.body.appendChild(entry);
                    });
                    const field = document.getElementById('js_offline_new_add');
                    const dialog = field.closest('.offline-box');
                    const close = () => { dialog.hidden = true; field.value = ''; };
                    document.querySelector('[btn=close]').onclick = close;
                    let hide;
                    document.querySelector('[data-btn="start"]').onclick = async () => {
                      if (!/^(magnet:|ed2k:)/i.test(field.value)) return;
                      if (!offline.KEY_OBJ) {
                        document.body.dataset.clickedTooEarly = 'true';
                        throw new Error('Cloud authorization not loaded');
                      }
                      const response = await fetch('/web/lixian/?ct=lixian&ac=add_task_url', {
                        method: 'POST', body: field.value
                      });
                      if (!response.ok) return;
                      const first = ++document.body.dataset.submissions % 2 === 1 ||
                        field.value === 'magnet:?xt=urn:btih:1123456789abcdef0123456789abcdef01234567' ||
                        field.value === 'magnet:?xt=urn:btih:3123456789abcdef0123456789abcdef01234567' ||
                        field.value === 'magnet:?xt=urn:btih:4123456789abcdef0123456789abcdef01234567';
                      if (first) close();
                      setTimeout(() => {
                        const toast = document.querySelector('.ex-popoup-hint');
                        toast.querySelector('[rel=con]').textContent = first ?
                          '成功添加云下载' : '任务已存在，请勿输入重复的链接地址';
                        toast.className = 'ex-popoup-hint ' + (first ? 'exph-suc' : 'exph-err');
                        toast.hidden = false;
                        clearTimeout(hide);
                        hide = setTimeout(() => toast.hidden = true, 2000);
                        if (first) location.href = '/?tab=offline&mode=wangpan';
                      }, 220);
                    };
                    </script>""").encode())
            elif path == "/external":
                link = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567"
                page = '<title>Background links test</title><link rel="icon" href="/tab-icon.svg">'
                page += f'<a id="magnet" style="position:absolute;left:10px;top:10px;width:180px;height:45px" href="{link}">Magnet fixture</a>'
                page += '<a id="ed2k" style="position:absolute;left:10px;top:65px;width:180px;height:45px" href="ed2k://|file|sample.bin|42|0123456789abcdef0123456789abcdef|/">ED2K fixture</a>'
                page += '<a style="position:absolute;left:10px;top:120px;width:180px;height:45px" href="/query-page?q=background">Background tab fixture</a>'
                self.send_response(200)
                self.send_header("Content-Type", "text/html")
                self.end_headers()
                self.wfile.write(page.encode())
            elif path == "/tab-icon.svg":
                self.send_response(200)
                self.send_header("Content-Type", "image/svg+xml")
                self.end_headers()
                self.wfile.write(b'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><rect width="16" height="16" rx="4" fill="#36b74b"/><circle cx="8" cy="8" r="4" fill="#fff"/></svg>')
            elif path in {"/account-login", "/verify-first"}:
                visible = "true" if path == "/verify-first" else "false"
                page = f"""<!doctype html><meta charset="utf-8">
                <a id="login-method" href="#" lgb-nav="login">使用账号登录</a>
                <form id="js-login_form" hidden>
                    <input id="js-account" name="account">
                    <input id="js-passwd" name="passwd" type="password">
                    <button type="button" id="js-submit">登录</button>
                </form>
                <div rel="login_agreement" hidden>
                    <button type="button" role="checkbox" aria-checked="false">选择</button>
                    <span>我已阅读并同意</span>
                </div>
                <input id="js-mvcode" autocomplete="one-time-code" hidden>
                <script>
                const q = selector => document.querySelector(selector);
                const form = q('form');
                const agreement = q('[rel=login_agreement]');
                const check = q('[role=checkbox]');
                const code = q('#js-mvcode');
                document.body.dataset.submits = '0';
                q('#login-method').onclick = event => {{
                    event.preventDefault();
                    form.hidden = agreement.hidden = false;
                }};
                check.onclick = () => check.setAttribute('aria-checked', 'true');
                q('#js-submit').onclick = () => {{
                    document.body.dataset.submits = String(Number(document.body.dataset.submits) + 1);
                    document.body.dataset.valid = String(q('#js-account').value === 'wall-qa' &&
                        q('#js-passwd').value === 'fixture-only' &&
                        check.getAttribute('aria-checked') === 'true');
                    code.hidden = false;
                }};
                code.hidden = !{visible};
                </script>"""
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.end_headers()
                self.wfile.write(page.encode())
            elif path == "/query-page":
                self.send_response(200)
                self.send_header("Content-Type", "text/html")
                self.end_headers()
                self.wfile.write(b'<title>History fixture</title><div id="history-fixture">History page</div>')
            elif path == "/login-redirect":
                self.send_response(302)
                self.send_header("Location", f"http://127.0.0.1:{self.server.server_port}/signed-in")
                self.end_headers()
            elif path == "/signed-in":
                self.send_response(200)
                self.send_header("Content-Type", "text/html")
                self.send_header("Set-Cookie", "login_fixture=yes; Path=/; HttpOnly; Max-Age=600")
                self.send_header("Set-Cookie", "session_fixture=yes; Path=/; HttpOnly")
                self.end_headers()
                self.wfile.write(b'<div id="login-complete">OK</div>')
            elif path == "/verify-login":
                self.send_response(200)
                self.send_header("Content-Type", "text/html")
                self.end_headers()
                ok = "login_fixture=yes" in self.headers.get("Cookie", "")
                session = str("session_fixture=yes" in self.headers.get("Cookie", "")).lower()
                self.wfile.write(f'<div id="session-persisted" data-session="{session}">OK</div>'.encode()
                                 if ok else b'<div>Signed out</div>')
            elif path.startswith("/watch/wall-"):
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.end_headers()
                self.wfile.write(b"""<!doctype html><title>Wall layout fixture</title><video></video>
                  <script>
                    const video = document.querySelector('video');
                    let paused = true;
                    Object.defineProperties(video, {
                      currentSrc: { value: 'fixture' },
                      paused: { get: () => paused },
                      currentTime: { value: 0 }
                    });
                    video.play = async () => { paused = false; };
                    video.pause = () => { paused = true; };
                  </script>""")
            elif path.startswith("/watch/"):
                shared = "yes" if "shared_profile=yes" in self.headers.get("Cookie", "") else "no"
                already_fullscreen = "true" if path.endswith("/2") else "false"
                page = f"""<!doctype html><title>Fixture video</title>
                <body data-shared-profile="{shared}" style="margin:0;background:#000">
                <script>
                document.body.dataset.documentId=crypto.randomUUID();
                document.body.dataset.fullscreenClicks='0';
                document.body.dataset.promoClosed='0';
                document.body.dataset.otherClosed='0';
                setTimeout(() => {{
                  const box=document.createElement('div');
                  box.id='js_common_mini-dialog';
                  box.innerHTML='<a href="#" rel="close">Close promotion</a>';
                  box.firstChild.onclick=(event) => {{
                    event.preventDefault();
                    document.body.dataset.promoClosed='1';
                    box.remove();
                  }};
                  document.body.appendChild(box);
                }}, 850);

                setTimeout(() => {{
                  const button=document.createElement('button');
                  button.setAttribute('rel','web_fullscreen');
                  const icon=document.createElement('i');
                  button.appendChild(icon);
                  const full={already_fullscreen};
                  if (full) icon.classList.add('iop-browser-exitfull');
                  button.onclick=() => {{
                    const enabled=icon.classList.toggle('iop-browser-exitfull');
                    document.body.dataset.webFullscreen=String(enabled);
                    document.body.dataset.fullscreenClicks=String(Number(document.body.dataset.fullscreenClicks)+1);
                  }};
                  document.body.dataset.webFullscreen=String(full);
                  document.body.appendChild(button);
                }}, 320);
                </script>
                <a rel="close" href="#" onclick="document.body.dataset.otherClosed='1'">Unrelated close button</a>
                <video muted autoplay loop controls playsinline style="width:100vw;height:100vh" src="/sample.mp4"></video>
                """
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.end_headers()
                self.wfile.write(page.encode())
            elif path == "/sample.mp4":
                requested = re.fullmatch(r"bytes=(\d+)-(\d*)", self.headers.get("Range", ""))
                start = int(requested[1]) if requested else 0
                end = min(len(sample) - 1, int(requested[2])) if requested and requested[2] else len(sample) - 1
                if start > end:
                    self.send_error(416)
                    return
                self.send_response(206 if requested else 200)
                self.send_header("Content-Type", "video/mp4")
                self.send_header("Accept-Ranges", "bytes")
                self.send_header("Content-Length", str(end - start + 1))
                if requested:
                    self.send_header("Content-Range", f"bytes {start}-{end}/{len(sample)}")
                self.end_headers()
                try:
                    self.wfile.write(sample[start:end + 1])
                except (BrokenPipeError, ConnectionResetError):
                    pass
            else:
                self.send_error(404)

        def send_json(self, value):
            payload = json.dumps(value).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)

        def do_POST(self):
            nonlocal submitted_magnets, submitted_preview, submitted_ed2k, submitted_rename_only
            nonlocal submitted_multi, submitted_unchanged
            data = self.rfile.read(int(self.headers.get("Content-Length", "0")))
            if self.path == "/fixture-moved":
                moved.append(data.decode())
                self.send_json({"state": True})
                return
            if self.path == "/fixture-rename":
                change = json.loads(data)
                file_id, name = change["id"], change["name"]
                # The official dialog closes before the rename is visible in the listing.
                sleep(3.2 if file_id == multi_video else 0.35)
                renamed[file_id] = name
                self.send_json({"state": True, "data": {file_id: name}})
                return
            if self.path == "/rb/delete":
                params = parse_qs(data.decode())
                folder = params.get("pid", [""])[0]
                recycle_attempts.append(folder)
                if folder == "208" and not self.headers.get("X-Fixture") and params == {
                        "pid": ["208"], "ignore_warn": ["1"], "fid[0]": ["702"]}:
                    self.send_json({"state": True})  # Accepted but still present.
                    return
                ids = {"202": ["302", "303"], "206": ["601", "602"]}.get(folder)
                if (not ids or self.headers.get("X-Fixture") != "native" or set(ids).intersection(recycled)
                        or params != {"pid": [folder], "ignore_warn": ["1"], "fid[0]": ids[:1], "fid[1]": ids[1:]}):
                    self.send_json({"state": False, "errno": 800007, "error": "private fixture error"})
                    return
                recycled.extend(ids)
                self.send_json({"state": True})
                return
            if self.path != "/web/lixian/?ct=lixian&ac=add_task_url":
                self.send_error(404)
                return
            if data == f"magnet:?xt=urn:btih:{preview_hash}".encode():
                submitted_preview = True
            elif data == f"magnet:?xt=urn:btih:{multi_hash}".encode():
                submitted_multi = True
            elif data == b"magnet:?xt=urn:btih:4123456789abcdef0123456789abcdef01234567":
                submitted_unchanged = True
            elif data == b"magnet:?xt=urn:btih:2123456789abcdef0123456789abcdef01234567":
                submitted_rename_only = True
            elif data.startswith(b"magnet:?xt=urn:btih:"):
                submitted_magnets += 1
            elif large_cleanup and data.startswith(b"ed2k://|file|"):
                submitted_ed2k = True
                self.send_json({"state": True, "data": [{"info_hash": ed2k_task_hash}]})
                return
            self.send_response(200 if data.startswith((b"magnet:?xt=urn:btih:", b"ed2k://|file|")) else 400)
            self.end_headers()

        def log_message(self, *args):
            pass

    return ThreadingHTTPServer(("127.0.0.1", 0), Fixture)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("mp4", type=Path, nargs="?", help="H.264 fixture longer than 12 seconds")
    parser.add_argument("--cleanup-only", action="store_true", help="Check cloud cleanup and autoplay with simulated media")
    parser.add_argument("--displays-only", action="store_true", help="Check display placement and restoration without video playback")
    parser.add_argument("--resume-only", action="store_true", help="Check just playback position in one WebView")
    parser.add_argument("--tabs-only", action="store_true", help="Check browser-tab restoration without media playback")
    parser.add_argument("--history-only", action="store_true", help="Check that opening a history entry keeps its window open")
    args = parser.parse_args()
    if not (args.cleanup_only or args.displays_only) and args.mp4 is None:
        parser.error("mp4 is required for playback modes")
    directory = Path(gettempdir()) / "115VideoWall-tests"
    directory.mkdir(parents=True, exist_ok=True)
    evidence = directory / f"smoke-{os.getpid()}.json"
    with serve(b"" if args.cleanup_only or args.displays_only else args.mp4.read_bytes(), large_cleanup=args.cleanup_only) as http:
        thread = Thread(target=http.serve_forever, daemon=True)
        thread.start()
        try:
            mode = ("--smoke-displays" if args.displays_only else "--smoke-cleanup" if args.cleanup_only else "--smoke-history" if args.history_only else "--smoke-browser-tabs" if args.tabs_only
                    else "--smoke-resume" if args.resume_only else "--smoke")
            process = subprocess.run(
                [str(args.exe.resolve()), mode,
                 f"http://127.0.0.1:{http.server_port}/", str(evidence)],
                timeout=130, check=False,
            )
            if not evidence.is_file():
                raise RuntimeError(f"The debug build exited without a result ({process.returncode})")
            result = json.loads(evidence.read_text(encoding="utf-8"))
            if process.returncode or args.resume_only or args.tabs_only or args.history_only or args.cleanup_only or args.displays_only:
                print(json.dumps(result, indent=2))
                return process.returncode
            restart_evidence = evidence.with_name(f"restart-{os.getpid()}.json")
            restart = subprocess.run(
                [str(args.exe.resolve()), "--smoke-restart", f"http://127.0.0.1:{http.server_port}/",
                 result["profileData"], str(restart_evidence)], timeout=45, check=False,
            )
            result["restart"] = json.loads(restart_evidence.read_text(encoding="utf-8"))
            print(json.dumps(result, indent=2))
            return restart.returncode
        finally:
            http.shutdown()


if __name__ == "__main__":
    raise SystemExit(main())
