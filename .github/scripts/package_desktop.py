"""Archive the Windows or Linux publish tree with its owned paths."""

import io
import json
from pathlib import Path, PurePosixPath
import stat
import sys
import tarfile
import zipfile

from release_plan import release_platforms
from stamp_desktop import STAMP_NAME

ROOT = PurePosixPath("Weavie")
INVENTORY = "desktop-files.json"


def package_entries(path):
    info = path.lstat()
    directory = stat.S_ISDIR(info.st_mode)
    if (not (directory or stat.S_ISREG(info.st_mode))
            or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise ValueError(f"Desktop publish tree must contain only regular files and directories: {path}")
    yield path, directory
    if directory:
        for child in sorted(path.iterdir()):
            yield from package_entries(child)


def package_desktop(rid, publish, expected_stamp, output_directory):
    platforms, _ = release_platforms()
    platform = next((p for p in platforms if p["rid"] == rid and p["name"] in ("windows", "linux")), None)
    if platform is None:
        raise ValueError(f"Unsupported portable desktop platform: {rid}")

    archive = output_directory / platform["asset"]
    if archive.resolve().is_relative_to(publish.resolve()):
        raise ValueError("The desktop archive must be outside the publish tree")
    entries = list(package_entries(publish))
    files = sorted(path.relative_to(publish).as_posix() for path, directory in entries if not directory)
    directories = sorted(path.relative_to(publish).as_posix()
                         for path, directory in entries if directory and path != publish)
    if any(name.casefold() == INVENTORY for name in (*files, *directories)):
        raise ValueError(f"Reserved desktop inventory path already exists: {INVENTORY}")
    entry = f"Weavie{platform['suffix']}"
    updater = f"weavie-desktop-updater{platform['suffix']}"
    if entry not in files:
        raise ValueError("Desktop publish tree is missing its entry point")
    if updater not in files:
        raise ValueError("Desktop publish tree is missing its updater")
    if platform["name"] == "linux":
        for name in (entry, updater):
            if not (publish / name).stat().st_mode & stat.S_IXUSR:
                raise ValueError(f"Desktop publish tree component '{name}' is missing its executable bit")
    if (publish / STAMP_NAME).read_bytes() != expected_stamp.read_bytes():
        raise ValueError("Packaged desktop release stamp differs from the release plan")

    inventory = (json.dumps({"files": sorted([*files, INVENTORY]), "directories": directories}, indent=2) + "\n").encode()
    paths = [(path, (ROOT / path.relative_to(publish).as_posix()).as_posix()) for path, _ in entries]
    inventory_path = (ROOT / INVENTORY).as_posix()
    if platform["name"] == "windows":
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for path, name in paths:
                bundle.write(path, name)
            bundle.writestr(inventory_path, inventory)
    else:
        with tarfile.open(archive, "w:gz", dereference=True) as bundle:
            for path, name in paths:
                bundle.add(path, name, recursive=False)
            member = tarfile.TarInfo(inventory_path)
            member.size = len(inventory)
            bundle.addfile(member, io.BytesIO(inventory))
    return archive


if __name__ == "__main__":
    rid, publish, stamp = sys.argv[1:]
    package_desktop(rid, Path(publish), Path(stamp), Path.cwd())
