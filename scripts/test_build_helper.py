"""Exercise the real SDK, both helper entry points and a tiny console stand-in for Desktop."""

import fnmatch
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import tempfile
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[1]
PROJECT = "src/TauTick.Desktop/TauTick.Desktop.csproj"
WINDOWS = os.name == "nt"
OUTPUT_OVERRIDES = dict(oUtDiR="bin/Release/net10.0/", BaseOutputPath="bin/", OutputPath="bin/Debug/",
                        BaseIntermediateOutputPath="obj/", IntermediateOutputPath="obj/Debug/",
                        MSBuildProjectExtensionsPath="obj/", RestoreOutputPath="obj/",
                        useartifactsoutput="false", UseArtifactsIntermediateOutput="false",
                        IncludeProjectNameInArtifactsPaths="false", ArtifactsPivots="release",
                        PdbFile="bin/Release/net10.0/TauTick.Desktop.pdb", eRrOrLoG="obj/Debug/analysis.sarif",
                        GeneratedGlobalUsingsFile="obj/Release/Generated.g.cs")


def sdk_environment():
    # Keep the suite's own direct SDK builds inside its disposable fixture.
    allowed = (ROOT / "scripts/BuildHelper/sdk-environment.txt").read_text().splitlines()
    return {k: v for k, v in os.environ.items() if any(fnmatch.fnmatchcase(k.upper(), p) for p in allowed)}


class BuildHelperTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="build helper ")
        cls.addClassCleanup(scratch.cleanup)
        cls.work = Path(scratch.name)
        subprocess.run(["dotnet", "build", "scripts/BuildHelper", "-c", "Debug",
                        "--artifacts-path", cls.work, "-noAutoResponse"],
                       cwd=ROOT, env=sdk_environment(), check=True)
        cls.helper = ["dotnet", cls.work / "bin/BuildHelper/debug/BuildHelper.dll"]

    def setUp(self):
        self.repo = self.work / self._testMethodName
        self.repo.mkdir()
        self.env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        self.env.update(GIT_CONFIG_GLOBAL=str(self.repo / "user.gitconfig"),
                        GIT_CONFIG_NOSYSTEM="1", XDG_DATA_HOME=str(self.work / "profile"))
        self.git("init", "--quiet")
        for file in ("Directory.Build.props", "global.json", "NuGet.Config", "run.ps1", "run.sh"):
            shutil.copyfile(ROOT / file, self.repo / file)
        shutil.copytree(ROOT / "scripts/BuildHelper", self.repo / "scripts/BuildHelper",
                        ignore=shutil.ignore_patterns("bin", "obj"))
        self.launcher = (["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                          "-File", self.repo / "run.ps1"] if WINDOWS else ["bash", self.repo / "run.sh"])
        project = self.repo / PROJECT
        project.parent.mkdir(parents=True)
        project.write_text("""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <Target Name="FailTest" BeforeTargets="VSTest"><Error Text="Deliberate test failure" /></Target>
</Project>""")
        (self.repo / "TauTick.slnx").write_text(f'<Solution><Project Path="{PROJECT}" /></Solution>')
        shutil.copyfile(ROOT / "scripts/BuildHelper/packages.lock.json", project.with_name("packages.lock.json"))
        project.with_name("Program.cs").write_text("""
if (Environment.GetEnvironmentVariable("GATE") is string gate)
{
    if (args.Length == 0 && Environment.GetEnvironmentVariable("SPAWN_WORKER") == "1")
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(Program).Assembly.Location, "worker" },
            RedirectStandardOutput = true, RedirectStandardError = true
        });
        for (int i = 0; i < 1800 && !File.Exists(gate + ".exit"); i++) Thread.Sleep(100);
        return int.Parse(Environment.GetEnvironmentVariable("APP_EXIT") ?? "37");
    }
    File.WriteAllText(gate + ".ready", AppContext.BaseDirectory);
    for (int i = 0; i < 1800 && !File.Exists(gate); i++) Thread.Sleep(100);
}
return int.Parse(Environment.GetEnvironmentVariable("APP_EXIT") ?? "0");
""")

    def git(self, *args):
        subprocess.run(["git", *args], cwd=self.repo, env=self.env, check=True)

    def invoke(self, *args, status=0, **env):
        result = subprocess.run([*self.helper, *args], cwd=self.repo, env={**self.env, **env},
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=120)
        self.assertEqual(status, result.returncode, result.stdout)
        return result.stdout

    @staticmethod
    def path(output, prefix="Run: "):
        return Path(next(line[len(prefix):] for line in output.splitlines() if line.startswith(prefix)))

    def remove_fixture(self, directory):
        # A retained fixture on Windows lives under LocalApplicationData, outside scratch.
        if directory.exists():
            self.assertEqual("TauTick.Build", directory.parents[2].name)
            self.assertEqual(32, len(directory.name))
            self.assertEqual(self.repo, Path(json.loads((directory / "owner.json").read_text())["Worktree"]))
            shutil.rmtree(directory)

    def test_precedence_and_retained_runs(self):
        self.git("config", "--global", "buildhelper.retention", "keep")
        output = self.invoke()
        self.assertIn("Retention: keep (user)", output)
        kept = self.path(output)
        self.addCleanup(self.remove_fixture, kept)
        self.git("config", "--local", "buildhelper.retention", "on-failure")
        output = self.invoke(APP_EXIT="27", status=27)
        self.assertIn("Retention: on-failure (clone)", output)
        failed = self.path(output)
        self.addCleanup(self.remove_fixture, failed)
        self.assertFalse(self.path(self.invoke()).exists())
        self.git("config", "--local", "buildhelper.retention", "invalid")
        self.assertNotIn("Run: ", self.invoke(status=1))
        self.assertNotIn("Run: ", self.invoke("--retention", "invalid", status=1))
        self.assertNotIn("Run: ", self.invoke("--task", "../untrusted", status=1))
        output = self.invoke("--retention", "discard", APP_EXIT="23", status=23)
        self.assertIn("Retention: discard (invocation)", output)
        self.assertFalse(self.path(output).exists())
        self.invoke("clean")
        for run in (kept, failed):
            self.assertTrue((run / "artifacts/bin").is_dir())

    def test_failed_stages_and_durable_reports(self):
        output = self.invoke("verify", status=1)
        self.assertIn("Deliberate test failure", output)
        reports = self.path(output, "Reports: ")
        self.assertTrue(reports.is_dir())
        self.assertFalse(self.path(output).exists())
        reports.rmdir()
        project = self.repo / PROJECT
        project.with_name("Program.cs").write_text("deliberate compilation error")
        output = self.invoke(status=1)
        self.assertIn("error CS", output)
        self.assertFalse(self.path(output).exists())
        project.with_name("packages.lock.json").write_text("invalid json")
        output = self.invoke(status=1)
        self.assertNotIn("error CS", output)
        self.assertFalse(self.path(output).exists())

    def start(self, gate, command=None, **env):
        process = subprocess.Popen([*(command or self.helper), "--task", "TAU-72"],
                                   env=dict(self.env, GATE=str(gate), **env), cwd=self.repo,
                                   stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        self.addCleanup(self.stop, process, gate)
        return process

    @staticmethod
    def stop(process, gate):
        gate.with_suffix(".exit").touch()
        gate.touch()
        process.communicate(timeout=90)

    def ready(self, process, gate):
        ready = gate.with_suffix(".ready")
        for _ in range(1200):
            if ready.exists() and (path := ready.read_text()):
                return Path(path).parents[3]
            if process.poll() is not None:
                self.fail(process.communicate()[0])
            time.sleep(.1)
        self.fail("Fixture did not start")

    def inventory(self):
        return {p.relative_to(self.repo): hashlib.sha256(p.read_bytes()).digest() if p.is_file() else None
                for p in self.repo.rglob("*") if ".git" not in p.parts}

    def parent_response_file(self):
        response = self.repo.parent / "Directory.Build.rsp"
        response.write_text("-p:OutDir=bin/Release/net10.0/\n-p:BaseIntermediateOutputPath=obj/\n")
        self.addCleanup(response.unlink)

    def test_simultaneous_launchers_and_cleanup_boundaries(self):
        a, b = self.work / "a", self.work / "b"
        for project in ("scripts/BuildHelper/BuildHelper.csproj", PROJECT):
            path = self.repo / project
            for config in ("Debug", "Release"):
                subprocess.run(["dotnet", "build", project, "-c", config, "-noAutoResponse",
                                "-p:RestoreLockedMode=true", "-v:q"], cwd=self.repo, env=sdk_environment(), check=True)
                for suffix in ("dll", "pdb"):
                    self.assertTrue((path.parent / "bin" / config / "net10.0" / f"{path.stem}.{suffix}").is_file())
        sentinels = [self.repo / file for file in ("recording", "settings", "package.zip", "cache/nupkg")]
        sentinels.extend((self.repo / PROJECT).parent / file for file in ("bin/Debug/a", "bin/Release/b", "obj/c"))
        for file in sentinels:
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_text("unchanged")
        before = self.inventory()
        # Even bootstrapping list must leave the prebuilt Release symbols intact.
        subprocess.run([*self.launcher, "list"], cwd=self.repo, check=True,
                       env=dict(self.env, OutDir="bin/Release/net10.0/", pDbFiLe="bin/Release/net10.0/BuildHelper.pdb"))
        self.assertEqual(before, self.inventory())
        self.parent_response_file()
        one = self.start(a, self.launcher, APP_EXIT="31", Configuration="Release", **OUTPUT_OVERRIDES)
        two = self.start(b, self.launcher, BaseIntermediateOutputPath="obj/")
        first, second = self.ready(one, a), self.ready(two, b)
        self.assertNotEqual(first, second)
        self.assertEqual(first.parent, second.parent)
        self.assertEqual(before, self.inventory())
        self.invoke("clean")
        a.touch()
        output = one.communicate(timeout=30)[0]
        self.assertEqual(31, one.returncode, output)
        self.assertIn("Retention: discard (default)", output)
        self.assertFalse(first.exists())
        self.assertTrue(second.is_dir())
        self.assertIsNone(two.poll())
        hazard = second / "artifacts/obj/hazard"
        if WINDOWS:
            lock = hazard.open("w")
        else:
            hazard.symlink_to(self.repo, target_is_directory=True)
        try:
            b.touch()
            output = two.communicate(timeout=30)[0]
            self.assertEqual(0, two.returncode, output)
            self.assertIn("Cleanup failed", output)
            self.assertIn("Cleanup failed", self.invoke("clean", status=1))
        finally:
            if WINDOWS:
                lock.close()
            else:
                hazard.unlink()
        if WINDOWS:
            import _winapi
            junction = second / "artifacts/junction"
            _winapi.CreateJunction(str(self.repo), str(junction))
            try:
                self.assertIn("Unexpected link", self.invoke("clean", status=1))
            finally:
                junction.rmdir()
        self.invoke("clean")
        self.assertFalse(second.exists())
        self.assertEqual(before, self.inventory())
        for file in sentinels:
            self.assertEqual("unchanged", file.read_text())

    def test_crash_skips_surviving_child_and_uncertain_records(self):
        gate = self.repo / "finish"
        process = self.start(gate)
        run = self.ready(process, gate)
        process.kill()
        process.wait(timeout=10)
        self.assertIn("Skipped (live)", self.invoke("clean"))
        other = run.parent / uuid.uuid4().hex
        other.mkdir()
        try:
            shutil.copyfile(run / "owner.json", other / "owner.json")
            gate.touch()
            process.communicate(timeout=10)
            for _ in range(50):
                if "Abandoned:" in self.invoke("list"):
                    break
                time.sleep(.1)
            self.assertTrue(run.exists())
            self.invoke("clean")
            self.assertFalse(run.exists())
            self.assertTrue(other.is_dir())
            (other / "owner.json").write_text("bad")
            self.assertIn("Skipped (uncertain)", self.invoke("clean"))
        finally:
            (other / "owner.json").unlink(missing_ok=True)
            other.rmdir()

    def test_worker_outlives_parent_and_blocks_both_cleanup_paths(self):
        for crash in (False, True):
            with self.subTest(crash=crash):
                gate = self.repo / f"worker-{crash}"
                process = self.start(gate, SPAWN_WORKER="1")
                run = self.ready(process, gate)
                if crash:
                    process.kill()
                gate.with_suffix(".exit").touch()
                # On Windows the worker can also inherit the output pipe.
                # Wait for the helper alone until we release the worker.
                process.wait(timeout=30)
                for _ in range(30):
                    output = self.invoke("clean")
                    if "Skipped (live)" not in output:
                        break
                    time.sleep(.1)
                self.assertIn("workers active", output)
                self.assertTrue((run / "artifacts/bin/TauTick.Desktop/debug/TauTick.Desktop.dll").is_file())
                gate.touch()
                output = process.communicate(timeout=30)[0]
                if not crash:
                    self.assertEqual(37, process.returncode, output)
                    self.assertIn("workers active", output)
                for _ in range(30):
                    if "Abandoned:" in self.invoke("list"):
                        break
                    time.sleep(.1)
                self.invoke("clean")
                self.assertFalse(run.exists())

    def test_cleanup_waits_for_worker_after_success(self):
        gate = self.repo / "finish"
        process = self.start(gate, SPAWN_WORKER="1", APP_EXIT="0")
        run = self.ready(process, gate)
        gate.with_suffix(".exit").touch()
        # A background build tool can shut down after the application.
        time.sleep(2)
        self.assertIsNone(process.poll())
        self.assertTrue(run.exists())
        gate.touch()
        output = process.communicate(timeout=30)[0]
        self.assertEqual(0, process.returncode, output)
        self.assertFalse(run.exists(), output)

    def test_separate_test_project_logs_and_reports(self):
        tests = self.repo / "tests"
        tests.mkdir()
        for path in ("Directory.Packages.props", "tests/Directory.Build.props"):
            shutil.copyfile(ROOT / path, self.repo / path)
        # Reuse the repository's locked test stack without its production reference.
        lock = json.loads((ROOT / "tests/TauTick.MarketData.Tests/packages.lock.json").read_text())
        packages = lock["dependencies"]["net10.0"]
        lock["dependencies"]["net10.0"] = {k: v for k, v in packages.items() if v["type"] != "Project"}
        names = ("First.Tests", "Second.Tests")
        projects = []
        for name in names:
            project = tests / name
            project.mkdir()
            (project / f"{name}.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk" />')
            (project / "packages.lock.json").write_text(json.dumps(lock))
            (project / "Check.cs").write_text("public class Check { [Fact] public void Pass() {} }")
            projects.append(f'<Project Path="tests/{name}/{name}.csproj" />')
        (self.repo / "TauTick.slnx").write_text("<Solution>" + "".join(projects) + "</Solution>")
        self.parent_response_file()
        before = self.inventory()
        output = self.invoke("verify", **OUTPUT_OVERRIDES)
        self.assertEqual(before, self.inventory())
        self.assertFalse(self.path(output).exists())
        reports = self.path(output, "Reports: ")
        self.assertEqual("reports", reports.parent.name)
        for name in names:
            trace = (reports / f"{name}.log").read_text(encoding="utf-8-sig")
            self.assertEqual(1, trace.count("Executor.Execute: Exiting with exit code of 0"))
            self.assertTrue(any(reports.glob(f"{name}.host.*.log")))
            self.assertIn('outcome="Passed"', (reports / f"{name}.trx").read_text(encoding="utf-8-sig"))
        for report in reports.iterdir():
            report.unlink()
        reports.rmdir()

    @unittest.skipIf(WINDOWS, "Uses Bash and Unix process groups")
    def test_interrupt_during_bootstrap_prevents_launch(self):
        for sig, group in ((signal.SIGTERM, False), (signal.SIGINT, False), (signal.SIGINT, True)):
            temp = self.work / f"bootstrap {sig} {group}"
            temp.mkdir()
            with self.subTest(signal=sig, group=group), subprocess.Popen(
                    self.launcher, env=dict(self.env, TMPDIR=str(temp)), cwd=self.repo,
                    start_new_session=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True) as process:
                # Wait until the actual SDK is writing its isolated intermediates.
                for _ in range(3000):
                    if any(temp.glob("tautick-helper-*/obj")):
                        break
                    if process.poll() is not None:
                        self.fail(process.communicate()[0])
                    time.sleep(.01)
                else:
                    self.fail("Bootstrap did not start")
                if group:
                    os.killpg(process.pid, sig)
                else:
                    process.send_signal(sig)
                output = process.communicate(timeout=90)[0]
                self.assertEqual(130, process.returncode, output)
                self.assertNotIn("Run: ", output)
                self.assertFalse(list(temp.glob("tautick-helper-*")))

    @unittest.skipIf(WINDOWS, "Uses the Unix termination signal")
    def test_term_cancels_the_child_and_cleans_up(self):
        gate = self.repo / "finish"
        process = self.start(gate, self.launcher)
        run = self.ready(process, gate)
        process.send_signal(signal.SIGTERM)
        output = process.communicate(timeout=30)[0]
        self.assertEqual(130, process.returncode, output)
        self.assertFalse(run.exists())


if __name__ == "__main__":
    unittest.main()
