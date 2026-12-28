"""The advisories the dependency audit skips by name: where they are written down, and whether each is still needed.

Run as a script, this asks the package index about every row of CONTRIBUTING.md's table and fails when an exception has run its course:
the advisory is no longer listed for the pin, a newer release with the fix is out, or the newest release is newer and not listed for it.
"""
from __future__ import annotations

import http.client
import json
import re
import sys
import time
import urllib.request
from pathlib import Path
from typing import Callable, Optional

REPO = Path(__file__).resolve().parents[2]
WORKFLOW = REPO / ".github" / "workflows" / "python-security.yml"
GUIDE = REPO / "CONTRIBUTING.md"
AUDIT = re.compile(r"-m pip_audit\b(.*)$")
ROW = re.compile(r"^\|\s*((?:GHSA|PYSEC|CVE)-[0-9A-Za-z-]+)\s*\|\s*`([^`|]+)`\s*\|\s*([^|]*?)\s*\|$")
PIN = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*==[A-Za-z0-9][A-Za-z0-9.!+_-]*")
FINAL = re.compile(r"(\d+(?:\.\d+)*)(?:\.post(\d+))?")
SKIP = "--ignore-vuln"
INDEX = "https://pypi.org/pypi/{}/json"
PAUSES = (2, 5)  # seconds before the second and the third try


def audit_commands(text: str) -> list[list[str]]:
    """The arguments of every pip-audit command line of a workflow or a guide; a commented-out line is no command."""
    lines = (line.strip() for line in text.splitlines())
    return [found.group(1).split() for line in lines if not line.startswith("#") and (found := AUDIT.search(line))]


def skipped(arguments: list[str]) -> list[str]:
    """The advisories a command skips, in every spelling its parser takes: `--ignore-vuln ID`, `--ignore-vuln=ID`, and a shortened option."""
    names = []
    for position, word in enumerate(arguments):
        option, joined, value = word.partition("=")
        if len(option) >= len("--ig") and SKIP.startswith(option):
            names.append(value if joined else "".join(arguments[position + 1:position + 2]))
    return names


def exceptions(text: str) -> dict[str, tuple[str, str]]:
    """The guide's table of skipped advisories: advisory -> (the pin it was accepted for, why)."""
    rows = (ROW.match(line.strip()) for line in text.splitlines())
    return {row.group(1): (row.group(2), row.group(3)) for row in rows if row}


def listed(release: dict, advisory: str) -> Optional[dict]:
    """The index's entry for an advisory in one release's data, found by its name or an alias; a withdrawn entry does not count."""
    for entry in release.get("vulnerabilities") or []:
        if not entry.get("withdrawn") and advisory in {entry.get("id"), *(entry.get("aliases") or [])}:
            return entry
    return None


def newer(candidate: str, version: str) -> bool:
    """True for a final release above another final release (a post release is final); a pre-release is never a release to move to."""
    order = []
    for text in (candidate, version):
        found = FINAL.fullmatch(text)
        if not found:
            return False
        numbers = [int(part) for part in found.group(1).split(".")]
        while numbers and numbers[-1] == 0:
            numbers.pop()
        order.append((numbers, int(found.group(2) or -1)))
    return order[0] > order[1]


def overdue(advisory: str, pin: str, fetch: Callable[[str], dict]) -> Optional[str]:
    """Why an exception should go, or None while there is no release to move to."""
    if not PIN.fullmatch(pin):
        return f"{advisory}: {pin!r} is not a pin (name==version)"
    name, _, version = pin.partition("==")
    entry = listed(fetch(f"{name}/{version}"), advisory)
    if entry is None:
        return f"{advisory} is no longer listed for {pin}: remove the exception"
    project = fetch(name)
    releases = project.get("releases") or {}
    # a fix counts once it is out: a final release above the pin with a file that was not yanked
    fixed = [release for release in entry.get("fixed_in") or []
             if newer(release, version) and any(not file.get("yanked") for file in releases.get(release) or [])]
    if fixed:
        return f"{advisory} is fixed in {name} {', '.join(fixed)}: update the pin and remove the exception"
    newest = project["info"]["version"]
    if newer(newest, version) and listed(fetch(f"{name}/{newest}"), advisory) is None:
        return f"{name} {newest} is out and not listed for {advisory}: check that it has the fix, then update the pin and remove the exception"
    return None


def fetch(path: str) -> dict:
    """One page of the index; a failed try is repeated, and the last failure is reported with the address."""
    url = INDEX.format(path)
    request = urllib.request.Request(url, headers={"User-Agent": "audit-exceptions"})
    for pause in (*PAUSES, None):
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                return json.load(response)
        except (OSError, ValueError, http.client.HTTPException) as error:
            if pause is None:
                raise OSError(f"{url}: {error}") from error
            time.sleep(pause)
    raise AssertionError("the last try returns or raises")


def main() -> int:
    table = exceptions(GUIDE.read_text(encoding="utf-8"))
    problems = []
    for advisory, (pin, _) in table.items():
        try:
            reason = overdue(advisory, pin, fetch)
        except (OSError, LookupError, TypeError, AttributeError) as error:
            reason = f"{advisory}: the package index could not be asked about {pin} ({type(error).__name__}: {error})"
        if reason:
            problems.append(reason)
    for line in problems:
        print(line)
    if not problems:
        print(f"{len(table)} skipped, no release to move to yet" if table else "the audit skips nothing")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
