# NeonSift style guide

Status: in use. The app, its icons, its waiting screens, the installer and the web page
follow it. It was written from the brand images in `docs/brand/`; where this guide and the
images disagree, the images are the source and the guide is wrong. The owner has answered
every question at the end.

The artwork is under the Creative Commons Attribution-NonCommercial 4.0 International
license (CC BY-NC 4.0): the images in `docs/brand/`, the mark, and the icons, splash screen
and tab icons made from it. NeonSift's code is under the MIT license; the two are separate
(see question 7).

## What the brand says

NeonSift sorts light. A beam of photographs goes into an aperture, a prism at its center
splits and orders them, and the answer comes out the other side. Three ideas carry that:

* **The aperture.** A six-bladed camera iris drawn as glass outlines. It says photographs.
* **The beam and the prism.** Parallel rays enter from the left and meet at a point. It says
  sifting: many in, the right few out.
* **Neon on night.** Thin glowing tubes, cyan running to violet, on a deep blue-black. It
  says fast and local: a machine working in the dark, on your own desk.

The product itself stays quiet. The app is a dark, neutral table, and the photographs are
the color on it. Neon is for the mark, for focus and for the one thing on a screen that matters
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
* **One color:** the small mark in a single flat color, for places that allow no gradient
  or glow (Android's themed icons, print, an engraving). Drawn as
  `neonsift-mark-mono.svg`: no tile, and a slit down the prism where the two-tone mark has
  a change of tone. It takes the color of the text around it and is Night on its own.
* **Pulsing:** the small mark as a tube that breathes, for the moments the app is waiting
  on something it cannot hurry: its engine starting, the phone looking for the computer.
  The tube stays lit; a wider, fainter tube behind it swells and fades every 1.8 seconds
  and the prism brightens with it. Drawn as `neonsift-mark-pulse.svg` and, in the app, by
  the `PulsingMark` component. It is always beside words that say what is being waited
  for, it is never a button, and it is still when the system asks for reduced motion.
  The small lamp in the status strip stays a lamp: at half a character high a hexagon is
  a dot anyway.

Rules:

* Clear space around the mark is a quarter of its width on every side.
* The rays always enter from the left and the gradient always runs cyan (left) to violet
  (right). Do not mirror or rotate it.
* The glow belongs on dark grounds only. On a light ground use the one-color mark in Night.
* Do not put the mark on a photograph, redraw it with thicker tubes, add a drop shadow, or
  recolor single blades.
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

## Color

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
| Glow white | `#F2FBFF` | The hot center of a tube, the prism's point; primary text on Night (17.8 : 1) |
| Mist | `#9FB1C7` | Secondary text and labels on Night (8.5 : 1) |

The **neon gradient** is Cyan to Sky to Violet, left to right (`linear-gradient(90deg,
#5FD8E8, #7AA6DC, #B07CF0)`). It is used for the mark, the wordmark, one rule or one
outline per screen, and nothing else. It is not a background.

States keep their own colors, chosen to sit apart from the gradient:

| Name | Hex | Where |
|---|---|---|
| Amber | `#E2A93B` | A drive that is not connected, something waiting (8.9 : 1) |
| Coral | `#FF6B5A` | A missing file, a destructive action, an error (6.7 : 1) |
| Leaf | `#8FBF9A` | Done, connected, healthy (9.0 : 1) |

Color never carries a meaning alone: a state has words or a shape beside it.

These are colors for dark grounds. On white, none of the gradient colors reaches 4.5 : 1
(Cyan 1.7, Sky 2.5, Violet 3.0), so on a light page the gradient is for the mark only and
text is Night (17.8 : 1 on Glow white). Line is a hairline color, 1.5 : 1 on Night: never
text, and never the only sign of a boundary that matters.

### In the app

The app keeps its neutral table and takes its accents from the palette. Until the
branding sprint it had one red-orange (`#ff5a36`) for both the accent and the warning.

* Grounds stay neutral, not blue: photographs are judged against gray. `--ns-ground`,
  `--ns-surface`, `--ns-rule` and the text colors are grays.
* `--ns-neon` is Cyan. It marks focus, the active tab, the dot after the name, the busy
  lamp and the chosen one of two options.
* `--ns-violet` is Violet, for "like this photo" search, so the two ways of searching read
  as the two ends of the gradient.
* `--ns-coral` is Coral, for a missing file, an error and a button that cannot be undone,
  so the accent and the warning are no longer the same color. Each of those also has
  words beside it.
* On the app's own grounds the ratios are: Cyan 10.3 : 1 on `--ns-ground` and 9.1 on
  `--ns-surface`; Violet 5.8 and 5.1; Coral 6.2 and 5.5.
* `--ns-night` is Night, for the screens shown before there are photographs to judge: the
  window before its first screen, the wait for the engine, the phone's splash, pairing and
  "looking for your computer" screens, and the pairing page a browser is sent. On those
  the text is Glow white and Mist and the panels are Deep and Line.

## Type

* **Interface:** the system's own typeface, so nothing is fetched and the app looks native:
  Segoe UI Variable on Windows, Roboto on Android. Weights 400 and 600; the name in 700.
* **Brand artwork:** the outlined tube lettering of the wordmark is drawn, not typed. For
  any other large text in artwork use **Lexend**: a geometric sans with round bowls and
  even stroke, under the SIL Open Font License. Weight 700 for the name, 400 for a line
  under it. It is for artwork only: the app and the web page fetch no font and keep the
  system's own.
* **Numbers** that change in place (counts, timings) use tabular figures.
* Sentence case everywhere in the product: headings, buttons, labels. The banner's
  all-capitals tagline is artwork; the app does not shout.
* Line length stays under about 62 characters for running text.

## Voice

* Say what happens in plain words, from the person's side: "Photos are being made
  searchable", not "Embedding pipeline running".
* A button says what it does, and the result uses the same word: "Forget this computer"
  leads to a phone that has forgotten it.
* An error says what went wrong and what to do next. It does not apologize and it is never
  vague.
* Claims are measured or they are not made. A number in artwork or on the release page
  (photos per second, milliseconds for a search) comes from section 5.2 of the design
  document, with the hardware it was measured on.
* The tagline is short and true: **"Find any photo, on your own machine."**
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
* **Motion:** two things only. The pulsing mark while the app waits (see "The mark"), and
  one moment, the rays converging on the prism when the app starts or a search returns
  (not built yet). Both are skipped when the system asks for reduced motion.

## Files

| File | Use |
|---|---|
| `docs/brand/neonsift-banner.jpg` | Wordmark, mark and sorted photos on Night, 1344 x 756; wide placements where its small text can be read |
| `docs/brand/neonsift-social.jpg` | The lockup with the tagline on Night, 1280 x 640; top of the README, social preview, the web page's link preview |
| `docs/brand/neonsift-hero.jpg` | The hero image, 1344 x 756; release page and project site |
| `docs/brand/neonsift-icon.svg` | The app icon as a vector; source for the icon set |
| `docs/brand/neonsift-mark-small.svg` | The small mark, for 16 to 32 px: the hexagon and the prism on a rounded Night tile |
| `docs/brand/neonsift-mark-mono.svg` | The one-color mark: no tile, no gradient; takes the surrounding text color |
| `docs/brand/neonsift-mark-pulse.svg` | The pulsing mark, animated, for waiting screens on Night |
| `docs/brand/neonsift-wordmark.svg` | The wordmark as a vector: "NeonSift" as neon tube lettering, no ground; for Night and other dark grounds |
| `docs/brand/neonsift-lockup.svg` | The lockup as a vector: the mark without its tile, then the wordmark; no ground |

The first four of these replaced the first three images (a banner, a hero and an icon, all JPEGs) on
28 December 2026. The parts of this guide written from the first set, and the open
questions below, have been revised only where the new images answer a question.

One retouch was made by hand: the hero's label read "cosine indexing" and was repainted as
"cosine search", set in Century Gothic (a commercial typeface that ships with Windows; the
image holds the rendered letters, not the font). How the images themselves were made is
in the answer to question 7.

Made in the branding sprint ([#101](https://github.com/mikelor/NeonSift/issues/101)): the vector mark, the small mark, the one-color
mark, the pulsing mark, the Windows icon file, the Android adaptive icon and splash
screen, the installer's icon and the social preview. Made after it: the wordmark and the
lockup as vectors. Still to be made: a themed one-color layer in the Android icon, which
the app build's icon step has no setting for.

The wordmark's letters are the outlines of Lexend Bold at one size, taken from the font
with Windows' own text engine and written into the files as paths, so the files carry no
font and need none to be shown. They are stroked, not filled, and drawn four times like
the mark (outer glow, inner glow, tube, hot core). The font file itself is not in the
repository. The social image's lettering is lighter than this and was not traced: the
JPEGs stay as they are.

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
4. **The app's accent: answered.** Changed to Cyan, with Violet and Coral beside it, in
   the branding sprint (see "In the app").
5. **Vector masters: answered.** There are no source files for the JPEGs, so the
   mark was redrawn as a vector from the social image (`neonsift-icon.svg`), and the small,
   one-color and pulsing marks were drawn from that. The wordmark and the lockup were drawn
   in Lexend once question 6 was answered. The three JPEGs are the only masters of those
   images.
6. **A typeface for artwork: answered** (the owner, 28 December 2026). Lexend, chosen
   over Outfit from samples of both: wider and more open, and its letters stay apart at
   small sizes. The wordmark and the lockup as vectors are drawn in it
   ([#104](https://github.com/mikelor/NeonSift/issues/104)).
7. **License of the artwork: answered** (the owner, 28 December 2026). The banner, the
   hero and the social image were generated with an AI tool; the vector marks were redrawn
   from them in this repository, and the icons are made from those. All of it is under
   CC BY-NC 4.0: anyone may copy and change it with credit to NeonSift, and not for
   commercial use. It is shipped in the repository and in the app's packages on that
   license. What follows from it: the MIT license covers the code and not the artwork, so
   someone who sells a build of NeonSift needs artwork of their own. And in some countries
   an image made wholly by a tool has no copyright for a license to rest on; the license
   then asks for no more than the law would.
8. **The tagline: answered** (the owner, 28 December 2026). "Find any photo, on your own
   machine." is the tagline, no longer a proposal.
