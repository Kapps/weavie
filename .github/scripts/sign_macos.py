"""Sign the complete Mac app in isolation and verify the ZIP that users will extract."""

import base64
import json
import os
import plistlib
import re
import secrets
import subprocess
import sys
import tempfile
from contextlib import contextmanager
from pathlib import Path

BUNDLE_IDENTIFIER = "io.github.kapps.weavie"
UPDATER = Path("Contents/MacOS/weavie-desktop-updater")


def required(name):
    value = os.environ.pop(name, "")
    if not value:
        raise ValueError(f"Missing macos-signing setting: {name}")
    return value


def run(*args):
    # CalledProcessError includes argv, which can contain keychain or Apple credentials.
    result = subprocess.run(args, check=False, stdout=subprocess.PIPE, text=True)
    if result.returncode:
        if args[0] == "syspolicy_check":
            print(result.stdout)
        raise RuntimeError(f"{args[0]} {args[1]} failed (exit {result.returncode})")
    return result.stdout


@contextmanager
def signing_identity(team, certificate, password):
    with tempfile.TemporaryDirectory() as folder:
        keychain = Path(folder) / "signing.keychain-db"
        p12 = Path(folder) / "identity.p12"
        p12.write_bytes(base64.b64decode(certificate.strip(), validate=True))
        key = secrets.token_hex(32)
        run("security", "create-keychain", "-p", key, keychain)
        try:
            run("security", "unlock-keychain", "-p", key, keychain)
            run("security", "import", p12, "-k", keychain, "-P", password, "-T", "/usr/bin/codesign")
            p12.unlink()
            run(
                "security",
                "set-key-partition-list",
                "-S",
                "apple-tool:,apple:,codesign:",
                "-s",
                "-k",
                key,
                keychain,
            )
            identities = run("security", "find-identity", "-v", "-p", "codesigning", keychain)
            matches = re.findall(
                r'([0-9A-Fa-f]{40}) "Developer ID Application: .*? \(' + team + r'\)"', identities
            )
            if len(matches) != 1:
                raise ValueError("Expected one valid Developer ID Application identity for APPLE_TEAM_ID")
            yield ("--keychain", keychain, "--sign", matches[0])
        finally:
            run("security", "delete-keychain", keychain)


def nested_code(app):
    contents = app / "Contents"
    info = plistlib.loads((contents / "Info.plist").read_bytes())
    if info.get("CFBundleIdentifier") != BUNDLE_IDENTIFIER or info.get("CFBundleExecutable") != "Weavie":
        raise ValueError("Unexpected Mac bundle identity or executable")
    executable = contents / "MacOS" / info["CFBundleExecutable"]
    for path in sorted(app.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"Unexpected symlink in Mac app: {path}")
        if path.is_file() and path != executable:
            kind = run("file", "-b", path)
            if "Mach-O" in kind:
                identifier = info["CFBundleIdentifier"] + "." + path.name.replace("_", "-")
                yield path, identifier, "executable" in kind


def release_code(app):
    code = list(nested_code(app))
    if not any(path == app / UPDATER and executable and os.access(path, os.X_OK)
               for path, _, executable in code):
        raise ValueError("The Mac bundle is missing its executable Mach-O updater")
    return code


def sign(app, identity):
    options = ("codesign", "--force", "--timestamp", *identity)
    for path, identifier, is_executable in release_code(app):
        runtime = ("--options", "runtime") if is_executable else ()
        run(*options, *runtime, "--identifier", identifier, path)
    run(*options, "--options", "runtime", app)


def verify(app, team):
    requirement = (
        "anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6] exists "
        "and certificate leaf[field.1.2.840.113635.100.6.1.13] exists "
        f'and certificate leaf[subject.OU] = "{team}"'
    )
    options = ("codesign", "--verify", "--strict", "-R=" + requirement)
    run(*options, "--deep", app)
    # The bundle seal treats MonoBundle libraries as resources. Check their signatures individually.
    for path, _, _ in release_code(app):
        run(*options, path)


def notarize(archive, credentials):
    print("Submitting the signed ZIP to Apple", flush=True)
    options = ("--output-format", "json", *credentials)
    submission = json.loads(run("xcrun", "notarytool", "submit", archive, *options))["id"]
    print(f"Waiting for Apple submission {submission}", flush=True)
    try:
        status = json.loads(run("xcrun", "notarytool", "wait", submission, *options))["status"]
        if status != "Accepted":
            raise RuntimeError(f"Apple did not accept this submission: {status}")
    except (RuntimeError, ValueError, KeyError):
        print(run("xcrun", "notarytool", "log", submission, *credentials))
        raise


def archive_app(app, archive):
    run("ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", app, archive)


def main(source, output):
    team = required("APPLE_TEAM_ID")
    if not re.fullmatch("[A-Z0-9]{10}", team):
        raise ValueError("Invalid APPLE_TEAM_ID")
    credentials = (
        "--apple-id",
        required("APPLE_ID"),
        "--team-id",
        team,
        "--password",
        required("APPLE_APP_SPECIFIC_PASSWORD"),
    )
    certificate = required("MACOS_CERT_P12")
    password = required("MACOS_CERT_PASSWORD")
    with tempfile.TemporaryDirectory() as folder:
        root = Path(folder)
        app = root / "Weavie.app"
        run("ditto", "-x", "-k", source, root)
        with signing_identity(team, certificate, password) as identity:
            sign(app, identity)
        verify(app, team)
        submission = root / "submit.zip"
        archive_app(app, submission)
        notarize(submission, credentials)
        run("xcrun", "stapler", "staple", app)
        archive_app(app, output)
        extracted = root / "extracted"
        run("ditto", "-x", "-k", output, extracted)
        final = extracted / app.name
        verify(final, team)
        run("xcrun", "stapler", "validate", final)
        print(run("syspolicy_check", "distribution", final))


if __name__ == "__main__":
    main(*sys.argv[1:])
