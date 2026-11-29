using System.Globalization;

#if NETCOREAPP2_1_OR_GREATER && !NETCOREAPP3_0_OR_GREATER || NETSTANDARD2_1_OR_GREATER
using System.Diagnostics;
#endif

namespace System;

internal static class NumberExtensions
{
    public static string ToShortestRoundtripString(this double value)
    {
        // NOTE: The "R" format specifier produces the shortest digit sequence that round-trips only starting with .NET Core 3.0
        // (except for some versions of .NET 8-10, which contain a regression: https://github.com/dotnet/runtime/issues/135582).
        // On older frameworks, its implementation is buggy, and there's no built-in way to get the shortest round-trip
        // digit sequence. We can implement a workaround using the portable "G" format specifier.
        // See also: https://devblogs.microsoft.com/dotnet/floating-point-parsing-and-formatting-improvements-in-net-core-3-0

#if NETCOREAPP3_0_OR_GREATER
        return value.ToString("R", CultureInfo.InvariantCulture);
#else
        if (value == 0) // necessary to preserve -0 (negative zero)
        {
            return BitConverter.DoubleToInt64Bits(value) >= 0 ? "0" : "-0";
        }

#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
        // Worst case for "G17" format:
        // 1 (sign) + 1 (integer part) + 1 (decimal point) + 16 (fractional part) + 1 ('E') + 1 (exponent sign) + 3 (exponent digits) = 24
        Span<char> buffer = stackalloc char[24];
        Span<char> formatChars = stackalloc char[3];
#endif

        // For normal values, it's enough to start at 15 significant digits, but subnormal values may
        // round-trip with far fewer digits, so the search starts at 1 significant digit for those.

        for (var precision = Math.Abs(value) >= 2.2250738585072014e-308 ? 15 : 1; ; precision++)
        {
#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
            formatChars[0] = 'G';
            var success = precision.TryFormat(formatChars.Slice(1), out var charsWritten, provider: CultureInfo.InvariantCulture);
            Debug.Assert(success);
            success = value.TryFormat(buffer, out charsWritten, formatChars.Slice(0, charsWritten + 1), CultureInfo.InvariantCulture);
            Debug.Assert(success);
            var s = buffer.Slice(0, charsWritten);
#else
            var s = value.ToString("G" + precision.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
#endif

            const NumberStyles floatNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
            // TryParse is necessary because .NET Framework throws OverflowException when the rounded digits exceed the range.
            if (precision == 17 || (double.TryParse(s, floatNumberStyles, CultureInfo.InvariantCulture, out var parsed) && parsed == value))
            {
                return s.ToString();
            }
        }
#endif
    }
}
