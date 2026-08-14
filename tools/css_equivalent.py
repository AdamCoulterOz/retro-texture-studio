#!/usr/bin/env python3
"""Are two stylesheets the same cascade?

Written for the app.css reorganisation, and kept because the same question comes
up every time a rule moves. Reordering CSS is not a formatting change: two rules
of equal specificity that set the same property on the same element are resolved
by which one comes last, so moving one past the other silently changes what the
browser paints. A text diff of a reordered file is unreadable and cannot tell you
that anyway.

This compares the two files as cascades:

  1. The multiset of (media, selector, property, value) must be unchanged.
     A declaration that disappears has to be one you meant to delete.
  2. No order-critical pair may flip. A pair is order-critical when both
     declarations set the same property under the same media condition with
     equal specificity and selectors that could match one element — the only
     case where source order picks the winner.

Pass both and the reorder cannot have changed rendering. Neither check needs a
browser, so it runs in a second; pair it with a computed-style diff of a page
that exercises every component for the empirical half.

    tools/css_equivalent.py OLD.css NEW.css
"""

import re, sys
from collections import Counter

def _mask(src):
    return re.sub(r'/\*.*?\*/', lambda m: '\x00' * len(m.group(0)), src, flags=re.S)

def blocks(src, masked, lo, hi, media=()):
    """Yield (media, selector, body_text) for every rule between lo and hi."""
    pos, start, depth = lo, lo, 0
    while pos < hi:
        c = masked[pos]
        if c == '{':
            if depth == 0: head_end = pos
            depth += 1
        elif c == '}':
            depth -= 1
            if depth == 0:
                head = re.sub(r'\x00+', ' ', masked[start:head_end])
                head = ' '.join(head.split())
                if head.startswith('@'):
                    at = head.split('{')[0].strip()
                    if at.startswith(('@media', '@supports', '@container')):
                        yield from blocks(src, masked, head_end + 1, pos, media + (at,))
                    else:
                        yield (media, head, src[head_end + 1:pos])   # @keyframes etc, opaque
                else:
                    yield (media, head, src[head_end + 1:pos])
                start = pos + 1
        pos += 1

def decls(body):
    body = re.sub(r'/\*.*?\*/', ' ', body, flags=re.S)
    out = []
    depth = 0; buf = ''
    for ch in body:
        if ch in '([': depth += 1
        elif ch in ')]': depth -= 1
        if ch == ';' and depth == 0:
            out.append(buf); buf = ''
        else:
            buf += ch
    out.append(buf)
    res = []
    for d in out:
        if ':' not in d: continue
        k, _, v = d.partition(':')
        k = k.strip(); v = ' '.join(v.split())
        if not k or not re.match(r'^-{0,2}[a-zA-Z][\w-]*$', k): continue
        res.append((k, v))
    return res

from functools import lru_cache

@lru_cache(maxsize=None)
def spec(sel):
    best = (0, 0, 0)
    for part in re.split(r',(?![^(]*\))', sel):
        p = part.strip()
        if not p: continue
        inner = re.sub(r':(?:is|not|has|where)\(([^)]*)\)', r' \1 ', p)
        base = inner if ':where(' not in p else re.sub(r':where\([^)]*\)', ' ', inner)
        ids = len(re.findall(r'#[\w-]+', base))
        cls = len(re.findall(r'\.[\w-]+', base)) + len(re.findall(r'\[[^\]]+\]', base)) \
            + len(re.findall(r'(?<![:\w]):(?!:)[a-z-]+(?:\([^)]*\))?', base))
        tag = len(re.findall(r'(?:^|[\s>+~])([a-z][\w-]*)', ' ' + base))
        best = max(best, (ids, cls, tag))
    return best

@lru_cache(maxsize=None)
def leaves(sel):
    """The final compound of each selector in the list — what the rule targets."""
    out = []
    for part in re.split(r',(?![^(]*\))', sel):
        part = part.strip()
        if not part: continue
        out.append(re.split(r'[\s>+~]+', part)[-1])
    return tuple(out)

@lru_cache(maxsize=None)
def may_share_element(a, b):
    """Could one element match both selectors?

    Deliberately generous. The first version of this asked whether the two
    selectors shared a class or tag anywhere, which is not the same question and
    is wrong in the case that matters: an element carrying two classes matches
    two selectors that have nothing in common. `.drawer-body` and `.dark-panel`
    share no token and sit on the same div, and moving one past the other took
    the padding off a drawer. Only a tag mismatch on the final compound is
    treated as proof of disjointness; everything else is assumed to overlap and
    gets reported."""
    for la in leaves(a):
        for lb in leaves(b):
            ta = re.match(r'^([a-z][\w-]*)', la)
            tb = re.match(r'^([a-z][\w-]*)', lb)
            if ta and tb and ta.group(1) != tb.group(1): continue
            return True
    return False

@lru_cache(maxsize=None)
def tokens(sel):
    return frozenset(re.findall(r'[.#][\w-]+', sel)) | frozenset(re.findall(r'(?:^|[\s>+~,(])([a-z][\w-]*)', ' ' + sel))

def flatten(path):
    src = open(path).read(); masked = _mask(src)
    rows = []
    for media, sel, body in blocks(src, masked, 0, len(src)):
        if sel.startswith('@'):
            rows.append((media, sel, '<opaque>', ' '.join(body.split())))
            continue
        for k, v in decls(body):
            rows.append((media, sel, k, v))
    return rows

# A shorthand and its longhands are the same declaration as far as the cascade is
# concerned: `background: transparent` wipes `background-color`. Comparing property
# NAMES misses that, so each property expands to the set of longhands it can write.
SHORTHAND = {
    'background': {'background-color','background-image','background-position',
                   'background-size','background-repeat','background-attachment',
                   'background-origin','background-clip'},
    'border': {'border-width','border-style','border-color'},
    'border-top': {'border-top-width','border-top-style','border-top-color'},
    'border-bottom': {'border-bottom-width','border-bottom-style','border-bottom-color'},
    'border-left': {'border-left-width','border-left-style','border-left-color'},
    'border-right': {'border-right-width','border-right-style','border-right-color'},
    'font': {'font-family','font-size','font-weight','font-style','line-height',
             'font-variant','font-stretch'},
    'padding': {'padding-top','padding-right','padding-bottom','padding-left'},
    'margin': {'margin-top','margin-right','margin-bottom','margin-left'},
    'inset': {'top','right','bottom','left'},
    'flex': {'flex-grow','flex-shrink','flex-basis'},
    'gap': {'row-gap','column-gap'},
    'outline': {'outline-width','outline-style','outline-color'},
    'overflow': {'overflow-x','overflow-y'},
    'transition': {'transition-property','transition-duration',
                   'transition-timing-function','transition-delay'},
    'animation': {'animation-name','animation-duration','animation-timing-function',
                  'animation-delay','animation-iteration-count','animation-direction',
                  'animation-fill-mode','animation-play-state'},
    'border-radius': {'border-top-left-radius','border-top-right-radius',
                      'border-bottom-right-radius','border-bottom-left-radius'},
    'place-items': {'align-items','justify-items'},
}
def touches(prop):
    return SHORTHAND.get(prop, set()) | {prop}

def critical(rows):
    """Indices of pairs whose relative order decides a winner.

    Media condition is deliberately NOT part of the grouping. A @media block adds
    no specificity, so when its condition holds its rules compete with everything
    outside it on source order alone — which is exactly the mistake that moving a
    dark-scheme block to the top of a file makes."""
    by = {}
    for i, (media, sel, k, v) in enumerate(rows):
        for eff in touches(k):
            by.setdefault(eff, []).append(i)
    pairs = []
    seen = set()
    for k, idxs in by.items():
        if k == '<opaque>': continue
        for a in range(len(idxs)):
            for b in range(a + 1, len(idxs)):
                i, j = idxs[a], idxs[b]
                si, sj = rows[i][1], rows[j][1]
                if spec(si) != spec(sj): continue
                if not may_share_element(si, sj): continue
                if (i, j) in seen: continue
                seen.add((i, j)); pairs.append((i, j))
    return pairs


def report(a_path, b_path):
    A, B = flatten(a_path), flatten(b_path)
    ca, cb = Counter(A), Counter(B)
    lost  = list((ca - cb).elements())
    added = list((cb - ca).elements())

    # order-critical pairs, expressed as declaration identities so they survive reordering
    def pairset(rows):
        out = set()
        for i, j in critical(rows):
            # identical declarations cannot be "out of order" with each other
            if rows[i] == rows[j]: continue
            out.add((rows[i], rows[j]))
        return out
    pa, pb = pairset(A), pairset(B)
    flipped = [(x, y) for (x, y) in pa if (y, x) in pb]

    import json, os
    print(f"A: {len(A)} declarations   B: {len(B)} declarations")
    print(f"lost:    {len(lost)}")
    print(f"added:   {len(added)}")
    print(f"flipped order-critical pairs: {len(flipped)}")
    for d in lost[:25]:
        print("  LOST  ", d[0] or '()', '|', d[1][:62], '|', d[2], ':', d[3][:44])
    for d in added[:25]:
        print("  ADDED ", d[0] or '()', '|', d[1][:62], '|', d[2], ':', d[3][:44])
    # A flip is a CANDIDATE, not a defect: the overlap test is deliberately generous,
    # so most pairs are selectors no single element ever carries at once. Deciding that
    # needs a DOM, which this cannot see — so the pairs go to a file, and the browser
    # answers "does any element match both?" against a page with real content loaded.
    if flipped:
        out = sorted({(x[1], y[1]) for x, y in flipped})
        path = os.environ.get('CSS_FLIPS_OUT', 'css-flips.json')
        json.dump(out, open(path, 'w'))
        print(f"  {len(out)} unique selector pairs written to {path}")
        print( "  These are candidates. Check them against a loaded page:")
        print( "    for each pair, is there an element matching BOTH? Only those can differ.")
        for x, y in out[:8]:
            print(f"    {x[:46]:46} vs {y[:40]}")
    ok = not lost and not added and not flipped
    print("EQUIVALENT" if ok else "DIFFERS")
    return ok


if __name__ == '__main__':
    if len(sys.argv) != 3:
        print(__doc__.strip().splitlines()[-1].strip()); sys.exit(2)
    sys.exit(0 if report(sys.argv[1], sys.argv[2]) else 1)
