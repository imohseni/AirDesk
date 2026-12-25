"""Collect the Windows media runtime and its imported DLLs for PopCornAirplay."""
import argparse
import json
import os
import re
import shutil
import struct
from pathlib import Path

PLUGINS = """
coreelements app playback typefindfunctions videoconvertscale videoparsersbad
d3d11 libav audioconvert audioresample audioparsers autodetect wasapi wasapi2
directsound volume level videofilter imagefreeze jpeg png pango hls adaptivedemux2
soup gio isomp4 mpegtsdemux opus fdkaac rawparse tcp udp videorate de265
openh264 matroska id3demux taglib subparse closedcaption
wavparse flac ogg vorbis mpg123
""".split()


def imports(path):
    data = path.read_bytes()
    def u16(p): return struct.unpack_from("<H", data, p)[0]
    def u32(p): return struct.unpack_from("<I", data, p)[0]
    pe = u32(0x3c)
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError(f"Not a PE file: {path}")
    count, optional_size = u16(pe + 6), u16(pe + 20)
    opt = pe + 24
    magic = u16(opt)
    if magic not in (0x10b, 0x20b):
        raise ValueError(f"Unknown PE format: {path}")
    directories = opt + (112 if magic == 0x20b else 96)
    image_base = struct.unpack_from("<Q" if magic == 0x20b else "<I", data, opt + (24 if magic == 0x20b else 28))[0]
    sections = []
    for i in range(count):
        s = opt + optional_size + i * 40
        sections.append((u32(s + 12), max(u32(s + 8), u32(s + 16)), u32(s + 20)))
    def offset(rva):
        for va, size, raw in sections:
            if va <= rva < va + size:
                return raw + rva - va
        if rva < u32(opt + 60):
            return rva
        raise ValueError(f"Invalid RVA {rva:x} in {path}")
    def string(rva):
        start = offset(rva)
        return data[start:data.index(b"\0", start)].decode("ascii").lower()
    names = set()
    for index, stride, name_offset in ((1, 20, 12), (13, 32, 4)):
        rva = u32(directories + index * 8)
        if not rva:
            continue
        p = offset(rva)
        while any(data[p:p + stride]):
            name = u32(p + name_offset)
            if index == 13 and not (u32(p) & 1):
                name -= image_base
            if name:
                names.add(string(name))
            p += stride
    return names


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--ucrt", required=True, type=Path)
    parser.add_argument("--engine", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    ucrt, output = args.ucrt.resolve(), args.output.resolve()
    if output.exists():
        raise SystemExit(f"Output must be a new directory: {output}")
    bin_dir = ucrt / "bin"
    plugins = ucrt / "lib" / "gstreamer-1.0"
    gio = ucrt / "lib" / "gio" / "modules"
    scanner = ucrt / "libexec" / "gstreamer-1.0" / "gst-plugin-scanner.exe"
    available = {p.name.lower(): p for p in bin_dir.glob("*.dll")}
    available.update({p.name.lower(): p for p in gio.glob("*.dll")})
    system32 = Path(os.environ["SystemRoot"]) / "System32"
    queue = []
    copied = set()
    missing = set()
    source_files = set()
    def copy(src, relative):
        dest = output / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dest)
        if src.is_relative_to(ucrt):
            source_files.add(src.relative_to(ucrt.parent).as_posix())
        if src.suffix.lower() in (".dll", ".exe"):
            queue.append(src)
    copy(args.engine.resolve(), Path("uxplay.exe"))
    fingerprint_tool = args.engine.resolve().parent / "popcornairplay-fingerprint.exe"
    if not fingerprint_tool.is_file():
        raise SystemExit(f"Missing fingerprint helper: {fingerprint_tool}")
    copy(fingerprint_tool, Path("popcornairplay-fingerprint.exe"))
    copy(scanner, Path("bin/gst-plugin-scanner.exe"))
    for name in PLUGINS:
        file = plugins / f"libgst{name}.dll"
        if not file.is_file():
            raise SystemExit(f"Required plugin missing: {file}")
        copy(file, Path("lib/gstreamer-1.0") / file.name)
    for file in gio.glob("*.dll"):
        copy(file, Path("lib/gio/modules") / file.name)
    if (gio / "giomodule.cache").exists():
        copy(gio / "giomodule.cache", Path("lib/gio/modules/giomodule.cache"))
    while queue:
        file = queue.pop()
        for name in imports(file):
            if name in copied:
                continue
            if name in available:
                source = available[name]
                # GIO modules stay in their own directory.
                copied.add(name)
                if source.parent == gio:
                    continue
                copy(source, Path("bin") / source.name)
            elif not (name.startswith(("api-ms-win-", "ext-ms-win-")) or (system32 / name).exists()):
                missing.add(name)
    if missing:
        print("System or optional driver imports not in MSYS2:", ", ".join(sorted(missing)))
    cert = ucrt / "etc/ssl/certs/ca-bundle.crt"
    if cert.exists():
        copy(cert, Path("etc/ssl/certs/ca-bundle.crt"))
    licenses = ucrt / "share/licenses"
    if licenses.exists():
        shutil.copytree(licenses, output / "licenses")
    packages = []
    database = ucrt.parent / "var/lib/pacman/local"
    for entry in database.glob("*"):
        files, desc = entry / "files", entry / "desc"
        if not files.is_file() or not desc.is_file():
            continue
        if not source_files.intersection(files.read_text(encoding="utf-8").splitlines()):
            continue
        fields = dict(re.findall(r"^%(\w+)%\n(.*?)(?=\n\n|\Z)", desc.read_text(encoding="utf-8"), re.M | re.S))
        base, version = fields.get("BASE", fields["NAME"]), fields["VERSION"].split(":")[-1]
        packages.append({
            "name": fields["NAME"], "version": fields["VERSION"],
            "license": fields.get("LICENSE", ""), "upstream": fields.get("URL", ""),
            "msys2_source": f"https://repo.msys2.org/mingw/sources/{base}-{version}.src.tar.zst"
        })
    (output / "packages.json").write_text(json.dumps(sorted(packages, key=lambda p: p["name"]), indent=2), encoding="utf-8")
    (output / "manifest.json").write_text(json.dumps({
        "plugins": PLUGINS, "dll_count": len(copied),
        "unresolved_system_or_driver_imports": sorted(missing)
    }, indent=2), encoding="utf-8")
    print(f"Packaged {len(copied)} runtime DLLs into {output}")


if __name__ == "__main__":
    main()
