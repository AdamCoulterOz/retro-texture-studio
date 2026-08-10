# Proposed reconciled design system

The companion to `wwwroot/design-sheet.html`, which shows what exists today. This is what to
converge on.

The audit's headline finding is that **the control system is already good** — one base button rule
with palette swaps, a real token palette, a documented dark theme, and now two label roles behind
composite tokens. What has drifted is everything *around* the controls: colour that never made it
into the palette, geometry that was never tokenised, and a file organised by the week the code was
written rather than by what it styles.

Reconciled with `main` as of `852d867`, and with review feedback from the session that produced it.

**This is not a ranked plan.** Each change below is self-contained and stated at the level that
actually fixes the problem, which sometimes means one change absorbs several separately-discovered
symptoms. Where that happens it is called out.

---

## Status

Most of this has now landed. Each change was verified against a computed-style probe covering 87
control families in both schemes, run before and after, so every commit could state exactly what
moved — and the design sheet renders through the real stylesheet, so it tracks the result.

| | Change | State |
|---|---|---|
| 1 | Defects — locale bug, menu containment, missing rules, theme-color, `.wide` | **done** |
| 2 | Own the reset; delete Bootstrap | **done** |
| 3 | One drop-indicator rule | **done** |
| 4 | One status palette | **done** |
| 5 | Token gaps — stacking + elevation | **done** |
| 5 | Token gaps — radius + control geometry | **done** |
| 5 | Token gaps — a uniform spacing scale | *withdrawn, see below* |
| 6 | Keyboard focus | **done** |
| 7 | Colour roles onto the fixed points | **done** — this table claimed it once before it was true; see below |
| 8 | Layer the ink tokens | **done** |
| 9 | `.cta2-btn` as a palette swap | **done** |
| 10 | Dead `border-color`; block chips | **done** |
| 11 | Reorganise the file | *open* |
| — | Control text at 16px | *question, see Open questions* |

**The uniform spacing scale is withdrawn, because the premise was wrong.** This document said
eleven gap values had "no scale", and cited 8 and 9 as two spellings of "gap inside a control".
They are not: 8px is padding on the box, from its edge to a leading icon, and 9px is a *flex gap*
from that icon to its label. The distinction is deliberate, documented in app.css, and load-bearing
— the gap keeps the rhythm correct when an icon is swapped or dropped, which padding could not.
Collapsing them onto one step would have undone a decision, not removed drift.

What was actually worth doing there is done: the roles are tokenised (`--ctl-h` at 27 call sites,
`--ctl-h-sm`, `--ctl-pad`, `--ctl-gap`) so the values stop being restated, without flattening what
they mean. A general spacing scale can wait until there is evidence that the remaining gap values
are accidental rather than tuned — reading the comments first, since several are.

**Why the file reorganisation is still open.** It is the highest-churn change of the set and the
one where equal-specificity source order can silently change which rule wins — a probe over 87
families is good evidence but not proof across 1400 lines, so it deserves to land alone rather
than buried under everything else.

**§7 was marked done before it was.** Only the region identity colours had been tokenised; eleven
literals were still sitting in rules, three of which ignored the scheme entirely — which is the
exact failure the section exists to remove. Finished in a follow-up. Worth recording because the
probe could not have caught it: a literal that never changes is invisible to a before/after diff.
Grepping for remaining hexes is the check that would have, and it is the one to run before calling
a consolidation complete.

---

## Fixed points

Values chosen deliberately, not accreted. Consolidation should preserve these exactly — tokenise
them, name them, stop them being re-typed, but do not re-derive them.

| | Light | Dark |
|---|---|---|
| Header ink | `#0D0D0D` | `#FFFFFF` |
| Body ink | `#616161` | `#B2B2B2` |
| Destructive fill / ink / hover | `#FCEAE9` / `#E12C22` / `#F5D9D7` | `#362A29` / `#ED716A` / `#4B3230` |
| Field & dropdown fill | `--field` | `#282828` |
| Select chevron | `#878787` | `#9D9D9D` |

Plus: control height **28px**, control text **16px**, section borders **0.5px or 1px**, section
shapes **squircles**.

Where a consolidation below names a red, an ink or a chevron grey, these are the values it
consolidates *onto*.

---

## 1 · Defects

Broken rather than uneven, and independent of everything else here. Each verified against source.

**`RegionStyle` breaks under comma-decimal locales.** `GroupPane.razor:1246` builds the revision
overlay geometry with a plain interpolated string. Its two siblings in the same file —
`PlacementStyle:607` and `Pct:886` — both wrap in `FormattableString.Invariant`; this one doesn't.
Blazor WASM takes `CurrentCulture` from the browser, so under de-DE/fr-FR/es-ES it emits
`left:12,345%`, which the browser drops. Every revision region overlay silently disappears.
→ Wrap in `FormattableString.Invariant`, and add a shared `CssPct(double)` so a fourth emitter
can't drift.

**Two menus can't be dismissed by clicking away.** `.group-pane` is `container-type: inline-size`.
Inline-size containment makes that element the containing block for `position: fixed` descendants —
and both of GroupPane's `.menu-backdrop` divs live inside it. So `inset: 0` resolves against the
pane, not the viewport, and is clipped by `.pane`'s `overflow-y`.
→ Hoist the menus to shell level, or move `container-type` onto an inner wrapper.

**`.set-column` has no CSS rule.** `Home.razor:662` renders it with an inline width, but nothing
defines it. Its sibling `.props-column` gets `flex: none`; `.side-section` doesn't, so it inherits
`flex-shrink: 1`. The set column is the only one of the three whose width is a suggestion rather
than a floor. → Add the rule, or fold both into one `.side-column`.

**The light-mode title bar mismatches its `theme-color`.** `index.html:37` declares `#e9ebef`; the
WCO topbar paints `--panel2` = `#fbfbfb`; the manifest declares a third value, `#16181c`. The
comment above the meta states these must match, and the dark pair does — only light is broken, so
an installed app in light mode shows grey blocks at both ends of a near-white bar.
→ One literal per scheme, mirrored in both files.

**`.wide` is 80% inert.** 36 uses across the Razor files. The only rule giving it a width is
`.settings .wide` — and nothing anywhere carries `class="settings"`. Seven uses match
`.drawer-body > .wide:has(> .ref-heading)` and do something; the other 29 do nothing.
→ Rename the seven to a semantic class, delete the rest with the orphaned `.settings` rules.

**Two comments describe decisions that were since reversed.** `app.css:889` still reads *"Field
labels take the Heading3 role"*, which `852d867` deliberately undid 750 lines above it. And the
select-chevron comment claims its fill is *"the `--dim` hex baked in twice"* — light bakes
`#878787`, dark bakes `#9D9D9D`, and `--dim` is neither. In a file where the comments carry this
much of the reasoning, a wrong one costs more than a missing one.
→ Rewrite both. See §7 for the chevron's token.

**Accessibility beyond the focus ring (§6).** Job cards, tabs, grid cells and splitters are
clickable `<div>`s with no `role`, `tabindex` or key handler; file-picker controls are
keyboard-unreachable; the toggle switch has no focus or hover state; `select`, `input` and
`textarea` have no disabled styling; the lightbox has no focus trap or focus restore and its
arrow-key handler hijacks typing in its own side-panel fields; `BrowserGate` sets `aria-modal` but
never takes focus or blocks the background. → Its own workstream, after §6.

---

## 2 · Own the reset

**One change, not two.** Deleting Bootstrap and deleting the Blazor-template block at the top of
`app.css` are the same job: the template block exists largely to fight the reboot, so removing one
without the other leaves the other looking arbitrary.

Bootstrap is 8.4 MB, linked from `index.html`, and across all 271 distinct class tokens in every
`.razor` file **zero** are Bootstrap's. Only its reboot is doing anything, invisibly.

Clean break, per review. Write the app's own reset rather than porting a minimal subset of
someone else's.

**One collision to handle deliberately rather than discover.** `.badge` is both the app's class
(three live elements) and Bootstrap's. `app.css` overrides its padding, font-size, line-height,
border-radius, background and colour — but not `display`, `font-weight`, `text-align`,
`white-space`, `vertical-align`, or the `top: -1px` from Bootstrap's second `.badge` rule. So on
removal:

- all three badges lose `font-weight: 700` and drop to 400;
- `.badge.store` (the only `position: static` one) goes `inline-block` → `inline`, losing its
  centring and `nowrap`;
- **`.badge.frames` moves.** `app.css` sets `top` only on `.badge.redraw`, so `.badge.frames`
  currently inherits Bootstrap's `top: -1px` alongside its own `bottom: 20px` — it is being
  stretched between the two. Remove Bootstrap and `top` becomes `auto`, so it resizes and shifts.

Carry those four declarations into the app's own `.badge` rule as part of the same commit, and the
break is invisible everywhere else. The design sheet before and after is a good enough check for
the rest of the reboot's inherited defaults.

**This also absorbs most of §10.** The first 115 lines of `app.css` are template leftovers —
`.btn-primary`, `.btn:focus`'s contradicting focus ring, `.content`, `.valid.modified`,
`.form-floating`, `code { color: #c02d76 }`, `a { color: #0071c1 }`. None are reachable from the
app's markup, and the last two hard-code colours that ignore dark mode. They go with the reboot
they were written against.

---

## 3 · One drop-indicator rule

**Absorbs the `.set-frame-row` defect and eight scattered rules.** Stating it at the level that
fixes it is better than fixing the missing rule and leaving the divergence.

Today there are eight rules across three shapes and two tokens:

| | Colour | Draw | Size |
|---|---|---|---|
| `.style-ref-row`, `.frame-row`, `.frame-drop-tail` | `--accent` | outset `0 -2px` | 2px |
| `.abs-cell`, `.run-cell` | `--accent` | **inset** | **3px** |
| `.set-row`, `.frame-cell` *(new)* | **`--cta`** | **inset** | 2px |
| `.spare-row` *(new)* | **`--cta`** | border swap | 1px |
| `.set-frame-row` | — | **missing entirely** | — |

The inset choice in the newest rules is the right one, for the stated reason: nothing reflows by a
pixel as the target moves under the cursor. Adopt it everywhere.

The colour split is the one to fix rather than keep. `--accent` and `--cta` are the *same hex in
light* and diverge only in dark, so nothing looked wrong while the newer rules were written — this
is the hazard the sheet flags, caught in the act. Dragging in one list now marks its target in a
different blue from dragging in another.

```css
/* rows — mark the leading edge */
.style-ref-row.drop-indicator, .frame-row.drop-indicator, .frame-drop-tail.drop-indicator,
.set-row.drop-indicator, .set-frame-row.drop-indicator
    { box-shadow: inset 0 2px 0 0 var(--accent); }

/* cells — a strip reorders horizontally, so mark the left edge */
.abs-cell.drop-target, .run-cell.drop-target, .frame-cell.drop-indicator
    { box-shadow: inset 2px 0 0 0 var(--accent); }

.spare-row.drop-indicator { border-color: var(--accent); border-style: solid; }
```

`--accent` rather than `--cta` because this is selection feedback, not a call to action — the same
role `.tile-cell.selected` and `.item-cell.selected` already use. Five rules change colour rather
than three, and every drop indicator in the app ends up on one token and one geometry.

---

## 4 · One status palette

`app.css` says *"Same hue as the card for the same state"* — three of five states don't match.
The cause is structural: the pill colours and the card colours are two independent lists.

```css
--st-running: var(--cta);  --st-ready: #b8860b;  --st-done: #25823c;
--st-failed: #d94f4f;  --st-cancelled: #767676;  --st-interrupted: var(--warn-icon);
```

Both `.job.state-*` / `.main-tab.state-*` and `.pill-*` read from this one list.

Which value wins is decided per state by contrast, since the pill is a fill under white text and
the card ink is not. Measured against white:

| State | Pill | Card | Keep |
|---|---|---|---|
| Running (light) | `--cta` 4.59:1 | `--accent` 4.59:1 | either — identical |
| Running (dark) | `--cta` **4.70:1** | `--accent` 2.91:1 | **pill** |
| Awaiting review | `#b8860b` **3.25:1** | `#d9a13c` 2.30:1 | **pill** |
| Failed | `#d94f4f` **4.05:1** | `#e05252` 3.82:1 | **pill** |
| Done | `#3fa65b` 3.08:1 | `--ok #2e9e4a` **3.44:1** | **card** |

The pill is canonical in three of four — its comments explain those as deliberate contrast choices,
and the card is the copy that never got updated. **Done is the exception**: there the pill's value
is the *worse* of the two, so `--ok` wins and the pill changes instead. Worth naming because the
obvious rule ("the pill always wins") would quietly make that one state less legible.

None of the five clears 4.5:1 in both themes. If AA on the pill numerals is a goal, that is a
separate pass — this table only picks the better of what already exists.

---

## 5 · Close the token gaps

Four scales exist as repeated literals.

```css
:root {
    /* Radius — replaces 9 ad-hoc values. Each carries its own corner-shape, so the ~60
       repetitions of superellipse(1.6) collapse to five. */
    --r-sm: 4px;    /* thumbnails, cells, swatches      — was 3/4/5 */
    --r-md: 6px;    /* inline cards, banners, help      — was 5/6   */
    --r-lg: 12px;   /* cards, popups, drawers, lightbox — was 9/10/12 */
    --r-pill: 999px;
    --corner: superellipse(1.6);

    /* Space — replaces 11 ungrouped gap values. */
    --s-1: 2px; --s-2: 4px; --s-3: 6px; --s-4: 8px;
    --s-5: 12px; --s-6: 16px; --s-7: 24px;

    /* Control geometry — 28px restated ~25 times, 20px ~10 times. Fixed points. */
    --ctl-h: 28px; --ctl-h-sm: 20px; --ctl-pad: 8px; --ctl-gap: 9px;

    /* Elevation — replaces 9 unrelated recipes. Alpha now rises with the layer. */
    --e-1: 0 2px 8px #0003;    --e-2: 0 6px 20px #0004;
    --e-3: 0 10px 32px #0005;  --e-4: 0 16px 56px #0007;

    /* Stacking — 14 scattered declarations, currently colliding at 60. */
    --z-sticky: 2; --z-drawer-back: 40; --z-drawer: 41; --z-titlebar: 45;
    --z-menu-back: 59; --z-menu: 60; --z-overlay-back: 70; --z-overlay: 71;
    --z-toast: 80; --z-blocking: 90; --z-gate: 100;
}
```

**Fixes a live collision:** `.lightbox-backdrop` and the popup menus both sit at 60 today, so which
wins depends on DOM order alone. The ladder separates them and leaves room between tiers, replacing
the current jump from 70 straight to 200.

`--r-sm` is the one to apply carefully: badges are currently the app's only rounded rect because
their 3px radius is the single place `corner-shape` was omitted. Folding them in makes them
squircles like everything else — consistent with the fixed point above, but a deliberate visual
change, not a no-op.

Also delete `.studio-grid`, the three-column grid the flex shell replaced, still declared and
applied to nothing.

---

## 6 · Fix keyboard focus

**The highest-impact item in the audit.** The app has no visible keyboard focus anywhere:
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

This narrows the existing policy rather than contradicting it. Keep the comment, amend its last
paragraph.

---

## 7 · Collapse the loose colour into roles

27 literals across four hues, none theme-aware. They reduce to six roles, consolidating **onto the
fixed-point values above**:

| Role | Token | Absorbs |
|---|---|---|
| Destructive ink | `--danger-ink` `#E12C22`/`#ED716A` | `#e05252` `#d94f4f` `#c74040` `#c43c3c` `#a83232` |
| Destructive hover | `--danger-hover` | `#a83232` |
| Caution | `--warn-icon` | `#d9a13c` `#e0a030` `#b8860b` |
| Update / offer | `--update-fill` / `-hover` | `#ffc61a` `#f5b301` |
| Success | `--ok` | `#3fa65b` `#24b53a` |
| Selection | `--accent` | `#2277ff` |

**Three sets stay literal, on purpose.**

The revision-block colours (`#ff0000` `#005aff` `#00c800` `#ff8c00`) are *identity*, not theme —
they label region 1/2/3/4 and must stay distinguishable and stable across schemes. Give them
`--block-1..4` names but don't theme them.

The window-controls-overlay `#262a31` is pinned to `index.html`'s `theme-color`, which the browser
reads before CSS exists — it can't be a variable.

**The select chevron is the same shape of problem, and the same answer.** It is baked into a
data-URI SVG, and `currentColor` does not reach into a resource referenced by `url()` — so the two
hexes genuinely cannot be replaced by a token. The only way to make them one is to move the chevron
onto a wrapper's `::after` and draw it with `mask-image` + `background-color`, which means changing
the markup around every `<select>` in the app. Not worth it.

So do what the codebase already does for `theme-color`: name the values, and document them as a
mirrored pair that changes together.

```css
/* Mirrors the fill baked into the two chevron data-URIs below. A url()-referenced SVG is a
   separate resource, so it cannot read these — change the token and the URI together. */
--chevron-ink: #878787;   /* dark: #9D9D9D */
```

Keep the dark `background-image` override — the two values differ by design. Just correct the
comment that currently calls them `--dim`.

---

## 8 · Layer the ink tokens

`852d867` added `--label-setting-ink` and `--label-field-ink` holding the same two values `--ink` /
`--ink-body` already hold — which, with the older `--text` / `--dim` spellings, makes **three
tokens per role and twelve literals across both schemes for four values**, each pair now
hand-synced.

The *intent* is right and worth keeping: a label role should be tunable per scheme without dragging
body text along. But the literal does not buy that — the **token** buys that. `--label-field-ink:
var(--ink-body)` and `--label-field-ink: #616161` behave identically today; the only difference is
what happens *later*, when someone retunes body ink. With the alias, the label follows. With the
literal, it silently stops matching and nobody finds out until they look.

And the independence is still there the moment it's wanted — it's one line:

```css
--label-field-ink: var(--ink-body);   /* follows body ink */
--label-field-ink: #7a7a7a;           /* ...or diverges, the day you want it to */
```

So the alias gives the same freedom, defaults to coherence rather than to a coincidence, and
removes eight hand-synced literals. Structure:

```css
/* the only place a hex is written */
--ink: #0D0D0D;  --ink-body: #616161;          /* dark: #FFFFFF / #B2B2B2 */

/* roles — alias, independently re-pointable, never silently out of sync */
--label-setting-ink: var(--ink);
--label-field-ink: var(--ink-body);
```

Then pick `--ink` / `--ink-body` as canonical (they name the role; `--text` / `--dim` name an
appearance), migrate the ~40 uses of the older pair, and delete it along with the comment
explaining the duplication.

*This is a structural call, and it is the one place below where the reasoning might not match the
original intent — see Open questions.*

---

## 9 · Make `.cta2-btn` a palette swap

`.cta2-btn` is already in the base rule's selector list, its shared `:hover` and its shared
`:disabled` — so it does inherit the state model, and `button.active` (0,1,1) already outranks
`.cta2-btn` (0,1,0) on both usages, which are `<button class="cta2-btn">`.

What's actually wrong is narrower: its later block restates seven declarations the base already
provides, and it never re-points `--btn-active`. So a toggled secondary button renders in the
global grey with `--btn-fg-strong` ink — losing the accent identity that is the entire point of the
variant.

```css
.cta2-btn { --btn-rest: none; --btn-fg: var(--accent); --btn-fg-strong: var(--accent);
    --btn-hover: color-mix(in srgb, var(--accent) 12%, transparent);
    --btn-active: color-mix(in srgb, var(--accent) 20%, transparent);
    border: 1px solid var(--accent); }
```

Seven redundant declarations become two, and the toggled state becomes accent-derived like every
other family's.

---

## 10 · Retire the dead `border-color` declarations

Buttons are `border: none`, so seven rules paint nothing. The revision chip's comment already
records this for itself; the rest were missed.

Most are simply deletable — `.generate`, `.pending.running`, `.toast-cancel`,
`.frame-remove-confirm`, `.join-btn.ticked`, `.role-toggle.has-role`.

**`.block-chip.c0–c3` was called a real bug here, and it is not — it is dead code.** No markup
renders a block chip; the live revision surfaces are `.region` and `.revset-box`, which is why
tokenising the four region colours was still worth doing. The chip fix below was applied to a
control that ships nowhere. Left in place because it is harmless and the rule is about to be
deleted with the rest of the dead set, but recorded because the mistake is instructive: reading a
stylesheet tells you what is *styled*, not what is *rendered*.

```css
.block-chip { box-shadow: inset 0 0 0 2px var(--block-c, transparent); }
.block-chip.c0 { --block-c: #ff0000aa; } .block-chip.c0.active { --block-c: #ff0000; }
```

`box-shadow` rather than a restored border, so the 28px height and the squircle stay intact.

---

## 11 · Reorganise the file

`app.css` is ordered by *when* code was written — the section headers read "Round-9 chrome",
"Round-11", "Round-12 sizing sweep", "Round-13". That's why `.close-btn` is defined three times
across 680 lines and `.side-section h5` three times, and why 28 selectors in total are declared
more than once with later ones silently cancelling earlier ones.

Reorder into layers and the duplicates become visible and self-resolving:

```
1. Tokens          :root, dark scheme, type roles
2. Reset           the app's own, from §2
3. Primitives      button + swaps, input, select, checkbox, range, focus
4. Compounds       seg, split, pill, chip, menu, card, tab, toast
5. Surfaces        pane, drawer, lightbox, gate, overlay, banner
6. Shell           topbar, statusbar, sidebar, splitters, wco
7. Features        platter, placement, frames, item grid, revisions
8. Responsive      the four breakpoints, together
```

Also name the breakpoints while doing it. Four values across three mechanisms, none shared:
`@media 900px` (lightbox), `@container 430px` / `330px` / `700px`. The container queries are right
and should stay — per-pane is what a splitter layout needs — they just shouldn't be rediscovered
each time.

**Do this last.** It touches every line, so it must land after the behavioural changes, or every
one of them becomes unreviewable inside the reshuffle.

---

## Open questions

Two places where a change would reverse a decision already made, rather than fix drift. Both are
aesthetic calls, so they're questions rather than proposals.

**Control text at 16px.** It was chosen explicitly (`2be3c8c`), and `852d867` moved field labels the
other way, so the spread is now: setting label 15px/500 to a control's left, field label 13px/400
above it, control text 16px/400. A button is 1px larger than the label it answers and 3px larger
than the label naming the box it sits in — it's the largest text in the app below H1.

That reads as deliberate emphasis on controls, which is a legitimate choice; it's only a problem if
the intent was for controls to sit *within* the type scale rather than above it. **Worth a look at
the two together in the running app before changing anything.** If it does move, 15px anchors it to
`--label-setting` — and either way it should become a composite token in the shape `852d867`
established:

```css
--label-control: 400 16px/1.2 var(--font);   /* or 15px */
```

That part is worth doing regardless of the value, since it removes ~12 restatements of
`font-size: 16px`.

**Whether label ink should follow body ink.** §8 recommends aliasing. The counter-argument is that
the field-label role was given its own values specifically so it *wouldn't* track body text.

The reason I'd still alias: the two are the same value today, so pinning them encodes a coincidence
as a constraint, and the divergence is one line away whenever it's actually wanted. But if the
intent is "I expect to move body ink soon and labels should stay put", the literal is defensible —
in which case keep it and add a comment saying *why* it isn't an alias, so the next reader doesn't
"fix" it back.

The rest of §8 — collapsing `--text` / `--dim` into `--ink` / `--ink-body` — stands either way.
