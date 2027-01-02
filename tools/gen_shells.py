"""Builds the controller shells inside PadForge.

Each shell is a folder, tools/shells/FAMILY/ID, that holds shell.json, the pictures it names and
sources.txt, which says where the look comes from. This writes one shell file a folder,
PadForge.App/Resources/Shells/FAMILY.ID.pfshell, and catalog.json, which lists them by family. The
shell file is the one a person's own shell is: JSON alone, or a zip that holds shell.json and the
pictures.

usage:
    python tools/gen_shells.py            write the shell files and the list again
    python tools/gen_shells.py --check    write nothing, and fail when a file is not what the folders say

Two fields of shell.json stay out of the shell file. "edition": true marks a special edition, one made
for a game, a film, a brand, a team or an event, which PadForge lists under a heading of its own.
Every other shell is a color, patterns included. "credits" says whose design the shell follows, for
README.md, LICENSE and the About page. What PadForge tells about a shell is in its language files,
under ColorwayStory_FAMILY_ID.

PadForge sorts the names itself. The zips are written with a fixed date, so a run that changes nothing
writes the same bytes.
"""
import io
import json
import os
import re
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SOURCES = os.path.join(ROOT, 'tools', 'shells')
OUT = os.path.join(ROOT, 'PadForge.App', 'Resources', 'Shells')

FAMILIES = ['XboxSeries', 'Xbox360', 'DS3', 'DS4', 'DualSense', 'DualSenseEdge', 'SwitchPro', 'Switch2Pro',
            'SteamController', 'SteamController2', 'SteamDeck']
COLORS = ['shell', 'back', 'middle', 'buttons', 'dpad', 'sticks', 'bumpers', 'triggers', 'touchpad', 'small',
          'guide', 'grips', 'rings', 'signs', 'letters', 'letterA', 'letterB', 'letterX', 'letterY', 'mark',
          'backsigns', 'arrows', 'mute', 'lightstrip']
# The signs a shell can leave out with "none" in the place of a color: a special edition has its own print
# where the plain controller has the maker's logo.
SIGNS = ['signs', 'letters', 'letterA', 'letterB', 'letterX', 'letterY', 'mark', 'backsigns', 'arrows']
# The key order ShellFile.ManifestBytes writes.
FIELDS = ['padforgeShell', 'family', 'name', 'author', 'about', 'gloss', 'colors', 'front', 'back', 'layout', 'signs']
FIXED_DATE = (1980, 1, 1, 0, 0, 0)
# ShellFile's limits.
MAX_FILE, MAX_PICTURE = 24 * 1024 * 1024, 16 * 1024 * 1024


def fail(where, what):
    sys.exit('%s: %s' % (where, what))


def read(folder, family):
    """The settings of a folder, its pictures and whether it is a special edition, checked."""
    where = os.path.relpath(folder, SOURCES).replace('\\', '/')
    with open(os.path.join(folder, 'shell.json'), encoding='utf-8-sig') as f:
        shell = json.load(f)
    edition = shell.pop('edition', False)
    if not isinstance(edition, bool):
        fail(where, 'edition is neither true nor false')
    if not shell.pop('credits', None):
        fail(where, 'there are no credits')
    unknown = [k for k in shell if k not in FIELDS]
    if unknown:
        fail(where, 'shell.json has a field nothing reads: ' + ', '.join(unknown))
    if shell.get('padforgeShell') != 1:
        fail(where, 'padforgeShell is not 1')
    if shell.get('family') != family:
        fail(where, 'the family is ' + str(shell.get('family')))
    if not shell.get('name'):
        fail(where, 'there is no name')
    for name, color in shell.get('colors', {}).items():
        if name not in COLORS:
            fail(where, 'no color goes under the name ' + name)
        if not (color == 'none' and name in SIGNS) and not re.fullmatch('#[0-9A-Fa-f]{6}', color):
            fail(where, name + ' is no color: ' + color)
    pictures = {}
    for field in ('front', 'back', 'layout', 'signs'):
        side = shell.get(field)
        if side is None:
            continue
        given = side['picture'] if isinstance(side, dict) else side
        with open(os.path.join(folder, given), 'rb') as f:
            data = f.read()
        if data[:4] == b'\x89PNG':
            ending = '.png'
        elif data[:2] == b'\xff\xd8':
            ending = '.jpg'
        else:
            fail(where, given + ' is neither a PNG nor a JPEG')
        if len(data) > MAX_PICTURE:
            fail(where, given + ' is too large')
        # The names ShellFile.EntryName gives them.
        pictures[field + ending] = data
        if field in ('front', 'back'):
            on = side.get('on', ['shell' if field == 'front' else 'back']) if isinstance(side, dict) else ['shell' if field == 'front' else 'back']
            for name in on:
                if name not in COLORS or name == 'letters':
                    fail(where, field + ' names no region: ' + name)
            shell[field] = {'picture': field + ending, 'on': on}
        else:
            shell[field] = field + ending
    if not os.path.exists(os.path.join(folder, 'sources.txt')):
        fail(where, 'there is no sources.txt')
    # Empty fields stay out, as ShellFile leaves them out.
    kept = {k: shell[k] for k in FIELDS if k in shell and shell[k] not in ('', None, 0, 0.0, {})}
    if 'colors' in kept:
        kept['colors'] = {n: kept['colors'][n] if kept['colors'][n] == 'none' else kept['colors'][n].upper() for n in COLORS if n in kept['colors']}
    return kept, pictures, edition


def pack(shell, pictures):
    manifest = json.dumps(shell, indent=2, ensure_ascii=False).encode('utf-8')
    if not pictures:
        return manifest
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, 'w') as package:
        entry = zipfile.ZipInfo('shell.json', FIXED_DATE)
        entry.compress_type = zipfile.ZIP_DEFLATED
        package.writestr(entry, manifest)
        for name, data in pictures.items():
            entry = zipfile.ZipInfo(name, FIXED_DATE)
            entry.compress_type = zipfile.ZIP_STORED
            package.writestr(entry, data)
    return buffer.getvalue()


def folders(family):
    base = os.path.join(SOURCES, family)
    if not os.path.isdir(base):
        return []
    return sorted(n for n in os.listdir(base) if os.path.exists(os.path.join(base, n, 'shell.json')))


def build():
    """The files the program holds: name and bytes."""
    files, catalog = {}, {}
    for family in FAMILIES:
        names = set()
        for id_ in folders(family):
            if not re.fullmatch('[A-Za-z0-9]+', id_):
                fail(family + '/' + id_, 'an id has letters and digits only')
            shell, pictures, edition = read(os.path.join(SOURCES, family, id_), family)
            if shell['name'].casefold() in names:
                fail(family + '/' + id_, 'two shells have the name ' + shell['name'])
            names.add(shell['name'].casefold())
            data = pack(shell, pictures)
            if len(data) > MAX_FILE:
                fail(family + '/' + id_, 'the shell file is too large')
            files['%s.%s.pfshell' % (family, id_)] = data
            catalog.setdefault(family, []).append({'id': id_, 'name': shell['name'], **({'edition': True} if edition else {})})
    files['catalog.json'] = (json.dumps(catalog, indent=2, ensure_ascii=False) + '\n').encode('utf-8')
    return files


def main():
    files = build()
    os.makedirs(OUT, exist_ok=True)
    there = [n for n in os.listdir(OUT) if n.endswith('.pfshell') or n == 'catalog.json']
    if '--check' in sys.argv:
        wrong = []
        for name in sorted(set(files) | set(there)):
            path = os.path.join(OUT, name)
            if name not in files:
                wrong.append(name + ' has no folder')
            elif not os.path.exists(path):
                wrong.append(name + ' is missing')
            else:
                with open(path, 'rb') as f:
                    data = f.read()
                # Git may change the line ends of the list.
                if name == 'catalog.json':
                    data = data.replace(b'\r\n', b'\n')
                if data != files[name]:
                    wrong.append(name + ' is not what its folder says')
        if wrong:
            sys.exit('\n'.join(wrong) + '\nrun python tools/gen_shells.py')
        print('%d shells are as their folders say' % (len(files) - 1))
        return
    for name in there:
        if name not in files:
            os.remove(os.path.join(OUT, name))
            print('removed ' + name)
    for name, data in files.items():
        with open(os.path.join(OUT, name), 'wb') as f:
            f.write(data)
    print('%d shells, %.1f MB' % (len(files) - 1, sum(len(d) for d in files.values()) / 1e6))


if __name__ == '__main__':
    main()
