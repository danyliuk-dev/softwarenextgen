"""Import locally built NetWidgets guides and verified release metadata into the portal."""
import argparse
import hashlib
import json
import shutil
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("distribution", type=Path, help="Directory containing linux-x64, win-x64 and osx-arm64 build outputs")
parser.add_argument("manual", type=Path, help="Generated manual directory from the same release")
args = parser.parse_args()
site = Path(__file__).resolve().parents[1] / "server"
docs = site / "manuals/netwidgets"
images = site / "wwwroot/images/netwidgets"
releases = []
for platform in ("linux-x64", "osx-arm64", "win-x64"):
    folder = args.distribution / platform
    release = json.loads((folder / "release.json").read_text())
    if release["platform"] != platform:
        raise ValueError(f"Wrong platform metadata in {folder}")
    for kind in ("installer", "payload"):
        item = release[kind]
        name = f"NetWidgets-{release['version']}-{platform}-{kind}.zip"
        if item["filename"] != name:
            raise ValueError(f"Unexpected filename for {kind} on {platform}")
        archive = folder / name
        with archive.open("rb") as stream:
            actual = hashlib.file_digest(stream, "sha256").hexdigest()
        if archive.stat().st_size != item["size"] or actual != item["sha256"]:
            raise ValueError(f"Archive integrity check failed for {name}")
    releases.append(release)
if len({row["version"] for row in releases}) != 1:
    raise ValueError("Build the same version on every platform before publishing")
index = json.loads((args.manual / "index.json").read_text())
slugs = {entry["Path"] for entry in index}
if len(slugs) != 73 or not {"overview", "installation", "getting-started", "updates"} <= slugs:
    raise ValueError("Incomplete NetWidgets reference")
docs.mkdir(parents=True, exist_ok=True)
images.mkdir(parents=True, exist_ok=True)
for source in (args.manual / "images").iterdir():
    shutil.copy2(source, images / source.name)
for slug in slugs:
    source = (args.manual / f"{slug}.html").read_text()
    (docs / f"{slug}.html").write_text(source.replace('src="images/', 'src="/images/netwidgets/'))
shutil.copy2(args.manual / "index.json", docs / "index.json")
(docs / "releases.json").write_text(json.dumps(releases, indent=2) + "\n")
print(f"Prepared {len(index)} guides and three platforms for {releases[0]['version']}")
