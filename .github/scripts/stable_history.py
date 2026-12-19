"""Build the Stable archive index from the verified, promoted version."""

import hashlib
import json
import re
import subprocess
import tempfile
from pathlib import Path

from release_plan import BUNDLE_NAME, MANIFEST_NAME, SHA, stable_head_sha, version_tuple
from stamp_desktop import desktop_identity

GITHUB_ISSUER = "https://token.actions.githubusercontent.com"
SLSA_PROVENANCE = "https://slsa.dev/provenance/v1"
SHA256 = re.compile(r"[0-9a-f]{64}\Z")


def manifest_bytes(manifest):
    return (json.dumps(manifest, indent=2) + "\n").encode("utf-8")


def read_manifest(raw):
    def unique_fields(fields):
        result = dict(fields)
        if len(result) != len(fields):
            raise ValueError("Duplicate field in the verified desktop manifest")
        return result

    return json.loads(raw, object_pairs_hook=unique_fields)


def version_plan(api, sha):
    annotated = api.get(f"git/tags/{sha}")
    plan = json.loads(annotated["message"])
    identity = desktop_identity(plan)
    tag = annotated["tag"]
    target = api.get(f"git/ref/tags/{tag}")["object"] if tag == f"v{identity['version']}" else {}
    if (identity["channel"] != "stable" or annotated["object"]["type"] != "commit"
            or annotated["object"]["sha"] != identity["commit"]
            or target.get("type") != "tag" or target.get("sha") != sha):
        raise ValueError(f"Invalid Stable annotated version {tag}")
    return tag, plan


def validated_history(history, identity):
    if not isinstance(history, list):
        raise ValueError("Stable manifest is missing its history")
    previous_build = 0
    previous_version = None
    version = version_tuple(f"v{identity['version']}")
    for entry in history:
        if (not isinstance(entry, dict) or set(entry) != {"tag", "build", "sha256"}
                or type(entry["build"]) is not int or not previous_build < entry["build"] < identity["build"]
                or not isinstance(entry["tag"], str)
                or not isinstance(entry["sha256"], str) or not SHA256.fullmatch(entry["sha256"])):
            raise ValueError("Invalid Stable history entry")
        entry_version = version_tuple(entry["tag"])
        if entry_version >= version or (previous_version is not None and entry_version <= previous_version):
            raise ValueError("Stable history versions must increase before the manifest version")
        previous_version, previous_build = entry_version, entry["build"]
    return history


def verified_manifest(repo, repo_id, release, tag):
    if release is None or release["tag_name"] != tag or release["draft"] or release["prerelease"]:
        raise ValueError(f"Stable version {tag} is missing its public release")
    with tempfile.TemporaryDirectory() as scratch:
        paths = [Path(scratch) / name for name in (MANIFEST_NAME, BUNDLE_NAME)]
        for path in paths:
            assets = [asset for asset in release["assets"] if asset["name"] == path.name]
            if len(assets) != 1 or assets[0]["state"] != "uploaded" or type(assets[0]["id"]) is not int:
                raise ValueError(f"Stable version {tag} requires one uploaded {path.name}")
            download = subprocess.run(
                ["gh", "api", "-H", "Accept: application/octet-stream", f"repos/{repo}/releases/assets/{assets[0]['id']}"],
                check=True, stdout=subprocess.PIPE)
            path.write_bytes(download.stdout)

        manifest, proof = paths
        raw, digest = verify_manifest_proof(repo, repo_id, manifest, proof)
        return raw, proof.read_bytes(), digest


def verify_manifest_proof(repo, repo_id, manifest, proof):
    workflow = f"https://github.com/{repo}/.github/workflows/release.yml@refs/heads/main"
    result = subprocess.run(
        ["gh", "attestation", "verify", str(manifest), "--repo", repo, "--bundle", str(proof),
         "--cert-identity", workflow, "--cert-oidc-issuer", GITHUB_ISSUER, "--predicate-type", SLSA_PROVENANCE,
         "--format", "json"],
        check=True, stdout=subprocess.PIPE)
    raw = manifest.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    verified = json.loads(result.stdout)
    for attestation in verified:
        verification = attestation["verificationResult"]
        certificate = verification["signature"]["certificate"]
        statement = verification["statement"]
        subjects = [subject for subject in statement["subject"] if subject.get("name") == MANIFEST_NAME]
        if (certificate.get("sourceRepositoryIdentifier") == repo_id
                and certificate.get("sourceRepositoryVisibilityAtSigning") == "public"
                and certificate.get("sourceRepositoryURI") == f"https://github.com/{repo}"
                and certificate.get("buildSignerURI") == workflow
                and certificate.get("sourceRepositoryRef") == "refs/heads/main"
                and statement["_type"] == "https://in-toto.io/Statement/v1"
                and attestation["attestation"]["bundle"]["verificationMaterial"].get("tlogEntries")
                and len(subjects) == 1 and subjects[0]["digest"].get("sha256") == digest):
            return raw, digest
    raise ValueError("The bundle has no verified desktop manifest subject")


def history_for_plan(api, history, plan):
    history = validated_history(history, plan)
    predecessor = plan["stablePredecessor"]
    if predecessor is not None:
        tag, previous = version_plan(api, predecessor)
        if "stablePredecessor" in previous:
            if not history or (history[-1]["tag"], history[-1]["build"]) != (tag, previous["build"]):
                raise ValueError(f"Stable history must end with its promoted predecessor {tag}")
            return history
    if history:
        raise ValueError("Stable bootstrap cannot have earlier desktop history")
    return history


def predecessor_history(api, repo, repo_id, predecessor, identity):
    if predecessor is None:
        return []
    tag, plan = version_plan(api, predecessor)
    previous = desktop_identity(plan)
    if previous["build"] >= identity["build"] or version_tuple(tag) >= version_tuple(f"v{identity['version']}"):
        raise ValueError("Stable predecessor must be older than the planned version")
    release = api.optional(f"releases/tags/{tag}")
    if "stablePredecessor" not in plan:
        if release is None or release["draft"] or release["prerelease"] or release["tag_name"] != tag:
            raise ValueError(f"Stable bootstrap predecessor {tag} has no public release")
        if any(asset["name"] in (MANIFEST_NAME, BUNDLE_NAME) for asset in release["assets"]):
            raise ValueError(f"Stable version {tag} has desktop metadata without a Stable history plan")
        return []
    raw, _, digest = verified_manifest(repo, repo_id, release, tag)
    manifest = read_manifest(raw)
    if desktop_identity(manifest) != previous:
        raise ValueError(f"Stable manifest identity does not match its version tag {tag}")
    return [*history_for_plan(api, manifest.get("history"), plan),
            {"tag": tag, "build": previous["build"], "sha256": digest}]


def stable_manifest(api, repo, repo_id, plan, manifest):
    predecessor = plan["stablePredecessor"]
    current = stable_head_sha(api)
    tag = f"v{plan['version']}"
    published = api.optional(f"releases/tags/{tag}")
    if published is not None and not published["draft"]:
        target = api.get(f"git/ref/tags/{tag}")["object"]
        if target["type"] != "tag" or not SHA.fullmatch(target["sha"]):
            raise ValueError(f"Stable version {tag} has no annotated version tag")
        published_sha = target["sha"]
        if current not in (predecessor, published_sha):
            raise ValueError("Stable changed after this release was planned")
        _, published_plan = version_plan(api, published_sha)
        if published_plan != plan:
            raise ValueError(f"Published Stable plan does not match {tag}")
        raw, proof, _ = verified_manifest(repo, repo_id, published, tag)
        existing = read_manifest(raw)
        history = history_for_plan(api, existing.pop("history", None), plan)
        if existing != manifest:
            raise ValueError(f"Published Stable manifest does not match the final archives for {tag}")
        if current != published_sha and history != predecessor_history(api, repo, repo_id, predecessor, manifest):
            raise ValueError(f"Published Stable manifest has different predecessor history for {tag}")
        return raw, proof

    if current != predecessor:
        raise ValueError("Stable changed after this release was planned")
    history = predecessor_history(api, repo, repo_id, predecessor, manifest)
    return manifest_bytes({**manifest, "history": history}), None
