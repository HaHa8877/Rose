"""Build the isolated 011 local preview MSI with Windows CPython 3.12 x64."""
import msilib as m
from msilib import schema, sequence
from pathlib import Path
import sys


def build(folder):
    source = folder / "Rose"
    target = folder / "Rose-1.6.3-local011-x64.msi"
    if not m.AMD64 or not (source / "Rose.exe").is_file() or target.exists():
        raise ValueError("Need x64 Python, a built Rose directory and a fresh MSI path")
    db = m.init_database(str(target), schema, "Rose Local 011", m.gen_uuid(),
                         "1.6.3", "Rose Local Build")
    for table in sequence.tables:
        rows = [row for row in getattr(sequence, table) if row[2] > 0]
        m.add_data(db, table, rows)
    m.add_data(db, "Property", [("ALLUSERS", "1"), ("INSTALLLEVEL", "1")])
    cab = m.CAB("local011.cab")
    root = m.Directory(db, cab, None, str(source), "TARGETDIR", "SourceDir")
    programs = m.Directory(db, cab, root, "", "ProgramFiles64Folder", ".")
    app = m.Directory(db, cab, programs, "", "INSTALLDIR", "ROSE011|Rose Local 011")
    m.Directory(db, cab, root, "", "ProgramMenuFolder", ".")
    m.Feature(db, "Rose", "Rose Local 011", None, 1).set_current()
    dirs = {source: app}
    for i, path in enumerate(sorted(source.rglob("*"))):
        parent = dirs[path.parent]
        if path.is_symlink() or path.is_junction() or not path.name.isascii():
            raise ValueError(path)
        if path.is_dir():
            dirs[path] = m.Directory(db, cab, parent, path.name, f"D{i}",
                                     parent.make_short(path.name) + "|" + path.name)
        else:
            parent.start_component(f"C{i}", flags=0, keyfile=path.name)
            file_id = parent.add_file(path.name)
            if path == source / "Rose.exe":
                m.add_data(db, "Shortcut", [
                    ("RoseShortcut", "ProgramMenuFolder", "ROSE011|Rose Local 011",
                     parent.component, f"[#{file_id}]", None, None, None, None,
                     None, 1, "INSTALLDIR")])
    cab.commit(db)
    print(target)


if __name__ == "__main__":
    build(Path(sys.argv[1]).resolve())
