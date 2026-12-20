import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from release_plan import release_platforms
from stamp_desktop import write_stamp


class DesktopStampTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.git("init", "-q")
        self.git("commit", "--allow-empty", "-m", "Selected source")
        self.source = self.git("rev-parse", "HEAD")
        self.git("commit", "--allow-empty", "-m", "Release workflow revision")
        self.workflow = self.git("rev-parse", "HEAD")
        self.plan_path = self.root / "release-plan.json"
        self.stamp = self.root / "publish" / "desktop-release.json"

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Release Test", "-c", "user.email=release@example.test", *args],
            cwd=self.root, text=True, stderr=subprocess.PIPE).strip()

    def plan(self, channel="stable", build=104):
        plan = {"channel": channel, "build": build, "version": "1.2.3", "commit": self.source,
                "automatic": False}
        self.plan_path.write_text(json.dumps(plan), encoding="utf-8")

    def test_both_channels_stamp_the_selected_source_for_each_platform(self):
        self.assertNotEqual(self.workflow, self.source)
        self.git("checkout", "--detach", self.source)
        platforms, _ = release_platforms()
        for channel in ("stable", "latest"):
            self.plan(channel=channel)
            for platform in platforms:
                with self.subTest(channel=channel, platform=platform["rid"]):
                    write_stamp(self.plan_path, platform["rid"], self.root, self.stamp)
                    self.assertEqual(
                        {"channel": channel, "build": 104, "version": "1.2.3",
                         "commit": self.source, "platform": platform["rid"]},
                        json.loads(self.stamp.read_text(encoding="utf-8")),
                    )

    def test_workflow_revision_cannot_substitute_for_selected_source(self):
        self.plan()
        with self.assertRaisesRegex(ValueError, "Checked-out source"):
            write_stamp(self.plan_path, "linux-x64", self.root, self.stamp)
        self.assertFalse(self.stamp.exists())

    def test_build_zero_cannot_be_stamped_as_a_release(self):
        self.git("checkout", "--detach", self.source)
        self.plan(build=0)
        with self.assertRaisesRegex(ValueError, "positive integer"):
            write_stamp(self.plan_path, "linux-x64", self.root, self.stamp)
        self.assertFalse(self.stamp.exists())
