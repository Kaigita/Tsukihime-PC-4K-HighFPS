"""Frozen identities for the 1.01 verification tools, independent of the C# reader."""
from __future__ import annotations

import hashlib

OFFICIAL = "c2843415fdfda5ebbc84f4d55c6cca044a7476436cf0cfdfccac83116beeb918"
BACKPORT = "9e74a735fb794c7aa42e798768eb89c52a81cadf9f2585dd287aff87116a02e4"
ALTERNATE_SCRIPTS = "4da27d7a014bb30db443894810e6cd514880777f08c7d18d86c1f42e3b68234f"


def _digest(name: str) -> str:
    from tsuki import image_dir
    folder = image_dir()
    if folder is None:
        raise FileNotFoundError("No game folder")
    return hashlib.sha256((folder / name).read_bytes()).hexdigest()


def alternate_scripts() -> bool:
    """A patch can replace scripts independently of eboot or localized text."""
    return _digest("allscr.mrg") == ALTERNATE_SCRIPTS


def alternate_text() -> bool:
    """Select the alternate text archive only by its own exact digest."""
    return _digest("script_text.mrg") == "6c5410846be02815a8017f9cd5261d692ee76c8ff2ce9839ca64a6222016b25c"
