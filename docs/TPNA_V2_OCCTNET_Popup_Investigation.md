# TPNA_V2 — Occt.NET (TengXue) popup in console/headless runs

**Investigation report — 2026-09-27**
Scope: the unexpected `Comet_PopupWindow` observed during spike console runs, ahead of any
performance/parallel-worker work. Constraints honoured throughout: **no binary patching, no
auto-clicking, no headless claim without an unattended run.**

---

## 0. Status: **OPEN — the window still appears**

Confirmed by the owner 2026-09-28: **the TengXue popup still visibly appears at the
bottom-right of the screen.** This issue is NOT resolved and must not be reported as
resolved, fixed, silenced, or "popup-free".

Precisely what has and has not been demonstrated:

| Claim | Status |
|---|---|
| (a) Tests/runs **finish without anyone clicking or otherwise interacting with the window** | **Demonstrated** (§5 unattended run: 91/92, exit 3, no interaction; also all later integration runs) |
| (b) The **window does not appear** | **NOT demonstrated — and the owner has observed the window appearing** |

Only (a) is supported by evidence. "Unattended", "non-blocking", "no manual click required"
and "auto-closes" describe (a) only; none of them mean the popup is gone.

Out of scope / not done, per the standing constraints: no binary patching, no auto-clicking
or hiding of the window, no vendor-supported suppression method is claimed (the package
documents none — §4). If a legitimate documented remedy is found it will be reported
separately for a decision, not applied silently.

**Documented remedies on record (§4, none applied):** engage the vendor (QQ 214850382 /
tengxuetech@qq.com) or replace the wrapper. The exact internal trigger predicate remains
unknown (§3, "Honest boundary") — that uncertainty is preserved, not resolved.

**Related, no change of status:** active-desktop isolation is a separate experiment
(`scratch/desktopiso`, local and not part of the checkpoint), unintegrated, with no retained
logs. It does not change this document's status, which stays **OPEN**.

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
| Behaviour | non-modal (`enabled=True`), focus behaviour **unresolved** (spike-era watching saw the foreground unchanged; all four Phase 2A runs recorded `workerWindowEverForeground=true` — the visible `Comet_PopupWindow` was in the foreground 321–578 ms after worker start; scratch/phase2a/runs/20261004-180956), auto-destroyed ~30 s after creation |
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
- Non-modal; no taskbar entry, no user-facing buttons; auto-closes after ~30 s. Focus behaviour
  unresolved: spike-era watching saw the foreground unchanged, while all four Phase 2A runs
  recorded the worker-owned popup in the foreground once each — see Plan_Skeleton.md E2.

**Unattended test (no user interaction at any point):** full `geomrec` run under the watcher —
popup captured by the watcher at **t = +3.0 s** (owner pid matched the run), run continued
unattended to completion:
- `[RUN] pid=25820 start=13:28:37.772Z` → run ended **13:41:18Z** (12 min 41 s)
- popup `0x8002` created t=3.01 s (≈13:28:41Z), pid 25820 — no interaction performed
- result: **91/92 checks passed, shell-captured exit code 3** — identical to the results of an
  earlier run in a non-popping flow (the "popup-free baseline" means a baseline computed
  without the window present; it is a results comparison only, **not** a claim that the
  popup is suppressed or gone) — `unattended_final.log` + `watch_final.log`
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
- `docs\\TPNA_V2_License_Inventory.md` — the earlier packaging/license inventory (unchanged;
  this report adds the popup specifics).

---

# Second-pass investigation — 2026-10-02 (owner criterion: NO popup visibly appears)

**Status after this pass: OPEN — VENDOR ACTION** (fixed and observed: NO; supported
configuration found: NO; replacement decision: open, candidate summarized below).

## 8. Production-path reproduction (current product, not the spike)

Runs used the ACTUAL production entry point: `IsolatedPartRecognizer` →
`TPNA_V2.Recognition.Worker.exe` (Occt.NET 7.9.0 natives in the worker's own directory),
fixture `P3-40x40x4 x 4.step` (approved, reliably triggers recognition). Read-only watcher
(`popup_watch2.py`, EnumWindows polling at 0.2 s, target class `Comet_PopupWindow`) started
BEFORE each launch; records timestamp, owning pid + executable, visibility, destroy time.

| Run | Context | Processes | Recognized | Popups | Popup lifetime |
|---|---|---|---|---|---|
| 1 | production worker ×3 (1 part each) | 3 fresh workers | 3/3 Observed, no input needed | 2/3 | ≈0.2 s (worker exited first — a FLASH, not suppression) |
| 2 | production worker ×1 (4-part batch, worker alive 25.9 s) | 1 fresh worker | 4/4 Observed | 1 | ≈19.4 s (until worker exit) |
| 7 | production worker ×3 re-run (same session as mirror tests) | 3 fresh workers | 3/3 Observed | 2/3 | rapid flash / ~13 s |
| 9 | worker launched DIRECTLY (no product parent; same fixture, pipes) | 3 fresh workers | 3/3 exit 0, response yes | 3/3 | flash (~0.2 s) |
| 10 | source-identical mirror of the FULL `ObserveBatch` measurement path, 7.9.0 (in-process console, linger) | 3 fresh processes | 3/3 + 1/1 Observed | 2/3 + 1/1 (recount corrected an earlier watcher-log race) | ≈33.3 s / ≈20.1 s |

- One popup per worker process (not per part); created ~5–7 s after entering the measurement path.
- The two "absences" in repeated runs are timing artifacts: the cold-start worker exits
  before the ~5–6 s trigger fires. **Per criterion: process-exited-first does NOT count as
  suppression** — those runs are recorded as inconclusive-for-absence, and every
  long-lived process popped.

## 9. Exact package/binary context (read-only, no cache edits)

| Evidence | Value |
|---|---|
| Package | Occt.NET **7.9.0** (NuGet; owners TianTeng/TengXueTech; © 北京腾雪科技 2022); global cache sole version |
| Wrapper | `Occt.NET.dll` FileVersion **7.9.0.0**; SHA-256 `519db78570a3a20b22d89a8c8166be161674ff19d21c60840a99d6ca4997483a` — byte-identical to the package-cache `lib/net8.0-windows7.0` copy; **worker output native set = 126 DLLs (+TxOcct/TxLib), 104 found in an older scratch dir is stale history, not on the product path** |
| Popup module | native **`TxLib.dll` v1.0.0.4** (inside the package's `occt/x64`): the ONLY DLL in the dependency set containing the `Comet_PopupWindow` class string (plain and UTF-16). Chain: `Occt.NET.dll` (mixed-mode) → `TxOcct.dll` → `TxLib.dll` |
| Popup internals (export symbols) | `TX::PopupWindow` = full Win32 self-drawn window (`Create/SetInfo/SetAutoClose/Hide/DestroyWindow/SetMainWindow/TimerID`, `WS_EX_TOPMOST|TOOLWINDOW` toast). `TX::LicenseFile` = `LoadLicenseFile/Parse/CheckSignature(公钥)/Generate/Save`, `*.lic` scan via `EnvironmentEx::GetCommonAppData`. Grep for 欢迎使用/机器码/腾雪 in TxLib: 0 — the toast's strings live in the MANAGED wrapper (`欢迎使用Occt.NET!`, machine-code URL); TxLib draws + timers |
| Managed surface | `Occt.NET.xml`/metadata expose **`TX.PopupWindow.{ctor,Create,SetInfo,Show,IsWindow}`**, `TX.DevelopLicense.Validate`, `TX.EnvironmentEx.MachineCode`, `TX.ManagementEx.IsWinServer`, `Occt.OcctLicense.Validate` — all native-export wrappers with **no documented managed switches** for the toast |

Proven vs hypothesis: the class string living in TxLib.dll, the wrapper import chain, and
hash equality are proven observations. Which managed/native call sequence arms the ~5 s
timer remains a hypothesis boundary (unchanged from the first pass; binary analysis of the
closed vendor component stays out of scope).

## 10. Remedies investigated (with sources; nothing invented or bypassed)

| Remedy | Result |
|---|---|
| Documented switch in the package (template/targets/MSBuild/env/registry) | **None** — re-checked 7.9.0 package contents; only the native-dir template exists (first-pass §4 finding re-verified) |
| Newer release: **7.9.3-alpha1** (NuGet, updated 2026-01-21, latest including prereleases) | **Tested and REJECTED as a fix**: disposable source-identical mirror of the full measurement path on 7.9.3-alpha1 → recognition succeeds (Observed, volume 695 235.382 mm³) but the popup fired **3/3 fresh processes** (visible=True, ~25 s life until linger exit) |
| Vendor docs (NuGet pages incl. 7.9.3-alpha1; tengxuekeji.com) | Contact (QQ 214850382 / tengxuetech@qq.com) and donation info only; vendor site has no license/popup documentation |
| Gitee community repo (gitee.com/tengxue/…) | **Access-blocked (403, login/bot-walled)** — could not re-check release notes/readme (blocker recorded, not assumed) |
| Licensing route | Package license subsystem expects a vendor-signed `*.lic` (RockeyARM dongle / `LicenseFile.CheckSignature`); no license file format/placement is documented publicly, and creating keys/licences is prohibited — **licensing clarification requires vendor action**, not a config we can set |
| Managed `TX.PopupWindow` API | Methods exist as native exports, but there is no supported "initialization mode" that would stop the vendor from creating its own toast; using the API ourselves would be our own window, not suppression of theirs |

Concrete blocker: vendor release notes/community material are unreachable from this
network (Gitee 403; search backends limited). Not re-attempted inside this bounded pass.

## 11. Candidate validation / FIX comparison

None — no supported remedy survived the re-checks above (7.9.3-alpha1 explicitly failed
the difference test at 3/3 popups; no configuration API exists to test). Product behavior
therefore remains UNCHANGED (no code/configuration remedy applied; product assemblies
untouched apart from nothing — git status unchanged at 19 uncommitted entries (as of the second-pass investigation,
2026-10-02) — and the
only modified file in this pass is the popup investigation document itself).

## 12. Decision requested (per criterion 5) — with one credible replacement candidate

- **Vendor-supported configuration / license clarification**, or
- **replacement of the vendor wrapper** (separate owner-approved task).

Candidate (not integrated, not fixture-tested): **OCCT C# wrapper / OCCT3D "Advanced C#
Wrapper"** (opencascade.org components / occt3d.com, updated 2026 releases):
- License: commercial (purchased full/source version; mixed-licensed wrapper tooling) —
  paid; for pricing and bindings, a vendor quotation request is needed.
- Windows/.NET: documented support for .NET Framework 4.0–4.8 and .NET 6.0–10.0 on
  Windows; NuGet packaging with platform-specific native assets (OCCT 8.0.0 wrapper
  release notes, July 2026).
- STEP/IGES: data exchange operations executed against native OCCT libraries (IGES, STEP,
  BREP supported in the sample library).
- Migration impact: API-shape differences (per-class C# OO API vs current flat wrapper);
  recognition pipeline touches (CadImporter, SolidMeasurement, PartRecognizer) would need
  class-by-class re-mapping; our process-isolation boundary (request/response evidence
  contract) already contains the change to the single Worker exe.

Draft vendor message (for review — NOT sent, per prohibition):

> Subject: Licensing question about Occt.NET welcome popup in unattended/headless runs
>
> Hello — we build a CAD nesting tool using your Occt.NET package (7.9.0, NuGet).
> When our recognition pipeline runs (import + measurements, single process), a small
> toast ("欢迎使用Occt.NET!" with machine code and a URL, class Comet_PopupWindow) appears
> bottom-right about 5–7 s in. In our unattended/automated runs, any visible popup
> disqualifies the build.
>
> Questions:
> 1. Is there a supported configuration switch, initialization call, or environment
>    variable that disables the welcome toast (licensed or otherwise)?
> 2. If not licensed: for a scope of "unattended recognition reads on STEP/IGES" without
>    visualization, what license type and fee applies, and where is the license file
>    format documented?
> 3. Are there maintenance releases (≥ 7.9.3-alpha1 or later) that address the popup for
>    unattended runs?
>
> We run Windows x64, .NET 8 (`net8.0-windows7.0`). Thank you!

## 13. Constraint compliance (second pass)

Nothing was hidden, patched, bypassed, auto-clicked, or run on a hidden desktop in this
pass. Watcher logs and probe sources live in the artifact locations below. All changes
remain uncommitted (as of the second-pass investigation, 2026-10-02); nothing outside `docs\TPNA_V2_OCCTNET_Popup_Investigation.md` was
modified.

## 14. Artifacts (second pass)

- `C:\Users\Berke\AppData\Local\hermes\cache\scratch\popup_watch2.py` — enhanced watcher.
- Watch logs: `watch2_run{1..12}.log` in the same scratch dir (each labelled per run).
- `worker_direct.py` — parentless-worker B-test harness.
- `txlib_strings.py / txlib_paths.py / txlib_gbk.py / tx_metadata.py` — read-only
  string/metadata triage of TxLib.dll / Occt.NET.dll (proxies for the documented §9 rows).
- Disposable probe projects were **deleted after the investigation** (scratch/mirror790,
  mirror793, popupver1, popupver793, licdump, popuprunner — never part of TPNA_V2.sln).
- Product code/config: **no changes** (git status unchanged since the last pass).
