# Proposed reconciled design system

The companion to `wwwroot/design-sheet.html`, which shows what exists today. This is what to
converge on. Every proposal below names the concrete rules it replaces.

The audit's headline finding is that **the control system is already good** — one base button rule
with palette swaps, a real token palette, a documented dark theme. What has drifted is everything
*around* the controls: colour that never made it into the palette, geometry that was never
tokenised, and a file organised by the week the code was written rather than by what it styles.

Ordered by value, not by effort.

**Reconciled with `main` as of `852d867`.** Two upstream commits landed in this area while the audit
ran; §A below covers what they changed and what still needs doing. §7 and §8 were rewritten to
match.

---

## A · Reconciling the upstream work

### A1 · `852d867` — label roles. Aligned; adopt the pattern more widely.

This is the same move §1 proposes, done first and done well: five copied
`font: 500 var(--h3-size)/1.35` declarations collapsed into two selector lists behind composite
tokens, each with its own per-scheme ink. The reasoning in the commit message is the right one —
*the list is the fix, not the token*, because a label that is simply never styled raises no error.
Nothing here needs reversing.

Two refinements:

**The ink tokens re-type literals instead of aliasing them.** `--label-field-ink: #616161` is the
value `--dim` and `--ink-body` already hold; `--label-setting-ink: #0d0d0d` is `--text` and `--ink`.
Counting both schemes that is twelve literals for four values, each pair now hand-synced. The
*intent* — "either can be tuned per scheme without dragging body text along with it" — is exactly
right and worth keeping; it just doesn't require a new copy of the hex:

```css
--label-field-ink: var(--ink-body);     /* re-point freely; no hand-sync */
--label-setting-ink: var(--ink);
```

An alias is still independently re-pointable — that's the whole property being bought — but it
can't silently disagree with its source. This is the same class of problem as §3, arriving through
a different door.

**A comment now contradicts the code it sits above.** `app.css:889` still reads *"Field labels take
the Heading3 role, the same as the settings drawers"*, while the new token comment 750 lines up
says *"Deliberately not `--h3-size` — a field label is not a heading."* Both describe
`.item-props label`. The old comment records the reasoning for a decision that has since been
reversed; delete it, or rewrite it to explain the reversal. Also, `.item-props label` is now
declared twice (`:330` for type, `:892` for layout) — worth folding, and it adds one to §11's count.

**Adopt the composite-token shape for control type.** `--label-field: 400 13px/1.35 var(--font)` is
a better pattern than the scalar `--ctl-size` this document originally proposed, because it keeps
size, weight and leading together where they can't drift apart. §7 now uses it.

### A2 · `c503d5b` — drag-and-drop feedback. Half aligned; needs converging.

New drop rules for the Item column (`.set-row`, `.spare-row`, `.frame-cell`). The choice of an
inset shadow is **better than what the app already had**, and for the stated reason: nothing
reflows by a pixel as the target moves under the cursor. That should become the standard.

But the commit describes them as marking a target *"the way every other reorder list in the app
marks one"*, and they don't — in three ways:

| | New (`app.css:1025–1027`) | Existing (5 rules) |
|---|---|---|
| Colour | `var(--cta)` | `var(--accent)` |
| Draw | `inset` | outset (`0 -2px 0 0`) |
| Cell width | `2px` | `3px` |

The colour split is the more serious one, and it is a live instance of the hazard §1 flags:
`--accent` and `--cta` are the *same colour in light* and differ only in dark, so nothing looked
wrong while the work was being done. Dragging in one list now marks the target in a different blue
from dragging in another.

**Converge on the new approach, not the old one** — inset, and one colour:

```css
.style-ref-row.drop-indicator, .frame-row.drop-indicator, .set-row.drop-indicator,
.set-frame-row.drop-indicator          /* ← the missing one, see §0 */
    { box-shadow: inset 0 2px 0 0 var(--accent); }
.abs-cell.drop-target, .run-cell.drop-target, .frame-cell.drop-indicator
    { box-shadow: inset 2px 0 0 0 var(--accent); }
```

`--accent` rather than `--cta`, because this is selection feedback, not a call to action — the same
role `.tile-cell.selected` and `.item-cell.selected` already use. That is five rules changing colour
rather than three, but it puts every drop indicator in the app on one token and one geometry.

`.set-frame-row.drop-indicator` is still undefined (§0). The Item column's half of this gesture was
just fixed and the Set column's half was missed, so the two now behave differently — which makes
this a better time to do all of them at once, not a worse one.

### A3 · `b850783` — dead code. No overlap.

Removed unused C# and Razor (`InspectorPane` −44, `StudioState` −23, `ProjectModel` −2). None of it
is CSS, so every dead-rule finding in §6 and §11 stands unchanged.

---

## 0 · Fix first — these are defects, not inconsistency

A second pass over the Razor and JS layers turned up eight items that are broken rather than
merely uneven. They don't belong in a design-system cleanup and shouldn't wait for one. Each was
re-verified against the source.

**`RegionStyle` breaks under comma-decimal locales.** `GroupPane.razor:1245` builds the revision
overlay geometry with a plain interpolated string. Its two siblings in the same file —
`PlacementStyle:606` and `Pct:885` — both wrap in `FormattableString.Invariant`; this one doesn't.
Blazor WASM takes `CurrentCulture` from the browser, so under de-DE/fr-FR/es-ES it emits
`left:12,345%`, which the browser drops. Every revision region overlay silently disappears.
→ Wrap in `FormattableString.Invariant`, and add a shared `CssPct(double)` so a fourth emitter
can't drift.

**Two menus can't be dismissed by clicking away.** `.group-pane` is `container-type: inline-size`
(`app.css:1295`). Inline-size containment makes that element the containing block for
`position: fixed` descendants — and both of GroupPane's `.menu-backdrop` divs live inside it. So
`inset: 0` resolves against the pane, not the viewport, and is clipped by `.pane`'s `overflow-y`.
→ Hoist the menus to shell level, or move `container-type` onto an inner wrapper.

**`.set-column` has no CSS rule.** `Home.razor:662` renders it with an inline width, but nothing
defines it. Its sibling `.props-column` gets `flex: none` (`app.css:571`); `.side-section` doesn't,
so it inherits `flex-shrink: 1`. The set column is the only one of the three whose width is a
suggestion rather than a floor. → Add the rule, or fold both into one `.side-column`.

**SetPane's drop indicator is invisible.** `SetPane.razor:22` and `:100` apply `drop-indicator` to
`.set-frame-row`. `app.css` defines that state for `.frame-row`, `.style-ref-row` and
`.frame-drop-tail` — not for `.set-frame-row`. The state is computed and tracked correctly and
then paints nothing. → One selector, or collapse all four onto a shared rule.

**The light-mode title bar mismatches its `theme-color`.** `index.html:37` declares `#e9ebef`;
the WCO topbar paints `--panel2` = `#fbfbfb`. The comment above the meta states these must match,
and the dark pair does (`#262a31` both sides) — only light is broken, so an installed app in light
mode shows grey blocks at both ends of a near-white bar. The manifest is a third value again
(`#16181c`), which governs the pre-CSS paint. → One literal per scheme, mirrored in both files.

**The select chevron is an undocumented third grey.** The comment at `app.css:292` says the fill is
"the `--dim` hex baked in twice". It isn't: light bakes `#878787` (that's `--btn-fg`, not `--dim`
`#616161`) and dark bakes `#9d9d9d`, which matches no token at all. → Bake `--btn-fg` `#878787`
into both; it's scheme-independent, so the dark `background-image` override can then be deleted
outright.

**`.wide` is 80% inert.** 36 uses across the Razor files. The only rule giving it a width is
`.settings .wide` — and no element anywhere carries `class="settings"`. Seven uses match
`.drawer-body > .wide:has(> .ref-heading)` and do something; the other 29 do nothing.
→ Rename the seven to a semantic class, delete the rest with the orphaned `.settings` rules.

**Accessibility beyond the focus ring (§4).** The audit found the missing focus indicator is the
visible symptom of a broader pattern: job cards, tabs, grid cells and splitters are clickable
`<div>`s with no `role`, `tabindex` or key handler; file-picker controls are keyboard-unreachable;
the toggle switch has no focus or hover state; `select`, `input` and `textarea` have no disabled
styling; the lightbox has no focus trap or focus restore, and its arrow-key handler hijacks typing
in its own side-panel fields; `BrowserGate` sets `aria-modal` but never takes focus or blocks the
background. → Its own workstream, sequenced after §4.

---

## 1 · Close the token gaps

Four scales exist in the app as repeated literals. Promote them to tokens. This is the change the
other nine depend on.

```css
:root {
    /* Radius — replaces 9 ad-hoc values (3,4,5,6,8,9,10,12,999). Each carries its own
       corner-shape so the ~60 repetitions of superellipse(1.6) collapse to five. */
    --r-sm: 4px;    /* thumbnails, cells, swatches      — was 3/4/5 */
    --r-md: 6px;    /* inline cards, banners, help      — was 5/6   */
    --r-lg: 12px;   /* cards, popups, drawers, lightbox — was 9/10/12 */
    --r-pill: 999px;
    --corner: superellipse(1.6);

    /* Space — replaces 11 ungrouped gap values (2,3,4,5,6,8,9,10,12,14,16). */
    --s-1: 2px; --s-2: 4px; --s-3: 6px; --s-4: 8px;
    --s-5: 12px; --s-6: 16px; --s-7: 24px;

    /* Control geometry — 28px is restated ~25 times, 20px ~10 times. */
    --ctl-h: 28px;       /* buttons, selects, inputs, seg, split */
    --ctl-h-sm: 20px;    /* pills, chips, nested closes */
    --ctl-pad: 8px;      /* edge to content */
    --ctl-gap: 9px;      /* icon to label */

    /* Elevation — replaces 9 unrelated recipes. Alpha now rises with the layer. */
    --e-1: 0 2px 8px #0003;    /* sticky rows, active tab */
    --e-2: 0 6px 20px #0004;   /* job cards, small menus */
    --e-3: 0 10px 32px #0005;  /* popups, drawers, jobs popup */
    --e-4: 0 16px 56px #0007;  /* lightbox, loading card, browser gate */

    /* Stacking — 14 scattered declarations, currently colliding at 60. */
    --z-sticky: 2; --z-drawer-back: 40; --z-drawer: 41; --z-titlebar: 45;
    --z-menu-back: 59; --z-menu: 60; --z-overlay-back: 70; --z-overlay: 71;
    --z-toast: 80; --z-blocking: 90; --z-gate: 100;
}
```

`--r-sm` is the one to apply carefully: badges are currently the app's only rounded rect because
their 3px radius is the single place `corner-shape` was omitted. Folding them into `--r-sm` +
`--corner` makes them squircles like everything else — a deliberate visual change, not a no-op.

**Fixes the z-index collision:** `.lightbox-backdrop` and the popup menus both sit at 60 today, so
which wins depends on DOM order alone. The ladder above separates them and leaves room between
tiers, replacing the current jump from 70 straight to 200.

---

## 2 · One status palette, consumed by both surfaces

The stylesheet says *"Same hue as the card for the same state"* — three of five states don't match
(§3 of the sheet). The cause is structural: the pill colours and the card colours are two
independent lists. Make one list, and have both read it.

```css
:root {
    --st-running:   var(--cta);        /* 4.7:1 under white — the pill's requirement */
    --st-review:    #b8860b;
    --st-done:      var(--ok);         /* the card's value — see the table below */
    --st-failed:    #d94f4f;
    --st-cancelled: var(--dim);
    --st-interrupted: var(--warn-icon);
}
.job.state-running, .main-tab.state-running, .job.state-queued, .main-tab.state-queued
                                          { --job-ink: var(--st-running); }
.pill-progress  { background: var(--st-running); }
/* …and so on, one token per state, two consumers each. */
```

Which value wins is decided per state by contrast, since the pill is a fill under white text and
the card ink is not. Measured against white:

| State | Pill | Card | Keep |
|---|---|---|---|
| Running (light) | `--cta` 4.59:1 | `--accent` 4.59:1 | either — identical |
| Running (dark) | `--cta` **4.70:1** | `--accent` 2.91:1 | **pill** |
| Awaiting review | `#b8860b` **3.25:1** | `#d9a13c` 2.30:1 | **pill** |
| Failed | `#d94f4f` **4.05:1** | `#e05252` 3.82:1 | **pill** |
| Done | `#3fa65b` 3.08:1 | `--ok #2e9e4a` **3.44:1** | **card** |

So the pill is canonical in three of four — its comments explain those as deliberate contrast
choices, and the card is the copy that never got updated. **Done is the exception**: there the
pill's `#3fa65b` is the *worse* of the two, so `--ok` wins and the pill changes instead. Worth
noting because the obvious rule ("the pill always wins") would quietly make that one state less
legible.

None of the five clears 4.5:1 in both themes, so if AA on the pill numerals is a goal, that is a
separate pass — the table above only picks the better of what already exists.

---

## 3 · Collapse the loose colour into roles

27 literals across four hues, none theme-aware (§2 of the sheet). They reduce to six roles:

| Role | Token | Absorbs |
|---|---|---|
| Destructive ink | `--danger-ink` | `#e05252` `#d94f4f` `#c74040` `#c43c3c` `#a83232` |
| Destructive hover | `--danger-hover` | `#a83232` |
| Caution | `--warn-icon` | `#d9a13c` `#e0a030` `#b8860b` |
| Update/offer | `--update-fill` / `--update-fill-hover` | `#ffc61a` `#f5b301` |
| Success | `--ok` | `#3fa65b` `#24b53a` |
| Selection | `--accent` | `#2277ff` |

**Two sets stay literal, on purpose.** The revision-block colours (`#ff0000` `#005aff` `#00c800`
`#ff8c00`) are *identity*, not theme — they label region 1/2/3/4 and must stay distinguishable and
stable across themes; give them `--block-1..4` names but don't theme them. Same for the
window-controls-overlay `#262a31`, which is pinned to `index.html`'s `theme-color` meta and can't
be a variable the browser never reads.

**Delete outright:** `a { color: #0071c1 }`, `code { color: #c02d76 }`, `.btn-primary`'s three
colours, and the `#258cfb` focus shadow — all Blazor-template leftovers (§11), all ignoring dark
mode, none reachable from the app's markup.

---

## 4 · Fix keyboard focus

**The highest-impact item on the sheet.** The app has no visible keyboard focus anywhere:
`outline: none` is set on both `:focus` and `:focus-visible` for button, select, input, textarea
and `[tabindex]`.

The stylesheet's reasoning is sound but over-generalised. `:focus-visible` genuinely does fire on
plain mouse clicks — **for text fields and selects**, because keystrokes really would go there.
It does *not* fire on mouse-clicked **buttons**, which is exactly the case it was designed for.
Buttons lost their ring to a problem they never had.

```css
/* Buttons, links and roving-tabindex targets: :focus-visible is correct here — a mouse
   click does not match it. This is the majority of the app's tab stops. */
button:focus-visible, .file-button:focus-visible, .icon-btn:focus-visible,
.close-btn:focus-visible, .cta-btn:focus-visible, .cta2-btn:focus-visible,
.danger-btn:focus-visible, .seg-btn:focus-visible, [tabindex]:focus-visible {
    outline: 2px solid var(--accent); outline-offset: 2px;
}

/* Fields: :focus-visible can't tell mouse from keyboard here, so gate on a real
   keyboard signal instead — one Tab keydown listener setting a root class. */
:root.kbd input:focus, :root.kbd textarea:focus, :root.kbd select:focus {
    outline: 2px solid var(--accent); outline-offset: 2px;
}
```

with three lines in `interop.js`:

```js
addEventListener('keydown', e => { if (e.key === 'Tab') document.documentElement.classList.add('kbd'); });
addEventListener('pointerdown', () => document.documentElement.classList.remove('kbd'));
```

This keeps the property the current policy was protecting — no ring ever appears from a mouse
click — while restoring a visible caret position for keyboard users. The `--accent` outline also
replaces the OS gold default the comment objected to.

Note this contradicts nothing in the existing comment; it narrows it. Keep the comment, amend the
last paragraph.

---

## 5 · Make `.cta2-btn` a palette swap like the others

Every button family is a re-pointing of `--btn-*` on the shared base rule — except the secondary
CTA, which hand-rolls height, padding, border-radius, corner-shape, font-size and cursor, and
defines only `:hover` and `:disabled`. It has no `.active`, so a secondary button cannot show as
toggled on.

```css
.cta2-btn { --btn-rest: none; --btn-fg: var(--accent); --btn-fg-strong: var(--accent);
    --btn-hover: color-mix(in srgb, var(--accent) 12%, transparent);
    --btn-active: color-mix(in srgb, var(--accent) 20%, transparent);
    border: 1px solid var(--accent); padding: 0 var(--ctl-pad); }
```

Six declarations become one plus a border, and it gains the toggled state for free. Add
`.cta2-btn` to the base rule's selector list and to the `.active` list.

---

## 6 · Retire the dead `border-color` declarations

Buttons are `border: none`, so seven rules paint nothing. The revision chip's comment already
records this for itself; the rest were missed.

Most are simply deletable — `.generate`, `.pending.running`, `.toast-cancel`,
`.frame-remove-confirm`, `.join-btn.ticked`, `.role-toggle.has-role`.

**`.block-chip.c0–c3` is a real bug, not dead code.** Those four chips are meant to be colour-coded
to the region colours; today only the active one shows any colour at all, via `color`. Give them a
visible carrier:

```css
.block-chip { box-shadow: inset 0 0 0 2px var(--block-c, transparent); }
.block-chip.c0 { --block-c: #ff0000aa; } .block-chip.c0.active { --block-c: #ff0000; }
```

`box-shadow` rather than restoring a border, so the 28px height and the squircle stay intact.

---

## 7 · Bring control text into the type scale

Buttons, selects and inputs all declare a literal `16px`. Control text is now the largest thing in
the app below H1 and the only role still outside the token system.

`852d867` widened this gap rather than closing it — correctly, but it does raise the priority.
Field labels moved from 15px to 13px, so the current spread is:

| Role | Size | Sits where relative to a control |
|---|---|---|
| Setting label | 15px / 500 | to its **left**, in a `.setting-row` |
| Field label | **13px / 400** | **above** it, in `.item-props` / `.field-row` |
| Control text | **16px / 400** | — |

A button is 1px larger than the setting label it answers and 3px larger than the field label naming
the box it sits in. Using the composite-token shape `852d867` established:

```css
--label-control: 400 15px/1.2 var(--font);
```

15px anchors to `--label-setting`, the label a control is actually paired with on a row — the field
label sits above its own box, where the value, not the control, is the thing being read. Applied to
the base button rule, `select`, `input`, `textarea` and the ~12 sites that restate `font-size: 16px`.

This is a visible change across the whole app — its own commit, judged on its own.

Separately, convert the three `rem` sizes to `px` for consistency with the other nine
(`0.75rem`→`12px`, `0.72rem`→`11.5px`, `0.8rem`→`13px`), and fold `11.5px` into `11px`.

---

## 8 · Resolve the token aliases

`--text`/`--dim` and `--ink`/`--ink-body` are two spellings of one role, both live, deliberately
kept in sync — and `852d867` added `--label-setting-ink`/`--label-field-ink` as a third, holding
the same two values again (§A1). Twelve literals across both schemes for four values.

Resolve it as one layer split, not one flat list:

```css
/* primitives — the only place a hex is written */
--ink: #0d0d0d; --ink-body: #616161;

/* roles — alias the primitives; independently re-pointable, never out of sync */
--label-setting-ink: var(--ink);
--label-field-ink: var(--ink-body);
```

Then pick `--ink`/`--ink-body` as canonical (they name the role; `--text`/`--dim` name an
appearance), migrate the ~40 uses of the older pair, and delete it along with the comment
explaining the duplication.

`--accent` and `--cta` genuinely are two roles — selection vs primary-action — but they're the same
colour in light and diverge only in dark, which is why they read as redundant. Keep both, and give
`--accent` a distinct light value so the split is visible in the theme a reviewer is most likely
looking at.

---

## 9 · Delete Bootstrap

8.4 MB in `wwwroot/lib/bootstrap`, with `bootstrap.min.css` linked from `index.html`. Across all
271 distinct class tokens in every `.razor` file, **zero** are Bootstrap's.

Only its reboot is doing anything, and it is doing it invisibly — which is part of why app.css opens
with 115 lines of rules fighting the template. Removing the `<link>` will shift some inherited
defaults (margins on `p`/`h*`/`ul`, `box-sizing`, table and form resets), so this is one to do
**with the app open side by side**, not blind. Replace with a ~15-line reset covering the parts the
app actually relies on.

Do this after §11, so the sheet can be diffed before and after.

---

## 10 · One responsive scale

Four breakpoints across three mechanisms, none shared: `@media 900px` (lightbox),
`@container 430px` (inspector), `@container 330px` (sidebar), `@container 700px` (results bar).

The container queries are right and should stay — they're per-pane, which is what a resizable
splitter layout needs. Just name the values (`--bp-narrow: 330px` etc.) so the same number isn't
independently rediscovered next time. The lone `@media` on the lightbox is correct as-is: the
lightbox is viewport-sized, not container-sized.

Also delete `.studio-grid` — the three-column grid the flex shell replaced, still declared and no
longer applied to anything.

---

## 11 · Reorganise the file, then de-duplicate

`app.css` is ordered by *when* code was written — the section headers literally read "Round-9
chrome", "Round-11", "Round-12 sizing sweep", "Round-13". That's why `.close-btn` is defined three
times across 680 lines and `.side-section h5` three times, and why 28 selectors in total are
declared more than once with later ones silently cancelling earlier ones.

Reorder into layers, and the duplicates become visible and self-resolving:

```
1. Tokens          :root, dark scheme, type roles
2. Reset           the ~15 lines replacing Bootstrap's reboot
3. Primitives      button + swaps, input, select, checkbox, range, focus
4. Compounds       seg, split, pill, chip, menu, card, tab, toast
5. Surfaces        pane, drawer, lightbox, gate, overlay, banner
6. Shell           topbar, statusbar, sidebar, splitters, wco
7. Features        platter, placement, frames, item grid, revisions
8. Responsive      the four breakpoints, together
```

**Do this last.** It touches every line, so it must land after the behavioural changes above, or
every one of them becomes unreviewable inside the reshuffle.

---

## Sequencing

| | Change | Risk | Visible? |
|---|---|---|---|
| 1 | §1 tokens (add only, no call sites yet) | none | no |
| 2 | §2 status palette | low | yes — 3 states recolour |
| 3 | §4 focus | low | yes — new, for keyboard only |
| 4 | §6 block chips | low | yes — 4 chips gain colour |
| 5 | §5 cta2, §8 aliases, §3 colour roles | low | barely |
| 6 | §1 call sites, §10 layout | medium | subtle — radii shift 1–3px |
| 7 | §7 control type scale | medium | **yes — app-wide** |
| 8 | §9 Bootstrap removal | medium | needs side-by-side check |
| 9 | §11 file reorganisation | high churn, low risk | no |

Steps 1–5 are safe to land together. 7 and 8 each deserve their own commit and their own look at
the running app.

---

## Keeping the sheet honest

`wwwroot/design-sheet.html` links the real `css/app.css` and declares no app tokens or app control
styles of its own — its only styles are namespaced `.ds-`. So it cannot drift: change a token and
the sheet changes with it.

It ships inside `wwwroot`, so it is reachable at `/design-sheet.html` on the dev server. If it
should not be in the published PWA, add it to the service worker's exclusion list in
`tools/sw_manifest.py` — it is currently unreferenced by `index.html`, so nothing links to it, but
it would still be precached.
