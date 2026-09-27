# Fixture provenance

| File | Origin | Notes |
|---|---|---|
| `Rectangular tube 60 X 40 X 3.2 - L = 250.step` | Copied 2026-09-26 from `C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\STEPAP214\` (user's own test-model library for the v1 Argent app) | Real, machine-representative single-part STEP (AP214), straight rectangular tube, nominal 60×40×3.2 mm wall, L = 250 mm |
| `Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut.step` | same library (`STEPAP214\`) | Same tube with angled (miter) end cut — exercises trimmed/angled faces |
| `Rectangular tube 60 X 40 X 3.2 - L = 250.igs` | same library (`IGES\`) | IGES twin of the straight tube |
| `Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut.igs` | same library (`IGES\`) | IGES twin of the miter-cut tube |

The library also contains STEP AP203 twins and square-tube/pipe models; not used in the spike.

Exact generator/tool that produced these files is unknown (pre-existing user files) —
recorded as "user-provided real samples, original authoring tool unknown".

Synthetic negative fixtures (generated at spike runtime, clearly labeled, used only to
distinguish parse failure from unsupported-shape results):
- `garbage.step` / `garbage.igs` — deliberately corrupt text (expect parse failure).
- `wire_only.step` — valid STEP containing only a wire/edge, no solid (expect successful
  parse but zero solids — an unsupported *shape*, not a parsing failure).

**Still requested from the user:** confirmation that these four files are the intended
Phase-0 representative samples, and any additional real production STEP/IGES exports
from the actual laser-cutting workflow (e.g. from the machine's CAM software).
