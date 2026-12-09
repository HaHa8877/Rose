"""Where skins come from.

One file, one place. If the library ever moves, this is the only module that has to change;
`tests/bugs/probe-catalog.ps1` asserts that no other file in the repository hardcodes the
repository name.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Dict

#: The remote library. Everything below is derived from these four values.
REPO = "HaHa8877/LeagueSkinsNew"
BRANCH = "main"
RAW_BASE = "https://raw.githubusercontent.com"
SKIN_DIR = "skins"

#: Catalogue file per collection. The names are the repository's, not ours.
COLLECTIONS: Dict[str, str] = {
    "skins": "index.json",
    "classic": "classic/index.json",
    "pbe": "PBE/index.json",
    "rainbow": "rainbow/index.json",
    "emotes": "emotes-index.json",
    "finishers": "finishers-index.json",
    "wards": "wards-index.json",
}


@dataclass(frozen=True)
class SourceConfig:
    """Everything needed to turn a catalogue entry into a URL."""

    repo: str = REPO
    branch: str = BRANCH
    raw_base: str = RAW_BASE
    skin_dir: str = SKIN_DIR
    cache_budget_bytes: int = 1500 * 1024 * 1024
    connect_timeout_s: float = 10.0
    read_timeout_s: float = 30.0

    def catalog_url(self, collection: str) -> str:
        """The catalogue URL for one collection."""
        path = COLLECTIONS.get(collection)
        if path is None:
            raise KeyError("unknown collection: %r" % (collection,))
        return "%s/%s/%s/%s" % (self.raw_base, self.repo, self.branch, path)

    def package_url(self, champion_key: str, display_name: str, variant_name: str = None) -> str:
        """The package URL for a skin, or for one of its chromas/forms.

        Two shapes, both measured against the live repository:

            skins/Aatrox/Blood Moon Aatrox.fantome
            skins/Aatrox/Blood Moon Aatrox/Paragon.fantome
        """
        from urllib.parse import quote

        head = "%s/%s/%s/%s/%s" % (
            self.raw_base,
            self.repo,
            self.branch,
            self.skin_dir,
            quote(champion_key, safe=""),
        )
        tail = quote(display_name, safe="")
        if variant_name is None:
            return "%s/%s.fantome" % (head, tail)
        return "%s/%s/%s.fantome" % (head, tail, quote(variant_name, safe=""))


DEFAULT = SourceConfig()
