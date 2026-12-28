# NeonSift style guide (proposed)

Status: a proposal, written from the three brand images in `docs/brand/` (the banner, the
app icon and the hero image). Nothing here is final until the open questions at the end are
answered. Where this guide and the images disagree, the images are the source and the guide
is wrong.

## What the brand says

NeonSift sorts light. A beam of photographs goes into an aperture, a prism at its centre
splits and orders them, and the answer comes out the other side. Three ideas carry that:

* **The aperture.** A six-bladed camera iris drawn as glass outlines. It says photographs.
* **The beam and the prism.** Parallel rays enter from the left and meet at a point. It says
  sifting: many in, the right few out.
* **Neon on night.** Thin glowing tubes, cyan running to violet, on a deep blue-black. It
  says fast and local: a machine working in the dark, on your own desk.

The product itself stays quiet. The app is a dark, neutral table, and the photographs are
the colour on it. Neon is for the mark, for focus and for the one thing on a screen that matters
most; it is never a wash over everything.

## The mark

The mark is the hexagonal aperture with the prism and the incoming rays.

* **Full mark:** aperture, prism and rays, as in the app icon. Use at 48 px and above.
* **Small mark:** the aperture outline and the prism only, no rays, no inner glyph, no
  construction grid. Use below 48 px (task bar, title bar, browser tab, Android status
  bar). The full mark's fine detail does not survive at 16 to 32 px. Drawn as
  `neonsift-mark-small.svg` on a 16-unit grid, with no glow, so its edges land on whole
  pixels at 16 px. The Windows app's icon file uses it at 16 to 40 px, and it is the tab
  icon of the web page and of the engine's own pages in a browser; `make-icons.py` in this
  folder writes those files.
* **One colour:** the small mark in a single flat colour, for places that allow no gradient
  or glow (Android's themed icons, print, an engraving).

Rules:

* Clear space around the mark is a quarter of its width on every side.
* The rays always enter from the left and the gradient always runs cyan (left) to violet
  (right). Do not mirror or rotate it.
* The glow belongs on dark grounds only. On a light ground use the one-colour mark in Night.
* Do not put the mark on a photograph, redraw it with thicker tubes, add a drop shadow, or
  recolour single blades.
* The app icon keeps its rounded-square tile. Android's adaptive icon uses the tile's
  ground as the background layer and the mark as the foreground, inside the safe zone
  (the middle 66 percent).

## The wordmark

"NeonSift", one word, capital N and capital S, set as outlined neon tube lettering: "Neon"
in cyan, "Sift" running to violet. The outlined lettering is artwork, used with the mark in
the banner and on release pages.

In running text and in the app's own header the name is plain text in the interface
typeface, weight 700. It is always written `NeonSift`: never "Neon Sift", "Neonsift" or
"NEONSIFT".

**The descriptor.** Where a stranger meets the name cold, it is written
"NeonSift: Local Photo Library": a store listing's title, the web page's title, the
README's heading, the repository's description. It names the category, not a feature, so it
stays true as search is joined by albums, editing and whatever follows; "local" is the one
claim that does not change. It is 29 characters, inside Google Play's limit of 30. It also
tells NeonSift apart from an unrelated game listed on Google Play as "Neon Sift".

Everywhere else the name is just "NeonSift": in the app, the window title, the installer,
the icon's label and the wordmark. The descriptor is not the tagline, which may change as
features arrive.

The lockup is mark left, wordmark right, the wordmark's height about 40 percent of the
mark's, with the tagline under the wordmark when there is room.

## Colour

Sampled from the brand images and rounded to values that hold up in an interface. The
ratios are WCAG contrast against Night, computed from the hex values; 4.5 : 1 is the
floor for text.

| Name | Hex | Where |
|---|---|---|
| Night | `#0B1220` | The brand ground: banners, the icon tile, splash screens |
| Deep | `#101B2B` | Panels and cards on Night |
| Line | `#24344A` | Hairlines, the circuit and grid texture, borders |
| Cyan | `#5FD8E8` | The start of the gradient; links, focus, the active item (11.1 : 1) |
| Sky | `#7AA6DC` | The middle of the gradient; secondary data marks (7.4 : 1) |
| Violet | `#B07CF0` | The end of the gradient; selection, the second series (6.2 : 1) |
| Glow white | `#F2FBFF` | The hot centre of a tube, the prism's point; primary text on Night (17.8 : 1) |
| Mist | `#9FB1C7` | Secondary text and labels on Night (8.5 : 1) |

The **neon gradient** is Cyan to Sky to Violet, left to right (`linear-gradient(90deg,
#5FD8E8, #7AA6DC, #B07CF0)`). It is used for the mark, the wordmark, one rule or one
outline per screen, and nothing else. It is not a background.

States keep their own colours, chosen to sit apart from the gradient:

| Name | Hex | Where |
|---|---|---|
| Amber | `#E2A93B` | A drive that is not connected, something waiting (8.9 : 1) |
| Coral | `#FF6B5A` | A missing file, a destructive action, an error (6.7 : 1) |
| Leaf | `#8FBF9A` | Done, connected, healthy (9.0 : 1) |

Colour never carries a meaning alone: a state has words or a shape beside it.

These are colours for dark grounds. On white, none of the gradient colours reaches 4.5 : 1
(Cyan 1.7, Sky 2.5, Violet 3.0), so on a light page the gradient is for the mark only and
text is Night (17.8 : 1 on Glow white). Line is a hairline colour, 1.5 : 1 on Night: never
text, and never the only sign of a boundary that matters.

### In the app

The app today uses neutral greys with a red-orange accent (`--ns-neon: #ff5a36`). The
proposal is to keep the neutral table and change only the accent:

* Grounds stay neutral, not blue: photographs are judged against grey. `--ns-ground`,
  `--ns-surface`, `--ns-rule` and the text colours stay as they are.
* `--ns-neon` becomes Cyan. It marks focus, the active tab, the dot after the name and the
  primary outline.
* Violet is added for selection and for "like this photo" search, so the two ways of
  searching read as the two ends of the gradient.
* On the app's own grounds the ratios are: Cyan 10.3 : 1 on `--ns-ground` and 9.1 on
  `--ns-surface`; Violet 5.8 and 5.1; Coral 6.2 and 5.5. Today's red-orange is 5.6 and 4.9.
* What red-orange meant as a warning (a missing file, a danger button) moves to Coral, so
  the accent and the warning are no longer the same colour.
* Night and the textured ground are for the brand surfaces: the splash screen, the pairing
  screen on the phone, the About section, the installer, the release page.

## Type

* **Interface:** the system's own typeface, so nothing is fetched and the app looks native:
  Segoe UI Variable on Windows, Roboto on Android. Weights 400 and 600; the name in 700.
* **Brand artwork:** the outlined tube lettering of the wordmark is drawn, not typed. For
  any other large text in artwork use a geometric sans with round bowls and even stroke
  (the banner's lettering is close to Outfit or Lexend; both are under the SIL Open Font
  Licence). Choosing one is an open question below.
* **Numbers** that change in place (counts, timings) use tabular figures.
* Sentence case everywhere in the product: headings, buttons, labels. The banner's
  all-capitals tagline is artwork; the app does not shout.
* Line length stays under about 62 characters for running text.

## Voice

* Say what happens in plain words, from the person's side: "Photos are being made
  searchable", not "Embedding pipeline running".
* A button says what it does, and the result uses the same word: "Forget this computer"
  leads to a phone that has forgotten it.
* An error says what went wrong and what to do next. It does not apologise and it is never
  vague.
* Claims are measured or they are not made. A number in artwork or on the release page
  (photos per second, milliseconds for a search) comes from section 5.2 of the design
  document, with the hardware it was measured on.
* The tagline is short and true. Proposed: **"Find any photo, on your own machine."**
  The technical line from the banner ("fast photo indexing, Neon SIMD cosine search") suits
  the repository page, not the app.

## Imagery

* **Texture:** faint circuit traces and a construction grid in Line on Night, at the edges,
  never behind text. It is decoration and is left out wherever it would compete.
* **Glass:** the blades and the prism are translucent with a thin bright edge. Use it for
  the mark only; interface panels are flat.
* **Photographs in artwork and screenshots** are synthetic or generated, never a real
  person's photographs: the project's rule for the README applies to all brand material.
* **Screenshots** show the real app on the platform named. See the open questions about
  the hero image.
* **Motion:** one moment only, the rays converging on the prism when the app starts or a
  search returns. It is skipped when the system asks for reduced motion.

## Files

| File | Use |
|---|---|
| `docs/brand/neonsift-banner.jpg` | Wordmark, mark and sorted photos on Night, 1344 x 756; wide placements where its small text can be read |
| `docs/brand/neonsift-social.jpg` | The lockup with the tagline on Night, 1280 x 640; top of the README, social preview, the web page's link preview |
| `docs/brand/neonsift-hero.jpg` | The hero image, 1344 x 756; release page and project site |
| `docs/brand/neonsift-icon.svg` | The app icon as a vector; source for the icon set |
| `docs/brand/neonsift-mark-small.svg` | The small mark, for 16 to 32 px: the hexagon and the prism on a rounded Night tile |

These four replaced the first three images (a banner, a hero and an icon, all JPEGs) on
28 December 2026. The parts of this guide written from the first set, and the open
questions below, have been revised only where the new images answer a question.

One retouch was made by hand: the hero's label read "cosine indexing" and was repainted as
"cosine search", set in Century Gothic (a commercial typeface that ships with Windows; the
image holds the rendered letters, not the font). How the images themselves were made is
still open question 7.

Still to be made (the branding sprint, [#101](https://github.com/mikelor/NeonSift/issues/101)): vector masters of the mark and the small mark, the
Windows `.ico` and MAUI icon sources, Android adaptive and themed icons, a splash screen,
and a social preview at 1280 x 640.

## Open questions

1. **The hero's window: answered by the second hero.** It now shows a window with Windows
   controls. It is still an illustration, not a screenshot: it shows a score on each
   picture and a timing in the search box, and the app shows neither.
2. **The hero's claims: answered, with one thing left.** It now says "7.7 ms, search across
   100,000 photos" (the measured p95 for a whole search, design 5.2), "ARM64 NEON SIMD"
   and "Neon SIMD cosine search", and no longer mentions FP16. Left: the image does not
   name the hardware, so wherever it is used the caption says the figure was measured on a
   Snapdragon X2 Elite.
3. **The photographs in the hero: answered.** The second hero's pictures are illustrations
   with no people.
4. **The app's accent:** change from red-orange to Cyan as proposed, or keep the current
   look for v0.1 and re-skin later?
5. **Vector masters: answered in part.** There are no source files for the JPEGs, so the
   mark was redrawn as a vector from the social image (`neonsift-icon.svg`). The small
   mark, the one-colour mark and the wordmark are still to be drawn, and the three JPEGs
   are the only masters of those images.
6. **A typeface for artwork:** Outfit, Lexend, or something already chosen?
7. **Licence of the artwork:** how were the images made, and may they be shipped in an
   open-source repository and in the app's packages?
