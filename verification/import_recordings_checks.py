"""Exercise the importer only against temporary files and synthetic PCM samples."""
from pathlib import Path
from contextlib import redirect_stdout
import importlib.util
import io
import json
import os
import runpy
import shutil
import struct
import subprocess
import sys
import tempfile
import types
import unittest
from unittest.mock import patch
import wave

IMPORTER = Path(__file__).resolve().parents[1] / "scripts/import-recordings.py"

class ImportChecks(unittest.TestCase):
    def invoke(self, source, output, fail_name=None, *, pcm=b"\x00\x40" * 22050, importer=IMPORTER, on_decode=None):
        self.decoded_names = []
        def decode(args, **kwargs):
            name = Path(args[args.index("-i") + 1]).name
            self.decoded_names.append(name)
            if name == fail_name:
                raise subprocess.CalledProcessError(1, "fake decoder")
            if on_decode:
                on_decode()
            return subprocess.CompletedProcess(args, 0, stdout=pcm)
        modules = {"imageio_ffmpeg": types.SimpleNamespace(get_ffmpeg_exe=lambda: "unused")}
        argv = [str(importer), "--source", str(source), "--output", str(output)]
        with patch.dict(sys.modules, modules), patch.object(subprocess, "run", decode), patch.object(sys, "argv", argv), redirect_stdout(io.StringIO()):
            runpy.run_path(str(importer), run_name="__main__")

    def folders(self):
        temporary = tempfile.TemporaryDirectory(prefix="neton-import-check-")
        self.addCleanup(temporary.cleanup)
        source = Path(temporary.name) / "source"
        output = source.parent / "output"
        source.mkdir()
        output.mkdir()
        return source, output

    def test_new_output_folder(self):
        with tempfile.TemporaryDirectory(prefix="neton-import-new-") as temporary:
            root = Path(temporary)
            source = root / "source"; source.mkdir()
            (source / "Internet is on.caf").write_bytes(b"source")
            output = root / "new" / "output"
            self.invoke(source, output)
            with wave.open(str(output / "internet-on.wav"), "rb") as clip:
                self.assertEqual(clip.getparams()[:4], (1, 2, 22050, 22050))
            manifest = json.loads((output / "manifest.json").read_text(encoding="utf-8"))
            self.assertEqual([entry["id"] for entry in manifest], ["internet-on"])
            self.assertEqual((source / "Internet is on.caf").read_bytes(), b"source")

    def test_decode_failure_preserves_existing_outputs(self):
        with tempfile.TemporaryDirectory(prefix="neton-import-atomic-") as temporary:
            root = Path(temporary)
            source = root / "source"; source.mkdir()
            output = root / "output"; output.mkdir()
            (source / "Colors reset.caf").write_bytes(b"source")
            (source / "Internet is on.caf").write_bytes(b"bad source")
            (output / "colors-reset.wav").write_bytes(b"original recording")
            old_manifest = '[{"id":"colors-reset","duration":9}]'
            (output / "manifest.json").write_text(old_manifest, encoding="utf-8")
            with self.assertRaises(subprocess.CalledProcessError):
                self.invoke(source, output, "Internet is on.caf")
            self.assertEqual((output / "colors-reset.wav").read_bytes(), b"original recording")
            self.assertEqual((output / "manifest.json").read_text(encoding="utf-8"), old_manifest)

    def test_commit_failure_rolls_back_existing_outputs(self):
        with tempfile.TemporaryDirectory(prefix="neton-import-commit-") as temporary:
            root = Path(temporary)
            source = root / "source"; source.mkdir()
            output = root / "output"; output.mkdir()
            (source / "Colors reset.caf").write_bytes(b"source")
            (output / "colors-reset.wav").write_bytes(b"original recording")
            old_manifest = '[{"id":"colors-reset","duration":9}]'
            (output / "manifest.json").write_text(old_manifest, encoding="utf-8")
            replace = os.replace
            def fail_manifest(src, dst):
                if Path(dst) == output / "manifest.json":
                    raise OSError("Simulated manifest commit failure")
                return replace(src, dst)
            with patch.object(os, "replace", fail_manifest), self.assertRaises(OSError):
                self.invoke(source, output)
            self.assertEqual((output / "colors-reset.wav").read_bytes(), b"original recording")
            self.assertEqual((output / "manifest.json").read_text(encoding="utf-8"), old_manifest)

    def test_full_product_recording_still_takes_precedence(self):
        with tempfile.TemporaryDirectory(prefix="neton-import-brand-") as temporary:
            root = Path(temporary)
            source = root / "source"; source.mkdir()
            for name in ("Voltura AB.caf", "NetOn by Voltura AB.caf"):
                (source / name).write_bytes(b"source")
            output = root / "output"
            self.invoke(source, output)
            self.assertEqual(self.decoded_names, ["NetOn by Voltura AB.caf"])
            manifest = json.loads((output / "manifest.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest[0]["spoken"], "NetOn by Voltura AB")

    def test_silent_or_partial_audio_cannot_replace_known_good_clip(self):
        source, output = self.folders()
        (source / "Internet is on.wav").write_bytes(b"source")
        (output / "internet-on.wav").write_bytes(b"good")
        for pcm in (bytes(128), b"", b"\x01"):
            with self.subTest(length=len(pcm)), self.assertRaises(ValueError):
                self.invoke(source, output, pcm=pcm)
            self.assertEqual((output / "internet-on.wav").read_bytes(), b"good")
            self.assertFalse((output / "manifest.json").exists())

    def test_same_directory_protects_originals(self):
        source, _ = self.folders()
        (source / "Internet is on.wav").write_bytes(b"input")
        (source / "internet-on.wav").write_bytes(b"original")
        with self.assertRaisesRegex(ValueError, "separate"):
            self.invoke(source, source)
        self.assertEqual((source / "internet-on.wav").read_bytes(), b"original")

    def test_unmatched_sources_do_not_publish_an_empty_manifest(self):
        source, output = self.folders()
        (source / "unknown.mp3").write_bytes(b"source")
        with self.assertRaisesRegex(ValueError, "No matching"):
            self.invoke(source, output)
        self.assertEqual(list(output.iterdir()), [])

    def test_directory_cannot_suppress_company_clip(self):
        source, output = self.folders()
        (source / "NetOn by Voltura AB.wav").mkdir()
        (source / "Voltura AB.caf").write_bytes(b"source")
        self.invoke(source, output)
        self.assertEqual(self.decoded_names, ["Voltura AB.caf"])

    def test_ambiguous_source_aliases_do_not_silently_overwrite_each_other(self):
        source, output = self.folders()
        for name in ("Please select a foreground color.wav", "please_select_foreground_color.caf"):
            (source / name).write_bytes(b"source")
        with self.assertRaisesRegex(ValueError, "Two recordings"):
            self.invoke(source, output)
        self.assertEqual(self.decoded_names, [])
        self.assertEqual(list(output.iterdir()), [])

    def test_rebuild_without_canonical_manifest(self):
        source, output = self.folders()
        importer = source.parent / "scripts" / IMPORTER.name
        importer.parent.mkdir()
        shutil.copy2(IMPORTER, importer)
        (source / "Internet is on.wav").write_bytes(b"input")
        self.invoke(source, output, importer=importer)
        entry = json.loads((output / "manifest.json").read_text(encoding="utf-8"))[0]
        self.assertEqual((entry["id"], entry["text"]), ("internet-on", "Internet enabled"))

    def test_windows_manifest(self):
        source, output = self.folders()
        (source / "Internet is on.wav").write_bytes(b"source")
        manifest = output / "manifest.json"
        manifest.write_text('[{"id":"startup-off"}]', encoding="utf-8-sig")
        self.invoke(source, output)
        entries = json.loads(manifest.read_text(encoding="utf-8"))
        self.assertEqual([entry["id"] for entry in entries], ["startup-off", "internet-on"])

    def test_refresh_stale_text(self):
        source, output = self.folders()
        (source / "Internet is off.wav").write_bytes(b"source")
        manifest = output / "manifest.json"
        manifest.write_text('[{"id":"internet-off","text":"old","extra":"keep me"}]', encoding="utf-8")
        self.invoke(source, output)
        entry = json.loads(manifest.read_text(encoding="utf-8"))[0]
        self.assertEqual((entry["text"], entry["extra"]), ("Internet disabled", "keep me"))

    def test_duplicate_manifest_ids_abort_batch(self):
        source, output = self.folders()
        (source / "Internet is on.wav").write_bytes(b"source")
        manifest = output / "manifest.json"
        original = '[{"id":"internet-on"},{"id":"internet-on"}]'
        manifest.write_text(original, encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.invoke(source, output)
        self.assertEqual(manifest.read_text(encoding="utf-8"), original)
        self.assertFalse((output / "internet-on.wav").exists())

    def test_preserve_other_import_committed_during_decode(self):
        source, output = self.folders()
        (source / "Colors reset.wav").write_bytes(b"source")
        manifest = output / "manifest.json"
        self.invoke(source, output, on_decode=lambda: manifest.write_text('[{"id":"startup-on"}]', encoding="utf-8"))
        changes = json.loads(manifest.read_text(encoding="utf-8"))
        self.assertEqual([entry["id"] for entry in changes], ["startup-on", "colors-reset"])

    def test_rollback_failure_keeps_backup_and_restores_remaining_clips(self):
        source, output = self.folders()
        for name in ("Colors reset.caf", "Internet is on.wav"):
            (source / name).write_bytes(b"source")
        for name in ("colors-reset.wav", "internet-on.wav"):
            (output / name).write_bytes(b"old")
        originals = output / ".neton-import-backup"
        replace = os.replace
        def fail_then_block_one_restore(src, dst):
            if Path(dst).name == "manifest.json" or Path(src) == originals / "internet-on.wav":
                raise OSError("file locked")
            return replace(src, dst)
        with patch.object(os, "replace", fail_then_block_one_restore), self.assertRaisesRegex(RuntimeError, "Rollback incomplete"):
            self.invoke(source, output)
        self.assertEqual((originals / "internet-on.wav").read_bytes(), b"old")
        self.assertEqual((output / "colors-reset.wav").read_bytes(), b"old")
        with self.assertRaisesRegex(RuntimeError, "recovery needed"):
            self.invoke(source, output)
        self.assertEqual((originals / "internet-on.wav").read_bytes(), b"old")

    @unittest.skipUnless(importlib.util.find_spec("imageio_ffmpeg"), "optional real decoder unavailable")
    def test_real_decode_preserves_samples_and_rejects_truncation(self):
        source, output = self.folders()
        path = source / "Internet is on.wav"
        with wave.open(str(path), "wb") as clip:
            clip.setparams((1, 2, 22050, 0, "NONE", ""))
            clip.writeframes(struct.pack("<4h", 0, -32768, 32767, 0) * 10000)
        original = path.read_bytes()
        command = [sys.executable, "-B", str(IMPORTER), "--source", str(source), "--output", str(output)]
        subprocess.run(command, check=True, capture_output=True)
        self.assertEqual(path.read_bytes(), original)
        target = output / "internet-on.wav"
        good_output = target.read_bytes()
        with wave.open(str(target), "rb") as clip:
            self.assertEqual(clip.getparams()[:4], (1, 2, 22050, 40000))
            self.assertEqual(struct.unpack("<4h", clip.readframes(4)), (0, -28836, 28834, 0))
        path.write_bytes(original[:-6000])
        self.assertNotEqual(subprocess.run(command, capture_output=True).returncode, 0)
        self.assertEqual(target.read_bytes(), good_output)

if __name__ == "__main__":
    unittest.main(verbosity=2)
