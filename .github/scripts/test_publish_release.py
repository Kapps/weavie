import hashlib
import io
import json
import os
import subprocess
import tarfile
import tempfile
import unittest
from contextlib import chdir
from pathlib import Path
from unittest.mock import patch

from publish_release import (
    ensure_latest_advances,
    immutable_tag,
    main,
    publish_stable,
    release_assets,
    runner_assets,
)
from release_plan import BUNDLE_NAME, MANIFEST_NAME, release_platforms
from stamp_desktop import desktop_identity

PREVIOUS = "d" * 40
NEWER = "e" * 40
PLAN = {"commit": "a" * 40, "build": 1507, "version": "0.2.1", "channel": "stable", "automatic": False,
        "stablePredecessor": PREVIOUS}
NAMES = ["weavie-runner-linux-x64.tar.gz", "weavie-runner-linux-arm64.tar.gz", "weavie-linux-x64.tar.gz",
         "weavie-osx-arm64.zip", "weavie-win-x64.zip", "release-plan.json", MANIFEST_NAME, BUNDLE_NAME]
ASSETS = {Path(name): {"size": 1, "sha256": "a" * 64} for name in NAMES}


class FakeGitHub:
    def __init__(self):
        self.refs = {"stable": {"object": {"sha": PREVIOUS, "type": "tag"}}}
        self.tags = {PREVIOUS: {"tag": "v0.2.0", "message": json.dumps({"build": 1506})}}
        self.release = None
        self.operations = []
        self.uploaded = []
        self.asset_info = ASSETS
        self.fail_upload = False
        self.fail_promote = False
        self.corrupt_upload = False

    def optional(self, path):
        if path.startswith("git/ref/tags/"):
            return self.refs.get(path.removeprefix("git/ref/tags/"))
        if path == "releases/tags/main-latest":
            return None
        assert path == "releases/tags/v0.2.1"
        return self.release if self.release and not self.release["draft"] else None

    def pages(self, path):
        assert path == "releases"
        return iter([self.release] if self.release is not None else [])

    def get(self, path):
        return self.tags[path.removeprefix("git/tags/")]

    def request(self, method, path, body):
        self.operations.append((method, path))
        if (method, path) == ("POST", "git/tags"):
            sha = f"{len(self.tags):040x}"
            self.tags[sha] = {"tag": body["tag"], "message": body["message"],
                              "object": {"type": body["type"], "sha": body["object"]}}
            return {"sha": sha}
        if (method, path) == ("POST", "git/refs"):
            name = body["ref"].removeprefix("refs/tags/")
            self.refs[name] = {"object": {"type": "tag", "sha": body["sha"]}}
        elif method == "DELETE" and path.startswith("releases/"):
            self.release = None
        elif method == "DELETE" and path.startswith("git/refs/tags/"):
            del self.refs[path.removeprefix("git/refs/tags/")]
        else:
            raise AssertionError((method, path, body))

    def set_ref(self, name, sha):
        assert name == "stable"
        assert self.release is not None and not self.release["draft"]
        self.operations.append(("PROMOTE", name))
        if self.fail_promote:
            raise RuntimeError("promotion failed")
        self.refs[name] = {"object": {"type": "tag", "sha": sha}}

    def command(self, command):
        assert command[:2] == ["gh", "release"]
        self.operations.append((command[2], command[3]))
        if command[2] == "create":
            paths = [Path(arg) for arg in command[command.index("--title") + 2:]]
            self.uploaded = [path.name for path in paths]
            contents = [{"name": path.name, "state": "uploaded", "size": self.asset_info[path]["size"],
                         "digest": f"sha256:{self.asset_info[path]['sha256']}"} for path in paths]
            if self.corrupt_upload:
                contents[-1]["digest"] = "sha256:different"
            self.release = {"tag_name": "v0.2.1", "id": 123, "draft": True, "prerelease": False,
                            "assets": contents}
            if self.fail_upload:
                raise RuntimeError("upload failed")
        elif "--draft=false" in command:
            self.release["draft"] = False


class PublicationTests(unittest.TestCase):
    def test_unknown_channel_cannot_create_even_a_build_tag(self):
        plan = {**PLAN, "channel": "unknown"}
        with patch.object(Path, "read_text", return_value=json.dumps(plan)), patch("publish_release.GitHub") as api:
            with self.assertRaisesRegex(ValueError, "Only stable and latest"):
                main()
            api.assert_not_called()

    def test_stable_advances_only_after_complete_publication(self):
        api = FakeGitHub()
        publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual(api.refs["v0.2.1"], api.refs["stable"])
        self.assertLess(api.operations.index(("edit", "v0.2.1")), api.operations.index(("PROMOTE", "stable")))
        self.assertFalse(any(method == "DELETE" for method, _ in api.operations))

    def test_upload_failure_preserves_stable_and_releases_version_reservation(self):
        api = FakeGitHub()
        api.fail_upload = True
        with self.assertRaisesRegex(RuntimeError, "upload failed"):
            publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual(PREVIOUS, api.refs["stable"]["object"]["sha"])
        self.assertNotIn("v0.2.1", api.refs)
        self.assertIsNone(api.release)

    def test_changed_uploaded_bytes_keep_the_draft_private(self):
        api = FakeGitHub()
        api.corrupt_upload = True
        with self.assertRaisesRegex(ValueError, f"{BUNDLE_NAME} does not match the staged bytes"):
            publish_stable(api, PLAN, ASSETS, api.command)
        self.assertIsNone(api.release)
        self.assertNotIn(("edit", "v0.2.1"), api.operations)
        self.assertEqual(PREVIOUS, api.refs["stable"]["object"]["sha"])

    def test_failed_promotion_resumes_without_replacing_release_or_artifacts(self):
        api = FakeGitHub()
        api.fail_promote = True
        with self.assertRaisesRegex(RuntimeError, "promotion failed"):
            publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual(PREVIOUS, api.refs["stable"]["object"]["sha"])
        self.assertFalse(api.release["draft"])
        api.fail_promote = False
        api.operations.clear()
        publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual([("PROMOTE", "stable"), ("edit", "v0.2.1")], api.operations)

    def test_retry_cannot_rewind_an_intervening_stable_release(self):
        api = FakeGitHub()
        api.fail_promote = True
        with self.assertRaises(RuntimeError):
            publish_stable(api, PLAN, ASSETS, api.command)
        api.tags[NEWER] = {"tag": "v0.2.2", "message": json.dumps({"build": 1508})}
        api.refs["stable"] = {"object": {"type": "tag", "sha": NEWER}}
        api.fail_promote = False
        api.operations.clear()
        with self.assertRaisesRegex(ValueError, "superseded"):
            publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual([], api.operations)
        self.assertEqual(NEWER, api.refs["stable"]["object"]["sha"])

    def test_retry_after_promotion_does_not_move_stable_or_upload(self):
        api = FakeGitHub()
        publish_stable(api, PLAN, ASSETS, api.command)
        api.operations.clear()

        publish_stable(api, PLAN, ASSETS, api.command)

        self.assertEqual([("edit", "v0.2.1")], api.operations)

    def test_retry_checks_immutable_asset_bytes_even_when_names_and_sizes_match(self):
        for name in (MANIFEST_NAME, BUNDLE_NAME, "weavie-runner-linux-arm64.tar.gz"):
            with self.subTest(asset=name):
                api = FakeGitHub()
                api.fail_promote = True
                with self.assertRaisesRegex(RuntimeError, "promotion failed"):
                    publish_stable(api, PLAN, ASSETS, api.command)
                next(asset for asset in api.release["assets"] if asset["name"] == name)["digest"] = "sha256:" + "b" * 64
                api.fail_promote = False
                api.operations.clear()
                with self.assertRaisesRegex(ValueError, f"{name} does not match the staged bytes"):
                    publish_stable(api, PLAN, ASSETS, api.command)
                self.assertEqual([], api.operations)
                self.assertEqual(PREVIOUS, api.refs["stable"]["object"]["sha"])

    def test_latest_rejects_stale_retries_but_accepts_new_builds_of_older_sources(self):
        class LatestApi:
            def optional(self, path):
                assert path == "releases/tags/main-latest"
                return {"id": 123}

        def download(command):
            assert command[:4] == ["gh", "release", "download", "main-latest"]
            with tarfile.open(Path(command[-1]) / command[-3], "w:gz") as archive:
                payload = json.dumps({"buildNumber": 1508, "spawnContract": 2}).encode()
                info = tarfile.TarInfo("versions/1508/manifest.json")
                info.size = len(payload)
                archive.addfile(info, io.BytesIO(payload))

        for number in (1507, 1508):
            with self.subTest(number=number), self.assertRaisesRegex(ValueError, "supersedes"):
                ensure_latest_advances(LatestApi(), {**PLAN, "build": number}, download)
        ensure_latest_advances(LatestApi(), {**PLAN, "build": 1509, "commit": "old-source"}, download)

    def stage_assets(self):
        directory = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(chdir(directory))
        assets = Path("release-assets")
        assets.mkdir()
        platforms, macos = release_platforms()
        for name in NAMES:
            (assets / name).write_bytes(f"fixture {name}".encode())
        archive = assets / macos["asset"]
        archive.write_bytes(b"verified ZIP")
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        return assets, archive, digest

    def test_unverified_mac_zip_stops_both_channels_before_any_github_access(self):
        assets, archive, digest = self.stage_assets()
        api = self.enterContext(patch("publish_release.GitHub"))
        for channel in ("stable", "latest"):
            (assets / "release-plan.json").write_text(json.dumps({**PLAN, "channel": channel}))
            for content, expected, error in (
                (None, digest, "Missing release asset"),
                (b"unsigned ZIP", digest, "does not match"),
                (b"verified ZIP", "", "does not match"),
            ):
                with self.subTest(channel=channel, content=content), patch.dict(os.environ, {"MACOS_SHA256": expected}):
                    if content is None:
                        archive.unlink()
                    else:
                        archive.write_bytes(content)
                    with self.assertRaisesRegex(ValueError, error):
                        main()
                    api.assert_not_called()

    def test_release_requires_every_runner_bundle(self):
        self.assertEqual(["weavie-runner-linux-x64.tar.gz", "weavie-runner-linux-arm64.tar.gz"], runner_assets())
        assets, archive, digest = self.stage_assets()
        released = release_assets(assets, digest)
        self.assertEqual(NAMES, [path.name for path in released])
        self.assertIn(archive, released)
        (assets / "weavie-runner-linux-arm64.tar.gz").unlink()
        with self.assertRaisesRegex(ValueError, "weavie-runner-linux-arm64.tar.gz"):
            release_assets(assets, digest)

    def make_release_manifest(self, directory, plan, digest):
        assets = release_assets(directory, digest)
        platforms, _ = release_platforms()
        manifest = {**desktop_identity(plan), "platforms": [
            {"platform": p["rid"], "asset": p["asset"], **assets[directory / p["asset"]]}
            for p in sorted(platforms, key=lambda platform: platform["rid"])]}
        if plan["channel"] == "stable":
            manifest["history"] = []
        (directory / MANIFEST_NAME).write_text(json.dumps(manifest))
        (directory / "release-plan.json").write_text(json.dumps(plan))

    def verified_fixture(self, repository, repository_id, manifest, bundle):
        self.assertEqual(("acme/weavie", "1234"), (repository, repository_id))
        self.assertEqual(BUNDLE_NAME, bundle.name)
        raw = manifest.read_bytes()
        return raw, hashlib.sha256(raw).hexdigest()

    def test_both_channels_publish_the_manifest_proof_and_original_runner_assets(self):
        directory, _, digest = self.stage_assets()
        for channel in ("stable", "latest"):
            with self.subTest(channel=channel):
                plan = {**PLAN, "channel": channel}
                self.make_release_manifest(directory, plan, digest)
                api = FakeGitHub()
                api.asset_info = release_assets(directory, digest)
                commands = []

                def run(command, *, check):
                    self.assertTrue(check)
                    if command[:2] == ["gh", "release"]:
                        api.command(command)
                    else:
                        commands.append(command)

                with patch.dict(os.environ, {"MACOS_SHA256": digest, "GITHUB_REPOSITORY": "acme/weavie",
                                             "GITHUB_REPOSITORY_ID": "1234", "GITHUB_RUN_ID": "99",
                                             "GITHUB_API_URL": "https://api.github.test", "GITHUB_STEP_SUMMARY": "summary"}):
                    with patch("publish_release.GitHub", return_value=api), patch(
                            "publish_release.subprocess.run", side_effect=run), patch(
                            "publish_release.verify_manifest_proof", side_effect=self.verified_fixture):
                        main()
                if channel == "stable":
                    self.assertEqual(NAMES, api.uploaded)
                    self.assertEqual(api.refs["v0.2.1"], api.refs["stable"])
                    self.assertEqual([], commands)
                else:
                    self.assertEqual(1, len(commands))
                    self.assertEqual(["bash", ".github/scripts/publish-main-latest.sh", plan["commit"],
                                      "main-latest-99", "https://api.github.test", "acme/weavie",
                                      "0.2.1.1507", "false",
                                      json.dumps({path.name: info for path, info in api.asset_info.items()}),
                                      *[str(directory / name) for name in NAMES]], commands[0])

    def test_failed_attestation_or_missing_proof_stops_both_channels_before_publication(self):
        directory, _, digest = self.stage_assets()
        for channel in ("stable", "latest"):
            with self.subTest(channel=channel), patch.dict(
                    os.environ, {"MACOS_SHA256": digest, "GITHUB_REPOSITORY": "acme/weavie", "GITHUB_REPOSITORY_ID": "1234"}):
                (directory / BUNDLE_NAME).write_text("proof fixture")
                self.make_release_manifest(directory, {**PLAN, "channel": channel}, digest)
                with patch("publish_release.GitHub") as api, patch(
                        "publish_release.verify_manifest_proof",
                        side_effect=subprocess.CalledProcessError(1, ["gh", "attestation", "verify"])) as verify:
                    with self.assertRaises(subprocess.CalledProcessError):
                        main()
                    verify.assert_called_once()
                    api.assert_not_called()
                    (directory / BUNDLE_NAME).unlink()
                    with self.assertRaisesRegex(ValueError, f"Missing release asset: .*{BUNDLE_NAME}"):
                        main()
                    api.assert_not_called()

    def test_valid_proof_for_a_different_desktop_archive_cannot_publish(self):
        directory, _, digest = self.stage_assets()
        self.make_release_manifest(directory, PLAN, digest)
        (directory / "weavie-win-x64.zip").write_bytes(b"substituted ZIP")
        with patch.dict(os.environ, {"MACOS_SHA256": digest, "GITHUB_REPOSITORY": "acme/weavie", "GITHUB_REPOSITORY_ID": "1234"}):
            with patch("publish_release.GitHub") as api, patch(
                    "publish_release.verify_manifest_proof", side_effect=self.verified_fixture):
                with self.assertRaisesRegex(ValueError, "does not match the staged archives"):
                    main()
                api.assert_not_called()

    def test_version_and_build_tags_cannot_be_reassigned(self):
        api = FakeGitHub()
        for name in ("v0.2.1", "build-1507"):
            immutable_tag(api, name, PLAN)
            with self.assertRaisesRegex(ValueError, "Refusing to replace"):
                immutable_tag(api, name, {**PLAN, "commit": "b" * 40})

    def test_existing_published_version_cannot_be_reused_by_another_build(self):
        api = FakeGitHub()
        publish_stable(api, PLAN, ASSETS, api.command)
        with self.assertRaisesRegex(ValueError, "immutable tag"):
            publish_stable(api, {**PLAN, "build": 1508}, ASSETS, api.command)

    def test_incomplete_published_release_is_not_promoted_or_deleted(self):
        api = FakeGitHub()
        immutable_tag(api, "v0.2.1", PLAN)
        api.release = {"tag_name": "v0.2.1", "id": 123, "draft": False, "prerelease": False, "assets": []}
        with self.assertRaisesRegex(ValueError, "complete Stable release"):
            publish_stable(api, PLAN, ASSETS, api.command)
        self.assertEqual(PREVIOUS, api.refs["stable"]["object"]["sha"])
        self.assertFalse(api.release["draft"])


if __name__ == "__main__":
    unittest.main()
