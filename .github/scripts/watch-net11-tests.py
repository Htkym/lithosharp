import json
import os
import re
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path


QUIET_SECONDS = 120
METHOD = re.compile(r"[A-Za-z0-9_.$`+<>\[\],: ~-]+")
FRAME = re.compile(r"[A-Za-z0-9_.$-]+!" + METHOD.pattern)
THREAD = re.compile(r"Thread \(0x[0-9a-f]+\):", re.IGNORECASE)


def core_processes(parent, dotnet):
    proc = Path("/proc")
    app = Path("tests/LithoSharp.Tests/bin/Release/net11.0/LithoSharp.Tests").resolve()
    dll = os.fsencode(str(app) + ".dll")
    processes = {}
    for directory in proc.iterdir():
        if not directory.name.isdecimal():
            continue
        try:
            if directory.stat().st_uid != os.getuid():
                continue
            fields = (directory / "stat").read_text().rpartition(") ")[2].split()
            processes[int(directory.name)] = (int(fields[1]), fields[19])
        except (OSError, ValueError, IndexError):
            continue

    def parents(pid):
        while pid in processes and pid > 1:
            pid = processes[pid][0]
            yield pid

    matches = {}
    for pid in processes:
        if parent not in parents(pid):
            continue
        try:
            directory = proc / str(pid)
            executable = (directory / "exe").resolve(strict=True)
            args = (directory / "cmdline").read_bytes().split(b"\0")[1:3] if executable == dotnet else []
            if executable == app or args[:1] == [dll] or args == [b"exec", dll]:
                matches[pid] = processes[pid][1]
        except OSError:
            continue
    return {pid: start for pid, start in matches.items() if not matches.keys() & set(parents(pid))}


def capture_stack(test, dotnet, evidence):
    identity = core_processes(test.pid, dotnet)
    if len(identity) != 1:
        print(f"Managed stack unavailable: {len(identity)} matching outer net11 core processes.", flush=True)
        return
    pid = next(iter(identity))
    tools = Path(os.environ["RUNNER_TEMP"]) / "lithosharp-net11-diagnostics"
    try:
        install = subprocess.run(
            [dotnet, "tool", "install", "dotnet-stack", "--version", "10.0.750501",
             "--tool-path", tools, "--source", "https://api.nuget.org/v3/index.json", "--allow-roll-forward"],
            stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT, timeout=30,
        )
        if install.returncode:
            print(f"Managed stack tool installation exited {install.returncode}.", flush=True)
            return
        if test.poll() is not None or core_processes(test.pid, dotnet) != identity:
            print("Managed stack unavailable: the original net11 process ended or changed.", flush=True)
            return
        report = subprocess.run(
            [tools / "dotnet-stack", "report", "--process-id", str(pid)],
            capture_output=True, text=True, errors="replace", timeout=20,
        )
    except (OSError, subprocess.TimeoutExpired):
        print("Managed stack helper did not finish within its diagnostic bounds.", flush=True)
        return
    if report.returncode:
        print(f"Managed stack report exited {report.returncode}.", flush=True)
        return
    lines = [f"LithoSharp.Tests net11.0 PID {pid}"]
    for raw in report.stdout.splitlines():
        line = raw.strip()
        method = line.partition("(")[0].rstrip()
        if THREAD.fullmatch(line):
            lines.append(line)
        elif FRAME.fullmatch(method):
            lines.append(f"  {method}")
    if len(lines) == 1:
        print("Managed stack report supplied no recognized frames.", flush=True)
        return
    output = "\n".join(lines)
    print(output, flush=True)
    (evidence / "managed-stack.txt").write_text(output + "\n", encoding="utf-8")


def events(evidence, offsets):
    for path in sorted(evidence.glob("*.jsonl")):
        with path.open("rb") as file:
            file.seek(offsets.get(path, 0))
            while line := file.readline():
                if not line.endswith(b"\n"):
                    break
                offsets[path] = file.tell()
                row = json.loads(line)
                if METHOD.fullmatch(row["method"]):
                    yield row


def main(evidence, arguments):
    evidence.mkdir(parents=True, exist_ok=True)
    dotnet = Path(shutil.which("dotnet")).resolve()
    test = subprocess.Popen([dotnet, *arguments], env={**os.environ, "LITHOSHARP_CI_TEST_PROGRESS": str(evidence)})
    offsets, active = {}, {}
    last_finish = None
    completed = 0
    last_progress = last_summary = time.monotonic()
    captured = False
    observation_failed = False
    while test.poll() is None:
        try:
            for row in events(evidence, offsets):
                if row["phase"] == "started":
                    active[row["id"]] = row
                elif row["phase"] == "ended":
                    active.pop(row["id"], None)
                    completed += 1
                    last_finish = row
                    last_progress = time.monotonic()
            now = time.monotonic()
            if last_finish and now - last_summary >= 45:
                last_summary = now
                print(f"net11 core: {completed} test hooks ended; latest {last_finish['method']}.", flush=True)
            if not captured and now - last_progress >= QUIET_SECONDS:
                captured = True
                oldest = sorted(active.values(), key=lambda row: row["at"])[:12]
                state = {"observedAt": datetime.now(timezone.utc).isoformat(), "completed": completed,
                         "lastEnded": last_finish, "openCount": len(active), "oldestOpen": oldest}
                text = json.dumps(state, indent=2)
                print(f"net11 core: no test end in {QUIET_SECONDS}s.\n{text}", flush=True)
                (evidence / "no-progress.json").write_text(text + "\n", encoding="utf-8")
                if not oldest:
                    capture_stack(test, dotnet, evidence)
        except (OSError, ValueError, KeyError) as error:
            if not observation_failed:
                print(f"net11 diagnostic observer failed: {type(error).__name__}.", flush=True)
                observation_failed = True
        try:
            test.wait(timeout=5)
        except subprocess.TimeoutExpired:
            pass
    return test.returncode if test.returncode >= 0 else 128 - test.returncode


if __name__ == "__main__":
    raise SystemExit(main(Path(sys.argv[1]).resolve(), sys.argv[2:]))
