# Third-party notices

TPNA_V2 itself is MIT-licensed (see `LICENSE`). This file records the
third-party components that the **OcctSharp branch** builds and distributes.

## CAD kernel and .NET binding

| Component | Version | License | Role |
|---|---|---|---|
| [OcctSharp](https://github.com/yoi102/OcctSharp) | 8.0.1-preview.85 | MIT | Managed .NET wrapper used by `TPNA_V2.Geometry` |
| [OcctSharp.Native](https://www.nuget.org/packages/OcctSharp.Native.win-x64) | 8.0.1-preview.85 | OCCT + bundled notices | Native OCCT 8.0.1 binaries and dependencies |
| [Open CASCADE Technology](https://dev.opencascade.org/) | 8.0.1 | LGPL-2.1 with Open CASCADE Exception 1.0 | B-rep kernel (read/measure/boolean/STEP) |

OCCT is linked as separate DLLs under `worker/occt/`; it is not statically
linked into TPNA_V2 code. The OCCT exception permits linking this application
without applying the LGPL to TPNA_V2's own source. Redistributors must keep
the OCCT licence and exception text with the binaries and must not prevent
replacement of the OCCT DLLs.

The native package also carries Qt 5, FFmpeg, FreeImage, FreeType, oneTBB,
jemalloc and OpenVR binaries. Their notices and licence texts are shipped in
the package's `licenses/` directory. `tools/publish-desktop.sh` copies that
whole directory to `<publish>/worker/licenses/`, and copies the OcctSharp
wrapper's MIT `LICENSE` there as `OcctSharp-LICENSE.txt`. A published folder
is therefore self-describing; do not redistribute it without that directory.

## Not in this branch

`Occt.NET` 7.9 (TianTeng) was used on `master` and is **not** referenced or
shipped by this branch. Its package declared no licence and contained no
notice files; the detailed record is in `docs/TPNA_V2_License_Inventory.md`.
The migration to OcctSharp exists so the project can be released without that
unlicensed dependency.

## No legal advice

This inventory is a technical record, not legal advice. Anyone redistributing
a build is responsible for the obligations of the licences above.
