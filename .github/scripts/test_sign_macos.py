import json
import os
import plistlib
import subprocess
import unittest
from pathlib import Path
from unittest.mock import patch

import sign_macos


class SigningTests(unittest.TestCase):
    def setUp(self):
        settings = {
            "APPLE_TEAM_ID": "ABCDE12345",
            "APPLE_ID": "someone@example.com",
            "APPLE_APP_SPECIFIC_PASSWORD": "test-only",
            "MACOS_CERT_P12": "YWJj",
            "MACOS_CERT_PASSWORD": "export",
        }
        self.enterContext(patch.dict(os.environ, settings))
        self.commands = []
        self.team = settings["APPLE_TEAM_ID"]
        self.status = "Accepted"
        self.bundle_id = sign_macos.BUNDLE_IDENTIFIER
        self.include_updater_in_final = True

    def run_tool(self, *args):
        self.commands.append(args)
        if args[:3] == ("ditto", "-x", "-k"):
            app = args[-1] / "Weavie.app" / "Contents"
            (app / "MacOS/script-bin").mkdir(parents=True)
            (app / "MonoBundle").mkdir()
            (app / "Info.plist").write_bytes(
                plistlib.dumps(
                    {
                        "CFBundleExecutable": "Weavie",
                        "CFBundleIdentifier": self.bundle_id,
                    }
                )
            )
            for name in ("MacOS/Weavie", "MacOS/script-bin/tool", "MonoBundle/new.dylib"):
                (app / name).touch()
            if args[-1].name != "extracted" or self.include_updater_in_final:
                updater = app / "MacOS/weavie-desktop-updater"
                updater.touch()
                updater.chmod(0o755)
        elif args[:2] == ("security", "find-identity"):
            return f'  1) {"A" * 40} "Developer ID Application: Example ({self.team})"'
        elif args[0] == "file":
            return {
                "tool": "Mach-O 64-bit executable arm64",
                "weavie-desktop-updater": "Mach-O 64-bit executable arm64",
                "new.dylib": "Mach-O shared library",
                "Info.plist": "XML document",
            }[args[-1].name]
        elif args[:2] == ("xcrun", "notarytool"):
            return json.dumps(
                {
                    "submit": {"id": "ticket"},
                    "wait": {"status": self.status},
                    "log": {"issues": ["bad signature"]},
                }[args[2]]
            )

    def exercise(self):
        with patch.object(sign_macos, "run", self.run_tool):
            sign_macos.main("input.zip", "output.zip")

    def test_signs_all_nested_code_and_checks_the_stapled_archive(self):
        self.exercise()
        signatures = [args for args in self.commands if args[:2] == ("codesign", "--force")]
        self.assertEqual("Weavie.app", signatures[-1][-1].name)
        self.assertCountEqual(
            [("tool", True), ("new.dylib", False), ("weavie-desktop-updater", True), ("Weavie.app", True)],
            [(args[-1].name, "runtime" in args) for args in signatures],
        )
        for args in signatures:
            self.assertIn("--timestamp", args)
            self.assertNotIn("--deep", args)
        archives = [args[-1] for args in self.commands if args[:2] == ("ditto", "-c")]
        self.assertEqual(["submit.zip", "output.zip"], [Path(path).name for path in archives])
        operations = [
            args[2] if args[0] == "xcrun" else args[1] for args in self.commands if args[0] in ("xcrun", "ditto")
        ]
        self.assertEqual(["-x", "-c", "submit", "wait", "staple", "-c", "-x", "validate"], operations)
        extraction = [args for args in self.commands if args[:3] == ("ditto", "-x", "-k")][-1]
        self.assertEqual(archives[-1], extraction[-2])
        final = self.commands[-1]
        self.assertEqual(("syspolicy_check", "distribution"), final[:2])
        self.assertEqual(extraction[-1] / "Weavie.app", final[-1])
        checked = [args[-1] for args in self.commands if args[:2] == ("codesign", "--verify")]
        self.assertIn(final[-1] / "Contents/MonoBundle/new.dylib", checked)
        self.assertIn(final[-1] / sign_macos.UPDATER, checked)

    def test_rejects_a_foreign_bundle_before_signing(self):
        self.bundle_id = "dev.example.app"
        with self.assertRaisesRegex(ValueError, "Unexpected Mac bundle identity"):
            self.exercise()
        self.assertFalse(any(args[0] == "codesign" for args in self.commands))

    def test_rejects_a_final_archive_missing_its_updater(self):
        self.include_updater_in_final = False
        with self.assertRaisesRegex(ValueError, "missing its executable Mach-O updater"):
            self.exercise()
        self.assertFalse(any(args[:3] == ("xcrun", "stapler", "validate") for args in self.commands))

    def test_wrong_team_prevents_signing_and_cleans_up_keychain(self):
        self.team = "OTHER12345"
        with self.assertRaisesRegex(ValueError, "Developer ID Application"):
            self.exercise()
        self.assertEqual(("security", "delete-keychain"), self.commands[-1][:2])
        self.assertFalse(any(args[0] == "codesign" for args in self.commands))

    def test_rejection_fetches_diagnostics_and_never_staples(self):
        self.status = "Invalid"
        with self.assertRaisesRegex(RuntimeError, "Invalid"):
            self.exercise()
        self.assertEqual(("xcrun", "notarytool", "log", "ticket"), self.commands[-1][:4])
        self.assertFalse(any("output.zip" in args for args in self.commands))

    def test_command_failure_does_not_print_password_arguments(self):
        self.enterContext(patch("subprocess.run", return_value=subprocess.CompletedProcess([], 1)))
        with self.assertRaises(RuntimeError) as error:
            sign_macos.run("security", "import", "-P", "private-password")
        self.assertNotIn("private-password", str(error.exception))

    def test_failed_wait_still_retrieves_the_log(self):
        responses = ['{"id":"ticket"}', RuntimeError("wait failed"), "diagnostics"]
        run = self.enterContext(patch.object(sign_macos, "run", side_effect=responses))
        with self.assertRaisesRegex(RuntimeError, "wait failed"):
            sign_macos.notarize("submit.zip", ())
        run.assert_called_with("xcrun", "notarytool", "log", "ticket")


if __name__ == "__main__":
    unittest.main()
