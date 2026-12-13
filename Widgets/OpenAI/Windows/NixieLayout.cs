using System;
using System.Collections.Generic;

// Shared with the Windows PowerShell build step. Keep this file compatible with its C# compiler.
namespace OpenAIUsage.Windows
{
    internal static class NixieLayout
    {
        // Cell 13 in the amber sheet is the same glass envelope with no lit cathode.
        internal const string Amber = "0123456789.\u00D7, ";

        internal static IEnumerable<int> Densities()
        {
            for (int scale = 60; scale <= 500; scale += scale < 200 ? 5 : 25)
                yield return scale;
        }

        internal static int PriceWidth(int density) { return (int)Math.Round(27 * density / 100.0); }
        internal static int Height(int density) { return (int)Math.Round(37 * density / 100.0); }
    }
}
