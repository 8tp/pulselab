"""Build unsigned per-user setup from a verified local portable ZIP."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PureWindowsPath
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
LANGUAGES = {
    "en": "English", "de": "German", "es": "Spanish", "fr": "French",
    "it": "Italian", "ja": "Japanese", "ko": "Korean", "pt-BR": "PortugueseBR",
    "ru": "Russian", "zh-Hans": "SimpChinese", "zh-Hant": "TradChinese",
}


def unpack(archive, folder):
    paths = set()
    names = set()
    budget = 2 << 30
    with zipfile.ZipFile(archive) as source:
        for entry in source.infolist():
            if entry.is_dir():
                continue
            name = entry.filename.replace("\\", "/")
            budget -= entry.file_size
            if (budget < 0 or len(paths) >= 10000 or len(name) > 240 or
                    name.lower() in names or name.lower() == "uninstall.exe" or
                    any(not re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9_. +()-]*", part)
                        or part.endswith((".", " ")) or
                        re.match(r"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", part, re.I)
                        for part in name.split("/"))):
                raise ValueError(f"Unsafe package entry {name!r}")
            target = folder / name
            target.parent.mkdir(parents=True, exist_ok=True)
            with source.open(entry) as data, target.open("xb") as output:
                shutil.copyfileobj(data, output)
            paths.add(name)
            names.add(name.lower())
    if not {"PulseLab.install", "PulseLab.exe", "PulseLab.dll", "cli/pulselab.exe",
            "cli/pulselab.dll", "SHA256SUMS.txt"} <= paths:
        raise ValueError("Incomplete portable build")
    manifest = (folder / "SHA256SUMS.txt").read_text("ascii").splitlines()
    expected = []
    for name in sorted(paths - {"SHA256SUMS.txt"}):
        with (folder / name).open("rb") as file:
            expected.append(f"{hashlib.file_digest(file, 'sha256').hexdigest()}  {name}")
    if sorted(expected) != sorted(manifest):
        raise ValueError("Unexpected file list or content")
    return sorted(paths)


def generate(paths, version):
    yield f'!define VERSION "{version}"'
    yield '!macro Languages'
    for language in LANGUAGES.values():
        yield f'!insertmacro MUI_LANGUAGE "{language}"'
    for code, language in LANGUAGES.items():
        source = ROOT / f"src/PulseLab.Core/Localization/{code}.json"
        catalog = json.loads(source.read_text(encoding="utf-8"))
        for key in ("desktop", "conflict", "busy"):
            text = catalog["setup." + key]
            if any(c in text for c in '"$\r\n'):
                raise ValueError(f"Unsupported setup text in {code}")
            yield f'LangString {key} ${{LANG_{language.upper()}}} "{text}"'
    yield '!macroend'
    yield '!macro RemovePayload'
    directories = set()
    for path in map(PureWindowsPath, paths):
        yield f'Delete "$INSTDIR\\{path}"'
        directories.update(path.parents)
    yield '!macroend'
    yield '!macro RemoveFolders'
    for path in sorted(directories, key=lambda p: (-len(p.parts), str(p))):
        if path.parts:
            yield f'RMDir "$INSTDIR\\{path}"'
    yield '!macroend'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("zip", type=Path)
    parser.add_argument("--makensis", default="makensis")
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("Invalid version")
    setup = args.zip.parent / f"Unsigned-PulseLab-v{version}-Setup-x64.exe"
    if setup.exists():
        raise FileExistsError(setup)
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        files = unpack(args.zip, work / "payload")
        (work / "generated.nsh").write_text("\n".join(generate(files, version)) + "\n", encoding="utf-8-sig")
        shutil.copy(ROOT / "src/PulseLab.App/Assets/app.ico", work)
        shutil.copy(ROOT / "scripts/installer.nsi", work)
        prefix = "/" if os.name == "nt" else "-"
        subprocess.run([args.makensis, prefix+"V2", prefix+"WX", "installer.nsi"], cwd=work, check=True)
        shutil.copyfile(work / "PulseLab-x64.exe", setup)
    with setup.open("rb") as file:
        line = f"{hashlib.file_digest(file, 'sha256').hexdigest()}  {setup.name}\n"
    setup.with_suffix(".exe.sha256").write_text(line, encoding="ascii")
    print(line, end="")


if __name__ == "__main__":
    main()
