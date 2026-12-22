"""Extract the regular files and directories in the MSYS2 base archive."""
import lzma
import shutil
import sys
import tarfile
from pathlib import Path, PurePosixPath


def extract(archive, destination):
    root = Path(destination).resolve()
    root.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r|xz") as source:
        for member in source:
            name = PurePosixPath(member.name)
            if (not name.parts or name.parts[0] != "msys64"
                    or name.is_absolute() or ".." in name.parts
                    or "\\" in member.name or ":" in member.name):
                raise ValueError(f"Unsafe archive path: {member.name}")
            target = root.joinpath(*name.parts).resolve()
            if not target.is_relative_to(root):
                raise ValueError(f"Unsafe archive path: {member.name}")
            if member.isdir():
                target.mkdir(parents=True, exist_ok=True)
            elif member.isfile():
                target.parent.mkdir(parents=True, exist_ok=True)
                with source.extractfile(member) as contents, target.open("xb") as output:
                    shutil.copyfileobj(contents, output)
            else:
                raise ValueError(f"Unsupported archive entry: {member.name}")


if __name__ == "__main__":
    extract(sys.argv[1], sys.argv[2])
