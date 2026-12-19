import hashlib
import io
import json
import os
from pathlib import Path
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from desktop_manifest import main, write_desktop_manifest
from release_plan import release_platforms
from stable_history import manifest_bytes

IDENTITY = {"channel": "stable", "version": "0.2.1", "build": 1507, "commit": "a" * 40}


class DesktopManifestTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.platforms, self.macos = release_platforms()
        self.target = self.root / "desktop-manifest.json"

    def stamp(self, identity, rid):
        return (json.dumps({**identity, "platform": rid}, indent=2) + "\n").encode("utf-8")

    def write_archive(self, platform, identity, *, signed=True, duplicate_stamp=False, stamp_rid=None):
        name, rid = platform["name"], platform["rid"]
        path = self.root / platform["asset"]
        stamp = self.stamp(identity, stamp_rid if stamp_rid is not None else rid)
        if name == "linux":
            with tarfile.open(path, "w:gz") as bundle:
                members = [("Weavie/desktop-release.json", stamp), ("Weavie/Weavie", b"linux payload")]
                if duplicate_stamp:
                    members.append(members[0])
                for filename, content in members:
                    member = tarfile.TarInfo(filename)
                    member.size = len(content)
                    bundle.addfile(member, io.BytesIO(content))
        else:
            with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
                if name == "macos":
                    bundle.writestr("Weavie.app/Contents/Resources/desktop-release.json", stamp)
                    bundle.writestr("Weavie.app/Contents/MacOS/Weavie", b"mac payload")
                    if signed:
                        bundle.writestr("Weavie.app/Contents/_CodeSignature/CodeResources", b"signing fixture")
                else:
                    bundle.writestr("Weavie/desktop-release.json", stamp)
                    bundle.writestr("Weavie/Weavie.exe", b"windows payload")
                    if duplicate_stamp:
                        bundle.writestr("Weavie/DESKTOP-RELEASE.JSON", stamp)
        return path

    def stage_archives(self, identity=IDENTITY):
        (self.root / "release-plan.json").write_text(json.dumps({**identity, "automatic": False}), encoding="utf-8")
        for platform in self.platforms:
            self.write_archive(platform, identity)
        return self.macos_digest()

    def write_manifest(self, digest):
        result, reuse_proof = write_desktop_manifest(
            self.root, digest, lambda plan, manifest: (manifest_bytes({**manifest, "history": []}), None))
        self.assertFalse(reuse_proof)
        return result

    def macos_digest(self):
        return hashlib.sha256((self.root / self.macos["asset"]).read_bytes()).hexdigest()

    def test_both_channels_record_exact_archive_sizes_and_hashes(self):
        for channel in ("stable", "latest"):
            with self.subTest(channel=channel):
                identity = {**IDENTITY, "channel": channel}
                signed_digest = self.stage_archives(identity)
                result = self.write_manifest(signed_digest)
                self.assertEqual(self.target, result)
                expected = []
                for platform in sorted(self.platforms, key=lambda platform: platform["rid"]):
                    asset = platform["asset"]
                    data = (self.root / asset).read_bytes()
                    expected.append({"platform": platform["rid"], "asset": asset, "size": len(data),
                                     "sha256": hashlib.sha256(data).hexdigest()})
                expected_manifest = {**identity, "platforms": expected}
                if channel == "stable":
                    expected_manifest["history"] = []
                self.assertEqual(expected_manifest, json.loads(result.read_bytes()))
                first = result.read_bytes()
                with patch("desktop_manifest.release_platforms", return_value=(self.platforms[::-1], self.macos)):
                    self.assertEqual(first, self.write_manifest(signed_digest).read_bytes())

    def test_missing_catalog_archive_blocks_manifest(self):
        signed_digest = self.stage_archives()
        missing = self.root / self.platforms[0]["asset"]
        missing.unlink()
        with self.assertRaisesRegex(ValueError, f"Missing desktop release asset: .*{missing.name}"):
            self.write_manifest(signed_digest)
        self.assertFalse(self.target.exists())

    def test_duplicate_platform_ids_or_archive_names_block_manifest(self):
        platform = self.platforms[0]
        for duplicate, key in (({**platform, "asset": "alternate.tar.gz"}, "rid"),
                               ({**platform, "rid": "alternate-linux"}, "asset")):
            with self.subTest(key=key), patch.object(Path, "read_text",
                                                     return_value=json.dumps([*self.platforms, duplicate])):
                with self.assertRaisesRegex(ValueError, f"Duplicate desktop {key}"):
                    self.write_manifest("")
                self.assertFalse(self.target.exists())

    def test_archive_cannot_claim_another_platform(self):
        signed_digest = self.stage_archives()
        windows = next(platform for platform in self.platforms if platform["name"] == "windows")
        self.write_archive(windows, IDENTITY, stamp_rid="linux-x64")
        with self.assertRaisesRegex(ValueError, "stamp does not match"):
            self.write_manifest(signed_digest)
        self.assertFalse(self.target.exists())

    def test_archive_from_another_source_blocks_even_if_mac_digest_matches(self):
        for platform in self.platforms:
            with self.subTest(platform=platform["rid"]):
                self.stage_archives()
                self.write_archive(platform, {**IDENTITY, "commit": "b" * 40})
                with self.assertRaisesRegex(ValueError, "stamp does not match"):
                    self.write_manifest(self.macos_digest())
                self.assertFalse(self.target.exists())

    def test_ambiguous_stamp_paths_block_manifest(self):
        for platform in self.platforms:
            if platform["name"] == "macos":
                continue
            with self.subTest(platform=platform["rid"]):
                signed_digest = self.stage_archives()
                self.write_archive(platform, IDENTITY, duplicate_stamp=True)
                with self.assertRaisesRegex(ValueError, "exactly one regular stamp"):
                    self.write_manifest(signed_digest)
                self.assertFalse(self.target.exists())

    def test_presigning_mac_zip_with_same_stamp_cannot_replace_final_zip(self):
        signed_digest = self.stage_archives()
        self.write_archive(self.macos, IDENTITY, signed=False)
        with self.assertRaisesRegex(ValueError, "does not match the verified signing job output"):
            self.write_manifest(signed_digest)
        self.assertFalse(self.target.exists())

    def test_workflow_attests_only_when_no_verified_published_bundle_was_reused(self):
        output = self.root / "github-output"
        for reuse in (False, True):
            with self.subTest(reuse=reuse), patch.dict(os.environ, {"GITHUB_OUTPUT": str(output), "MACOS_SHA256": "digest"}):
                with patch("desktop_manifest.sys.argv", ["desktop_manifest.py", str(self.root)]), patch(
                        "desktop_manifest.write_desktop_manifest", return_value=(self.target, reuse)):
                    main()
        self.assertEqual("reuse-proof=false\nreuse-proof=true\n", output.read_text())
