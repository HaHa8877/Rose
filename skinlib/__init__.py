"""The remote skin library.

The product used to keep a 4 GB mirror of every skin on disk and call it a library. It now keeps
one 352 KB index and downloads the package the player actually picks, which is both smaller and
faster to build: a package from this source has no model files, so the overlay is one champion wad
instead of a champion wad plus two gigabytes of map.

Modules:

* :mod:`source` — where the files live (one place to change the repository).
* :mod:`client` — HTTP with the failure kinds the UI needs to explain.
* :mod:`catalog` — the index, parsed into champions/skins/variants, with an on-disk snapshot.
* :mod:`downloader` — one package to one path, atomically, with concurrent requests merged.
* :mod:`ensure` — "make sure this skin is on disk", which is the only entry point callers need.
* :mod:`cache` — the budget, so the folder cannot grow back to 4 GB.

Nothing here writes to the game directory and nothing talks to a server other than the one named in
:mod:`source`.
"""

__all__ = ["cache", "catalog", "client", "downloader", "ensure", "source"]

VERSION = "1.0"
