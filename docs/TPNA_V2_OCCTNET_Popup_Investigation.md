# TPNA_V2 — Occt.NET (TengXue) popup in console/headless runs

**Investigation report — 2026-09-27**
Scope: the unexpected `Comet_PopupWindow` observed during spike console runs, ahead of any
performance/parallel-worker work. Constraints honoured throughout: **no binary patching, no
auto-clicking, no headless claim without an unattended run.**

---

## 1. What the window is

| Property | Finding |
|---|---|
| Window class | `Comet_PopupWindow` |
| Owning process | **the run's own process** (`Phase0.CadSpike.exe`, owner PID verified per event) — created in-process by the wrapper, no helper process |
| Title (GBK bytes) | `北京腾雪科技有限责任公司` — Beijing TengXue Technology Co., Ltd. |
| Content strings (GBK) | `欢迎使用Occt.NET!` ("Welcome to Occt.NET!"), `当前计算机机器码:` ("current machine code:"), URL `http://www.tengxuekeji.com?MachineCode=%s` |
| Vendor contact strings | `腾雪科技`, QQ `214850382`, `tengxuetech@qq.com` |
| Geometry | 250×180 px toast, bottom-right of the screen |
| Window style | `WS_EX_TOPMOST | WS_EX_TOOLWINDOW` (no caption, no taskbar entry) |
| Behaviour | non-modal (`enabled=True`), **no focus theft** (foreground stayed on the user's browser), auto-destroyed ~30 s after creation |
| Origin | the **Occt.NET NuGet wrapper** by TianTeng / Beijing TengXue — community/donation-ware, *not* official OCCT SAS packaging. The package carries a vendor license subsystem: `TX.LicenseFile.CheckSignature` ("验证签名"), `TX.DevelopLicense`, **`RockeyARM` (USB dongle)** imports, and a public `Occt.Standard_LicenseNotFound` exception type |

This is a vendor welcome/license toast, not an error, not a crash, and not Qt/OCCT itself.

## 2. Reproduction

- **Smallest `probe` command:** `dotnet run -c Release --no-build -- probe` (the reflection
  capability probe) — **never triggers it**. Verified across multiple runs; likewise
  `licprobe`, `igesbrep`, `surfaceprobe`, and `all` (a 34–43 s, 17/17 S-suite run).
- **Reliable reproducer:** `dotnet run -c Release --no-build -- geomrec` → popup appears
  **~2.6–4.3 s after process start** (2/2 full runs; plus 8 further reduced variants).
- **Minimal popping variant** (skips Task A; retains only scan + measurement loop):
  `GEOMREC_SKIP_TASKA=1 GEOMREC_STOP=import1 dotnet run -c Bisect --no-build -- geomrec`
  → popup ~2.8–4.3 s in (4/4).
- Detection: WinEventHook watcher (`popup_watch2.py`) + per-run `[RUN] pid=…` lines, so every
  window event is attributed to the exact run that owns it. Watcher logs: `watch_long.log`,
  `watch_full2.log`, `watch_final.log` (in `spike\artifacts\popup_evidence\`).

## 3. The trigger — reduction chain

Exhaustive elimination over 50+ logged runs (same machine, same session):

| Hypothesis | Test | Result |
|---|---|---|
| A specific OCCT operation | popuptest executed byte-identical ops: same STEP fixture import (×1–15), 26/39 distinct-fixture imports, BRepCheck, volume, face signatures, axis, sections, IGES import, Task-A fs sequence copy | **No popup — 40+ runs** |
| First-OCCT-use timing | pre-sleeps 0.4–3.0 s before first touch; early forced touch at +2 ms; assembly load measured directly (`INITPROBE`, first touch 100–650 ms across flows) | **No correlation** |
| Arguments / env / foreground vs background / exit code | swap test: geomrec *code* under `popuptest` argv → **still pops**; popuptest *code* under `geomrec` argv → **no pop** | Follows the code path, nothing else |
| Task A (fixture scan/CSV/manifest) | Task A alone → no popup; Task A skipped entirely → **still pops** | Exonerated |
| Configuration (Release vs Bisect build) | both configs pop for the measuring flows; neither pops for harness flows | Exonerated |
| Single wrapper types (sewing, MakeSolid, Bnd_Box, Geom_Plane, GProp) | isolated late-JIT type touches | No popup (5 clean types; 5 others aborted at the touch itself — wrapper has no default-ctor shapes; inconclusive) |
| **The product measurement path** | **Every run that enters `MeasurePart()`** (geomrec, pairdemo, and all their variants: full, stop-after-import, skip-Task-A, swapped-argv, and popuptest-calling-`MeasurePart`) pops — **10/10. No run that does not call it pops — 0/40+.** The stop-bisect shows the toast is armed at/inside `MeasurePart`'s first import call (it fires even when `MeasurePart` is stopped immediately after `ImportReport`) | **The surviving discriminator** |

**Practical statement of the trigger:** the toast fires ~2–4 s after the process enters the
measurement path — the first call into `MeasurePart()` (which JITs that method and reaches the
first part import). It is *not* tied to any single OCCT API: the identical API calls issued from
the harness/test code path produce no popup, while the same calls issued from inside the
measurement path reproduce it deterministically.

**Honest boundary:** the exact native predicate inside the wrapper's license/popup module
(`TX::PopupWindow`, armed a few seconds after the measurement path is entered) could not be
identified further without binary analysis/instrumentation of the vendor's closed component,
which is out of scope per the constraints. The black-box rule above is deterministic in this
session (10/10 vs 0/40+) and is sufficient to plan around.

## 4. Officially supported non-interactive configuration — **none exists**

- The package's only user-facing configuration template (`OcctConfiguration.cs.pp`) registers
  native DLL search directories. It has **no** popup/license/notification switches.
- No MSBuild props/targets hooks, no app-config knobs, no environment variables, no registry keys
  are documented or referenced anywhere in the package.
- The only documented licensing API is `TX.LicenseFile.CheckSignature(string publicKey)` —
  "验证签名" (verify signature). The subsystem references a RockeyARM dongle; the welcome toast
  itself carries the vendor URL + machine code (a license-acquisition prompt).
- Vendor documentation (NuGet package pages including the latest 7.9.3-alpha1, and
  tengxuekeji.com) contains contact information and a donation request only — no license file
  format/placement, no trial or silent switches, no CI/headless guidance.
- **Conclusion:** the only "official" ways to regulate/silence the toast are to engage the vendor
  (QQ 214850382 / tengxuetech@qq.com) or to replace the wrapper for production use. Unsupported
  hacks (registry/file shims, window patching) were explicitly out of scope and were not attempted.

## 5. Unattended operation — MCP-worker verdict

**Evidence the popup cannot block an unattended worker:**
- Non-modal, never takes focus (verified: foreground window unchanged while it was visible),
  no taskbar entry, no user-facing buttons; auto-closes after ~30 s.

**Unattended test (no user interaction at any point):** full `geomrec` run under the watcher —
popup captured by the watcher at **t = +3.0 s** (owner pid matched the run), run continued
unattended to completion:
- `[RUN] pid=25820 start=13:28:37.772Z` → run ended **13:41:18Z** (12 min 41 s)
- popup `0x8002` created t=3.01 s (≈13:28:41Z), pid 25820 — no interaction performed
- result: **91/92 checks passed, shell-captured exit code 3** — identical to the popup-free
  baseline (sole FAIL = the known B11 miter-pipe data item) — `unattended_final.log` + `watch_final.log`
- This matches the earlier full runs: 2 full runs completed with the popup visible, identical
  results (`spike_log_geomrec_full2.txt`, exit 3), and all shorter suites (17/17, 39/40, 6/6)
  ran with the toast firing in the equivalent flows.

**Verdict: an MCP worker can run without user interaction.** The toast is cosmetic — workloads
complete with identical results and exit codes with nobody clicking anything. Caveats
(stated, not hand-waved):
1. It is *visible* on whatever interactive desktop the process runs on (cosmetic annoyance for
   a human sitting at the machine).
2. True headless / session-0 / no-desktop behaviour was **not** tested here (needs admin);
   the popup is best treated as "may appear if a desktop exists; never blocks".
3. If the owner wants it gone entirely → vendor contact (above) or wrapper replacement.

## 6. Constraint compliance

- **No binary patching** — every experiment was driven from source-level, env-gated switches in
  the disposable spike (all default-off; shipped Phase-0.1 zips predate them).
- **No auto-clicking** — the window was never interacted with.
- **No unverified headless claim** — §5 rests on the logged unattended run.
- Performance/parallel-worker work: **not started**, pending this report's review.

## 7. Artifacts

- `spike\artifacts\popup_evidence\` — watcher logs + all run logs cited above, with `INDEX.md`
  mapping each file to its finding.
- `spike\Phase0.CadSpike\Spike.PopupTest.cs`, `Spike.TaskASeq.cs`, `Spike.LicProbe.cs` and the
  env-gated hooks in `Program.cs` / `Spike.GeomRec.cs` (`GEOMREC_STOP`, `GEOMREC_SKIP_TASKA`,
  `INITPROBE`, `PT_*`) — disposable investigation scaffolding, default-off.
- `docs\TPNA_V2_License_Inventory.md` — the earlier packaging/license inventory (unchanged;
  this report adds the popup specifics).
