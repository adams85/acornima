using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Acornima.Ast;
using Acornima.Helpers;

namespace Acornima;

// https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/scope.js > `class Scope`

/// <summary>
/// Stores variable scope information.
/// </summary>
/// <remarks>
/// Scopes are created for exactly the following types of AST nodes:
/// <list type="bullet">
/// <item><see cref="Program"/></item>
/// <item><see cref="IFunction"/> (be aware that no separate scopes are created for the parameter list and the body of the function, see also <seealso cref="VarParamCount"/>)</item>
/// <item><see cref="IClass"/></item>
/// <item><see cref="StaticBlock"/></item>
/// <item><see cref="NestedBlockStatement"/></item>
/// <item><see cref="CatchClause"/> (be aware that no separate scopes are created for the parameter list and the body of the catch clause, see also <seealso cref="LexicalParamCount"/>)</item>
/// <item><see cref="ForStatement"/>, <see cref="ForInStatement"/>, <see cref="ForOfStatement"/> (a separate scope is created for the initialization part of the statement)</item>
/// <item><see cref="SwitchStatement"/> (a scope is created for the body of the statement; be aware that the discriminant expression is not part of this scope)</item>
/// </list>
/// </remarks>
public struct Scope
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlyRef<Scope> GetScopeRef(ArrayList<Scope> scopeStack, int index)
    {
#if NETSTANDARD2_1_OR_GREATER || NETCOREAPP2_1_OR_GREATER
        return new ReadOnlyRef<Scope>(ref scopeStack.GetItemRef(index));
#else
        return new ReadOnlyRef<Scope>(scopeStack.AsReadOnlySpan(), index);
#endif
    }

    internal int _id;
    internal ScopeFlags _flags;
    internal int _currentVarScopeIndex;
    internal int _currentThisScopeIndex;
    internal VariableSet _var;
    internal VariableSet _lexical;
    internal VariableSet _functions;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Reset(int id, ScopeFlags flags, int currentVarScopeIndex, int currentThisScopeIndex)
    {
        _id = id;
        _flags = flags;
        _currentVarScopeIndex = currentVarScopeIndex;
        _currentThisScopeIndex = currentThisScopeIndex;
        _var.Reset();
        _lexical.Reset();
        _functions.Reset();
    }

    /// <remarks>
    /// It is guaranteed that <see cref="Id"/> values are assigned sequentially, starting with zero (assigned to the root scope).
    /// </remarks>
    public readonly int Id { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _id; }

    public readonly int CurrentVarScopeIndex { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _currentVarScopeIndex; }

    public readonly int CurrentThisScopeIndex { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _currentThisScopeIndex; }

    /// <summary>
    /// A list of var-declared variables in the current lexical scope. In the case of function scopes, also includes parameters (listed at the beginning of the span).
    /// </summary>
    /// <remarks>
    /// Variables declared in a nested statement block are hoisted, meaning that the variable identifier will be included in the <see cref="VarVariables"/> span of
    /// the parent scopes, up to the root var scope (i.e. the scope introduced by the closest <see cref="Program"/>, <see cref="IFunction"/> or <see cref="StaticBlock"/> node).
    /// </remarks>
    public readonly ReadOnlySpan<Variable> VarVariables { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _var.AsReadOnlySpan(); }

    /// <summary>
    /// The number of parameter names at the beginning of the <see cref="VarVariables"/> span.
    /// </summary>
    public readonly int VarParamCount { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _var.ParamCount; }

    /// <summary>
    /// A list of lexically-declared variables in the current lexical scope. In the case of catch clause scopes, also includes parameters (listed at the beginning of the span).
    /// </summary>
    public readonly ReadOnlySpan<Variable> LexicalVariables { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _lexical.AsReadOnlySpan(); }

    /// <summary>
    /// The number of parameter names at the beginning of the <see cref="LexicalVariables"/> span.
    /// </summary>
    public readonly int LexicalParamCount { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _lexical.ParamCount; }

    /// <summary>
    /// A list of lexically-declared <see cref="FunctionDeclaration"/>s in the current lexical scope.
    /// </summary>
    /// <remarks>
    /// Functions declared in a nested statement block are not hoisted, meaning that the function identifiers will not be included in the <see cref="Functions"/> span of
    /// the parent scopes. (This is relevant only in non-strict contexts as strict mode prevents functions from being hoisted out of the scope in they are declared.)
    /// </remarks>
    public readonly ReadOnlySpan<Variable> Functions { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _functions.AsReadOnlySpan(); }
}
