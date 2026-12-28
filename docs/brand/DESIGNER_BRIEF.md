# NeonSift brand artwork: corrections and deliverables

A brief for the graphic designer. It is drawn from the [style guide](STYLE_GUIDE.md) and
from what the three supplied images (banner, app icon, hero) get wrong.

NeonSift is an open-source photo catalog and search app for Windows and Android. The three
existing images set the look and we are keeping it. This brief covers what is wrong in them
and what we still need.

Status, 28 December 2026: a second set of images has since arrived and answers section 1
(the hero) and the banner's tagline; the mark exists as a vector (`neonsift-icon.svg`).
The small mark, the one-colour mark and a pulsing mark are drawn too
(`neonsift-mark-small.svg`, `neonsift-mark-mono.svg`, `neonsift-mark-pulse.svg`), and the
phone's splash screen is the mark on Night.
Still wanted from this brief: the wordmark and lockup as vectors, the Android themed
layer, layered masters, and section 7.

The tagline, the 7.7 ms wording for the hero and the replacement of the banner's technical
line are proposals, like the style guide itself, until the owner confirms them.

## 1. Corrections to the hero image

* **Remove the macOS window.** The window has macOS controls and a sidebar the app does not
  have. NeonSift runs on Windows 11 and Android. Either build the hero around a real
  screenshot we supply, or make it clearly an illustration with no operating-system window
  at all.
* **Fix the "2.9 ms / 100,000 photos" line.** That figure is one internal step, not a whole
  search. Use "7.7 ms" with the wording "search across 100,000 photos", or leave the number
  out.
* **Remove "FP16 dot product".** It is not what the app does. "ARM64 NEON SIMD" may stay.
* **Replace the photographs.** Every photo shown in artwork must be generated or synthetic,
  with no real people or recognisable private places. Tell us how each one was made.

## 2. The mark

The mark is a six-bladed hexagonal aperture with a prism at its centre and rays entering
from the left.

* **Fixed direction:** rays enter from the left; the gradient runs cyan (left) to violet
  (right). Never mirrored or rotated.
* **No changes to the drawing:** no thicker tubes, no drop shadow, no recoloured single
  blades, never placed on a photograph.
* **Clear space:** a quarter of the mark's width on every side.
* **Glow on dark grounds only.** On a light ground, use the one-colour version in Night.

We need three versions, all as vectors:

| Version | What it contains | Used |
|---|---|---|
| Full mark | Aperture, prism and rays | 48 px and above |
| Small mark | Aperture outline and prism only: no rays, no inner glyph, no grid | Below 48 px; must be legible at 16 px |
| One-colour mark | The small mark in a single flat colour, no gradient or glow | Android themed icons, print |

The current icon's fine detail disappears at 16 to 32 px, so the small mark has to be
redrawn, not scaled down.

## 3. The wordmark and lockup

* **Spelling:** "NeonSift", one word, capital N and capital S.
* **Lettering:** outlined neon tube lettering, "Neon" in cyan, "Sift" running to violet.
* **Lockup:** mark on the left, wordmark on the right, wordmark height about 40 percent of
  the mark's.
* **Tagline:** "Find any photo, on your own machine." Sentence case, under the wordmark.
  This replaces the banner's all-capitals technical line.

## 4. Colour

| Name | Hex | Use |
|---|---|---|
| Night | `#0B1220` | Ground for banners, icon tile, splash |
| Deep | `#101B2B` | Panels on Night |
| Line | `#24344A` | Hairlines, circuit and grid texture |
| Cyan | `#5FD8E8` | Start of the gradient |
| Sky | `#7AA6DC` | Middle of the gradient |
| Violet | `#B07CF0` | End of the gradient |
| Glow white | `#F2FBFF` | Hot centre of a tube, the prism's point, text on Night |
| Mist | `#9FB1C7` | Secondary text on Night |

* **The gradient** is Cyan to Sky to Violet, left to right. It is for the mark, the
  wordmark and at most one rule or outline. It is never a background wash.
* **Texture** (circuit traces, construction grid) is faint, in Line, at the edges, and
  never behind text.
* **Text** in artwork must reach a contrast of 4.5 : 1 against its ground.

## 5. Type in artwork

The wordmark is drawn. Any other large text uses one geometric sans with round bowls and
even strokes. Outfit and Lexend are both close to the banner and both under the SIL Open
Font Licence; please recommend one and use it throughout.

## 6. Files to deliver

* **Vector masters** (SVG, plus the working file) of the full mark, small mark, one-colour
  mark, wordmark and lockup.
* **Windows icon:** the rounded-square tile as PNG at 16, 24, 32, 48, 64, 128 and 256 px,
  using the small mark at 32 px and below.
* **Android adaptive icon:** separate background layer (the tile's ground) and foreground
  layer (the mark), with the mark inside the middle 66 percent. Plus the one-colour layer
  for themed icons.
* **Splash screen:** the mark centred on Night, as a vector.
* **Social preview:** the lockup on Night at 1280 x 640.
* **Corrected hero**, as a layered file and a flattened export.
* **Corrected banner** with the new tagline.

## 7. What we need from you in writing

* How each image was made (tools, any stock or generated sources).
* Confirmation that we may ship the artwork in a public open-source repository and inside
  the app's installers.
