import hashlib
import json
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

from release_plan import BUNDLE_NAME, MANIFEST_NAME
from stable_history import manifest_bytes, stable_manifest
from stamp_desktop import desktop_identity

REPO = "Kapps/weavie"
REPO_ID = "1269767106"


def stable_plan(version, build, **kwargs):
    return {"version": version, "build": build, "commit": "a" * 40, "channel": "stable", "automatic": False, **kwargs}


def current_manifest(plan):
    return {**desktop_identity(plan),
            "platforms": [{"platform": "linux-x64", "asset": "weavie-linux-x64.tar.gz", "size": 101, "sha256": "b" * 64}]}


class PublishedReleases:
    def __init__(self):
        self.refs = {}
        self.tags = {}
        self.releases = {}
        self.assets = {}
        self.downloads = []
        self.certificate_repo_id = REPO_ID

    def get(self, path):
        resource = self.optional(path)
        if resource is None:
            raise AssertionError(f"Unexpected request for {path}")
        return resource

    def optional(self, path):
        if path.startswith("git/ref/tags/"):
            return self.refs.get(path.removeprefix("git/ref/tags/"))
        if path.startswith("git/tags/"):
            return self.tags.get(path.removeprefix("git/tags/"))
        if path.startswith("releases/tags/"):
            return self.releases.get(path.removeprefix("releases/tags/"))
        raise AssertionError(path)

    def publish(self, plan, raw=None, *, promote=False):
        tag = f"v{plan['version']}"
        sha = f"{plan['build']:040x}"
        self.refs[tag] = {"object": {"type": "tag", "sha": sha}}
        self.tags[sha] = {"tag": tag, "message": json.dumps(plan), "object": {"sha": plan["commit"], "type": "commit"}}
        release = self.releases[tag] = {"tag_name": tag, "draft": False, "prerelease": False, "assets": []}
        if raw is not None:
            self.add_asset(release, MANIFEST_NAME, raw)
            self.add_asset(release, BUNDLE_NAME, self.proof_for(raw))
        if promote:
            self.refs["stable"] = self.refs[tag]
        return sha

    def add_asset(self, release, name, content):
        asset_id = len(self.assets) + 1
        self.assets[asset_id] = (release["tag_name"], name, content)
        release["assets"].append({"name": name, "id": asset_id, "state": "uploaded"})

    def proof_for(self, raw):
        return b"fixture proof:" + hashlib.sha256(raw).hexdigest().encode()

    def run(self, command, *, check, stdout):
        assert check and stdout == subprocess.PIPE
        if command[:2] == ["gh", "api"]:
            assert command[2:4] == ["-H", "Accept: application/octet-stream"]
            assert command[-1].startswith(f"repos/{REPO}/releases/assets/")
            tag, name, content = self.assets[int(command[-1].rsplit("/", 1)[1])]
            self.downloads.append((tag, name))
            return subprocess.CompletedProcess(command, 0, stdout=content)

        assert command[:3] == ["gh", "attestation", "verify"]
        workflow = f"https://github.com/{REPO}/.github/workflows/release.yml@refs/heads/main"
        for arg, value in (("--cert-identity", workflow), ("--cert-oidc-issuer", "https://token.actions.githubusercontent.com"),
                           ("--repo", REPO), ("--predicate-type", "https://slsa.dev/provenance/v1"), ("--format", "json")):
            assert command[command.index(arg) + 1] == value
        raw = Path(command[3]).read_bytes()
        proof = Path(command[command.index("--bundle") + 1]).read_bytes()
        if proof != self.proof_for(raw):
            raise subprocess.CalledProcessError(1, command)
        verified = [{
            "attestation": {"bundle": {"verificationMaterial": {"tlogEntries": [{}]}}},
            "verificationResult": {
                "signature": {"certificate": {"sourceRepositoryIdentifier": self.certificate_repo_id,
                                             "sourceRepositoryURI": f"https://github.com/{REPO}",
                                             "sourceRepositoryRef": "refs/heads/main",
                                             "sourceRepositoryVisibilityAtSigning": "public",
                                             "buildSignerURI": workflow}},
                "statement": {"_type": "https://in-toto.io/Statement/v1",
                              "subject": [{"name": MANIFEST_NAME, "digest": {"sha256": hashlib.sha256(raw).hexdigest()}}]},
            },
        }]
        return subprocess.CompletedProcess(command, 0, stdout=json.dumps(verified).encode())


class StableHistoryTests(unittest.TestCase):
    def setUp(self):
        self.api = PublishedReleases()
        self.enterContext(patch("stable_history.subprocess.run", side_effect=self.api.run))

    def generate(self, plan):
        return stable_manifest(self.api, REPO, REPO_ID, plan, current_manifest(plan))

    def bootstrap(self):
        legacy = self.api.publish(stable_plan("0.2.0", 100), promote=True)
        first = stable_plan("0.2.1", 104, stablePredecessor=legacy)
        raw = manifest_bytes({**current_manifest(first), "history": []})
        return self.api.publish(first, raw, promote=True), raw

    def test_first_stable_manifest_starts_with_empty_history(self):
        new = stable_plan("0.2.0", 100, stablePredecessor=None)
        raw, proof = self.generate(new)
        self.assertEqual([], json.loads(raw)["history"])
        self.assertIsNone(proof)
        self.assertEqual([], self.api.downloads)

    def test_bootstrap_uses_a_legacy_promoted_version_without_desktop_metadata(self):
        legacy = self.api.publish(stable_plan("0.2.0", 100), promote=True)
        raw, proof = self.generate(stable_plan("0.2.1", 104, stablePredecessor=legacy))
        self.assertEqual([], json.loads(raw)["history"])
        self.assertIsNone(proof)
        self.assertEqual([], self.api.downloads)

    def test_history_keeps_prior_entries_and_only_adds_the_promoted_predecessor(self):
        first, first_raw = self.bootstrap()
        first_entry = {"tag": "v0.2.1", "build": 104, "sha256": hashlib.sha256(first_raw).hexdigest()}
        head = stable_plan("0.2.2", 106, stablePredecessor=first)
        head_raw = manifest_bytes({**current_manifest(head), "history": [first_entry]})
        head_sha = self.api.publish(head, head_raw, promote=True)
        orphan = stable_plan("0.2.3", 107, stablePredecessor=head_sha)
        self.api.publish(orphan, manifest_bytes({**current_manifest(orphan), "history": [first_entry]}))
        raw, proof = self.generate(stable_plan("0.2.4", 108, stablePredecessor=head_sha))
        self.assertEqual([first_entry, {"tag": "v0.2.2", "build": 106, "sha256": hashlib.sha256(head_raw).hexdigest()}],
                         json.loads(raw)["history"])
        self.assertIsNone(proof)
        self.assertEqual([("v0.2.2", MANIFEST_NAME), ("v0.2.2", BUNDLE_NAME)], self.api.downloads)

    def test_missing_promoted_archive_metadata_cannot_bootstrap_again(self):
        first, _ = self.bootstrap()
        plan = stable_plan("0.2.2", 106, stablePredecessor=first)
        release = self.api.releases["v0.2.1"]
        for missing in (MANIFEST_NAME, BUNDLE_NAME):
            with self.subTest(missing=missing), patch.dict(
                    release, {"assets": [asset for asset in release["assets"] if asset["name"] != missing]}):
                with self.assertRaisesRegex(ValueError, f"requires one uploaded {missing}"):
                    self.generate(plan)
        del self.api.releases["v0.2.1"]
        with self.assertRaisesRegex(ValueError, "missing its public release"):
            self.generate(plan)

    def test_missing_pinned_stable_pointer_cannot_bootstrap_again(self):
        first, _ = self.bootstrap()
        del self.api.refs["stable"]
        with self.assertRaisesRegex(ValueError, "Stable changed"):
            self.generate(stable_plan("0.2.2", 106, stablePredecessor=first))

    def test_retry_reuses_exact_bytes_when_its_version_is_already_promoted(self):
        first, first_raw = self.bootstrap()
        plan = stable_plan("0.2.2", 106, stablePredecessor=first)
        content = {**current_manifest(plan), "history": [
            {"tag": "v0.2.1", "build": 104, "sha256": hashlib.sha256(first_raw).hexdigest()},
        ]}
        published = json.dumps(content, separators=(",", ":")).encode() + b"\n\n"
        self.api.publish(plan, published, promote=True)
        raw, proof = self.generate(plan)
        self.assertEqual(published, raw)
        self.assertEqual(self.api.proof_for(published), proof)
        self.assertEqual([("v0.2.2", MANIFEST_NAME), ("v0.2.2", BUNDLE_NAME)], self.api.downloads)

    def test_retry_reuses_an_unpromoted_public_version_without_adding_it_to_history(self):
        first, _ = self.bootstrap()
        plan = stable_plan("0.2.2", 106, stablePredecessor=first)
        published, _ = self.generate(plan)
        self.api.publish(plan, published)
        self.assertEqual((published, self.api.proof_for(published)), self.generate(plan))
        self.assertEqual(first, self.api.refs["stable"]["object"]["sha"])

    def test_new_manifest_rejects_invalid_or_unverified_predecessor_history(self):
        first, _ = self.bootstrap()
        head = stable_plan("0.2.2", 106, stablePredecessor=first)
        for history in (None, [], [{"tag": "v0.2.3", "build": 107, "sha256": "0" * 64}]):
            with self.subTest(history=history):
                head_sha = self.api.publish(head, manifest_bytes({**current_manifest(head), "history": history}),
                                            promote=True)
                plan = stable_plan("0.2.3", 108, stablePredecessor=head_sha)
                with self.assertRaisesRegex(ValueError, "[Hh]istory"):
                    self.generate(plan)
        self.api.certificate_repo_id = "different-repository"
        with self.assertRaisesRegex(ValueError, "no verified desktop manifest subject"):
            self.generate(plan)

    def test_verified_manifest_with_duplicate_history_field_is_refused(self):
        legacy = self.api.publish(stable_plan("0.2.0", 100), promote=True)
        first = stable_plan("0.2.1", 104, stablePredecessor=legacy)
        raw = manifest_bytes({**current_manifest(first), "history": []}).replace(
            b'"history": []', b'"history": [], "history": []')
        first_sha = self.api.publish(first, raw, promote=True)
        with self.assertRaisesRegex(ValueError, "Duplicate field"):
            self.generate(stable_plan("0.2.2", 106, stablePredecessor=first_sha))
