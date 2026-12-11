"""Validate Metia metadata and merge one published Shoko release into the feed."""

import argparse
import json
from pathlib import Path
from xml.etree import ElementTree


def check(feed, project):
    for key, field in (("id", "PluginID"), ("name", "PluginName"), ("namespace", "PluginNamespace")):
        if feed[key] != project.findtext(f".//{field}"):
            raise ValueError(f"Manifest {key} differs from {field}")


def merge(feed, published, tag):
    if published["id"] != feed["id"]:
        raise ValueError("Published manifest belongs to a different plugin")
    matches = [r for r in published["releases"] if r["tag"] == tag]
    if len(matches) != 1 or not matches[0].get("archives"):
        raise ValueError(f"Expected one packaged release for {tag}")
    release = matches[0]
    history = feed["releases"]
    for index, previous in enumerate(history):
        if previous["version"] == release["version"]:
            if previous["tag"] == tag:
                history[index] = release
            elif previous.get("channel") == "Stable" and release.get("channel") != "Stable":
                return  # Replaying a preview must preserve the stable release.
            elif previous.get("released_at", "") <= release.get("released_at", "") or release.get("channel") == "Stable":
                history[index] = release
            return
    history.append(release)
    history.sort(key=lambda item: tuple(map(int, item["version"].split("."))), reverse=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("check")
    update = commands.add_parser("merge")
    update.add_argument("--manifest", type=Path, required=True)
    update.add_argument("--released", type=Path, required=True)
    update.add_argument("--tag", required=True)
    args = parser.parse_args()
    if args.command == "check":
        check(json.loads(Path("manifest.json").read_text()), ElementTree.parse("src/Metia/Metia.csproj"))
        return
    feed = json.loads(args.manifest.read_text())
    merge(feed, json.loads(args.released.read_text()), args.tag)
    args.manifest.write_text(json.dumps(feed, indent=2, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
