#!/usr/bin/env python3
"""Check a translation against MechJeb's en-us.cfg from the exact 2.15.4.1 tag."""
import collections
import pathlib
import re
import sys

if len(sys.argv) != 2:
    raise SystemExit('Usage: python3 translation/tools/check.py /path/to/MechJeb2/Localization/en-us.cfg')

translation = pathlib.Path(__file__).resolve().parents[1] / 'MechJeb2/Localization/ru.cfg'

def load(path):
    result = collections.defaultdict(list)
    for line in pathlib.Path(path).read_text(encoding='utf-8-sig').splitlines():
        match = re.match(r'^\s*(#[\w]+)\s*=\s*(.*)$', line)
        if match:
            result[match.group(1)].append(match.group(2))
    return result

english, russian = load(sys.argv[1]), load(translation)
problems = []
for key, values in russian.items():
    if len(values) != 1:
        problems.append(f'{key}: duplicate key')
for key in english:
    if key not in russian:
        problems.append(f'{key}: missing translation')
        continue
    placeholders = lambda value: sorted(re.findall(r'<<\d+(?:\[[^]]+\])?>>', value))
    if placeholders(english[key][0]) != placeholders(russian[key][0]):
        problems.append(f'{key}: placeholders differ')
for problem in problems:
    print(problem)
print(f'{len(russian)} keys checked; {len(problems)} problems')
sys.exit(bool(problems))
