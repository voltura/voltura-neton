"""Convert the publisher's recordings into embedded offline clips.

Requires imageio-ffmpeg. Original files are never modified.
"""
import argparse
from array import array
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import wave

import imageio_ffmpeg

ROOT = Path(__file__).resolve().parents[1]
RATE = 22050
# The importer can rebuild an empty output folder, including its manifest.
# IDs and announcement text correspond to RecordedVoice.Phrases.
PHRASES = {
    "internet_is_on": ("internet-on", "Internet enabled", "Internet is on."),
    "internet_is_off": ("internet-off", "Internet disabled", "Internet is off."),
    "neton_will_start_with_windows": ("startup-on", "NetOn set to start with Windows", "NetOn will start with Windows."),
    "neton_will_not_start_with_windows": ("startup-off", "NetOn will not start with Windows", "NetOn will not start with Windows."),
    "colors_reset": ("colors-reset", "Colors reset", "Colors reset."),
    "please_select_a_foreground_color": ("foreground", "Please select foreground color", "Please select a foreground color."),
    "please_select_a_background_color": ("background", "Please select background color", "Please select a background color."),
    "voltura_ab": ("about", "NetOn by Voltura AB", "Voltura AB"),
    "neton_by_voltura_ab": ("about", "NetOn by Voltura AB", "NetOn by Voltura AB"),
}
PHRASES["please_select_foreground_color"] = PHRASES["please_select_a_foreground_color"]
PHRASES["please_select_background_color"] = PHRASES["please_select_a_background_color"]


def select_sources(folder):
    candidates = [(path, path.stem.lower().replace(" ", "_")) for path in sorted(folder.iterdir())
                  if path.is_file() and path.suffix.lower() in {".caf", ".wav", ".m4a", ".mp3"}]
    full_brand = any(key == "neton_by_voltura_ab" for _, key in candidates)
    selected = {}
    for path, key in candidates:
        if key not in PHRASES or (key == "voltura_ab" and full_brand):
            continue
        identifier, text, spoken = PHRASES[key]
        if identifier in selected:
            raise ValueError(f"Two recordings for {identifier}: {selected[identifier][0].name} and {path.name}")
        selected[identifier] = (path, text, spoken)
    if not selected:
        raise ValueError(f"No matching recordings in {folder}")
    return selected


def convert(source, destination):
    # A truncated file can otherwise decode partially with a successful exit code.
    decoded = subprocess.run([
        imageio_ffmpeg.get_ffmpeg_exe(), "-nostdin", "-v", "error", "-xerror", "-i", str(source),
        "-ar", str(RATE), "-ac", "1", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1",
    ], check=True, stdout=subprocess.PIPE).stdout
    if not decoded or len(decoded) % 2:
        raise ValueError(f"Missing or incomplete 16-bit audio in {source.name}")
    samples = array("h", decoded)
    if sys.byteorder != "little":
        samples.byteswap()
    peak = max(map(abs, samples))
    if not peak:
        raise ValueError(f"Silent recording in {source.name}")
    # Keep every sample, including natural pauses and quiet consonants.
    gain = .88 * 32768 / peak
    for i, sample in enumerate(samples):
        samples[i] = math.floor(sample * gain)
    with wave.open(str(destination), "wb") as target:
        target.setparams((1, 2, RATE, 0, "NONE", ""))
        target.writeframes(samples)
    return len(samples) / RATE


def update_manifest(path, changes):
    manifest = json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else []
    if not isinstance(manifest, list):
        raise ValueError(f"Expected a list in {path}")
    entries = {}
    for entry in manifest:
        identifier = entry.get("id") if isinstance(entry, dict) else None
        if not isinstance(identifier, str) or not identifier or identifier in entries:
            raise ValueError(f"Invalid or duplicate recording ID in {path}: {identifier}")
        entries[identifier] = entry
    for identifier, change in changes.items():
        if identifier not in entries:
            entries[identifier] = {"id": identifier}
            manifest.append(entries[identifier])
        entries[identifier].update(change)
    return json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"


def commit(output, staged, changes):
    # Serialize the manifest merge and commit. A failed rollback keeps originals
    # here, with their real filenames, instead of deleting the only backups.
    originals = output / ".neton-import-backup"
    try:
        originals.mkdir()
    except FileExistsError as error:
        raise RuntimeError(f"Import in progress or recovery needed. Check {originals}") from error
    keep_originals = False
    try:
        manifest = update_manifest(output / "manifest.json", changes)
        (staged / "manifest.json").write_text(manifest, encoding="utf-8")
        names = [identifier + ".wav" for identifier in changes] + ["manifest.json"]
        for name in names:
            if (output / name).exists():
                shutil.copy2(output / name, originals / name)
        committed = []
        try:
            for name in names:
                os.replace(staged / name, output / name)
                committed.append(name)
        except BaseException as failure:
            keep_originals = True
            errors = []
            for name in reversed(committed):
                try:
                    if (originals / name).exists():
                        os.replace(originals / name, output / name)
                    else:
                        (output / name).unlink()
                except OSError as error:
                    errors.append(f"{name}: {error}")
            if errors:
                raise RuntimeError(f"Rollback incomplete. Check {originals}. " + ", ".join(errors)) from failure
            keep_originals = False
            raise
    finally:
        if not keep_originals:
            shutil.rmtree(originals)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, default=ROOT / "sounds")
    parser.add_argument("--output", type=Path, default=ROOT / "assets/voice")
    args = parser.parse_args()
    if args.source.resolve() == args.output.resolve():
        raise ValueError("Use a separate output directory to protect original recordings.")
    sources = select_sources(args.source)
    args.output.mkdir(parents=True, exist_ok=True)
    changes, messages = {}, []
    with tempfile.TemporaryDirectory(prefix=".neton-import-", dir=args.output) as temporary:
        staged = Path(temporary)
        for identifier, (source, text, spoken) in sources.items():
            duration = convert(source, staged / (identifier + ".wav"))
            changes[identifier] = dict(text=text, spoken=spoken, voice="user-provided recording",
                                       phonemes=None, speed=1, sampleRate=RATE, duration=round(duration, 3))
            messages.append(f"{source.name} -> {identifier}.wav ({duration:.2f}s)")
        commit(args.output, staged, changes)
    for message in messages:
        print(message)


if __name__ == "__main__":
    main()
