import os
import re
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path


PROC = Path("/proc")
RESULT = re.compile(r"^(passed|failed|skipped|error|timed out|canceled|cancelled) \S")
RUN_OUTPUT = re.compile(
    r"^(?:Running tests from |Test run summary:|Test run completed with |Exit code:|"
    r"Build failed with |Unhandled exception|\S.*\.dll \(net11\.0\|x64\) (?:passed|failed)|"
    r"  (?:total|failed|succeeded|skipped|duration|errors|timed out|canceled|cancelled): )"
)
FAILURE_DETAIL = re.compile(r"^  (?!\s)(?:\[Test Failure\]|\[Error\]|[\w.]+Exception:|at )|^    at ")
THREAD = re.compile(r"Thread \(0x[0-9a-fA-F]+\):", re.IGNORECASE)
FRAME = re.compile(r"[A-Za-z0-9_.$-]+![A-Za-z0-9_.$`+<>\[\],: ~-]+")


def report_results(lines, progress):
    failed = False
    for raw in lines:
        line = raw.rstrip("\r\n")
        result = RESULT.match(line)
        if result:
            failed = result[1] not in {"passed", "skipped"}
            progress()
            print(line, flush=True)
        elif RUN_OUTPUT.match(line) or (failed and FAILURE_DETAIL.match(line)):
            print(line, flush=True)


def process_identity(pid):
    try:
        fields = (PROC / str(pid) / "stat").read_text().rpartition(") ")[2].split()
        return int(fields[1]), fields[19]
    except (OSError, ValueError, IndexError):
        return 0, None


def belongs_to(pid, ancestor):
    while pid > 1:
        pid, _ = process_identity(pid)
        if pid == ancestor:
            return True
    return False


def find_core_test(ancestor, app, dotnet):
    targets = []
    for entry in PROC.iterdir():
        if not entry.name.isdecimal():
            continue
        try:
            pid = int(entry.name)
            identity = process_identity(pid)
            if not identity[1] or entry.stat().st_uid != os.getuid() or not belongs_to(pid, ancestor):
                continue
            exe = (entry / "exe").resolve(strict=True)
            if exe == dotnet:
                args = (entry / "cmdline").read_bytes().split(b"\0")[1:3]
                dll = os.fsencode(str(app) + ".dll")
                if args[:1] == [dll] or args == [b"exec", dll]:
                    targets.append((pid, identity))
            elif exe == app:
                targets.append((pid, identity))
        except OSError:
            continue
    return [target for target in targets
            if not any(belongs_to(target[0], other[0]) for other in targets if target != other)]


def sample_stack(test, dotnet, workspace, destination):
    app = workspace / "tests/LithoSharp.Tests/bin/Release/net11.0/LithoSharp.Tests"
    matches = find_core_test(test.pid, app, dotnet)
    if len(matches) != 1:
        print(f"Managed stack unavailable: {len(matches)} matching net11.0 core test processes.", flush=True)
        return
    pid, identity = matches[0]
    tools = Path(os.environ["RUNNER_TEMP"]) / "lithosharp-ubuntu-net11-tools"
    try:
        install = subprocess.run(
            [dotnet, "tool", "install", "dotnet-stack", "--version", "10.0.750501",
             "--tool-path", tools, "--source", "https://api.nuget.org/v3/index.json", "--allow-roll-forward"],
            stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT, timeout=45,
        )
        if install.returncode:
            print(f"Managed stack unavailable: dotnet-stack install exit {install.returncode}.", flush=True)
            return
        if (test.poll() is not None or process_identity(pid) != identity
                or find_core_test(test.pid, app, dotnet) != matches):
            print("Managed stack unavailable: the original net11.0 core test process changed.", flush=True)
            return
        stack = subprocess.run(
            [tools / "dotnet-stack", "report", "--process-id", str(pid)],
            capture_output=True, text=True, errors="replace", timeout=30,
        )
    except subprocess.TimeoutExpired:
        print("Managed stack unavailable: the diagnostics helper timed out.", flush=True)
        return
    except (OSError, KeyError):
        print("Managed stack unavailable: the diagnostics helper could not start.", flush=True)
        return
    if stack.returncode:
        print(f"Managed stack unavailable: dotnet-stack report exit {stack.returncode}.", flush=True)
        return
    report = [f"Managed stack for LithoSharp.Tests net11.0 PID {pid}"]
    for raw in stack.stdout.splitlines():
        line = raw.strip()
        method = line.partition("(")[0].rstrip()
        if THREAD.fullmatch(line):
            report.append(line)
        elif FRAME.fullmatch(method):
            report.append(f"  {method}")
    if len(report) == 1:
        print("Managed stack unavailable: dotnet-stack returned no recognized frames.", flush=True)
        return
    content = "\n".join(report)
    print(content, flush=True)
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(content + "\n", encoding="utf-8")


def main(destination, arguments):
    workspace = Path.cwd().resolve()
    dotnet = Path(shutil.which("dotnet")).resolve()
    test = subprocess.Popen(
        [dotnet, *arguments, "--output", "Detailed", "--ansi", "off", "--progress", "off"],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace",
        env={**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en"},
    )
    finished = threading.Event()
    last_result = time.monotonic()

    def progress():
        nonlocal last_result
        last_result = time.monotonic()

    def observe():
        while not finished.wait(max(0, last_result + 1800 - time.monotonic())):
            if time.monotonic() - last_result >= 1800:
                try:
                    sample_stack(test, dotnet, workspace, destination)
                except OSError:
                    print("Managed stack unavailable: process metadata or report storage failed.", flush=True)
                return

    watcher = threading.Thread(target=observe)
    watcher.start()
    try:
        with test.stdout as output:
            report_results(output, progress)
        code = test.wait()
    finally:
        finished.set()
        watcher.join()
    if code:
        print(f"net11.0 dotnet test exit code: {code}.", flush=True)
    return code if code >= 0 else 128 - code


if __name__ == "__main__":
    raise SystemExit(main(Path(sys.argv[1]), sys.argv[2:]))
