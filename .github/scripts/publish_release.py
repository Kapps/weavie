"""Publish complete immutable releases, then atomically advance the stable tag."""

import hashlib
import json
import os
import subprocess
import sys
import tarfile
import tempfile
from pathlib import Path

from desktop_manifest import require_macos_digest
from github_api import GitHub
from release_plan import BUNDLE_NAME, MANIFEST_NAME, release_platforms, stable_head_sha, version_tuple
from stable_history import read_manifest, validated_history, verify_manifest_proof
from stamp_desktop import desktop_identity


def immutable_tag(api, name, plan):
    existing = api.optional(f"git/ref/tags/{name}")
    if existing is not None:
        target = existing["object"]
        if target["type"] != "tag":
            raise ValueError(f"{name} is not an annotated release tag")
        tag = api.get(f"git/tags/{target['sha']}")
        if (tag["tag"] != name or tag["object"]["type"] != "commit"
                or tag["object"]["sha"] != plan["commit"] or json.loads(tag["message"]) != plan):
            raise ValueError(f"Refusing to replace immutable tag {name}")
        return target["sha"]
    tag = api.request("POST", "git/tags", {"tag": name, "message": json.dumps(plan, sort_keys=True),
                                         "object": plan["commit"], "type": "commit"})
    api.request("POST", "git/refs", {"ref": f"refs/tags/{name}", "sha": tag["sha"]})
    return tag["sha"]


def find_release(api, tag):
    published = api.optional(f"releases/tags/{tag}")
    if published is not None:
        return published
    return next((release for release in api.pages("releases") if release["tag_name"] == tag), None)


def asset_metadata(assets):
    return {path.name: info for path, info in assets.items()}


def require_uploaded_assets(release, tag, expected, *, prerelease):
    channel = "Latest" if prerelease else "Stable"
    actual = release["assets"] if release is not None else []
    if (release is None or release["tag_name"] != tag or release["prerelease"] != prerelease
            or (prerelease and not release["draft"]) or len(actual) != len(expected)
            or {asset["name"] for asset in actual} != set(expected)):
        raise ValueError(f"{tag} does not contain the complete {channel} release")
    for asset in actual:
        name = asset["name"]
        info = expected[name]
        if (asset.get("state") != "uploaded" or asset.get("size") != info["size"]
                or asset.get("digest") != f"sha256:{info['sha256']}"):
            raise ValueError(f"{channel} asset {tag}/{name} does not match the staged bytes")


def publish_stable(api, plan, assets, run_command):
    tag = f"v{plan['version']}"
    existing = find_release(api, tag)
    tag_sha = immutable_tag(api, tag, plan)
    try:
        if existing is None or existing["draft"]:
            if existing is not None:
                api.request("DELETE", f"releases/{existing['id']}", None)
            # gh prepends --notes to the generated notes.
            run_command(["gh", "release", "create", tag, "--draft", "--verify-tag", "--generate-notes",
                         "--notes", f"Build {plan['version']}.{plan['build']} from commit {plan['commit']}.",
                         "--title", f"Weavie {plan['version']} (build {plan['build']})", *map(str, assets)])
            require_uploaded_assets(find_release(api, tag), tag, asset_metadata(assets), prerelease=False)
            run_command(["gh", "release", "edit", tag, "--draft=false", "--latest=false"])
        else:
            require_uploaded_assets(existing, tag, asset_metadata(assets), prerelease=False)
    except Exception:
        # An unpublished attempt must not reserve a public version; a published version is immutable.
        current = find_release(api, tag)
        if current is None or current["draft"]:
            if current is not None:
                api.request("DELETE", f"releases/{current['id']}", None)
            api.request("DELETE", f"git/refs/tags/{tag}", None)
        raise
    current = stable_head_sha(api)
    if current not in (plan["stablePredecessor"], tag_sha):
        raise ValueError(f"Release {tag} was superseded by a change to Stable")
    if current is not None and current != tag_sha:
        predecessor = api.get(f"git/tags/{current}")
        if (version_tuple(predecessor["tag"]) >= version_tuple(tag)
                or json.loads(predecessor["message"])["build"] >= plan["build"]):
            raise ValueError(f"Release {tag} would rewind Stable")
    # Readers pin the annotated version object before looking up its immutable release assets.
    if current != tag_sha:
        api.set_ref("stable", tag_sha)
    run_command(["gh", "release", "edit", tag, "--latest"])


def runner_assets():
    runners = json.loads((Path(__file__).parents[1] / "runner-platforms.json").read_text())
    return [f"weavie-runner-{runner['rid']}.tar.gz" for runner in runners]


def release_assets(directory, macos_sha256):
    platforms, macos = release_platforms()
    names = [*runner_assets(), *[p["asset"] for p in platforms], "release-plan.json", MANIFEST_NAME, BUNDLE_NAME]
    assets = {}
    for name in names:
        asset = directory / name
        if not asset.is_file() or asset.stat().st_size == 0:
            raise ValueError(f"Missing release asset: {asset}")
        with asset.open("rb") as file:
            assets[asset] = {"size": os.fstat(file.fileno()).st_size,
                             "sha256": hashlib.file_digest(file, "sha256").hexdigest()}
    require_macos_digest(assets[directory / macos["asset"]]["sha256"], macos_sha256)
    return assets


def require_attested_release(directory, plan, assets, repo, repo_id):
    manifest_path = directory / MANIFEST_NAME
    raw, digest = verify_manifest_proof(repo, repo_id, manifest_path, directory / BUNDLE_NAME)
    if digest != assets[manifest_path]["sha256"]:
        raise ValueError("Desktop manifest changed during publication")
    manifest = read_manifest(raw)
    if desktop_identity(manifest) != desktop_identity(plan):
        raise ValueError("Attested desktop manifest does not match the release plan")
    platforms, _ = release_platforms()
    expected = [{"platform": p["rid"], "asset": p["asset"], **assets[directory / p["asset"]]}
                for p in sorted(platforms, key=lambda platform: platform["rid"])]
    if manifest["platforms"] != expected:
        raise ValueError("Attested desktop manifest does not match the staged archives")
    if plan["channel"] == "stable":
        validated_history(manifest.get("history"), manifest)
    elif "history" in manifest:
        raise ValueError("Latest desktop manifest cannot carry Stable history")


def ensure_latest_advances(api, plan, run_command):
    if api.optional("releases/tags/main-latest") is None:
        return
    # The published runner manifest is the authoritative build identity used by the updater itself;
    # every runner bundle of a release carries the same one.
    bundle = runner_assets()[0]
    with tempfile.TemporaryDirectory() as scratch:
        run_command(["gh", "release", "download", "main-latest", "--pattern", bundle, "--dir", scratch])
        with tarfile.open(Path(scratch) / bundle) as archive:
            manifests = [member for member in archive.getmembers()
                         if len(Path(member.name).parts) == 3 and Path(member.name).parts[0] == "versions"
                         and Path(member.name).name == "manifest.json" and member.isfile()]
            if len(manifests) != 1:
                raise ValueError("Published latest runner must contain exactly one version manifest")
            current = json.load(archive.extractfile(manifests[0]))["buildNumber"]
    if current >= plan["build"]:
        raise ValueError(f"Latest build {current} supersedes build {plan['build']}; start a new workflow to rebuild")


def main():
    directory = Path("release-assets")
    plan = json.loads((directory / "release-plan.json").read_text())
    if plan["channel"] not in ("stable", "latest"):
        raise ValueError("Only stable and latest plans can publish releases")
    assets = release_assets(directory, os.environ["MACOS_SHA256"])
    require_attested_release(directory, plan, assets, os.environ["GITHUB_REPOSITORY"], os.environ["GITHUB_REPOSITORY_ID"])
    api = GitHub()
    if plan["channel"] == "latest":
        ensure_latest_advances(api, plan, lambda command: subprocess.run(command, check=True))
    immutable_tag(api, f"build-{plan['build']}", plan)
    if plan["channel"] == "stable":
        publish_stable(api, plan, assets, lambda command: subprocess.run(command, check=True))
        link = f"https://github.com/{os.environ['GITHUB_REPOSITORY']}/releases/tag/v{plan['version']}"
    elif plan["channel"] == "latest":
        subprocess.run(["bash", ".github/scripts/publish-main-latest.sh", plan["commit"],
                        f"main-latest-{os.environ['GITHUB_RUN_ID']}", os.environ["GITHUB_API_URL"],
                        os.environ["GITHUB_REPOSITORY"], f"{plan['version']}.{plan['build']}",
                        str(plan["automatic"]).lower(), json.dumps(asset_metadata(assets)), *map(str, assets)], check=True)
        link = f"https://github.com/{os.environ['GITHUB_REPOSITORY']}/releases/tag/main-latest"
    else:
        raise ValueError("Unknown release channel")
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
        summary.write(f"\n[Download {plan['channel']} {plan['version']}.{plan['build']}]({link})\n")


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "verify-latest-draft":
        require_uploaded_assets(json.load(sys.stdin), sys.argv[2], json.loads(sys.argv[3]), prerelease=True)
    else:
        main()
