using System.Runtime.CompilerServices;
using Acornima.Ast;

namespace Acornima;

public struct Variable
{
    internal int _hashCode;
    internal int _next; // 0-based index of next entry in chain; -1 means end of chain
    internal Identifier _identifier;

    public readonly Identifier Identifer { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _identifier; }
}
