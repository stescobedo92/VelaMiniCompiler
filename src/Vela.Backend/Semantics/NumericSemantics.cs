using Vela.Core.Diagnostics;
using Vela.Core.Source;

namespace Vela.Backend.Semantics;

/// <summary>Common conversion rules. Assignment widening and mixed arithmetic are distinct.</summary>
internal static class NumericSemantics
{
    internal static bool CanWiden(string from, string to) => (from, to) switch
    {
        ("Int" or "UInt", "Long" or "Float" or "Double" or "Decimal") => true,
        ("Long", "Float" or "Double" or "Decimal") => true,
        ("Float", "Double") => true,
        _ => false
    };

    internal static VelaType Promote(DiagnosticBag diagnostics, VelaType left, VelaType right, TextSpan span)
    {
        if (!left.IsNumeric || !right.IsNumeric)
        {
            return VelaType.Unknown;
        }

        if (left.IsSameAs(right))
        {
            return left;
        }

        if (left.IsSameAs(VelaType.Decimal) || right.IsSameAs(VelaType.Decimal))
        {
            if (left.IsSameAs(VelaType.Float) || left.IsSameAs(VelaType.Double) || right.IsSameAs(VelaType.Float) || right.IsSameAs(VelaType.Double))
            {
                diagnostics.ReportError("VEL3002", span, "Decimal values cannot be combined with Float or Double values.", "Convert both operands explicitly to Decimal or to the same binary floating-point type.");
                return VelaType.Unknown;
            }

            return VelaType.Decimal;
        }

        if (left.IsSameAs(VelaType.Double) || right.IsSameAs(VelaType.Double))
        {
            return VelaType.Double;
        }

        if (left.IsSameAs(VelaType.Float) || right.IsSameAs(VelaType.Float))
        {
            return VelaType.Float;
        }

        if (left.IsSameAs(VelaType.Long) || right.IsSameAs(VelaType.Long))
        {
            if (left.IsSameAs(VelaType.UInt) || right.IsSameAs(VelaType.UInt))
            {
                diagnostics.ReportError("VEL3002", span, "UInt values cannot be combined implicitly with signed integer values.", "Convert one operand explicitly before performing arithmetic.");
                return VelaType.Unknown;
            }

            return VelaType.Long;
        }

        if (left.IsSameAs(VelaType.UInt) || right.IsSameAs(VelaType.UInt))
        {
            diagnostics.ReportError("VEL3002", span, "UInt values cannot be combined implicitly with Int values.", "Convert one operand explicitly before performing arithmetic.");
            return VelaType.Unknown;
        }

        return VelaType.Int;
    }
}
