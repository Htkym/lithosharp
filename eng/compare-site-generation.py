#!/usr/bin/env python3
"""Compare a small deterministic site on one runner; not a speed ranking."""
import hashlib
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

SDK = "11.0.100"
RUNTIME = "10.0.14"
FRAMEWORK = "net10.0"
PAGES = 100
HARNESS = Path("benchmarks/LithoSharp.Performance")
PROJECT = HARNESS / "LithoSharp.Performance.csproj"
ORDER = ("baseline", "candidate", "candidate", "baseline")
MATRIX = json.loads(Path(__file__).with_name("version-matrix.json").read_text(encoding="utf-8"))
RELEASE_BASELINE = MATRIX["performanceBaselineCommit"]
WORKLOADS = ("clean", "warm-cache", "no-op", "single-page-change", "layout-change")


def capture(args, cwd):
    return subprocess.check_output(args, cwd=cwd, text=True, timeout=60).strip()


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def files_manifest(root, exclude=()):
    return {p.relative_to(root).as_posix(): sha(p)
            for p in sorted(root.rglob("*"))
            if p.is_file() and p.name not in exclude}


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")


def overlay_harness(harness, common, framework):
    lock = harness / "packages.lock.json"
    if not lock.is_file():
        raise RuntimeError("Selected revision needs its own committed harness packages.lock.json")
    graph = json.loads(lock.read_bytes())
    if graph.get("version") not in (1, 2) or not isinstance(graph.get("dependencies"), dict):
        raise RuntimeError("Invalid selected-revision harness lock graph")
    if framework not in graph["dependencies"]:
        raise RuntimeError(f"Selected revision's harness lock does not support {framework}")
    if not (harness / PROJECT.name).is_file():
        raise RuntimeError("Selected revision needs its own committed harness project")
    if any(Path(name).name != name or Path(name).suffix != ".cs" for name in common):
        raise RuntimeError("Common harness files must be C# sources")
    for source in harness.glob("*.cs"):
        source.unlink()
    for name, data in common.items():
        (harness / name).write_bytes(data)
    return lock


def verify_lock(lock, expected):
    if not lock.is_file() or sha(lock) != expected:
        raise RuntimeError("Selected-revision harness lock changed during restore or build")


def validate_workloads(workloads):
    names = [item["Name"] for item in workloads]
    if len(names) != len(WORKLOADS) or set(names) != set(WORKLOADS):
        raise RuntimeError("Expected exactly one sample for each of the five site workloads")


def run(args, cwd, log, limit):
    started = time.monotonic()
    with log.open("w", encoding="utf-8") as stream:
        process = subprocess.run(args, cwd=cwd, stdout=stream,
                                 stderr=subprocess.STDOUT, timeout=limit)
    if process.returncode:
        raise RuntimeError(f"Command exited {process.returncode}; see {log.name}")
    return time.monotonic() - started


def resolve_baseline(repo, supplied):
    if supplied and supplied != "0" * 40:
        if not re.fullmatch(r"[0-9a-fA-F]{40}", supplied):
            raise ValueError("Baseline must be a full 40-character commit SHA")
        # A force-push's previous head may not be reachable from fetched branches.
        if subprocess.run(["git", "cat-file", "-e", supplied + "^{commit}"],
                          cwd=repo, stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL).returncode:
            subprocess.run(["git", "fetch", "--no-tags", "origin", supplied],
                           cwd=repo, check=True, timeout=120)
        return capture(["git", "rev-parse", supplied + "^{commit}"], repo), "requested-or-push-before"
    return capture(["git", "rev-parse", RELEASE_BASELINE + "^{commit}"], repo), "released-" + MATRIX["currentStableConsumerBaseline"]


def summarize(report):
    paired = report["comparisonKind"] == "feature-scope-difference"
    title = "comparison" if paired else "measurement"
    lines = [f"# Site generation {title}", "",
             f"Status: **{report['status']}**",
             f"Candidate: `{report.get('candidate', 'unknown')}`"]
    if paired:
        lines += [f"Baseline: `{report.get('baseline', 'unresolved')}`",
                  f"Baseline selection: {report.get('baselineSelection', 'unresolved')}",
                  "Each revision uses its own project and dependency lock. Pre-v6 revisions keep their compatible measurement sources.",
                  "Each observation records feature scope, including whether 404.html was generated.",
                  "Order A/B/B/A."]
    lines += [f"{report['framework']} with SDK {report['sdk']} and runtime {report['runtime']}. {report['pages']} Blog pages.",
              f"Acceptance: {report['acceptance']}.",
              "Generation time excludes restore and compilation. The v6 pipeline includes input reading, parsing and quality checks.", ""]
    if report.get("error"):
        lines += ["Failure: " + report["error"], "No failed observation was replaced or retried.", ""]
    if report.get("comparison"):
        lines += ["| Workload | Baseline median ms (range) | Candidate median ms (range) | Difference ms |",
                  "|---|---:|---:|---:|"]
        for item in report["comparison"]:
            a, b = item["baseline"], item["candidate"]
            lines.append(f"| {item['workload']} | {statistics.median(a):.2f} ({min(a):.2f}–{max(a):.2f}) | "
                         f"{statistics.median(b):.2f} ({min(b):.2f}–{max(b):.2f}) | "
                         f"{statistics.median(b)-statistics.median(a):+.2f} |")
        lines += ["", "Only two observations per revision: small differences are inconclusive.",
                  "Timing differences never fail this job.",
                  f"Final-state output bytes equal across all observations: **{report['finalStateOutputBytesEqual']}**.",
                  "Hashes cover only the final mutated corpus and output after layout-change, not each workload.",
                  "Output differences are reported for review, not automatically classified as defects.",
                  "The harness separately checks file counts and incremental invalidation invariants.",
                  "Only the internal .lithosharp-output-manifest.json is excluded from byte comparison."]
    if not paired and report["status"] == "completed":
        lines += ["| Workload | Elapsed ms |", "|---|---:|"]
        for workload in report["observations"][0]["workloads"]:
            lines.append(f"| {workload['Name']} | {workload['ElapsedMilliseconds']:.2f} |")
    return "\n".join(lines) + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", default=os.environ.get("BASELINE_SHA", ""))
    parser.add_argument("--sdk", default=SDK)
    parser.add_argument("--runtime", default=RUNTIME)
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default=FRAMEWORK)
    parser.add_argument("--candidate-only", action="store_true")
    parser.add_argument("--pages", type=int, choices=(100, 1000, 5000, 10000), default=PAGES)
    parser.add_argument("--output", type=Path)
    options = parser.parse_args()
    sdk, runtime, framework, pages = options.sdk, options.runtime, options.framework, options.pages
    binary = HARNESS / "bin" / "Release" / framework / "LithoSharp.Performance.dll"
    order = ("candidate",) if options.candidate_only else ORDER
    repo = Path(__file__).resolve().parents[1]
    output = (options.output or repo / ".local/site-generation-comparison").resolve()
    output.mkdir(parents=True, exist_ok=False)
    report = {"status": "incomplete", "sdk": sdk, "runtime": runtime, "framework": framework,
              "pages": pages, "comparisonKind": "candidate-only" if options.candidate_only else "feature-scope-difference",
              "acceptance": "not-evaluated", "observations": [], "setup": {}}
    try:
        candidate = capture(["git", "rev-parse", "HEAD"], repo)
        report["candidate"] = candidate
        revisions = {"candidate": candidate}
        if not options.candidate_only:
            baseline, reason = resolve_baseline(repo, options.baseline)
            report.update(baseline=baseline, baselineSelection=reason)
            revisions = {"baseline": baseline, **revisions}
        report["harnessFiles"] = {p.name: sha(p) for p in (repo / HARNESS).iterdir() if p.is_file()}
        shared = repo / "eng/performance"
        report["sharedHarnessFiles"] = files_manifest(shared)
        common = {p.name: p.read_bytes() for p in (repo / HARNESS).glob("*.cs") if p.is_file()}
        report["runner"] = {key: os.environ.get(key) for key in
                            ("RUNNER_OS", "RUNNER_ARCH", "ImageOS", "ImageVersion", "GITHUB_RUN_ID", "GITHUB_RUN_ATTEMPT")}
        (output / "dotnet-info.txt").write_text(capture(["dotnet", "--info"], repo) + "\n")
        cpu_command = ["powershell", "-NoProfile", "-Command", "Get-CimInstance Win32_Processor | Select-Object Name,NumberOfLogicalProcessors | ConvertTo-Json"] if os.name == "nt" else ["lscpu"]
        (output / "cpu.txt").write_text(capture(cpu_command, repo) + "\n")
        work = Path(tempfile.mkdtemp(prefix="lithosharp-compare-", dir=os.environ.get("RUNNER_TEMP")))
        trees = {}
        for label, commit in revisions.items():
            tree = work / label
            subprocess.run(["git", "worktree", "add", "--detach", str(tree), commit], cwd=repo, check=True, timeout=120)
            trees[label] = tree
            harness = tree / HARNESS
            if not (tree / "src/LithoSharp/LithoSharp.csproj").is_file():
                raise RuntimeError(f"{label} does not contain the compatible LithoSharp project")
            legacy = (tree / "src/LithoSharp/SiteGenerator.cs").is_file()
            sources = {p.name: p.read_bytes() for p in harness.glob("*.cs")} if legacy else common
            if not legacy:
                shutil.copytree(shared, tree / "eng/performance", dirs_exist_ok=True)
            lock = overlay_harness(harness, sources, framework)
            lock_hash = sha(lock)
            lock_evidence = output / f"{label}-packages.lock.json"
            shutil.copyfile(lock, lock_evidence)
            report["setup"][label] = {
                "status": "prepared", "commit": commit,
                "harnessSource": "selected-revision" if legacy else "candidate",
                "sourceHashes": {name: hashlib.sha256(data).hexdigest() for name, data in sources.items()},
                "sharedSourceHashes": files_manifest(tree / "eng/performance"),
                "lockSource": "selected revision's committed harness lock",
                "lockSha256": lock_hash, "lockEvidence": lock_evidence.name,
                "restoreMode": "locked"}
            write_json(output / "comparison.json", report)
            global_path = tree / "global.json"
            config = json.loads(global_path.read_text()) if global_path.exists() else {}
            config["sdk"] = {"version": sdk, "rollForward": "disable"}
            write_json(global_path, config)
            if capture(["dotnet", "--version"], tree) != sdk:
                raise RuntimeError("Unexpected SDK selection")
            restore = run(["dotnet", "restore", str(PROJECT), "--locked-mode"], tree,
                          output / f"{label}-restore.log", 300)
            verify_lock(lock, lock_hash)
            build = run(["dotnet", "build", str(PROJECT), "--no-restore", "--configuration", "Release",
                         "--framework", framework], tree,
                        output / f"{label}-build.log", 300)
            verify_lock(lock, lock_hash)
            report["setup"][label].update(status="completed", restoreSeconds=restore,
                                         buildSeconds=build, lockVerifiedAfterBuild=True,
                                         assemblies=files_manifest((tree / binary).parent))
            write_json(output / "comparison.json", report)
        for index, label in enumerate(order, 1):
            tree = trees[label]
            run_dir = output / f"{index:02d}-{label}"
            run_dir.mkdir()
            result = run_dir / "result.json"
            observation = {"order": index, "revision": label, "status": "started"}
            report["observations"].append(observation)
            write_json(output / "comparison.json", report)
            run(["dotnet", "exec", "--fx-version", runtime, str(tree / binary), "--size", str(pages),
                 "--mode", "site", "--smoke", "--output", str(result)], tree, run_dir / "run.log", 180)
            data = json.loads(result.read_text())
            if data["Environment"]["Runtime"] != runtime:
                raise RuntimeError("Actual benchmark runtime did not match the pin")
            for section in ("Environment", "Provenance"):
                if data[section]["Commit"] != revisions[label]:
                    raise RuntimeError(f"{section} commit did not match the selected revision")
                if data[section]["SdkVersion"] != sdk:
                    raise RuntimeError(f"{section} SDK did not match the pin")
            actual_framework = data["Provenance"]["DependencyVersions"].get("TargetFramework")
            if actual_framework != framework:
                raise RuntimeError(f"Provenance TargetFramework {actual_framework!r} did not match {framework}")
            if data["Corpus"]["PageCount"] != pages:
                raise RuntimeError("Actual corpus page count did not match the requested size")
            validate_workloads(data["Workloads"])
            # The harness mutates the corpus and site in place; these are final-state hashes.
            inputs = files_manifest(run_dir / f"corpus-{pages}")
            generated = files_manifest(run_dir / f"site-{pages}", (".lithosharp-output-manifest.json",))
            if not inputs or not generated:
                raise RuntimeError("Input or generated output is empty")
            write_json(run_dir / "final-input-files.json", inputs)
            write_json(run_dir / "final-output-files.json", generated)
            observation.update(status="completed", workloads=data["Workloads"], finalInputFiles=inputs,
                               finalOutputFiles=generated, provenance=data["Provenance"], identity=data.get("Identity"),
                               featureScope={"profile": "blog",
                                             "quality": data.get("Profile", {}).get("Quality", "disabled"),
                                             "measurementScope": data.get("Scope"),
                                             "automaticNotFoundPage": "404.html" in generated,
                                             "finalArtifactCount": len(generated)},
                               rawResult=str(result.relative_to(output)))
            write_json(output / "comparison.json", report)
        if not options.candidate_only:
            first = report["observations"][0]
            if any(x["finalInputFiles"] != first["finalInputFiles"] for x in report["observations"]):
                raise RuntimeError("The paired observations did not use the same inputs")
            report["finalStateOutputBytesEqual"] = all(x["finalOutputFiles"] == first["finalOutputFiles"] for x in report["observations"])
            report["comparison"] = []
            for name in WORKLOADS:
                row = {"workload": name}
                for label in revisions:
                    row[label] = [next(w["ElapsedMilliseconds"] for w in o["workloads"] if w["Name"] == name)
                                  for o in report["observations"] if o["revision"] == label]
                report["comparison"].append(row)
        report["status"] = "completed"
    except Exception as error:
        status = "timeout" if isinstance(error, subprocess.TimeoutExpired) else "failed"
        report.update(status=status, error=str(error))
        if report["observations"] and report["observations"][-1]["status"] == "started":
            report["observations"][-1]["status"] = status
        raise
    finally:
        write_json(output / "comparison.json", report)
        summary = summarize(report)
        (output / "summary.md").write_text(summary, encoding="utf-8")
        if os.environ.get("GITHUB_STEP_SUMMARY"):
            with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as stream:
                stream.write(summary)


if __name__ == "__main__":
    main()
