"""Prepare the identity file that a desktop project includes in its release package."""

import json
from pathlib import Path
import subprocess
import sys

from release_plan import SHA, release_platforms, version_tuple


def write_stamp(plan_path, platform, source_root, destination):
    platforms, _ = release_platforms()
    if not any(entry["rid"] == platform for entry in platforms):
        raise ValueError(f"Unknown desktop platform: {platform}")
    plan = json.loads(plan_path.read_text(encoding="utf-8"))
    channel, version, build, commit = (plan[key] for key in ("channel", "version", "build", "commit"))
    if channel not in ("stable", "latest"):
        raise ValueError(f"Unknown desktop release channel: {channel}")
    version_tuple(f"v{version}")
    if type(build) is not int or build <= 0:
        raise ValueError("Desktop releases require a positive integer build number")
    if SHA.fullmatch(commit) is None:
        raise ValueError("Desktop releases require a full source commit")
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=source_root, text=True).strip()
    if commit != head:
        raise ValueError("Checked-out source does not match the desktop release plan")
    destination.parent.mkdir(parents=True, exist_ok=True)
    stamp = {"channel": channel, "version": version, "build": build, "platform": platform, "commit": commit}
    destination.write_text(json.dumps(stamp, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    plan, rid, output = sys.argv[1:]
    write_stamp(Path(plan), rid, Path.cwd(), Path(output))
