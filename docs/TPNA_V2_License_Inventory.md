# TPNA_V2 — License Inventory (Phase-0, corrected)

> **Superseded on `feat/occtsharp` (2026-11-11).** This document records the
> Occt.NET 7.9 package that motivated the migration. The branch now uses
> OcctSharp 8.0.1 (MIT wrapper) + OCCT 8.0.1 native binaries; see
> `THIRD-PARTY-NOTICES.md`. Kept as the audit trail for why the wrapper changed.

Scope: the `Occt.NET` 7.9.0 NuGet package as installed at
`C:\Users\Berke\.nuget\packages\occt.net\7.9.0` (102 native DLLs in
`build/occt/x64`, managed `Occt.NET.dll` in `lib/net8.0-windows7.0`).
Compiled 2026-09-26 from package contents + upstream license research.

**This is a technical inventory, not legal advice. It grants no
redistribution clearance.** "Verified" below means the upstream project's
license was confirmed by source (license page/repository). "Unverified"
means the exact license status of the BINARY SHIPPED IN THIS PACKAGE could
not be determined from the package itself. Redistribution decisions need
the author's clarification and/or legal review.

**Package-wide finding (verified 2026-09-26): the NuGet package contains
ZERO license, notice, or copying files anywhere in its tree**
(`find … -iname '*license*' -o -iname '*copying*' -o -iname '*notice*'`
returns nothing). As shipped, none of the attribution/license-text
obligations of the components below are satisfied by the package.

## 1. CAD kernel

| Component | Files | Upstream license | Status |
|---|---|---|---|
| OCCT 7.9.0 kernel | 70 × `TK*.dll` | **LGPL-2.1 with Open CASCADE Exception 1.0** (SPDX: `LGPL-2.1-only` + exception) | Verified upstream (dev.opencascade.org). The exception permits linking proprietary application code without GPL contamination of the app. Obligations: ship OCCT's license + exception text, allow relinking/substitution of the kernel libraries. **License text not included in the package.** |

## 2. The .NET binding itself

| Component | Files | Upstream license | Status |
|---|---|---|---|
| Occt.NET 7.9.0 (TianTeng) | `Occt.NET.dll`, `TxLib.dll`, `TxOcct.dll` | **NONE DECLARED** | **UNVERIFIED — primary blocker.** The `.nuspec` declares no license; the NuGet page lists none; no license file in the package. The wrapper is a C++/CLI derivative of OCCT (itself LGPL-2.1+exception), which raises its own question of what the author had the right to relicense. Additionally the DLL contains a `TX.LicenseFile.CheckSignature` licensing gate whose terms are undocumented. Redistribution rights must be clarified with the author before any product distribution. |

## 3. Each native dependency (third-party DLLs)

| Component | Files | Upstream license | Status |
|---|---|---|---|
| FreeImage | `FreeImage.dll` | **Dual-licensed: GPLv2 OR GPLv3 OR FreeImage Public License (FIPL)** — verified at freeimage.sourceforge.net/license.html. The FIPL explicitly permits commercial use with obligations (ship the chosen license text + an acknowledgment in About/manual). | **NOT "GPLv3-only"** (corrected). Which of the three options applies to this binary is **unmarked → UNVERIFIED**. Commercial redistribution is plausible via FIPL but must be confirmed against the actual binary provenance and obligations must be met. |
| Qt 5 | `Qt5Core.dll`, `Qt5Gui.dll`, `Qt5Widgets.dll` | Qt 5 is dual: **commercial OR LGPLv3** (some Qt modules GPLv3-only) — verified at doc.qt.io | Whether this build is a commercial or LGPLv3 build is **UNVERIFIED**. LGPLv3 path imposes dynamic-linking/relinking + source-offer obligations. |
| FFmpeg | `avcodec-58.dll`, `avdevice-58.dll`, `avfilter-7.dll`, `avformat-58.dll`, `avutil-56.dll`, `postproc-55.dll`, `swresample-3.dll`, `swscale-5.dll` | **LGPL-2.1+ by default; becomes GPL v2+ if configured with `--enable-gpl`** — verified at ffmpeg.org/legal.html | The build configuration of these binaries is unknown → **UNVERIFIED whether the GPL applies**. If it does, it would be the most restrictive component in the tree. |
| FreeType | `freetype.dll` | Dual: **FTL (BSD-style) OR GPL** | Binary's chosen option **unmarked → UNVERIFIED**. |
| Intel oneTBB | `tbb12.dll`, `tbbbind_2_5.dll`, `tbbmalloc.dll`, `tbbmalloc_proxy.dll` | **Apache-2.0** (oneTBB lineage; note the older "TBB" was GPLv3+exception — the `tbb12` name indicates oneTBB) | Upstream license verified; exact binary version/build unmarked. Low risk. |
| Microsoft VC++ runtime | `msvcp140.dll`, `msvcp140_1.dll`, `vcruntime140.dll`, `vcruntime140_1.dll` | Microsoft Visual C++ Redistributable — redistribution permitted **under Microsoft's redistributable terms** | Subject to MS software license terms (verify the exact redistributable package terms before shipping). |
| Tcl/Tk | `tcl86t.dll`, `tk86t.dll` | Tcl/Tk BSD-style license terms | Upstream verified; binary unmarked. Low risk. |
| OpenVR | `openvr_api.dll` | OpenVR (Valve) — BSD-3-Clause | Upstream verified; binary unmarked. Low risk. |
| libpng | `libpng16.dll` | libpng license (BSD-like) | Low risk. |
| zlib | `zlib.dll`, `zlib1.dll` | zlib license (permissive) | Low risk. |
| bzip2 | `libbz2.dll` | bzip2 license (BSD-like) | Low risk. |
| ANGLE (ES2) | `libGLESv2.dll` | ANGLE — BSD-3-Clause (as used by Qt builds) | Which build/unmarked → UNVERIFIED (low risk if upstream ANGLE). |

## 4. Open questions (must be resolved before distribution)

1. **Occt.NET/Tx wrapper license** — ask the author (TianTeng) for an
   explicit license, and how they reconcile it with OCCT's LGPL-2.1+
   exception as a derivative work. Also: terms of the
   `TX.LicenseFile.CheckSignature` gate.
2. **FreeImage binary provenance** — which of GPL/FIPL the shipped DLL
   was released under; if FIPL, its text + acknowledgment obligations.
3. **Qt5 build flavor** — commercial vs LGPLv3; if LGPLv3, relinking and
   source-offer obligations apply.
4. **FFmpeg build flags** — `--enable-gpl` or not (license file provided
   with the binaries; ffmpeg.org compliance checklist requires shipping
   the configure line).
5. **Package redistribution hygiene** — all of the above ship without any
   license texts; a redistribution build must include them regardless.

Possible mitigation to discuss with the owner: most of the Qt5/FreeImage/
FFmpeg/Tcl/OpenVR/ANGLE DLLs relate to OCCT's optional visualization and
image/codec layers (Qt/FreeImage/ffmpeg) — a nesting application that
uses only OCCT's modeling + STEP/IGES data exchange may not need to
redistribute them at all (surgical pruning; must be validated by loading
the real feature set). The `TK*` kernel + MSVC runtime + possibly TBB
would remain.

## Provenance of this inventory

- Package file listing and the absence of license texts: verified locally
  in `~/.nuget/packages/occt.net/7.9.0` on 2026-09-26.
- FreeImage dual license: freeimage.sourceforge.net/license.html (2026-09-26).
- FFmpeg license behavior: ffmpeg.org/legal.html + FFmpeg LICENSE.md (2026-09-26).
- Qt licensing: doc.qt.io licensing pages (2026-09-26).
- OCCT LGPL-2.1 + exception: verified earlier in Phase-0 (report §6).
