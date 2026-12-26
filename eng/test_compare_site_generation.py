"""Pure-Python runner regression tests; no dotnet, Git, Node or measurements."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location(
    "site_comparison", Path(__file__).with_name("compare-site-generation.py"))
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class RunnerContractTests(unittest.TestCase):
    def test_overlay_preserves_each_revisions_project_and_exact_lock(self):
        common = {"Program.cs": b"common source"}
        with tempfile.TemporaryDirectory() as temporary:
            for arm, frameworks in (("baseline", ["net10.0"]), ("candidate", ["net10.0", "net11.0"])):
                harness = Path(temporary) / arm
                harness.mkdir()
                original = json.dumps({"version": 1, "dependencies": dict.fromkeys(frameworks, {})}).encode()
                project = harness / runner.PROJECT.name
                project.write_text(";".join(frameworks))
                (harness / "packages.lock.json").write_bytes(original)
                (harness / "stale.cs").write_text("old source")
                lock = runner.overlay_harness(harness, common, "net10.0")
                self.assertEqual(lock.read_bytes(), original)
                self.assertEqual(project.read_text(), ";".join(frameworks))
                self.assertEqual((harness / "Program.cs").read_bytes(), common["Program.cs"])
                self.assertFalse((harness / "stale.cs").exists())

    def test_missing_lock_fails_before_overlay(self):
        with tempfile.TemporaryDirectory() as temporary:
            harness = Path(temporary)
            sentinel = harness / "Program.cs"
            sentinel.write_text("original")
            with self.assertRaisesRegex(RuntimeError, "own committed"):
                runner.overlay_harness(harness, {}, "net10.0")
            self.assertEqual(sentinel.read_text(), "original")

    def test_invalid_inputs_fail_before_overlay(self):
        with tempfile.TemporaryDirectory() as temporary:
            harness = Path(temporary)
            lock = harness / "packages.lock.json"
            (harness / runner.PROJECT.name).touch()
            source = harness / "Program.cs"
            source.write_text("original")
            net10_lock = b'{"version":1,"dependencies":{"net10.0":{}}}'
            for contents, common, framework, error in (
                    (b'{}', {}, "net10.0", "Invalid"),
                    (net10_lock, {}, "net11.0", "does not support net11.0"),
                    (net10_lock, {"packages.lock.json": b"wrong arm"}, "net10.0", "C# sources")):
                lock.write_bytes(contents)
                with self.assertRaisesRegex(RuntimeError, error):
                    runner.overlay_harness(harness, common, framework)
                self.assertEqual(lock.read_bytes(), contents)
                self.assertEqual(source.read_text(), "original")

    def test_changed_or_missing_lock_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            lock = Path(temporary) / "packages.lock.json"
            lock.write_text("original")
            expected = runner.sha(lock)
            lock.write_text("changed")
            with self.assertRaisesRegex(RuntimeError, "lock changed"):
                runner.verify_lock(lock, expected)
            lock.unlink()
            with self.assertRaisesRegex(RuntimeError, "lock changed"):
                runner.verify_lock(lock, expected)

    def test_exact_five_workloads_include_warm_cache(self):
        rows = [{"Name": name} for name in runner.WORKLOADS]
        runner.validate_workloads(rows)
        runner.validate_workloads(list(reversed(rows)))
        self.assertIn("warm-cache", runner.WORKLOADS)
        for invalid in (rows[:1] + rows[2:], rows + [rows[0]], rows[:-1] + [rows[0]],
                        rows + [{"Name": "unexpected"}]):
            with self.assertRaisesRegex(RuntimeError, "exactly one"):
                runner.validate_workloads(invalid)

    def test_default_and_zero_baseline_resolve_to_release_600(self):
        with patch.object(runner, "capture", return_value=runner.RELEASE_BASELINE) as capture:
            for supplied in ("", "0" * 40):
                sha, reason = runner.resolve_baseline(Path("unused"), supplied)
                self.assertEqual(sha, "46495911c17a5df442b39e6c381ae9cc143001d8")
                self.assertEqual(reason, "released-6.0.0")
                self.assertEqual(capture.call_args.args[0][-1], sha + "^{commit}")

    def test_net10_comparison_retains_single_target_baseline(self):
        report = self.run_comparison("net10.0", "10.0.15")
        self.assertEqual(report["comparisonKind"], "feature-scope-difference")
        self.assertEqual([item["revision"] for item in report["observations"]], list(runner.ORDER))
        self.assertEqual({row["workload"] for row in report["comparison"]}, set(runner.WORKLOADS))
        self.assertFalse(report["finalStateOutputBytesEqual"])
        self.assertEqual(report["setup"]["baseline"]["harnessSource"], "selected-revision")
        self.assertEqual(report["setup"]["candidate"]["harnessSource"], "candidate")

    def test_net11_measurement_does_not_require_a_net11_baseline(self):
        report = self.run_comparison("net11.0", "11.0.0", "--candidate-only")
        self.assertEqual(report["comparisonKind"], "candidate-only")
        self.assertEqual([item["revision"] for item in report["observations"]], ["candidate"])
        self.assertNotIn("baseline", report)
        self.assertNotIn("comparison", report)

    def test_net11_measurement_rejects_net10_provenance(self):
        with self.assertRaisesRegex(RuntimeError, r"Provenance TargetFramework 'net10\.0' did not match net11\.0"):
            self.run_comparison("net11.0", "11.0.0", "--candidate-only", recorded_framework="net10.0")

    def run_comparison(self, framework, runtime, *flags, recorded_framework=None):
        with tempfile.TemporaryDirectory() as temporary:
            repo = Path(temporary) / "repo"
            harness = repo / runner.HARNESS
            harness.mkdir(parents=True)
            (harness / "Program.cs").write_text("common")
            (harness / runner.PROJECT.name).write_text("net10.0;net11.0")
            (repo / "eng/performance").mkdir(parents=True)
            work = Path(temporary) / "work"
            work.mkdir()
            output = Path(temporary) / "results"
            candidate = "c" * 40
            sdk = "11.0.123"
            binary = runner.HARNESS / "bin" / "Release" / framework / "LithoSharp.Performance.dll"

            def capture(args, cwd):
                if args[0] == "git":
                    if flags:
                        self.assertEqual(args[-1], "HEAD")
                    return candidate if args[-1] == "HEAD" else runner.RELEASE_BASELINE
                if args[-1] == "--version":
                    self.assertEqual(json.loads((cwd / "global.json").read_text())["sdk"],
                                     {"version": sdk, "rollForward": "disable"})
                    return sdk
                return "fixture environment"

            def checkout(args, **kwargs):
                self.assertEqual(args[:3], ["git", "worktree", "add"])
                tree = Path(args[-2])
                target = tree / runner.HARNESS
                target.mkdir(parents=True)
                frameworks = ["net10.0"] if tree.name == "baseline" else ["net10.0", "net11.0"]
                (target / runner.PROJECT.name).write_text(";".join(frameworks))
                (target / "packages.lock.json").write_text(json.dumps({"version": 1,
                    "dependencies": {tfm: {"arm": tree.name} for tfm in frameworks}}))
                product = tree / "src/LithoSharp/LithoSharp.csproj"
                product.parent.mkdir(parents=True)
                product.write_text("unchanged " + tree.name)
                if tree.name == "baseline":
                    (product.parent / "SiteGenerator.cs").touch()
                    (target / "Program.cs").write_text("released")

            def command(args, tree, log, limit):
                if args[1] == "restore":
                    self.assertIn("--locked-mode", args)
                    self.assertNotIn("--framework", args)
                    self.assertEqual((tree / runner.PROJECT).read_text(),
                                     "net10.0" if tree.name == "baseline" else "net10.0;net11.0")
                    self.assertEqual((tree / runner.HARNESS / "Program.cs").read_text(),
                                     "released" if tree.name == "baseline" else "common")
                if args[1] == "build":
                    self.assertEqual(args[args.index("--framework") + 1], framework)
                    (tree / binary).parent.mkdir(parents=True)
                    (tree / binary).write_bytes(b"fixture")
                if args[1] == "exec":
                    self.assertEqual(args[2:5], ["--fx-version", runtime, str(tree / binary)])
                    result = Path(args[-1])
                    identity = {"Runtime": runtime, "SdkVersion": sdk,
                                "Commit": runner.RELEASE_BASELINE if tree.name == "baseline" else candidate}
                    provenance = {**identity, "DependencyVersions": {"TargetFramework": recorded_framework or framework}}
                    runner.write_json(result, {"Environment": identity, "Provenance": provenance,
                        "Corpus": {"PageCount": 100}, "Workloads": [
                            {"Name": name, "ElapsedMilliseconds": 1} for name in runner.WORKLOADS]})
                    for directory in ("corpus-100", "site-100"):
                        folder = result.parent / directory
                        folder.mkdir()
                        (folder / "page.html").write_text("same")
                    if tree.name == "candidate":
                        (result.parent / "site-100/404.html").write_text("not found")
                return 0.01

            with patch.object(runner, "__file__", str(repo / "eng/compare-site-generation.py")), \
                 patch.object(runner.sys, "argv", ["runner", "--output", str(output), "--framework", framework,
                                                  "--sdk", sdk, "--runtime", runtime, *flags]), \
                 patch.dict(runner.os.environ, {"BASELINE_SHA": "", "GITHUB_STEP_SUMMARY": ""}), \
                 patch.object(runner, "capture", side_effect=capture), \
                 patch.object(runner.subprocess, "run", side_effect=checkout), \
                 patch.object(runner, "run", side_effect=command), \
                 patch.object(runner.tempfile, "mkdtemp", return_value=str(work)):
                runner.main()
            report = json.loads((output / "comparison.json").read_text())
            self.assertEqual(report["status"], "completed")
            self.assertEqual(report["acceptance"], "not-evaluated")
            self.assertEqual((report["framework"], report["runtime"], report["sdk"]), (framework, runtime, sdk))
            for arm, setup in report["setup"].items():
                self.assertTrue(setup["lockVerifiedAfterBuild"])
                self.assertEqual(setup["lockSha256"], runner.sha(output / setup["lockEvidence"]))
                self.assertEqual(json.loads((output / setup["lockEvidence"]).read_text())[
                    "dependencies"][framework]["arm"], arm)
                self.assertEqual((work / arm / "src/LithoSharp/LithoSharp.csproj").read_text(),
                                 "unchanged " + arm)
            return report

    def test_summary_discloses_feature_scope_and_incomplete_acceptance(self):
        report = {"status": "failed", "sdk": runner.SDK, "runtime": runner.RUNTIME,
                  "framework": runner.FRAMEWORK, "pages": 100, "comparisonKind": "feature-scope-difference",
                  "acceptance": "not-evaluated", "error": "fixture failure"}
        summary = runner.summarize(report)
        self.assertIn("Acceptance: not-evaluated", summary)
        self.assertIn("404.html", summary)
        self.assertIn("fixture failure", summary)
        self.assertNotIn("Status: **completed**", summary)


if __name__ == "__main__":
    unittest.main()
