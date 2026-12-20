import json
import os
from pathlib import Path
import stat
import tarfile
import tempfile
import unittest
import zipfile

from package_desktop import package_desktop


class DesktopPackageTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.publish = self.root / "published files"
        self.publish.mkdir()
        self.expected_stamp = self.root / "desktop-release.json"
        self.expected_stamp.write_text('{"build":104}', encoding="utf-8")
        self.write_payload("desktop-release.json", self.expected_stamp.read_bytes())

    def write_payload(self, path, content, mode=0o644):
        file = self.publish / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(content)
        file.chmod(mode)

    def check_extracted(self, archive, payload):
        downloads = self.root / "unpacked downloads"
        downloads.mkdir()
        neighbor = downloads / "desktop-release.json"
        neighbor.write_bytes(b"unrelated file")
        if archive.suffix == ".zip":
            with zipfile.ZipFile(archive) as bundle:
                bundle.extractall(downloads)
        else:
            with tarfile.open(archive) as bundle:
                bundle.extractall(downloads, filter="data")

        self.assertEqual({"Weavie", neighbor.name}, {path.name for path in downloads.iterdir()})
        self.assertEqual(b"unrelated file", neighbor.read_bytes())
        root = downloads / "Weavie"
        for path, content in payload.items():
            self.assertEqual(content, (root / path).read_bytes(), path)
        inventory = json.loads((root / "desktop-files.json").read_bytes())
        files = sorted(path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file())
        directories = sorted(path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_dir())
        self.assertEqual(sorted([*payload, "desktop-release.json", "desktop-files.json"]), files)
        self.assertEqual({"files": files, "directories": directories}, inventory)
        self.assertIn("empty directory", directories)
        self.assertEqual(self.expected_stamp.read_bytes(), (root / "desktop-release.json").read_bytes())
        self.assertFalse((self.publish / "desktop-files.json").exists())
        return root

    def test_windows_zip_keeps_entry_point_libraries_helpers_and_assets_together(self):
        payload = {
            "Weavie.exe": b"app", "Weavie.dll": b"managed app", "coreclr.dll": b"runtime",
            "weavie-hook-relay.exe": b"relay", "weavie-mcp-proxy.exe": b"proxy", "script-bin/weavie.exe": b"cli",
            "weavie-desktop-updater.exe": b"updater",
            "wwwroot/index.html": b"page", "wwwroot/assets/app.css": b"styles",
            "wwwroot/.well-known/data": b"hidden payload",
        }
        for path, content in payload.items():
            self.write_payload(path, content)
        (self.publish / "empty directory").mkdir()
        archive = package_desktop("win-x64", self.publish, self.expected_stamp, self.root)
        self.assertEqual("weavie-win-x64.zip", archive.name)
        self.check_extracted(archive, payload)

    @unittest.skipIf(os.name == "nt", "Linux publication requires Unix file modes")
    def test_linux_tarball_preserves_program_modes_desktop_entry_and_libraries(self):
        payload = {
            "Weavie": b"app", "weavie-hook-relay": b"relay", "weavie-mcp-proxy": b"proxy", "script-bin/weavie": b"cli",
            "weavie-desktop-updater": b"updater",
            "libweavie-display-sync.so": b"native", "libe_sqlite3.so": b"sqlite",
            "io.github.kapps.weavie.desktop": b"[Desktop Entry]\nExec=Weavie\n", "weavie.png": b"icon",
            "wwwroot/index.html": b"page", "wwwroot/assets/app.css": b"styles",
        }
        executables = {"Weavie", "weavie-hook-relay", "weavie-mcp-proxy", "script-bin/weavie", "weavie-desktop-updater"}
        for path, content in payload.items():
            self.write_payload(path, content, mode=0o755 if path in executables else 0o644)
        (self.publish / "empty directory").mkdir()
        archive = package_desktop("linux-x64", self.publish, self.expected_stamp, self.root)
        self.assertEqual("weavie-linux-x64.tar.gz", archive.name)
        root = self.check_extracted(archive, payload)
        with tarfile.open(archive) as bundle:
            for path in payload:
                mode = 0o755 if path in executables else 0o644
                self.assertEqual(mode, bundle.getmember(f"Weavie/{path}").mode, path)
                self.assertEqual(mode, stat.S_IMODE((root / path).stat().st_mode), path)

    def test_stamp_mismatch_prevents_packaging(self):
        self.write_payload("Weavie.exe", b"app")
        self.write_payload("weavie-desktop-updater.exe", b"updater")
        self.write_payload("desktop-release.json", b"wrong release")
        with self.assertRaisesRegex(ValueError, "release stamp differs"):
            package_desktop("win-x64", self.publish, self.expected_stamp, self.root)
        self.assertFalse((self.root / "weavie-win-x64.zip").exists())

    def test_missing_entry_point_prevents_packaging(self):
        with self.assertRaisesRegex(ValueError, "missing its entry point"):
            package_desktop("win-x64", self.publish, self.expected_stamp, self.root)
        self.assertFalse((self.root / "weavie-win-x64.zip").exists())

    def test_windows_archive_requires_the_updater(self):
        self.write_payload("Weavie.exe", b"app")
        with self.assertRaisesRegex(ValueError, "missing its updater"):
            package_desktop("win-x64", self.publish, self.expected_stamp, self.root)
        self.assertFalse((self.root / "weavie-win-x64.zip").exists())

    @unittest.skipIf(os.name == "nt", "Linux publication requires Unix file modes")
    def test_linux_archive_requires_an_executable_updater(self):
        self.write_payload("Weavie", b"app", mode=0o755)
        with self.assertRaisesRegex(ValueError, "missing its updater"):
            package_desktop("linux-x64", self.publish, self.expected_stamp, self.root)
        self.write_payload("weavie-desktop-updater", b"updater")
        with self.assertRaisesRegex(ValueError, "weavie-desktop-updater.*executable bit"):
            package_desktop("linux-x64", self.publish, self.expected_stamp, self.root)
        self.assertFalse((self.root / "weavie-linux-x64.tar.gz").exists())

    def test_inventory_never_shadows_an_existing_payload_file(self):
        self.write_payload("Weavie.exe", b"app")
        self.write_payload("desktop-files.json", b"unexpected file")
        with self.assertRaisesRegex(ValueError, "Reserved desktop inventory path"):
            package_desktop("win-x64", self.publish, self.expected_stamp, self.root)
        self.assertEqual(b"unexpected file", (self.publish / "desktop-files.json").read_bytes())
        self.assertFalse((self.root / "weavie-win-x64.zip").exists())

    @unittest.skipIf(os.name == "nt", "Windows symlink creation may require elevated permissions")
    def test_link_outside_the_publish_tree_prevents_packaging(self):
        self.write_payload("Weavie", b"app")
        (self.publish / "external").symlink_to(self.expected_stamp)
        with self.assertRaisesRegex(ValueError, "only regular files and directories"):
            package_desktop("linux-x64", self.publish, self.expected_stamp, self.root)
        self.assertFalse((self.root / "weavie-linux-x64.tar.gz").exists())
