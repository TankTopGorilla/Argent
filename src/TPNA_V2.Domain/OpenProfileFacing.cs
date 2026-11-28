namespace TPNA_V2.Domain;

/// <summary>The open-section families the stock orientation rule supports.</summary>
public enum OpenProfileFamily
{
    /// <summary>A C-channel / UNP: one web, two flanges, one mouth.</summary>
    Channel = 0,

    /// <summary>An L-profile: two legs, one open corner. No web.</summary>
    Angle = 1,

    /// <summary>An I-beam / H-beam (IPE / HEA / HEB): two opposite flanges, one centered web, two mouths.</summary>
    IBeam = 2,
}

/// <summary>
/// PHASE 4 — the ONE rule that orients an OPEN profile in the stock frame.
///
/// <para><b>Why an open profile needs its own rule.</b> A closed tube is oriented by its THIN
/// (minimum-support-width) direction, and that scalar does not exist for an open section: the
/// outline's area centroid lies in the mouth cavity / the notch, i.e. OUTSIDE the steel, so a support
/// ray finds no boundary and there is no width profile at all (measured on both real fixtures: 0
/// samples, not 360). An open profile is oriented by its <b>facing</b> instead, and the facing is a
/// fact about the outline's own minimum-area frame — which the recognition reader measures and, before
/// this phase, discarded.</para>
///
/// <para><b>The rule is LOCKED (D1, 2026-11-14), never inferred per part.</b> The user's words:
/// <i>"Imagine it like real U and make the up face the bottom one."</i></para>
/// <list type="bullet">
/// <item><b>Channel:</b> the web is UP, the open face points DOWN.</item>
/// <item><b>Angle:</b> the leg that runs along the outline's long axis lies FLAT (its outer face is the
/// bottom face) and the open corner faces UP. On the equal-leg fixture in this repo both legs measure
/// 110.000, so "long leg horizontal" selects neither leg; laying the long-axis leg flat is the
/// decidable form of the same rule and IS the long leg on an unequal-leg angle, whose long extent is
/// the long leg's length.</item>
/// </list>
///
/// <para><b>The frame rotation is an INPUT, never an assumption.</b> The occupancies live in the
/// outline's minimum-area frame, so which physical side carries the web/mouth depends on where that
/// frame sits inside the section's (u, v) basis. Measured on the real fixtures, the frame's long axis
/// is at 0° on all four channels but at 0° / 90° / −90° / 90° on the four angles — four poses of the
/// SAME profile. A rule with a constant angle would orient one of them and roll the other three.</para>
///
/// <para><b>Pure arithmetic on purpose.</b> No CAD type, no tolerance from the product, no state: the
/// rule is exercisable without a kernel, and the exporter feeds it only measured facts. The unit
/// tolerance below is a numerical-identity check on a unit vector, not a product tolerance.</para>
///
/// <para><b>Refuse, never guess.</b> An occupancy that matches neither arm returns false with a reason
/// naming the measured occupancy and both expected patterns. A non-finite occupancy, a frame axis that
/// is not a unit vector, or an unknown family is refused the same way: an arbitrary orientation would
/// be a part the shop cuts wrongly, which is worse than a named refusal.</para>
/// </summary>
public static class OpenProfileFacingRule
{
    /// <summary>How far a frame axis may be from unit length before the rotation is rejected.</summary>
    private const double UnitLengthTolerance = 1e-9;

    /// <summary>
    /// A side counts as FULL at or above this outline coverage — the recognition reader's own
    /// <c>OccupancyFullFraction</c>, restated here because the domain may not reference the geometry
    /// slice. A test holds the two equal, so this is a shared number, not a second convention.
    /// </summary>
    public const double FullFraction = 0.98;

    /// <summary>
    /// A side counts as BARE (a mouth / an inner face) at or below this outline coverage — the
    /// reader's <c>OccupancyBareFraction</c>. The real channel's bare side measures 0.0456 and the
    /// angle's 0.0273 (the fillet toes), so a tighter bound would misread both fixtures.
    /// </summary>
    public const double BareFraction = 0.10;

    /// <summary>
    /// Maximum outline coverage of an I-beam / H-beam mouth side. Unlike a tapered C-channel whose
    /// flange toes are chamfered down to ~0.05 of the mouth, a parallel-flange I-beam has two full-
    /// thickness flange edges lying on each mouth side (<c>2 * tf / H</c>: 0.1667 on HE100A, 0.2000 on
    /// HE100B, up to ~0.44 on jumbo HD columns). Half-side coverage separates every real rolled I/H
    /// beam from a shallow notch or closed side while staying far below <see cref="FullFraction"/>.
    /// </summary>
    public const double IBeamMouthMaxFraction = 0.50;

    /// <summary>
    /// The orientation of an open section, as the thin-direction angle <c>StockFrameBuilder.Build</c>
    /// already consumes: the direction that must map to the stock's <b>+Z</b>, expressed as
    /// <c>cos(angle)·u + sin(angle)·v</c> in the section's own (u, v) basis.
    /// </summary>
    /// <param name="family">The open section's family.</param>
    /// <param name="longAxisU">The outline frame's long axis, U component inside (u, v).</param>
    /// <param name="longAxisV">The same axis, V component. Must be a unit vector; the frame's SHORT axis
    /// is then <c>(−longAxisV, longAxisU)</c>, the reader's own convention.</param>
    /// <param name="occupancyAtShortPlus">Outline coverage of the side sitting at Short = +half. That
    /// side runs ALONG the long axis, so it is the web (or the bare mouth) of a channel, and the outer
    /// face of the leg that runs along the long axis of an angle.</param>
    /// <param name="occupancyAtShortMinus">The same side at Short = −half.</param>
    /// <param name="occupancyAtLongPlus">Outline coverage of the side sitting at Long = +half. That side
    /// runs along the SHORT axis: a flange face on a channel, the second leg's outer face on an angle.</param>
    /// <param name="occupancyAtLongMinus">The same side at Long = −half.</param>
    /// <param name="thinDirectionAngleDeg">The angle to hand <c>StockFrameBuilder.Build</c>, in degrees.
    /// Zero when the method returns false — never a fabricated orientation.</param>
    /// <param name="failure">Why the profile could not be oriented, in words a machinist can act on.</param>
    /// <returns>True when the measured occupancy matches one of the two locked rules.</returns>
    public static bool TryThinDirectionAngleDeg(
        OpenProfileFamily family,
        double longAxisU,
        double longAxisV,
        double occupancyAtShortPlus,
        double occupancyAtShortMinus,
        double occupancyAtLongPlus,
        double occupancyAtLongMinus,
        out double thinDirectionAngleDeg,
        out string? failure)
    {
        thinDirectionAngleDeg = 0;
        failure = null;

        if (!double.IsFinite(longAxisU) || !double.IsFinite(longAxisV))
        {
            failure = Inv($"the outline frame's long axis is not finite ({longAxisU:R}, {longAxisV:R}), so no rotation can be derived from it");
            return false;
        }

        double axisLength = Math.Sqrt((longAxisU * longAxisU) + (longAxisV * longAxisV));
        if (Math.Abs(axisLength - 1.0) > UnitLengthTolerance)
        {
            failure = Inv($"the outline frame's long axis ({longAxisU:R}, {longAxisV:R}) is not a unit vector (length {axisLength:R}): it is not a rotation of the section basis");
            return false;
        }

        if (!double.IsFinite(occupancyAtShortPlus) || !double.IsFinite(occupancyAtShortMinus) ||
            !double.IsFinite(occupancyAtLongPlus) || !double.IsFinite(occupancyAtLongMinus))
        {
            failure = "a side occupancy is not finite (short+=" + Show(occupancyAtShortPlus) +
                      ", short-=" + Show(occupancyAtShortMinus) +
                      ", long+=" + Show(occupancyAtLongPlus) +
                      ", long-=" + Show(occupancyAtLongMinus) +
                      "), so this outline was never measured in its own frame";
            return false;
        }

        bool fullShortPlus = occupancyAtShortPlus >= FullFraction;
        bool fullShortMinus = occupancyAtShortMinus >= FullFraction;
        bool bareShortPlus = occupancyAtShortPlus <= BareFraction;
        bool bareShortMinus = occupancyAtShortMinus <= BareFraction;
        bool fullLongPlus = occupancyAtLongPlus >= FullFraction;
        bool fullLongMinus = occupancyAtLongMinus >= FullFraction;
        bool bareLongPlus = occupancyAtLongPlus <= BareFraction;
        bool bareLongMinus = occupancyAtLongMinus <= BareFraction;

        int full = (fullShortPlus ? 1 : 0) + (fullShortMinus ? 1 : 0) +
                   (fullLongPlus ? 1 : 0) + (fullLongMinus ? 1 : 0);

        // The frame's SHORT axis inside (u, v) — the same handedness the reader builds its ring with.
        double shortU = -longAxisV;
        double shortV = longAxisU;

        switch (family)
        {
            // ---- CHANNEL — three full sides: one of the two SHORT-side faces is the full web and the
            // other is a BARE mouth; both LONG sides are full flanges.
            // LOCKED RULE: the web's outward normal maps to +Z, so the open face points at −Z.
            case OpenProfileFamily.Channel:
            {
                bool oneFullShortSide = fullShortPlus ^ fullShortMinus;
                bool aBareShortSide = bareShortPlus || bareShortMinus;
                if (full != 3 || !oneFullShortSide || !aBareShortSide || !fullLongPlus || !fullLongMinus)
                {
                    failure = Refusal(family, occupancyAtShortPlus, occupancyAtShortMinus,
                        occupancyAtLongPlus, occupancyAtLongMinus, full,
                        "a channel is three full sides of the outline's own rectangle and one BARE " +
                        "mouth: both flange sides full, exactly one of the two web/mouth sides full " +
                        "and the other bare");
                    return false;
                }

                int webSign = fullShortPlus ? +1 : -1;   // the web is the full side; the mouth is the bare one
                // thin = webSign * short  =>  the web's outward normal is the stock's +Z.
                double thinU = webSign * shortU;
                double thinV = webSign * shortV;
                thinDirectionAngleDeg = Degrees(Math.Atan2(thinV, thinU));
                return true;
            }

            // ---- ANGLE — two ADJACENT full sides (one on a short side, one on a long side) with the
            // opposite two bare.
            // LOCKED RULE: the leg that runs along the LONG axis lies FLAT (its outward face becomes
            // the stock's −Z), so the open corner points UP (+Z).
            case OpenProfileFamily.Angle:
            {
                bool oneFullShortSide = fullShortPlus ^ fullShortMinus;
                bool oneFullLongSide = fullLongPlus ^ fullLongMinus;
                bool otherShortBare = fullShortPlus ? bareShortMinus : bareShortPlus;
                bool otherLongBare = fullLongPlus ? bareLongMinus : bareLongPlus;

                if (full != 2 || !oneFullShortSide || !oneFullLongSide || !otherShortBare || !otherLongBare)
                {
                    failure = Refusal(family, occupancyAtShortPlus, occupancyAtShortMinus,
                        occupancyAtLongPlus, occupancyAtLongMinus, full,
                        "an angle is two ADJACENT full sides with the two opposite sides bare: one " +
                        "leg's outer face full on a web/mouth side, the other leg's full on a flange " +
                        "side, and both inner faces bare");
                    return false;
                }

                int flatLegSign = fullShortPlus ? +1 : -1;   // outward normal of the leg laid flat
                // thin = -flatLegSign * short  =>  that leg's outward face is the stock's −Z (bottom).
                double thinU = -flatLegSign * shortU;
                double thinV = -flatLegSign * shortV;
                thinDirectionAngleDeg = Degrees(Math.Atan2(thinV, thinU));
                return true;
            }

            // ---- I-BEAM / H-BEAM — two OPPOSITE full flange sides with the two perpendicular mouth
            // sides open (covered only by the two flange outer edges, <= IBeamMouthMaxFraction).
            // LOCKED RULE: the flanges sit horizontally as the top (+Z) and bottom (−Z) faces with the
            // web vertical along Z and the two mouths opening along ±Y. Handles both narrow-flange
            // profiles (IPE, H > B, flanges on long+/long−) and wide-flange profiles (HEA/HEB, B >= H,
            // flanges on short+/short−).
            case OpenProfileFamily.IBeam:
            {
                bool flangesAlongLong =
                    fullShortPlus && fullShortMinus &&
                    occupancyAtLongPlus <= IBeamMouthMaxFraction &&
                    occupancyAtLongMinus <= IBeamMouthMaxFraction;
                bool flangesAlongShort =
                    fullLongPlus && fullLongMinus &&
                    occupancyAtShortPlus <= IBeamMouthMaxFraction &&
                    occupancyAtShortMinus <= IBeamMouthMaxFraction;

                if (full != 2 || !(flangesAlongLong ^ flangesAlongShort))
                {
                    failure = Refusal(family, occupancyAtShortPlus, occupancyAtShortMinus,
                        occupancyAtLongPlus, occupancyAtLongMinus, full,
                        "an I-beam is two OPPOSITE full flange sides with the two perpendicular mouth " +
                        "sides open (<= 0.50 coverage)");
                    return false;
                }

                // Flange normals map to ±Z (top/bottom flanges horizontal, web vertical along Z).
                double thinU = flangesAlongLong ? shortU : longAxisU;
                double thinV = flangesAlongLong ? shortV : longAxisV;
                thinDirectionAngleDeg = Degrees(Math.Atan2(thinV, thinU));
                return true;
            }

            default:
                failure = Inv($"open-profile family '{family}' has no facing rule: only {OpenProfileFamily.Channel}, {OpenProfileFamily.Angle} and {OpenProfileFamily.IBeam} are supported, so no orientation is issued");
                return false;
        }

        // The refusal text names the measured occupancy and supported patterns, so the shape that
        // was refused is visible without a debugger and the reader sees what would have been accepted.
        string Refusal(
            OpenProfileFamily refusedFamily,
            double shortPlus, double shortMinus, double longPlus, double longMinus, int fullCount,
            string expected)
        {
            string asked = refusedFamily switch
            {
                OpenProfileFamily.Channel => "channel",
                OpenProfileFamily.Angle => "angle",
                OpenProfileFamily.IBeam => "I-beam",
                _ => refusedFamily.ToString(),
            };
            return Inv($"side occupancy [short+={shortPlus:F4} short-={shortMinus:F4} long+={longPlus:F4} long-={longMinus:F4}] has {fullCount} full side(s), which is not the {asked} pattern asked for: {expected}. Neither supported open profile matches: a channel is three full sides plus one BARE mouth, an angle is two ADJACENT full sides with the two opposite sides bare, and an I-beam is two OPPOSITE full flange sides with two open mouths. No orientation is issued - an unsupported profile is refused by name rather than exported in an arbitrary orientation");
        }
    }

    /// <summary>Culture-invariant formatting of an interpolated string.</summary>
    private static string Inv(FormattableString text) => text.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Degrees from radians, in the range <c>StockFrameBuilder</c> accepts (<c>atan2</c>'s).</summary>
    private static double Degrees(double radians) => radians * 180.0 / Math.PI;

    private static string Show(double value) =>
        double.IsFinite(value)
            ? value.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)
            : "NaN";
}
