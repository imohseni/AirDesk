"""Add the project source and runtime notices to a published PopCornAirplay folder."""
import argparse
import json
import os
import shutil
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    output = args.output.resolve()
    source = output / "source"
    if source.exists():
        raise SystemExit(f"Source directory already exists: {source}")
    source.mkdir(parents=True)
    for name in ("PopCornAirplay", "scripts", "tests", "packaging"):
        shutil.copytree(root / name, source / name,
                        ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
    shutil.copytree(root / "vendor/UxPlay", source / "vendor/UxPlay",
                    ignore=shutil.ignore_patterns("build", ".git", "__pycache__"))
    for name in ("LICENSE", "README.md", "README.fa.md", "AGENTS.md", "ARCHITECTURE.md",
                 "DEVELOPMENT.md", "CONTRIBUTING.md", "SECURITY.md", "NuGet.Config", ".gitignore", ".gitattributes",
                 "setup-engine.ps1", "build-engine.sh", "download-resumable.ps1",
                 "extract-msys2.py", "package-offline.ps1"):
        shutil.copy2(root / name, source / name)
    shutil.copy2(root / "packaging/README-FA.txt", output / "README-FA.txt")
    shutil.copy2(root / "LICENSE", output / "LICENSE.txt")
    licenses = output / "licenses"
    licenses.mkdir(exist_ok=True)
    config_file = output / "PopCornAirplay.runtimeconfig.json"
    if config_file.exists():
        config = json.loads(config_file.read_text(encoding="utf-8"))
        frameworks = config["runtimeOptions"]["includedFrameworks"]
    else:
        # Single-file publishes embed runtimeconfig. The build's dependency
        # manifest records the exact runtime packs included in the bundle.
        deps_file = root / "PopCornAirplay/obj/Release/net8.0-windows/win-x64/PopCornAirplay.deps.json"
        deps = json.loads(deps_file.read_text(encoding="utf-8"))
        frameworks = []
        for library in deps["libraries"]:
            if library.lower().startswith("runtimepack."):
                name, version = library[len("runtimepack."):].rsplit("/", 1)
                if name.lower().endswith(".runtime.win-x64"):
                    frameworks.append({"name": name[:-len(".runtime.win-x64")], "version": version})
        if not frameworks:
            raise SystemExit("No bundled runtime packs found in the build dependency manifest")
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    for framework in frameworks:
        name = framework["name"].lower()
        package = cache / (name + ".runtime.win-x64") / framework["version"]
        for file in package.iterdir():
            if file.is_file() and ("license" in file.name.lower() or "notices" in file.name.lower()):
                shutil.copy2(file, licenses / (name + "-" + file.name))
    if not any(licenses.iterdir()):
        raise SystemExit("No .NET runtime license files found in the NuGet cache")


if __name__ == "__main__":
    main()
