"""Create and verify a portable ZIP without changing the published directory."""
import argparse
import hashlib
import zipfile
from pathlib import Path


def digest(stream):
    result = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        result.update(block)
    return result.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--folder", required=True, type=Path)
    parser.add_argument("--zip", required=True, type=Path)
    args = parser.parse_args()
    folder, target = args.folder.resolve(), args.zip.resolve()
    partial = target.with_suffix(target.suffix + ".partial")
    if target.exists() or partial.exists() or target.is_relative_to(folder):
        raise SystemExit("ZIP must be a new file outside the package directory")
    if not (folder / "PopCornAirplay.exe").is_file() or not (folder / "media/uxplay.exe").is_file():
        raise SystemExit("Published application or receiver missing")
    files = sorted(p for p in folder.rglob("*") if p.is_file())
    with zipfile.ZipFile(partial, "w", zipfile.ZIP_DEFLATED, compresslevel=4, allowZip64=True) as archive:
        for file in files:
            archive.write(file, (Path(folder.name) / file.relative_to(folder)).as_posix())
    with zipfile.ZipFile(partial) as archive:
        bad = archive.testzip()
        if bad:
            raise SystemExit(f"ZIP CRC error: {bad}")
        with archive.open(folder.name + "/PopCornAirplay.exe") as zipped, (folder / "PopCornAirplay.exe").open("rb") as original:
            if digest(zipped) != digest(original):
                raise SystemExit("Executable hash mismatch")
    partial.rename(target)
    print(f"Verified {len(files)} files in {target}")


if __name__ == "__main__":
    main()
