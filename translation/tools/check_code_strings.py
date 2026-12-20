#!/usr/bin/env python3
"""Check the in-code display string dictionary against MechJeb2 sources.

The dictionary lives in src/MJCodeLocalization/DisplayText.cs and translates
English text that MechJeb draws straight from code. This script verifies that
the dictionary parses cleanly, that its keys are consistent, that every key can
actually be found in the MechJeb2 sources, and that no drawable English string
from the sources is left without either a translation or an explicit exclusion.

Usage:
    python3 translation/tools/check_code_strings.py /path/to/MechJeb2-2.15.4.1
"""
import collections
import pathlib
import re
import sys

if len(sys.argv) != 2:
    raise SystemExit('Usage: python3 translation/tools/check_code_strings.py /path/to/MechJeb2-2.15.4.1')

root = pathlib.Path(sys.argv[1])
if not root.is_dir():
    raise SystemExit(f'not a directory: {root}')

dictionary_path = pathlib.Path(__file__).resolve().parents[2] / 'src' / 'MJCodeLocalization' / 'DisplayText.cs'
if not dictionary_path.is_file():
    raise SystemExit(f'dictionary not found: {dictionary_path}')

# Strings that stay in English on purpose: units, abbreviations, parameter
# identifiers, formulas, proper names, and fragments that cannot be translated
# safely at the display boundary. Anything else found in the sources must be
# covered by DisplayText.cs.
IGNORE = {
    'Clegg', 'BetterController', 'LQRController',
    'HDG', 'PIT', 'ROL', 'YAW', 'CUR', 'dhms',
    'Ki = pid.Kp / (', 'Kp = pid.Kd / (', ' * Math.Sqrt(2) * Tf)',
    'kPa', 'Pa-rad', 'rpm', 'sec',
    'MOI', 'Omega', 'MaxOmega', 'MaxAlpha', 'TargetAlpha', 'TargetOmega',
    'Pos PTerm', 'Pos ITerm', 'Pos DTerm', 'Vel PTerm', 'Vel ITerm', 'Vel DTerm',
    'SmoothIn', 'SmoothOut', 'phiVector', 'MaxStoppingTime', 'RollControlRange',
    'ControlTorque', 'TargetTorque', 'Actuation',
    'RCS', 'MechJeb ',
    '\\nASL:', 'ASL: ',
}

problems = []


def section(text, marker):
    start = text.find(marker)
    if start < 0:
        problems.append(f'marker not found: {marker.strip()}')
        return ''
    end = text.find('\n        };', start)
    return text[start:end] if end > 0 else text[start:]


source = dictionary_path.read_text(encoding='utf-8')

string = r'"(?:[^"\\]|\\.)*"'
side = rf'(?:{string}(?:\s*\+\s*{string})*)'
map_entry = re.compile(rf'\[({side})\]\s*=\s*({side})')
replace_rule = re.compile(rf'new\[\]\s*\{{\s*({side})\s*,\s*({side})(?:\s*,\s*({side}))?\s*\}}')


def joined(match_side):
    # C# "part one" + "part two" concatenation becomes the runtime string.
    return ''.join(re.findall(r'"((?:[^"\\]|\\.)*)"', match_side))


exact_pairs = [(joined(k), joined(v)) for k, v in
               map_entry.findall(section(source, 'Exact = new Dictionary'))]
prefix_pairs = [(joined(k), joined(v)) for k, v in
                map_entry.findall(section(source, 'Prefix = new Dictionary'))]
replace_rules = [tuple(joined(part) if part is not None else None for part in rule)
                 for rule in replace_rule.findall(section(source, 'Replace ='))]

exact = dict(exact_pairs)
prefix = dict(prefix_pairs)
replaces = [rule for rule in replace_rules]

for name, pairs, parsed in (('Exact', exact_pairs, exact), ('Prefix', prefix_pairs, prefix)):
    if not pairs:
        problems.append(f'{name}: no entries parsed')
    if len(pairs) != len(parsed):
        seen = collections.Counter(key for key, _ in pairs)
        for key, count in seen.items():
            if count > 1:
                problems.append(f'{name}: duplicate key {key!r}')

if not replaces:
    problems.append('Replace: no entries parsed')
for find, value, guard in replaces:
    if not find or not value:
        problems.append(f'Replace: empty entry {find!r} -> {value!r}')

overlap = set(exact) & set(prefix)
for key in sorted(overlap):
    problems.append(f'key present in both Exact and Prefix: {key!r}')

prefix_keys = sorted(prefix, key=len)
for i, first in enumerate(prefix_keys):
    for second in prefix_keys[i + 1:]:
        if second.startswith(first):
            problems.append(f'Prefix overlap: {first!r} is a prefix of {second!r}')

# Every key must be traceable back to the sources: all words of the key have to
# appear somewhere in the MechJeb2 C# files, which catches typos and stale keys.
corpus_parts = []
for path in sorted(root.rglob('*.cs')):
    corpus_parts.append(path.read_text(encoding='utf-8', errors='replace'))
corpus = '\n'.join(corpus_parts)
if not corpus.strip():
    problems.append(f'no C# sources found under {root}')

checked = 0
for key in list(exact) + list(prefix) + [rule[0] for rule in replaces]:
    checked += 1
    words = re.findall(r'[A-Za-z]{3,}', key)
    if words:
        missing = [word for word in words if word not in corpus]
        if missing:
            problems.append(f'key not found in sources: {key!r} (missing {", ".join(missing)})')
    elif key not in corpus:
        problems.append(f'key not found in sources: {key!r}')


# Coverage: re-derive the set of drawable English literals from the sources and
# require each of them to be translated or explicitly ignored. This mirrors the
# display-boundary scan used to build the dictionary (comment-stripped code,
# GUILayout/GUI calls and GuiUtils label helpers, localization keys excluded).
def strip_comments(text):
    out = []
    i = 0
    n = len(text)
    mode = None
    while i < n:
        c = text[i]
        two = text[i:i + 2]
        if mode is None:
            if two == '//':
                mode = 'line'
                i += 2
                continue
            if two == '/*':
                mode = 'block'
                i += 2
                continue
            if c == '"':
                mode = '"'
                out.append(c)
                i += 1
                continue
            if c == "'":
                mode = "'"
                out.append(c)
                i += 1
                continue
            out.append(c)
            i += 1
        elif mode == 'line':
            if c == '\n':
                mode = None
                out.append(c)
            i += 1
        elif mode == 'block':
            if two == '*/':
                mode = None
                i += 2
                continue
            if c == '\n':
                out.append(c)
            i += 1
        elif mode == '"':
            out.append(c)
            if c == '\\' and i + 1 < n:
                out.append(text[i + 1])
                i += 2
                continue
            if c == '"':
                mode = None
            i += 1
        else:
            out.append(c)
            if c == '\\' and i + 1 < n:
                out.append(text[i + 1])
                i += 2
                continue
            if c == "'":
                mode = None
            i += 1
    return ''.join(out)


display_call = re.compile(r'\b(GUILayout|GUI)\.(Label|Button|Toggle|Box|Window|Toolbar|SelectionGrid)\s*\(')
helper_call = re.compile(r'\bGuiUtils\.(SimpleTextBox|ToggledTextBox|SimpleLabel)\s*\(')
literal = re.compile(r'"((?:[^"\\]|\\.)*)"')


def call_arguments(text, pattern):
    for match in pattern.finditer(text):
        depth = 0
        j = match.end() - 1
        while j < len(text):
            if text[j] == '(':
                depth += 1
            elif text[j] == ')':
                depth -= 1
                if depth == 0:
                    break
            j += 1
        yield text[match.end():j]


def strip_localization_keys(arguments):
    out = arguments
    for name in ('Localizer.Format', 'Localizer.GetStringByTag', 'Localizer.FormatWithNames',
                 'CachedLocalizer.Instance'):
        while True:
            at = out.find(name + '(') if not name.startswith('Cached') else out.find(name)
            if at < 0:
                break
            open_paren = out.find('(', at)
            if open_paren < 0:
                break
            depth = 0
            j = open_paren
            while j < len(out):
                if out[j] == '(':
                    depth += 1
                elif out[j] == ')':
                    depth -= 1
                    if depth == 0:
                        break
                j += 1
            inner = out[open_paren + 1:j]
            found = re.search(r'"((?:[^"\\]|\\.)*)"', inner)
            if name.startswith('Cached') or (found and found.group(1).startswith('#')):
                out = out[:at] + out[j + 1:]
            else:
                out = out[:at] + '\x01' + out[at + len(name):]
        out = out.replace('\x01', '')
    return out


def is_phrase(text):
    stripped = text.strip()
    if not stripped or text.startswith('#'):
        return False
    if re.fullmatch(r'[\d\s.,:%°∆√±·+\-*/xXkKpPidDtTfQq|<>\[\]▲▼◄►◀▶↓↑←→\'"’“”:;!?()]+', text):
        return False
    if re.fullmatch(r'(m/s|km|m|s|%)', stripped):
        return False
    if text.startswith('{'):
        return False
    return len(re.findall(r'[A-Za-z]{3,}', text)) >= 1


drawable = set()
for path in sorted(root.rglob('*.cs')):
    text = strip_comments(path.read_text(encoding='utf-8', errors='replace'))
    for pattern in (display_call, helper_call):
        for arguments in call_arguments(text, pattern):
            cleaned = strip_localization_keys(arguments)
            for match in literal.finditer(cleaned):
                value = match.group(1)
                if is_phrase(value):
                    drawable.add(value)

translated = set(exact) | set(prefix) | {rule[0] for rule in replaces}
uncovered = sorted(value for value in drawable if value not in translated and value not in IGNORE)
for value in uncovered:
    problems.append(f'drawable string not covered: {value!r}')

for problem in problems:
    print(problem)
print(f'{checked} keys checked; {len(drawable)} drawable strings scanned; {len(problems)} problems')
sys.exit(bool(problems))
