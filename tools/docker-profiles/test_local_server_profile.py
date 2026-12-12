import contextlib
import importlib.util
import io
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location(
    "local_server_profile", Path(__file__).with_name("local-server-profile.py")
)
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)


class LocalServerProfileTests(unittest.TestCase):
    def test_snapshot_includes_saved_edits_without_changing_the_checkout(self):
        with TemporaryDirectory() as temporary:
            original = Path(temporary) / "original"
            original.mkdir()
            helper.git(original, "init", "--quiet")
            helper.git(original, "config", "diff.noprefix", "true")
            helper.git(original, "config", "color.ui", "always")
            (original / ".gitignore").write_text("ignored\n")
            (original / "edited").write_text("original\n")
            (original / "removed").write_bytes(b"\x00original")
            helper.git(original, "add", ".")
            helper.git(
                original, "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                "-c", "core.hooksPath=/dev/null", "commit", "--no-gpg-sign", "--quiet", "-m", "Fixture",
            )

            (original / "edited").write_text("staged\n")
            helper.git(original, "add", "edited")
            (original / "edited").write_text("working tree\n")
            (original / "removed").unlink()
            (original / "new file").write_bytes(b"\x00new")
            (original / "ignored").write_text("ignored\n")
            initial_head = helper.git(original, "rev-parse", "HEAD")
            initial_status = helper.git(original, "status", "--porcelain")
            index = original / ".git" / "index"
            initial_index = index.read_bytes()

            snapshot = Path(temporary) / "snapshot"
            with patch.dict(os.environ, {"GIT_INDEX_FILE": str(index)}):
                revision = helper.snapshot(original, snapshot)

            self.assertEqual(initial_index, index.read_bytes())
            self.assertNotEqual(initial_head.decode().strip(), revision)
            self.assertEqual("working tree\n", (snapshot / "edited").read_text())
            self.assertEqual(b"\x00new", (snapshot / "new file").read_bytes())
            self.assertFalse((snapshot / "removed").exists())
            self.assertFalse((snapshot / "ignored").exists())
            self.assertEqual(initial_head, helper.git(original, "rev-parse", "HEAD"))
            self.assertEqual(initial_status, helper.git(original, "status", "--porcelain"))

    def test_profile_choices_are_the_canonical_recipes(self):
        """--profile builds essentials or core; Image Builder accepts only Core, whose recipe needs no settings or add-ons."""
        root = Path(__file__).resolve().parents[2]
        for arguments, profile, image_builder in (
            ([], "essentials", False), (["--profile", "essentials"], "essentials", False),
            (["--profile", "core"], "core", False), (["--profile", "core", "--image-builder"], "core", True),
        ):
            with self.subTest(arguments=arguments), patch.object(helper, "build") as build, \
                    patch("sys.argv", ["local-server-profile.py", *arguments]):
                helper.main()
                self.assertEqual(build.call_args.args[1], profile)
                self.assertEqual(build.call_args.args[5], image_builder)
                self.assertTrue((root / helper.PROFILE_ROOT / profile / "Dockerfile").is_file())
        for arguments, message in (
            (["--profile", "essentials-curated"], "invalid choice"),
            (["--profile", "elsa3-import"], "invalid choice"),
            (["--image-builder"], "--image-builder currently supports the core profile"),
            (["--profile", "essentials", "--image-builder"], "--image-builder currently supports the core profile"),
        ):
            with self.subTest(arguments=arguments), patch.object(helper, "build") as build, \
                    patch("sys.argv", ["local-server-profile.py", *arguments]), \
                    contextlib.redirect_stderr(io.StringIO()) as error, self.assertRaises(SystemExit) as raised:
                helper.main()
            self.assertEqual(raised.exception.code, 2)
            self.assertIn(message, error.getvalue())
            build.assert_not_called()
        core = root / helper.PROFILE_ROOT / "core"
        self.assertFalse((core / "settings").exists())
        self.assertNotIn("--allow-add-ons", (core / "Dockerfile").read_text())
