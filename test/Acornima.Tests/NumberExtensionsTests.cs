using System;
using System.Globalization;
using TUnit.Core;
using Xunit;

namespace Acornima.Tests;

public class NumberExtensionsTests
{
    [Test]
    // Zero values
    [Arguments(0.0, "0")]
    [Arguments(0.0, "-0", true)]
    // Regular decimals
    [Arguments(1.0, "1")]
    [Arguments(-1.0, "-1")]
    [Arguments(0.1, "0.1")]
    [Arguments(-0.1, "-0.1")]
    [Arguments(0.1 + 0.2, "0.30000000000000004")]
    [Arguments(1.5, "1.5")]
    [Arguments(3.141592653589793, "3.141592653589793")]
    [Arguments(0.3000000000000009, "0.3000000000000009")]
    [Arguments(0.87090686143883822, "0.8709068614388382")]
    [Arguments(0.87090686143883822, "0.8709068614388382")]
    // Integers / large numbers
#if NET6_0_OR_GREATER
    [Arguments(1e15, "1000000000000000")]
#else
    [Arguments(1e15, "1E+15")] // "G15" seems to have a different threshold
#endif
    [Arguments(1.0e+100, "1E+100")]
    // Small numbers
    [Arguments(2.2250738585072014e-308, "2.2250738585072014E-308")]
    [Arguments(double.Epsilon, "5E-324")]
    [Arguments(-1.4681480238887838e-6, "-1.4681480238887838E-06")]
    // Scientific-notation boundaries
    [Arguments(0.999999999999999e-6, "9.99999999999999E-07")]
    [Arguments(-0.999999999999999e-6, "-9.99999999999999E-07")]
    [Arguments(0.9999999999999999e-6, "1E-06")]
    [Arguments(-0.9999999999999999e-6, "-1E-06")]
    [Arguments(0.9999999999999999e21, "9.999999999999999E+20")]
    [Arguments(-0.9999999999999999e21, "-9.999999999999999E+20")]
    [Arguments(1e21, "1E+21")]
    [Arguments(-1e21, "-1E+21")]
    [Arguments(123456789012345680000.0, "1.2345678901234568E+20")]
    [Arguments(1e-7, "1E-07")]
    [Arguments(-1.5e-7, "-1.5E-07")]
    [Arguments(-0.000001, "-1E-06")]
    [Arguments(1.2345e25, "1.2345E+25")]
    [Arguments(100.0, "100")]
    [Arguments(0.99999999999999999e21, "1E+21")]
    [Arguments(-0.99999999999999999e21, "-1E+21")]
    // Rounding edge cases
    [Arguments(1.000000000000000056e-01, "0.1")]
    [Arguments(-1.000000000000000056e-01, "-0.1")]
    [Arguments(1.199999999999999956e+00, "1.2")]
    [Arguments(-1.199999999999999956e+00, "-1.2")]
    [Arguments(1.229999999999999982e+00, "1.23")]
    [Arguments(-1.229999999999999982e+00, "-1.23")]
    [Arguments(1.233999999999999986e+00, "1.234")]
    [Arguments(-1.233999999999999986e+00, "-1.234")]
    [Arguments(1.234499999999999931e+00, "1.2345")]
    [Arguments(-1.234499999999999931e+00, "-1.2345")]
    [Arguments(1.002000000000000028e+02, "100.2")]
    [Arguments(-1.002000000000000028e+02, "-100.2")]
    [Arguments(1.030000000000000000e+05, "103000")]
    [Arguments(-1.030000000000000000e+05, "-103000")]
    [Arguments(1.003001000000000005e+02, "100.3001")]
    [Arguments(-1.003001000000000005e+02, "-100.3001")]
    // Extremes
    [Arguments(double.MaxValue, "1.7976931348623157E+308")]
    [Arguments(double.MinValue, "-1.7976931348623157E+308")]
    // Round-trip sensitive values
#if NETFRAMEWORK || !NETCOREAPP3_1_OR_GREATER
    [Arguments(0.6822871999174, "0.6822871999173999")]
#else
    [Arguments(0.6822871999174, "0.6822871999174")]
#endif
#if NETFRAMEWORK
    [Arguments(2.9802322387695312e-8, "2.9802322387695313E-08")]
#elif NET9_0
    [Arguments(2.9802322387695312e-8, "2.980232238769531E-08", false, false)] // .NET 9, early .NET 10 regression (https://github.com/dotnet/runtime/issues/135582)
#else
    [Arguments(2.9802322387695312e-8, "2.9802322387695312E-08")]
#endif
    // Special values
    [Arguments(double.NaN, "NaN")]
    [Arguments(double.PositiveInfinity, "Infinity")]
    [Arguments(double.NegativeInfinity, "-Infinity")]
    public void ToShortestRoundtripString_Double_ProducesRoundtrippableStrings(double value, string expectedResult, bool negate = false, bool roundtrips = true)
    {
        if (negate)
        {
            value = -value;
        }

        var actualResult = value.ToShortestRoundtripString();

        Assert.Equal(expectedResult, actualResult);

        if (roundtrips)
        {
            var parsedValue = double.Parse(actualResult, CultureInfo.InvariantCulture);

            Assert.Equal(value, parsedValue);
        }
    }
}
