"""Describe the exact desktop archives produced by the release jobs."""

import hashlib
import json
import os
from pathlib import Path
import stat
import sys
import tarfile
import zipfile

from github_api import GitHub
from package_desktop import ROOT
from release_plan import BUNDLE_NAME, MANIFEST_NAME, release_platforms
from stable_history import manifest_bytes, stable_manifest
from stamp_desktop import STAMP_NAME, desktop_identity, stamp_bytes

MAC_STAMP_PATH = f"Weavie.app/Contents/Resources/{STAMP_NAME}"
PORTABLE_STAMP_PATH = (ROOT / STAMP_NAME).as_posix()


def require_macos_digest(digest, signing_digest):
    if digest != signing_digest:
        raise ValueError("macOS release ZIP does not match the verified signing job output")


def check_stamp(file, platform, expected):
    name = MAC_STAMP_PATH if platform["name"] == "macos" else PORTABLE_STAMP_PATH
    invalid = f"{platform['asset']} must contain exactly one regular stamp at {name}"
    if platform["name"] == "linux":
        with tarfile.open(fileobj=file, mode="r:gz") as archive:
            members = [member for member in archive if member.name == name]
            if len(members) != 1 or not members[0].isfile():
                raise ValueError(invalid)
            with archive.extractfile(members[0]) as stamp:
                actual = stamp.read(len(expected) + 1)
    else:
        with zipfile.ZipFile(file) as archive:
            members = [member for member in archive.infolist()
                       if member.filename.rstrip("/").casefold() == name.casefold()]
            if (len(members) != 1 or members[0].filename != name
                    or stat.S_IFMT(members[0].external_attr >> 16) not in (0, stat.S_IFREG)
                    or members[0].external_attr & stat.FILE_ATTRIBUTE_DIRECTORY):
                raise ValueError(invalid)
            with archive.open(members[0]) as stamp:
                actual = stamp.read(len(expected) + 1)
    if actual != expected:
        raise ValueError(f"{platform['asset']} stamp does not match the desktop release plan")


def write_desktop_manifest(directory, macos_sha256, prepare_stable):
    platforms, macos = release_platforms()
    plan = json.loads((directory / "release-plan.json").read_text(encoding="utf-8"))
    identity = desktop_identity(plan)

    archives = []
    for platform in sorted(platforms, key=lambda platform: platform["rid"]):
        asset = platform["asset"]
        path = directory / asset
        if not path.is_file():
            raise ValueError(f"Missing desktop release asset: {path}")
        with path.open("rb") as file:
            size = os.fstat(file.fileno()).st_size
            digest = hashlib.file_digest(file, "sha256").hexdigest()
            if platform == macos:
                require_macos_digest(digest, macos_sha256)
            file.seek(0)
            check_stamp(file, platform, stamp_bytes(identity, platform["rid"]))
        archives.append({"platform": platform["rid"], "asset": asset, "size": size, "sha256": digest})

    manifest = {**identity, "platforms": archives}
    proof = None
    if identity["channel"] == "stable":
        payload, proof = prepare_stable(plan, manifest)
        if proof is not None:
            (directory / BUNDLE_NAME).write_bytes(proof)
    else:
        payload = manifest_bytes(manifest)
    destination = directory / MANIFEST_NAME
    destination.write_bytes(payload)
    return destination, proof is not None


def prepare_stable_manifest(plan, manifest):
    return stable_manifest(GitHub(), os.environ["GITHUB_REPOSITORY"], os.environ["GITHUB_REPOSITORY_ID"], plan, manifest)


def main():
    _, reuse_proof = write_desktop_manifest(Path(sys.argv[1]), os.environ["MACOS_SHA256"], prepare_stable_manifest)
    if output := os.environ.get("GITHUB_OUTPUT"):
        with open(output, "a", encoding="utf-8") as commands:
            commands.write(f"reuse-proof={str(reuse_proof).lower()}\n")


if __name__ == "__main__":
    main()
