"""Extract and verify the macOS class libraries from Unity 6000.3.26f1."""
from pathlib import Path
import gzip
import hashlib
import json
import sys

FILES = json.loads(Path(__file__).with_name("mono-sha256.json").read_text())
PREFIX = "./Unity/Unity.app/Contents/Resources/Scripting/MonoBleedingEdge/lib/mono/unityjit-macos/"

def extract(source, target):
    remaining = set(FILES)
    with source.open("rb") as package:
        package.seek(3446694)
        with gzip.GzipFile(fileobj=package) as payload:
            while remaining:
                header = payload.read(76)
                if header[:6] != b"070707":
                    raise ValueError("Unexpected Unity archive format")
                name = payload.read(int(header[59:65], 8))[:-1].decode()
                length = int(header[65:76], 8)
                relative = name.removeprefix(PREFIX)
                if not name.startswith(PREFIX) or relative not in remaining:
                    payload.seek(length, 1)
                    continue
                binary = payload.read(length)
                if hashlib.sha256(binary).hexdigest() != FILES[relative]:
                    raise ValueError(name)
                path = target / relative
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(binary)
                remaining.remove(relative)
    print("Verified", len(FILES), "macOS Mono assemblies")

if __name__ == "__main__":
    extract(Path(sys.argv[1]), Path(sys.argv[2]))
