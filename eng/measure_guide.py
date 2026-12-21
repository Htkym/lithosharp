import argparse
import hashlib
import http.client
import json
from pathlib import Path
import shutil
import statistics
import subprocess
import tempfile
import time
import threading
from urllib.parse import urlsplit


def run(tool, site):
    start = time.perf_counter_ns()
    command = subprocess.run([tool, "build", site], capture_output=True, timeout=30)
    ms = (time.perf_counter_ns() - start) / 1e6
    if command.returncode:
        raise RuntimeError(command.stderr.decode())
    return round(ms, 3), command.stdout


def snapshot(site):
    dist = site / "dist"
    files = {}
    for path in dist.rglob("*"):
        name = path.relative_to(dist).as_posix()
        assert not any(part.startswith(".") for part in path.relative_to(dist).parts), name
        if not path.is_file():
            continue
        data = path.read_bytes()
        files[name] = hashlib.sha256(data).hexdigest()
        if name.startswith("guide/") and name.endswith(".html"):
            html = data.decode()
            assert html.count("<h1 ") == 1
            assert html.count('class="docs-toc"') == 1
            toc = html.split('class="docs-toc"', 1)[1].split("</nav>", 1)[0]
            assert 'href="#操作手順"' in toc and "配信画面の設定" not in toc
            assert '.html#操作手順"' in html and ".md#操作手順" not in html
    assert sum(name.endswith(".html") for name in files) == 48
    assert {"sitemap.xml", "search-index.json", "llms.txt", "llms-full.txt"} <= files.keys()
    return files


def preview(tool, site, count):
    times = []
    with subprocess.Popen([tool, "serve", site, "--format", "json", "--control-stdin"],
                          stdout=subprocess.PIPE, stdin=subprocess.PIPE) as server:
        try:
            startup = json.loads(server.stdout.readline())
            assert startup["event"] == "startup", startup
            reader = threading.Thread(target=server.stdout.read, daemon=True)
            reader.start()
            uri = urlsplit(startup["url"])
            sse = http.client.HTTPConnection(uri.hostname, uri.port, timeout=15)
            sse.request("GET", "/_lithosharp/reload")
            events = sse.getresponse()
            assert events.status == 200 and events.readline().startswith(b":")
            browser = http.client.HTTPConnection(uri.hostname, uri.port, timeout=15)
            path = site / "content" / "guide" / "1.md"
            original = path.read_bytes()
            for i in range(count):
                marker = f"guide-edit-{i}".encode()
                start = time.perf_counter_ns()
                path.write_bytes(original + b"\n" + marker + b"\n")
                while True:
                    line = events.readline()
                    assert line and not line.startswith(b"data: error"), line
                    if not line.startswith(b"data: reload"):
                        continue
                    delivered = time.perf_counter_ns()
                    browser.request("GET", "/guide/1.html")
                    response = browser.getresponse()
                    data = response.read()
                    assert response.status == 200
                    if marker in data:
                        times.append([round((delivered - start) / 1e6, 3),
                                      round((time.perf_counter_ns() - start) / 1e6, 3)])
                        break
            events.close()
            sse.close()
            browser.close()
        finally:
            server.stdin.close()
            try:
                server.wait(10)
            except subprocess.TimeoutExpired:
                server.kill()
                raise
        assert server.returncode == 0
    return times


def tree_hash(files):
    sha = hashlib.sha256()
    for name, digest in sorted(files.items()):
        sha.update(name.encode("utf-8") + b"\0" + bytes.fromhex(digest))
    return sha.hexdigest()


def measure(tool, source, count, interval):
    inputs = {p.relative_to(source).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
              for p in [source / "lithosharp.json", *(source / "content").rglob("*")] if p.is_file()}
    assert len(inputs) == 46, "Expected 45 manuscripts and one configuration"
    samples = {"cold": [], "warm": [], "sse": [], "http": []}
    baseline = None
    with tempfile.TemporaryDirectory(dir=source.parent) as temp:
        for i in range(count):
            site = Path(temp) / str(i)
            shutil.copytree(source / "content", site / "content")
            shutil.copy(source / "lithosharp.json", site)
            if interval:
                time.sleep(interval)
            for phase, message in [("cold", b"Published"), ("warm", b"Up to date")]:
                ms, output = run(tool, site)
                assert output.startswith(message), output
                samples[phase].append(ms)
                hashes = snapshot(site)
                if baseline is None:
                    baseline = hashes
                assert hashes == baseline
        for sse, http in preview(tool, site, count):
            samples["sse"].append(sse)
            samples["http"].append(http)
    report = {key: {"median": statistics.median(values), "ms": values} for key, values in samples.items()}
    report["evidence"] = {"toolSha256": hashlib.sha256(tool.read_bytes()).hexdigest(),
                          "inputSha256": tree_hash(inputs), "outputSha256": tree_hash(baseline),
                          "files": len(baseline), "intervalSeconds": interval}
    print(json.dumps(report, indent=2))
    assert statistics.median(samples["cold"]) <= 150
    assert statistics.median(samples["warm"]) <= 20
    assert statistics.median(samples["sse"]) <= 30
    assert statistics.median(samples["http"]) <= 30


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("tool", type=Path)
    parser.add_argument("source", type=Path)
    parser.add_argument("--count", type=int, default=7)
    parser.add_argument("--interval", type=float, default=0,
                        help="seconds to leave the filesystem idle before each cold trial, outside both timers")
    args = parser.parse_args()
    measure(args.tool.resolve(), args.source.resolve(), args.count, args.interval)
