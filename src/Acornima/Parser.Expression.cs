using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using Acornima.Ast;
using Acornima.Helpers;

namespace Acornima;

using static SyntaxErrorMessages;
using static Unsafe;

// https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js

// A recursive descent parser operates by defining functions for all
// syntactic elements, and recursively calling those, each function
// advancing the input stream and returning an AST node. Precedence
// of constructs (for example, the fact that `!x[1]` means `!(x[1])`
// instead of `(!x)[1]` is handled by the fact that the parser
// function that parses unary prefix operators is called first, and
// in turn calls the function that parses `[]` subscripts — that
// way, it'll receive the node for `x[1]` already parsed, and wraps
// *that* in the unary operator node.
//
// Acorn uses an [operator precedence parser][opp] to handle binary
// operator precedence, because it is much more compact than using
// the technique outlined above, which uses different, nesting
// functions to specify precedence, for all of the ten binary
// precedence levels that JavaScript defines.
//
// [opp]: http://en.wikipedia.org/wiki/Operator-precedence_parser

public partial class Parser
{
    // Check if property name clashes with already added.
    // Object/class getters and setters are not allowed to clash —
    // either with each other or with an init property — and in
    // strict mode, init properties are also not allowed to be repeated.
    private void CheckPropertyClash(Node property, ref bool hasProto, ref Dictionary<string, int>? propHash,
        int objectStartIndex, ref DestructuringErrors destructuringErrors)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.checkPropClash = function`

        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES9 && property.Type == NodeType.SpreadElement)
        {
            return;
        }

        var prop = (ObjectProperty)property;
        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6 && (prop.Computed || prop.Method || prop.Shorthand))
        {
            return;
        }

        var key = prop.Key;
        string name;
        if (key is Identifier identifier)
        {
            name = identifier.Name;
        }
        else if (key is Literal literal)
        {
            Debug.Assert(literal.Kind is TokenKind.StringLiteral or TokenKind.NumericLiteral or TokenKind.BigIntLiteral);
            name = Convert.ToString(literal.Value, CultureInfo.InvariantCulture)!;
        }
        else
        {
            return;
        }

        var kind = prop.Kind;
        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6)
        {
            if (kind == PropertyKind.Init && name == "__proto__")
            {
                if (hasProto)
                {
                    if (IsNullRef(ref destructuringErrors))
                    {
                        // RaiseRecoverable(key.Start, "Redefinition of __proto__ property"); // original acornjs error reporting
                        Raise(key.Start, DuplicateProto);
                    }
                    else if (destructuringErrors.DoubleProto < objectStartIndex)
                    {
                        destructuringErrors.DoubleProto = key.Start;
                    }
                }
                else
                {
                    hasProto = true;
                }
            }
        }
        else
        {
            propHash ??= new Dictionary<string, int>();
            if (propHash.TryGetValue(name, out var other))
            {
                const int initPropFlag = 1 << (int)PropertyKind.Init;
                const int getterFlag = 1 << (int)PropertyKind.Get;
                const int setterFlag = 1 << (int)PropertyKind.Set;

                var redefinition = kind == PropertyKind.Init
                    ? _strict && (other & initPropFlag) != 0 || (other & (getterFlag | setterFlag)) != 0
                    : (other & (initPropFlag | 1 << (int)kind)) != 0;

                if (redefinition)
                {
                    // RaiseRecoverable(key.Start, "Redefinition of property"); // original acornjs error reporting
                    Raise(key.Start, PropertyRedefinition, new object[] { name });
                }
            }
            else
            {
                other = 0;
            }

            propHash[name] = other | (1 << (int)kind);
        }
    }

    // These nest, from the most general expression type at the top to
    // 'atomic', nondivisible expression types at the bottom. Most of
    // the functions will simply let the function(s) below them parse,
    // and, *if* the syntactic construct they handle is present, wrap
    // the AST node that the inner parser gave them in another node.

    // Parse a full expression. The optional arguments are used to
    // forbid the `in` operator (in for loops initalization expressions)
    // and provide reference for storing '=' operator inside shorthand
    // property assignment in contexts where both object expression
    // and object pattern might appear (so it's possible to raise
    // delayed syntax error at correct position).
    internal Expression ParseExpression(ref DestructuringErrors destructuringErrors, ExpressionContext context = ExpressionContext.Default)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExpression = function`

        var startMarker = StartNode();

        var expression = ParseMaybeAssign(ref destructuringErrors, context);

        if (_tokenizer._type == TokenType.Comma)
        {
            var expressions = new ArrayList<Expression>() { expression };

            while (Eat(TokenType.Comma))
            {
                expressions.Add(ParseMaybeAssign(ref destructuringErrors, context));
            }

            return FinishNode(startMarker, new SequenceExpression(NodeList.From(ref expressions)));
        }

        return expression;
    }

    // Parse an assignment expression. This includes applications of
    // operators like `+=`.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    internal Expression ParseMaybeAssign(ref DestructuringErrors destructuringErrors, ExpressionContext context = ExpressionContext.Default)
    {
        // https://github.com/acornjs/acorn/blob/a4770ae863b1abf56e6aca75bf37f0578078a3ff/acorn/src/expression.js > `pp.parseMaybeAssign = function`

        EnterRecursion();

        Debug.Assert(!IsNullRef(ref destructuringErrors) || !_suppressOnNode);
        var oldSuppressOnNode = _suppressOnNode;
        _suppressOnNode = false;

        Expression left;

        if (IsContextual("yield"))
        {
            if (InGenerator)
            {
                // Tokenizer's context tracking doesn't handle yield expressions in all cases. It's impossible to do that reliably
                // (see also https://github.com/acornjs/acorn/pull/1443#issuecomment-5170294599). However, JSX parsing relies on
                // this currently, so ensure the correct state.
                _tokenizer._expressionAllowed = _tokenizer._trackRegExpContext;

                left = ParseYield(context);
                _suppressOnNode = oldSuppressOnNode;
                return ExitRecursion(left);
            }

            // The tokenizer will assume an expression is allowed after
            // `yield`, but this isn't that kind of yield
            _tokenizer._expressionAllowed = false;
        }

        int oldParenAssign, oldTrailingComma;

        DestructuringErrors ownDestructuringErrors;
        SkipInit(out ownDestructuringErrors);
        ref var actualDestructuringErrors = ref ownDestructuringErrors;
        var ownsDestructuringErrors = IsNullRef(ref destructuringErrors);
        if (ownsDestructuringErrors)
        {
            actualDestructuringErrors = new DestructuringErrors();

            SkipInit(out oldParenAssign);
            SkipInit(out oldTrailingComma);
        }
        else
        {
            actualDestructuringErrors = ref destructuringErrors;

            oldParenAssign = actualDestructuringErrors.ParenthesizedAssign;
            oldTrailingComma = actualDestructuringErrors.TrailingComma;

            actualDestructuringErrors.ParenthesizedAssign = actualDestructuringErrors.TrailingComma = -1;
        }

        var startMarker = StartNode();

        if (_tokenizer._type == TokenType.ParenLeft || _tokenizer._type == TokenType.Name)
        {
            _potentialArrowAt = _tokenizer._start;
        }

        left = ParseMaybeConditional(ref actualDestructuringErrors, context);

        if (_tokenizer._type.IsAssignment)
        {
            var op = AssignmentExpression.OperatorFromString((string)_tokenizer._value.Value!);
            Debug.Assert(op != Operator.Unknown);

            [MethodImpl(MethodImplOptions.NoInlining)]
            Node ReinterpretAssignmentTarget(Node leftNode, Operator op, ref DestructuringErrors destructuringErrors, bool ownsDestructuringErrors)
            {
                // This piece of code was extracted into a non-inlined method to increase maximum possible stack depth.

                if (_tokenizer._type == TokenType.Eq)
                {
                    leftNode = ToAssignable(leftNode, ref destructuringErrors, isBinding: false,
                        isInPattern: destructuringErrors.IsInPattern, lhsKind: LeftHandSideKind.Assignment);
                }

                if (!ownsDestructuringErrors)
                {
                    destructuringErrors.ParenthesizedAssign = destructuringErrors.TrailingComma = -1;

                    if (destructuringErrors.ShorthandAssign >= leftNode.Start)
                    {
                        destructuringErrors.ShorthandAssign = -1;
                    }

                    if (destructuringErrors.DoubleProto >= leftNode.Start)
                    {
                        destructuringErrors.DoubleProto = -1;
                    }

                    if (oldParenAssign >= 0)
                    {
                        destructuringErrors.ParenthesizedAssign = oldParenAssign;
                    }

                    if (oldTrailingComma != -1)
                    {
                        destructuringErrors.TrailingComma = oldTrailingComma;
                    }
                }

                if (_tokenizer._type == TokenType.Eq)
                {
                    CheckLValPattern(leftNode, isInPattern: destructuringErrors.IsInPattern, allowCall: true, lhsKind: LeftHandSideKind.Assignment);
                }
                else
                {
                    // Logical assignments (&&=, ||=, ??=) require 'simple' assignment target,
                    // not 'web-compat' (Annex B.3.9 does not apply to logical assignments).
                    CheckLValSimple(leftNode,
                        isInPattern: destructuringErrors.IsInPattern,
                        allowCall: op is not (Operator.LogicalAndAssignment or Operator.LogicalOrAssignment or Operator.NullishCoalescingAssignment),
                        lhsKind: LeftHandSideKind.Assignment);
                }

                return leftNode;
            }

            Node leftNode = ReinterpretAssignmentTarget(left, op, ref actualDestructuringErrors, ownsDestructuringErrors);

            Next();

            var right = ParseMaybeAssign(ref NullRef<DestructuringErrors>(), context);

            _suppressOnNode = oldSuppressOnNode;

            return ExitRecursion(FinishNode(startMarker, new AssignmentExpression(op, leftNode, right)));
        }

        _suppressOnNode = oldSuppressOnNode;

        if (ownsDestructuringErrors)
        {
            InvokeOnNodeIfDeferred(left, maybeDestructuring: true);

            CheckExpressionErrors(ref actualDestructuringErrors, andThrow: true);
        }
        else
        {
            if (oldParenAssign >= 0)
            {
                actualDestructuringErrors.ParenthesizedAssign = oldParenAssign;
            }

            if (oldTrailingComma != -1)
            {
                actualDestructuringErrors.TrailingComma = oldTrailingComma;
            }
        }

        return ExitRecursion(left);
    }

    // Parse a ternary conditional (`?:`) operator.
    private Expression ParseMaybeConditional(ref DestructuringErrors destructuringErrors, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseMaybeConditional = function`

        var startMarker = StartNode();

        var expr = ParseMaybeBinary(ref destructuringErrors, context);
        if (CheckExpressionErrors(ref destructuringErrors))
        {
            return expr;
        }

        if (_tokenizer._type == TokenType.Question && !(expr.Type == NodeType.ArrowFunctionExpression && expr._range.Start == startMarker.Index))
        {
            InvokeOnNodeIfDeferred(expr, maybeDestructuring: !IsNullRef(ref destructuringErrors));

            Next();

            var consequent = ParseMaybeAssign(ref NullRef<DestructuringErrors>());

            Expect(TokenType.Colon);
            var alternate = ParseMaybeAssign(ref NullRef<DestructuringErrors>(), context);

            return FinishNode(startMarker, new ConditionalExpression(test: expr, consequent, alternate));
        }

        return expr;
    }

    // Start the precedence parser.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseMaybeBinary(ref DestructuringErrors destructuringErrors, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExprOps = function`

        var startMarker = StartNode();

        var expr = ParseMaybeUnary(sawUnary: false, incDec: false, ref destructuringErrors, context);
        if (CheckExpressionErrors(ref destructuringErrors))
        {
            return expr;
        }

        return expr.Start == startMarker.Index && expr.Type == NodeType.ArrowFunctionExpression
            ? expr
            : ParseBinaryOp(startMarker, expr, minPrec: -1, maybeDestructuring: !IsNullRef(ref destructuringErrors), context);
    }

    // Parse binary operators with the operator precedence parsing
    // algorithm. `left` is the left-hand side of the operator.
    // `minPrec` provides context that allows the function to stop and
    // defer further parser to one of its callers when it encounters an
    // operator that has a lower precedence than the set it is parsing.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseBinaryOp(in Marker leftStartMarker, Expression left, int minPrec, bool maybeDestructuring, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExprOp = function`

        int prec;
        // NOTE: TokenType.Precedence defaults to -1 for non-binary operator tokens.
        while ((prec = _tokenizer._type.Precedence) > minPrec
            && ((context & ExpressionContext.ForInit) == 0 || _tokenizer._type != TokenType.In)
            && (_tokenizer._type.Keyword is null || !_tokenizer._containsEscape || _tokenizer._lastTokenEndLocation.Line == _tokenizer._startLocation.Line))
        {
            InvokeOnNodeIfDeferred(left, maybeDestructuring);

            Operator op;
            bool coalesce;
            var logical = _tokenizer._type == TokenType.LogicalOr || _tokenizer._type == TokenType.LogicalAnd;
            if (logical)
            {
                coalesce = false;
                op = _tokenizer._type == TokenType.LogicalOr ? Operator.LogicalOr : Operator.LogicalAnd;
            }
            else if (_tokenizer._type == TokenType.Coalesce)
            {
                coalesce = true;
                op = Operator.NullishCoalescing;

                // Handle the precedence of `TokenType.Coalesce` as equal to the range of logical expressions.
                // In other words, `BinaryExpession.Right` shouldn't contain logical expressions in order to check the mixed error.
                prec = TokenType.LogicalAnd.Precedence;
            }
            else
            {
                coalesce = false;
                op = NonLogicalBinaryExpression.OperatorFromString((string)_tokenizer._value.Value!);
                Debug.Assert(op != Operator.Unknown);
            }

            Next();

            var rightStartMarker = StartNode();
            // NOTE: We don't need stack overflow protection here because this recursion is known to be bounded (by the number of precedence levels).
            var right = ParseBinaryOp(rightStartMarker, ParseMaybeUnary(sawUnary: false, incDec: false, ref NullRef<DestructuringErrors>(), context),
                prec, maybeDestructuring: false, context);
            var node = BuildBinary(leftStartMarker, left, right, op, logical || coalesce);

            if (logical && _tokenizer._type == TokenType.Coalesce
                || coalesce && (_tokenizer._type == TokenType.LogicalOr || _tokenizer._type == TokenType.LogicalAnd))
            {
                // RaiseRecoverable(_tokenizer._start, "Logical expressions and coalesce expressions cannot be mixed. Wrap either by parentheses"); // original acornjs error reporting
                RaiseRecoverable(_tokenizer._start, _tokenizer._type, _tokenizer._value.Value);
            }

            // NOTE: Original acornjs implementation does a recursive call here, but we can optimize that into a loop to keep the call stack shallow.
            left = node;
            maybeDestructuring = false;
        }

        return left;
    }

    private BinaryExpression BuildBinary(in Marker startMarker, Expression left, Expression right, Operator op, bool logical)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.buildBinary = function`

        if (right.Type == NodeType.PrivateIdentifier)
        {
            // Raise(right.Start, "Private identifier can only be left side of binary expression"); // original acornjs error reporting
            Unexpected(right.Start, TokenType.PrivateId, right.As<PrivateIdentifier>().Name);
        }

        return FinishNode<BinaryExpression>(startMarker, logical
            ? new LogicalExpression(op, left, right)
            : new NonLogicalBinaryExpression(op, left, right));
    }

    // Parse unary operators, both prefix and postfix.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseMaybeUnary(bool sawUnary, bool incDec, ref DestructuringErrors destructuringErrors, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseMaybeUnary = function`

        var startMarker = StartNode();

        Expression expr;
        Operator op;
        if (IsContextual("await") && CanAwait)
        {
            // Tokenizer's context tracking doesn't handle await expressions at all. It's impossible to do that reliably
            // (see also https://github.com/acornjs/acorn/pull/1443#issuecomment-5170294599). However, JSX parsing relies on
            // this currently, so ensure the correct state.
            _tokenizer._expressionAllowed = _tokenizer._trackRegExpContext;

            EnterRecursion();
            expr = ExitRecursion(ParseAwait(context));
            sawUnary = true;
        }
        else if (_tokenizer._type.Prefix)
        {
            var update = _tokenizer._type == TokenType.IncDec;
            op = update
                ? UpdateExpression.OperatorFromString((string)_tokenizer._value.Value!)
                : NonUpdateUnaryExpression.OperatorFromString((string)_tokenizer._value.Value!);
            Debug.Assert(op != Operator.Unknown);

            Next();

            EnterRecursion();
            var argument = ExitRecursion(ParseMaybeUnary(sawUnary: true, incDec: update, ref NullRef<DestructuringErrors>(), context));

            // Original acornjs implementation needs this check, however it can be skipped here as both double proto and
            // shorthand initializer is checked eagerly in this implementation (see ParseObject and ParsePropertyValue).
            // CheckExpressionErrors(ref destructuringErrors, andThrow: true);

            if (update)
            {
                CheckLValSimple(argument,
                    isInPattern: !IsNullRef(ref destructuringErrors) && destructuringErrors.IsInPattern,
                    allowCall: true,
                    lhsKind: LeftHandSideKind.PrefixUpdate);
            }
            else
            {
                if (op == Operator.Delete)
                {
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    void CheckDeleteErrors(Expression argument)
                    {
                        if (_strict && IsLocalVariableAccess(argument, out var identifier))
                        {
                            // RaiseRecoverable(startMarker.Index, "Deleting local variable in strict mode"); // original acornjs error reporting
                            RaiseRecoverable(identifier.Start, StrictDelete);
                        }
                        else if (IsPrivateFieldAccess(argument, out identifier))
                        {
                            // RaiseRecoverable(startMarker.Index, "Private fields can not be deleted"); // original acornjs error reporting
                            Raise(identifier.Start, DeletePrivateField);
                        }
                    }

                    CheckDeleteErrors(argument);
                }

                // Original acornjs implementation sets this flag in an else branch.
                // TODO: report bug(?)
                sawUnary = true;
            }

            expr = FinishNode<UnaryExpression>(startMarker, update
                ? new UpdateExpression(op, argument, prefix: true)
                : new NonUpdateUnaryExpression(op, argument));
        }
        else if (!sawUnary && _tokenizer._type == TokenType.PrivateId)
        {
            if (_options._checkPrivateFields && ((context & ExpressionContext.ForInit) != 0 || _privateNameStack.Count == 0))
            {
                Unexpected();
            }

            expr = ParsePrivateIdentifier();

            // only could be private fields in 'in', such as #x in obj
            if (_tokenizer._type != TokenType.In || _tokenizer._containsEscape)
            {
                // Unexpected(); // original acornjs error reporting
                Unexpected(expr.Start, TokenType.PrivateId, expr.As<PrivateIdentifier>().Name);
            }
        }
        else
        {
            expr = ParseExprSubscripts(ref destructuringErrors, context);
            if (CheckExpressionErrors(ref destructuringErrors))
            {
                return expr;
            }

            var maybeDestructuring = !IsNullRef(ref destructuringErrors);

            while (_tokenizer._type.Postfix && !CanInsertSemicolon())
            {
                InvokeOnNodeIfDeferred(expr, maybeDestructuring);

                op = UpdateExpression.OperatorFromString((string)_tokenizer._value.Value!);
                CheckLValSimple(expr,
                    isInPattern: !IsNullRef(ref destructuringErrors) && destructuringErrors.IsInPattern,
                    allowCall: true,
                    lhsKind: LeftHandSideKind.PostfixUpdate);
                Next();

                expr = FinishNode(startMarker, new UpdateExpression(op, expr, prefix: false));
                maybeDestructuring = false;
            }
        }

        if (_tokenizer._type == TokenType.StarStar && !incDec && !(expr.Type == NodeType.ArrowFunctionExpression && expr._range.Start == startMarker.Index))
        {
            Next();

            if (sawUnary)
            {
                // Unexpected(_tokenizer._lastTokenStart); // original acornjs error reporting
                Raise(_tokenizer._lastTokenStart, UnexpectedTokenUnaryExponentiation);
            }
            else
            {
                EnterRecursion();
                var right = ExitRecursion(ParseMaybeUnary(sawUnary: false, incDec: false, ref NullRef<DestructuringErrors>(), context));
                return BuildBinary(startMarker, left: expr, right, Operator.Exponentiation, logical: false);
            }
        }

        return expr;
    }

    private static bool IsLocalVariableAccess(Expression expr, [NotNullWhen(true)] out Expression? identifier)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `function isLocalVariableAccess`

        for (; ; )
        {
            switch (expr)
            {
                case Identifier:
                    identifier = expr;
                    return true;

                case ParenthesizedExpression parenthesizedExpression:
                    // NOTE: Original acornjs implementation does a recursive call here, but we can optimize that into a loop to keep the call stack shallow.
                    expr = parenthesizedExpression.Expression;
                    continue;
            }

            identifier = default;
            return false;
        }
    }

    private static bool IsPrivateFieldAccess(Expression expr, [NotNullWhen(true)] out Expression? identifier)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `function isPrivateFieldAccess`

        for (; ; )
        {
            switch (expr)
            {
                case MemberExpression { Property.Type: NodeType.PrivateIdentifier } memberExpression:
                    identifier = memberExpression.Property;
                    return true;

                case ChainExpression chainExpression:
                    // NOTE: Original acornjs implementation does a recursive call here, but we can optimize that into a loop to keep the call stack shallow.
                    expr = chainExpression.Expression;
                    continue;

                case ParenthesizedExpression parenthesizedExpression:
                    // NOTE: Original acornjs implementation does a recursive call here, but we can optimize that into a loop to keep the call stack shallow.
                    expr = parenthesizedExpression.Expression;
                    continue;
            }

            identifier = default;
            return false;
        }
    }

    // Parse call, dot, and `[]`-subscript expressions.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseExprSubscripts(ref DestructuringErrors destructuringErrors, ExpressionContext context = ExpressionContext.Default)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExprSubscripts = function`

        var startMarker = StartNode();

        int oldShorthandAssign, oldDoubleProto;
        if (!IsNullRef(ref destructuringErrors))
        {
            oldShorthandAssign = destructuringErrors.ShorthandAssign;
            oldDoubleProto = destructuringErrors.DoubleProto;
        }
        else
        {
            SkipInit(out oldShorthandAssign);
            SkipInit(out oldDoubleProto);
        }

        Expression expr;
        if ((context & ExpressionContext.Decorator) == 0)
        {
            expr = ParseExprAtom(ref destructuringErrors, context);
        }
        else
        {
            if (_tokenizer._type != TokenType.Name && _tokenizer._type != TokenType.ParenLeft)
            {
                Unexpected();
            }

            expr = ParseExprAtom(ref destructuringErrors, context & ~ExpressionContext.Decorator);
        }

        if (!IsNullRef(ref destructuringErrors))
        {
            if (oldShorthandAssign >= 0)
            {
                Swap(ref destructuringErrors.ShorthandAssign, ref oldShorthandAssign);
            }
            else
            {
                oldShorthandAssign = destructuringErrors.ShorthandAssign;
            }

            if (oldDoubleProto >= 0)
            {
                Swap(ref destructuringErrors.DoubleProto, ref oldDoubleProto);
            }
            else
            {
                oldDoubleProto = destructuringErrors.DoubleProto;
            }

            if (oldShorthandAssign >= expr.Start || oldDoubleProto >= expr.Start)
            {
                return expr;
            }
        }

        if (expr.Type == NodeType.ArrowFunctionExpression
            && _tokenizer._input.SliceBetween(_tokenizer._lastTokenStart, _tokenizer._lastTokenEnd) is not ")")
        {
            return expr;
        }

        var result = ParseSubscripts(startMarker, expr, noCalls: false, maybeDestructuring: !IsNullRef(ref destructuringErrors), context);

        if (!IsNullRef(ref destructuringErrors) && !ReferenceEquals(result, expr))
        {
            if (destructuringErrors.ParenthesizedAssign >= result.Start)
            {
                destructuringErrors.ParenthesizedAssign = -1;
            }

            if (destructuringErrors.ParenthesizedBind >= result.Start)
            {
                destructuringErrors.ParenthesizedBind = -1;
            }

            if (destructuringErrors.GetTrailingComma() >= result.Start)
            {
                destructuringErrors.TrailingComma = -1;
            }
        }

        return result;
    }

    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseSubscripts(in Marker startMarker, Expression baseExpr, bool noCalls, bool maybeDestructuring, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseSubscripts = function`

        const string asyncKeyword = "async";

        var maybeAsyncArrow = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8 && baseExpr is Identifier { Name: asyncKeyword }
            && _tokenizer._lastTokenEnd == baseExpr.End && !CanInsertSemicolon() && baseExpr.End - baseExpr.Start == asyncKeyword.Length
            && _potentialArrowAt == baseExpr.Start;

        var optionalChainPos = -1;
        var hasCall = false;

        for (; ; )
        {
            var element = ParseSubscript(startMarker, baseExpr, noCalls, maybeDestructuring, maybeAsyncArrow, ref optionalChainPos, ref hasCall, context);

            if (ReferenceEquals(element, baseExpr) || element.Type == NodeType.ArrowFunctionExpression)
            {
                if (optionalChainPos >= 0)
                {
                    element = FinishNode(startMarker, new ChainExpression(element));
                }

                return element;
            }

            baseExpr = element;
            maybeAsyncArrow = false;
            maybeDestructuring = false;
        }
    }

    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseSubscript(in Marker startMarker, Expression baseExpr, bool noCalls, bool maybeDestructuring, bool maybeAsyncArrow,
        ref int optionalChainPos, ref bool hasCall, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseSubscript = function`

        var optional = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES11 && Eat(TokenType.QuestionDot);
        if (optional)
        {
            if (noCalls)
            {
                // Raise(_tokenizer._lastTokenStart, "Optional chaining cannot appear in the callee of new expressions"); // original acornjs error reporting
                Raise(_tokenizer._lastTokenStart, OptionalChainingNoNew);
            }

            if ((context & ExpressionContext.Decorator) != 0)
            {
                Raise(_tokenizer._lastTokenStart, InvalidDecoratorMemberExpr);
            }

            if (optionalChainPos < 0)
            {
                optionalChainPos = _tokenizer._lastTokenStart;
            }
        }

        var computed = Eat(TokenType.BracketLeft);
        if (computed
            || (optional && _tokenizer._type != TokenType.ParenLeft && _tokenizer._type != TokenType.BackQuote)
            || Eat(TokenType.Dot))
        {
            InvokeOnNodeIfDeferred(baseExpr, maybeDestructuring);

            Expression property;
            if (computed)
            {
                if ((context & ExpressionContext.Decorator) != 0)
                {
                    Raise(_tokenizer._lastTokenStart, InvalidDecoratorMemberExpr);
                }

                property = ParseExpression(ref NullRef<DestructuringErrors>());
                Expect(TokenType.BracketRight);
            }
            else
            {
                if (hasCall && (context & ExpressionContext.Decorator) != 0)
                {
                    Raise(_tokenizer._lastTokenStart, InvalidDecoratorMemberExpr);
                }

                property = _tokenizer._type == TokenType.PrivateId && baseExpr.Type != NodeType.Super
                    ? ParsePrivateIdentifier()
                    : ParseIdentifier(liberal: _options._allowReserved != AllowReservedOption.Never);
            }

            baseExpr = FinishNode(startMarker, new MemberExpression(obj: baseExpr, property, computed, optional));
        }
        else if (!noCalls && Eat(TokenType.ParenLeft))
        {
            InvokeOnNodeIfDeferred(baseExpr, maybeDestructuring);

            if (hasCall && (context & ExpressionContext.Decorator) != 0)
            {
                Raise(_tokenizer._lastTokenStart, InvalidDecoratorMemberExpr);
            }

            var destructuringErrors = new DestructuringErrors();
            var oldYieldPos = _yieldPosition;
            var oldAwaitPos = _awaitPosition;
            var oldAwaitIdentPos = _awaitIdentifierPosition;
            _yieldPosition = _awaitPosition = _awaitIdentifierPosition = 0;

            Debug.Assert(!_suppressOnNode);
            _suppressOnNode = true;

            NodeList<Expression> exprList = ParseExprList(close: TokenType.ParenRight,
                allowTrailingComma: _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8, allowEmptyItem: false,
                ref destructuringErrors)!;

            _suppressOnNode = false;

            if (maybeAsyncArrow && !optional && !CanInsertSemicolon() && Eat(TokenType.Arrow))
            {
                CheckPatternErrors(ref destructuringErrors, isAssign: false);
                CheckYieldAwaitInDefaultParams();
                if (_awaitIdentifierPosition > 0)
                {
                    // Raise(_awaitIdentifierPosition, "Cannot use 'await' as identifier inside an async function"); // original acornjs error reporting
                    Raise(_awaitIdentifierPosition, AwaitBindingIdentifier);
                }

                _yieldPosition = oldYieldPos;
                _awaitPosition = oldAwaitPos;
                _awaitIdentifierPosition = oldAwaitIdentPos;
                return ParseArrowExpression(startMarker, exprList.AsNodes()!, isAsync: true, context);
            }

            InvokeOnNodeIfDeferred(exprList.AsNodes().AsSpan(), maybeDestructuring: true);

            CheckExpressionErrors(ref destructuringErrors, andThrow: true);

            if (oldYieldPos != 0)
            {
                _yieldPosition = oldYieldPos;
            }
            if (oldAwaitPos != 0)
            {
                _awaitPosition = oldAwaitPos;
            }
            if (oldAwaitIdentPos != 0)
            {
                _awaitIdentifierPosition = oldAwaitIdentPos;
            }
            baseExpr = FinishNode(startMarker, new CallExpression(callee: baseExpr, exprList, optional));
            hasCall = true;
        }
        else if (_tokenizer._type == TokenType.BackQuote)
        {
            InvokeOnNodeIfDeferred(baseExpr, maybeDestructuring);

            if (optionalChainPos >= 0)
            {
                // Raise(_tokenizer._start, "Optional chaining cannot appear in the tag of tagged template expressions"); // original acornjs error reporting
                Raise(optionalChainPos, OptionalChainingNoTemplate);
            }

            if ((context & ExpressionContext.Decorator) != 0)
            {
                Raise(_tokenizer._start, InvalidDecoratorMemberExpr);
            }

            var quasi = ParseTemplate(isTagged: true);
            baseExpr = FinishNode(startMarker, new TaggedTemplateExpression(tag: baseExpr, quasi));
        }

        return baseExpr;
    }

    // Parse an atomic expression — either a single token that is an
    // expression, an expression started by a keyword like `function` or
    // `new`, or an expression wrapped in punctuation like `()`, `[]`,
    // or `{}`.
    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    internal Expression ParseExprAtom(ref DestructuringErrors destructuringErrors, ExpressionContext context = ExpressionContext.Default)
    {
        // https://github.com/acornjs/acorn/blob/db38c47db7e6cce1a9aa1b82b25525289cf25a60/acorn/src/expression.js > `pp.parseExprAtom = function`

        // WARNING: ExpressionContext.ForNew should not be propagated in most cases.

        var startMarker = StartNode();

        Expression? expr;
        bool canBeArrow;

        switch (_tokenizer._type.Kind)
        {
            case TokenKind.Keyword:
                switch (_tokenizer._type.Keyword!.Value)
                {
                    case Keyword.Super:
                        if (!AllowSuper)
                        {
                            // Raise(_tokenizer._start, "'super' keyword outside a method"); // original acornjs error reporting
                            Raise(_tokenizer._start, UnexpectedSuper);
                        }

                        Next();
                        if (_tokenizer._type == TokenType.ParenLeft && !AllowDirectSuper)
                        {
                            // Raise(startMarker.Index, "super() call outside constructor of a subclass"); // original acornjs error reporting
                            Raise(startMarker.Index, UnexpectedSuper);
                        }

                        // The `super` keyword can appear at below:
                        // SuperProperty:
                        //     super [ Expression ]
                        //     super . IdentifierName
                        // SuperCall:
                        //     super ( Arguments )
                        if (_tokenizer._type != TokenType.Dot && _tokenizer._type != TokenType.BracketLeft && _tokenizer._type != TokenType.ParenLeft)
                        {
                            // Unexpected(); // original acornjs error reporting
                            Raise(startMarker.Index, UnexpectedSuper);
                        }

                        return FinishNode(startMarker, new Super());

                    case Keyword.This:
                        Next();
                        return FinishNode(startMarker, new ThisExpression());

                    case Keyword.Function:
                        Next();
                        return (FunctionExpression)ParseFunction(startMarker, FunctionOrClassFlags.None);

                    case Keyword.Class:
                        Next();
                        EnterRecursion();
                        return ExitRecursion((ClassExpression)ParseClass(startMarker, FunctionOrClassFlags.None));

                    case Keyword.New:
                        EnterRecursion();
                        return ExitRecursion(ParseNew());

                    case Keyword.Import when _tokenizerOptions._ecmaVersion >= EcmaVersion.ES11:
                        return ParseExprImport(context);
                }
                goto default;

            case TokenKind.Identifier when _tokenizer._type == TokenType.Name:
                canBeArrow = _potentialArrowAt == _tokenizer._start;
                var containsEsc = _tokenizer._containsEscape;

                // Even though ParseArrowExpression calls ToAssignable, identifiers are not reinterpreted,
                // so we don't need to defer OnNode in this case.
                var id = ParseIdentifier(liberal: false);

                if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES8 && !containsEsc && id.Name == "async" && !CanInsertSemicolon() && _tokenizer._type == TokenType.Function)
                {
                    _tokenizer.OverrideContext(TokenContext.FunctionInExpression);
                    Next();
                    return (FunctionExpression)ParseFunction(startMarker, FunctionOrClassFlags.None, isAsync: true, context & ~ExpressionContext.ForNew);
                }

                if (canBeArrow && !CanInsertSemicolon())
                {
                    if (Eat(TokenType.Arrow))
                    {
                        return ParseArrowExpression(startMarker, parameters: new NodeList<Node>(id), isAsync: false, context & ~ExpressionContext.ForNew);
                    }

                    if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES8 && !containsEsc && id.Name == "async" && _tokenizer._type == TokenType.Name
                        && ((context & ExpressionContext.AwaitForInit) != ExpressionContext.AwaitForInit || !"of".Equals(_tokenizer._value.Value) || _tokenizer._containsEscape))
                    {
                        containsEsc = _tokenizer._containsEscape;
                        id = ParseIdentifier();
                        if (CanInsertSemicolon() || !Eat(TokenType.Arrow))
                        {
                            // Unexpected(); // original acornjs error reporting
                            if ((context & ExpressionContext.AwaitForInit) == ExpressionContext.ForInit && !containsEsc && id.Name == "of")
                            {
                                if (startMarker.Index == _forInitPosition)
                                {
                                    Raise(_forInitPosition, ForOfAsync);
                                }
                                else
                                {
                                    Raise(_forInitPosition, InvalidLhsInFor);
                                }
                            }
                            else
                            {
                                Unexpected();
                            }
                        }

                        return ParseArrowExpression(startMarker, parameters: new NodeList<Node>(id), isAsync: true, context & ~ExpressionContext.ForNew);
                    }
                }

                return id;

            case TokenKind.NullLiteral:
            case TokenKind.BooleanLiteral:
                var raw = _tokenizer._containsEscape
                    ? Tokenizer.DeduplicateString(_tokenizer._input.SliceBetween(_tokenizer._start, _tokenizer._end), ref _tokenizer._stringPool)
                    : _tokenizer._type.Label;
                Literal literal = _tokenizer._type.Kind == TokenKind.NullLiteral
                    ? new NullLiteral(raw)
                    : new BooleanLiteral(_tokenizer._type.Value, raw);
                Next();
                return FinishNode(startMarker, literal);

            case TokenKind.StringLiteral:
            case TokenKind.NumericLiteral:
            case TokenKind.BigIntLiteral:
            case TokenKind.RegExpLiteral:
                raw = Tokenizer.DeduplicateString(_tokenizer._input.SliceBetween(_tokenizer._start, _tokenizer._end), ref _tokenizer._stringPool, Tokenizer.NonIdentifierDeduplicationThreshold);
                literal = _tokenizer._type.Kind switch
                {
                    TokenKind.StringLiteral => new StringLiteral((string)_tokenizer._value.Value!, raw),
                    TokenKind.NumericLiteral => new NumericLiteral(_tokenizer._value.NumericValue, raw),
                    TokenKind.BigIntLiteral => new BigIntLiteral(_tokenizer._value.BigIntValue, raw),
                    _ => CreateRegExpLiteral(_tokenizer._value, raw)
                };

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                static RegExpLiteral CreateRegExpLiteral(in TokenValue value, string raw)
                {
                    var tuple = (Tuple<RegExpValue, RegExpParseResult>)value.Value!;
                    return new RegExpLiteral(tuple.Item1, tuple.Item2, raw);
                }

                Next();
                return FinishNode(startMarker, literal);

            case TokenKind.Punctuator when _tokenizer._type == TokenType.ParenLeft:
                canBeArrow = _potentialArrowAt == _tokenizer._start;
                expr = ParseParenAndDistinguishExpression(canBeArrow, context & ~ExpressionContext.ForNew);
                if (!IsNullRef(ref destructuringErrors))
                {
                    if (destructuringErrors.ParenthesizedAssign < 0 && !IsSimpleAssignTarget(expr))
                    {
                        destructuringErrors.ParenthesizedAssign = startMarker.Index;
                    }

                    if (destructuringErrors.ParenthesizedBind < 0)
                    {
                        destructuringErrors.ParenthesizedBind = startMarker.Index;
                    }
                }

                return expr;

            case TokenKind.Punctuator when _tokenizer._type == TokenType.BracketLeft:
                SkipInit(out canBeArrow); // used as a dummy storage in this case to avoid repeated branching
                ref var isInPattern = ref (!IsNullRef(ref destructuringErrors) && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES6
                    ? ref destructuringErrors.IsInPattern
                    : ref canBeArrow);
                var oldIsInPattern = isInPattern;
                isInPattern = true;

                Debug.Assert(!_suppressOnNode);
                _suppressOnNode = !IsNullRef(ref destructuringErrors);

                Next();
                var elements = ParseExprList(close: TokenType.BracketRight, allowTrailingComma: true, allowEmptyItem: true, ref destructuringErrors);
                expr = FinishNode(startMarker, new ArrayExpression(elements));

                _suppressOnNode = false;

                isInPattern = oldIsInPattern;
                return expr;

            case TokenKind.Punctuator when _tokenizer._type == TokenType.BraceLeft:
                _tokenizer.OverrideContext(TokenContext.BracketsInExpression);

                SkipInit(out canBeArrow); // used as a dummy storage in this case to avoid repeated branching
                isInPattern = ref (!IsNullRef(ref destructuringErrors) && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES6
                    ? ref destructuringErrors.IsInPattern
                    : ref canBeArrow);
                oldIsInPattern = isInPattern;
                isInPattern = true;

                Debug.Assert(!_suppressOnNode);
                _suppressOnNode = !IsNullRef(ref destructuringErrors);

                EnterRecursion();
                expr = ExitRecursion((Expression)ParseObject(isPattern: false, ref destructuringErrors));

                _suppressOnNode = false;

                isInPattern = oldIsInPattern;
                return expr;

            case TokenKind.Punctuator when _tokenizer._type == TokenType.BackQuote:
                return ParseTemplate(isTagged: false);

            case TokenKind.Punctuator when _tokenizer._type == TokenType.Slash:
                // If a division operator appears in an expression position, the
                // tokenizer got confused (or configured not to track regexps at all), and we force it to read a regexp instead.
                _tokenizer.ReadRegExp();
                goto case TokenKind.RegExpLiteral;

            case TokenKind.Punctuator when _tokenizer._type == TokenType.Assign && "/=".Equals(_tokenizer._value.Value):
                _tokenizer._position -= 1;
                _tokenizer.ReadRegExp();
                goto case TokenKind.RegExpLiteral;

            case TokenKind.Punctuator when _tokenizer._type == TokenType.At:
                EnterRecursion();
                return ExitRecursion(ParseDecoratedClassExpression(startMarker));

            default:
                if (_extension is not null)
                {
                    return _extension.ParseExprAtom();
                }

                return Unexpected<Expression>();
        }
    }

    private Expression ParseExprImport(ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExprImport = function`

        var startMarker = StartNode();

        // Consume `import` as an identifier for `import.meta`.
        // Because `ParseIdentifier(true)` doesn't check escape sequences, it needs the check of `ContainsEscape`.
        if (_tokenizer._containsEscape)
        {
            // RaiseRecoverable(_tokenizer._start, "Escape sequence in keyword import"); // original acornjs error reporting
            RaiseRecoverable(_tokenizer._start, InvalidEscapedReservedWord);
        }

        Next();

        ImportExpression? import;
        if (_tokenizer._type == TokenType.ParenLeft)
        {
            import = ParseDynamicImport(startMarker);
        }
        else if (_tokenizer._type == TokenType.Dot)
        {
            var meta = FinishNode(startMarker, new Identifier(TokenType.Import.Label));
            var expr = ParseImportMetaOrPhase(startMarker, meta, context);
            import = expr as ImportExpression;
            if (import is null)
            {
                return expr;
            }
        }
        else
        {
            return Unexpected<Expression>();
        }

        if ((context & ExpressionContext.ForNew) != 0)
        {
            // Unexpected(); // original acornjs error reporting
            var importExpr = "import" + (import.Phase == ImportPhase.None ? string.Empty : ".") + ImportDeclaration.GetImportPhaseToken(import.Phase);
            Raise(import.Start, ImportCallNotNewExpression, new[] { importExpr });
        }

        return import;
    }

    private ImportExpression ParseDynamicImport(in Marker startMarker, ImportPhase phase = ImportPhase.None)
    {
        // https://github.com/acornjs/acorn/blob/e37a9c31423db95ee8de97a2e645a702240e2aa8/acorn/src/expression.js > `pp.parseDynamicImport = function`

        Next(); // skip `(`

        if (_tokenizer._type == TokenType.ParenRight)
        {
            // Unexpected(); // original acornjs error reporting
            var importExpr = "import" + (phase == ImportPhase.None ? string.Empty : ".") + ImportDeclaration.GetImportPhaseToken(phase);
            Raise(_tokenizer._lastTokenStart, ImportMissingSpecifier, new object[] { importExpr });
        }

        // Parse node.source.
        var source = ParseMaybeAssign(ref NullRef<DestructuringErrors>());

        Expression? options = null;
        if (!Eat(TokenType.ParenRight))
        {
            if (phase == ImportPhase.None && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES16
                || phase == ImportPhase.Defer)
            {
                Expect(TokenType.Comma);

                if (!AfterTrailingComma(TokenType.ParenRight))
                {
                    options = ParseMaybeAssign(ref NullRef<DestructuringErrors>());

                    if (!Eat(TokenType.ParenRight))
                    {
                        Expect(TokenType.Comma);

                        if (!AfterTrailingComma(TokenType.ParenRight))
                        {
                            Unexpected();
                        }
                    }
                }
            }
            else
            {
                // Verify ending.

                // Original acornjs implementation.
                //var errorState = new TokenState(_tokenizer);

                //if (Eat(TokenType.Comma) && Eat(TokenType.ParenRight))
                //{
                //    RaiseRecoverable(errorPos, "Trailing comma is not allowed in import()"); // original acornjs error reporting
                //}
                //else
                //{
                //    Unexpected(errorState);
                //}

                if (!Eat(TokenType.Comma)
                    || !AfterTrailingComma(TokenType.ParenRight, isAllowed: phase != ImportPhase.None))
                {
                    Unexpected();
                }
            }
        }

        return FinishNode(startMarker, new ImportExpression(source, options, phase));
    }

    private Expression ParseImportMetaOrPhase(in Marker startMarker, Identifier meta, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseImportMeta = function`

        Next(); // skip `.`

        var containsEsc = _tokenizer._containsEscape;
        var property = ParseIdentifier(liberal: true);

        if (property.Name == "meta")
        {
            if (containsEsc)
            {
                // RaiseRecoverable(property.Start, "'import.meta' must not contain escaped characters"); // original acornjs error reporting
                RaiseRecoverable(property.Start, InvalidEscapedMetaProperty, new object[] { "import.meta" });
            }
            if (!_inModule && !_options._allowImportExportEverywhere)
            {
                //RaiseRecoverable(property.Start, "Cannot use 'import.meta' outside a module"); // original acornjs error reporting
                Raise(property.Start, ImportMetaOutsideModule);
            }

            return FinishNode(startMarker, new MetaProperty(meta, property));
        }

        if (_tokenizerOptions.AllowSourcePhaseImports() && property.Name == "source"
            || _tokenizerOptions.AllowDeferImportEvaluation() && property.Name == "defer")
        {
            if (containsEsc)
            {
                var importExpr = string.Concat("import", ".", property.Name);
                RaiseRecoverable(property.Start, InvalidEscapedMetaProperty, new object[] { importExpr });
            }
            if (_tokenizer._type != TokenType.ParenLeft)
            {
                Unexpected();
            }
            return ParseDynamicImport(startMarker, property.Name[0] == 's' ? ImportPhase.Source : ImportPhase.Defer);
        }

        // RaiseRecoverable(property.Start, "The only valid meta property for import is 'import.meta'"); // original acornjs error reporting
        Unexpected(property.Start, TokenType.Name, property.Name);
        return default!; // unreachable, just to keep the compiler happy
    }

    private Expression ParseParenExpression()
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseParenExpression = function`

        Expect(TokenType.ParenLeft);
        var val = ParseExpression(ref NullRef<DestructuringErrors>());
        Expect(TokenType.ParenRight);
        return val;
    }

    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Expression ParseParenAndDistinguishExpression(bool canBeArrow, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseParenAndDistinguishExpression = function`

        var startMarker = StartNode();
        Expression val;

        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6)
        {
            Next();

            var innerStartMarker = StartNode();
            var exprList = new ArrayList<Expression>();

            var destructuringErrors = new DestructuringErrors();
            var oldYieldPos = _yieldPosition;
            var oldAwaitPos = _awaitPosition;
            // Do not save awaitIdentPos to allow checking awaits nested in parameters
            _yieldPosition = _awaitPosition = 0;

            var spreadStart = -1;

            var first = true;
            var allowTrailingComma = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8;
            var lastIsComma = false;

            Debug.Assert(!_suppressOnNode);
            _suppressOnNode = true;

            // NOTE: This loop is very similar to ParseExprList, reusing that here is something to consider.
            while (_tokenizer._type != TokenType.ParenRight)
            {
                if (!first)
                {
                    // Expect(TokenType.Comma); // original acornjs error reporting
                    if (!Eat(TokenType.Comma))
                    {
                        CheckExpressionErrors(ref destructuringErrors, andThrow: true);
                        Unexpected();
                    }

                    // We deviate a bit from the original acornjs implementation here to make trailing comma errors recoverable.
                    if (AfterTrailingComma(TokenType.ParenRight, allowTrailingComma, notNext: true))
                    {
                        lastIsComma = true;
                        break;
                    }
                }
                else
                {
                    first = false;
                }

                if (_tokenizer._type == TokenType.Ellipsis)
                {
                    if (spreadStart < 0)
                    {
                        spreadStart = _tokenizer._start;
                    }

                    // Original acornjs implementation:
                    //parameters.Add(ParseRestBinding());
                    //if (_tokenizer._type == TokenType.Comma)
                    //{
                    //    Raise(_tokenizer._start, "Comma is not permitted after the rest element");
                    //}

                    // We deviate a bit from the original acornjs implementation here to
                    // make the parsing of non-async and async arrow functions consistent.
                    // (The comma after rest element case is checked by CheckPatternErrors below.)
                    exprList.Add(ParseSpread(ref destructuringErrors));
                    if (_tokenizer._type == TokenType.Comma && destructuringErrors.GetTrailingComma() < 0)
                    {
                        // As opposed to the original acornjs implementation, we report the position of the rest element.
                        destructuringErrors.SetTrailingComma(exprList.LastItemRef().As<SpreadElement>().Argument.Start, isParam: true);
                    }
                }
                else
                {
                    exprList.Add(ParseMaybeAssign(ref destructuringErrors, ExpressionContext.Default));
                }
            }

            _suppressOnNode = false;

            var innerEndMarker = new Marker(_tokenizer._lastTokenEnd, _tokenizer._lastTokenEndLocation);

            Expect(TokenType.ParenRight);

            if (canBeArrow && !CanInsertSemicolon() && Eat(TokenType.Arrow))
            {
                CheckPatternErrors(ref destructuringErrors, isAssign: false);
                CheckYieldAwaitInDefaultParams();
                _yieldPosition = oldYieldPos;
                _awaitPosition = oldAwaitPos;

                return ParseArrowExpression(startMarker, NodeList.From(ref exprList).AsNodes()!, isAsync: false, context);
            }

            // We deviate a bit from the original acornjs implementation here to make trailing comma errors recoverable.
            if (exprList.Count == 0)
            {
                Unexpected(_tokenizer._lastTokenStart, TokenType.ParenRight, TokenType.ParenRight.Value);
            }

            InvokeOnNodeIfDeferred(parameters.AsSpan(), maybeDestructuring: true);

            if (spreadStart >= 0)
            {
                Unexpected(spreadStart, TokenType.Ellipsis, TokenType.Ellipsis.Value);
            }

            CheckExpressionErrors(ref destructuringErrors, andThrow: true);

            if (allowTrailingComma && lastIsComma)
            {
                RaiseRecoverable(_tokenizer._lastTokenStart, TokenType.ParenRight, TokenType.ParenRight.Value);
            }

            if (oldYieldPos != 0)
            {
                _yieldPosition = oldYieldPos;
            }
            if (oldAwaitPos != 0)
            {
                _awaitPosition = oldAwaitPos;
            }

            if (exprList.Count > 1)
            {
                val = FinishNodeAt(innerStartMarker, innerEndMarker, new SequenceExpression(NodeList.From(ref exprList)));
            }
            else
            {
                val = exprList[0];
            }
        }
        else
        {
            val = ParseParenExpression();
        }

        return _options._preserveParens
            ? FinishNode(startMarker, new ParenthesizedExpression(val))
            : val;
    }

    // New's precedence is slightly tricky. It must allow its argument to
    // be a `[]` or dot subscript expression, but not a call — at least,
    // not without wrapping it in parentheses. Thus, it uses the noCalls
    // argument to parseSubscripts to prevent it from consuming the
    // argument list.
    private Expression ParseNew()
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseNew = function`

        if (_tokenizer._containsEscape)
        {
            // RaiseRecoverable(_tokenizer._start, "Escape sequence in keyword new"); // original acornjs error reporting
            RaiseRecoverable(_tokenizer._start, InvalidEscapedReservedWord);
        }

        var startMarker = StartNode();
        Next();

        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6 && _tokenizer._type == TokenType.Dot)
        {
            var meta = FinishNode(startMarker, new Identifier(TokenType.New.Label));
            Next();

            var containsEsc = _tokenizer._containsEscape;
            var property = ParseIdentifier(liberal: true);
            if (property.Name != "target")
            {
                // RaiseRecoverable(property.Start, "The only valid meta property for new is 'new.target'"); // original acornjs error reporting
                Unexpected(property.Start, TokenType.Name, property.Name);
            }
            if (containsEsc)
            {
                // RaiseRecoverable(startMarker.Index, "'new.target' must not contain escaped characters"); // original acornjs error reporting
                RaiseRecoverable(property.Start, InvalidEscapedMetaProperty, new object[] { "new.target" });
            }
            if (!AllowNewDotTarget)
            {
                // RaiseRecoverable(startMarker.Index, "'new.target' can only be used in functions and class static block"); // original acornjs error reporting
                Raise(property.Start, UnexpectedNewTarget);
            }

            return FinishNode(startMarker, new MetaProperty(meta, property));
        }

        var calleeStartMarker = StartNode();
        var callee = ParseSubscripts(calleeStartMarker, ParseExprAtom(ref NullRef<DestructuringErrors>(), ExpressionContext.ForNew),
            noCalls: true, maybeDestructuring: false, ExpressionContext.Default);

        if (callee.Type == NodeType.Super)
        {
            // RaiseRecoverable(calleeStartMarker.Index, "Invalid use of 'super'"); // original acornjs error reporting
            Raise(calleeStartMarker.Index, UnexpectedSuper);
        }

        var arguments = Eat(TokenType.ParenLeft)
            ? ParseExprList(close: TokenType.ParenRight, allowTrailingComma: _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8, allowEmptyItem: false, ref NullRef<DestructuringErrors>())!
            : new NodeList<Expression>();

        return FinishNode(startMarker, new NewExpression(callee, arguments));
    }

    // Parse template expression.
    private TemplateElement ParseTemplateElement()
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseTemplateElement = function`

        var startMarker = StartNode();

        var value = new TemplateValue(cooked: _tokenizer._value.TemplateCooked, raw: (string)_tokenizer._value.Value!);

        Next();
        var tail = _tokenizer._type == TokenType.BackQuote;
        return FinishNode(startMarker, new TemplateElement(value, tail));
    }

    private TemplateLiteral ParseTemplate(bool isTagged)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseTemplate = function`

        var startMarker = StartNode();
        Next(requireValidEscapeSequenceInTemplate: !isTagged);

        var currentElement = ParseTemplateElement();
        var quasis = new ArrayList<TemplateElement> { currentElement };
        var expressions = new ArrayList<Expression>();
        while (!currentElement.Tail)
        {
            if (_tokenizer._type == TokenType.EOF)
            {
                // Raise(_tokenizer._position, "Unterminated template literal"); // original acornjs error reporting
                Raise(_tokenizer._start, UnexpectedEOS);
            }

            var errorPos = _tokenizer._start;
            Expect(TokenType.DollarBraceLeft);
            expressions.Add(ParseExpression(ref NullRef<DestructuringErrors>()));
            if (_tokenizer._type == TokenType.BraceRight)
            {
                Next(requireValidEscapeSequenceInTemplate: !isTagged);
            }
            else
            {
                // Unexpected(); // original acornjs error reporting
                Raise(errorPos, UnterminatedTemplateExpr);
            }
            quasis.Add(currentElement = ParseTemplateElement());
        }

        Next();
        return FinishNode(startMarker, new TemplateLiteral(NodeList.From(ref quasis), NodeList.From(ref expressions)));
    }

    private bool IsAsyncProperty(Expression key, bool computed)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.isAsyncProp = function`

        return !computed && key is Identifier { Name: "async" }
            && (_tokenizer._type == TokenType.Name
                || _tokenizer._type == TokenType.BracketLeft
                || _tokenizer._type.Kind is TokenKind.StringLiteral or TokenKind.NumericLiteral or TokenKind.BigIntLiteral
                || _tokenizer._type.Keyword is not null
                || _tokenizerOptions._ecmaVersion >= EcmaVersion.ES9 && _tokenizer._type == TokenType.Star)
            && _tokenizer._lastTokenEndLocation.Line == _tokenizer._startLocation.Line;
    }

    // Parse an object literal or binding pattern.
    private Node ParseObject(bool isPattern, ref DestructuringErrors destructuringErrors)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseObj = function`

        var startMarker = StartNode();
        var properties = new ArrayList<Node>();

        Next();

        var first = true;
        var hasProto = false;
        var allowTrailingComma = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES5;
        Dictionary<string, int>? propHash = null;
        while (!Eat(TokenType.BraceRight))
        {
            if (!first)
            {
                //Expect(TokenType.Comma); // original acornjs error reporting
                if (!Eat(TokenType.Comma))
                {
                    CheckExpressionErrors(ref destructuringErrors, andThrow: true);
                    Unexpected();
                }

                // We deviate a bit from the original acornjs implementation here to make trailing comma errors recoverable.
                if (AfterTrailingComma(TokenType.BraceRight, allowTrailingComma))
                {
                    break;
                }
            }
            else
            {
                first = false;
            }

            var property = ParseProperty(isPattern, startMarker.Index, ref destructuringErrors);
            if (!isPattern)
            {
                propHash ??= new Dictionary<string, int>();
                CheckPropertyClash(property, ref hasProto, ref propHash, startMarker.Index, ref destructuringErrors);
            }

            properties.Add(property);
        }

        return FinishNode<Node>(startMarker, isPattern
            ? new ObjectPattern(NodeList.From(ref properties))
            : new ObjectExpression(NodeList.From(ref properties)));
    }

    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Node ParseProperty(bool isPattern, int objectStartIndex, ref DestructuringErrors destructuringErrors)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseProperty = function`

        var propertyStartMarker = StartNode();
        bool oldSuppressOnNode;

        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES9 && Eat(TokenType.Ellipsis))
        {
            if (isPattern)
            {
                _bindingPatternDepth++;
                var argument = ParseIdentifier(liberal: false);
                _bindingPatternDepth--;

                if (_tokenizer._type == TokenType.Comma)
                {
                    // RaiseRecoverable(_tokenizer._start, "Comma is not permitted after the rest element"); // original acornjs error reporting

                    // As opposed to the original acornjs implementation, we report the position of the rest argument.
                    Raise(argument.Start, ElementAfterRest);
                }

                return FinishNode(propertyStartMarker, new RestElement(argument));
            }
            else
            {
                // Parse argument.
                oldSuppressOnNode = _suppressOnNode;
                _suppressOnNode = false;
                var argument = ParseMaybeAssign(ref destructuringErrors, ExpressionContext.Default);
                _suppressOnNode = oldSuppressOnNode;

                // To disallow trailing comma via `ToAssignable()`.
                if (_tokenizer._type == TokenType.Comma && !IsNullRef(ref destructuringErrors) && destructuringErrors.GetTrailingComma() < 0)
                {
                    // As opposed to the original acornjs implementation, we report the position of the rest element.
                    destructuringErrors.SetTrailingComma(argument.Start, isParam: false);
                }

                // Finish
                return FinishNode(propertyStartMarker, new SpreadElement(argument));
            }
        }

        bool isGenerator, isAsync;
        Marker startMarker;
        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6)
        {
            if (isPattern || !IsNullRef(ref destructuringErrors))
            {
                startMarker = StartNode();
            }
            else
            {
                SkipInit(out startMarker);
            }
            isGenerator = !isPattern && Eat(TokenType.Star);
        }
        else
        {
            SkipInit(out startMarker);
            isGenerator = false;
        }

        bool containsEsc = _tokenizer._containsEscape, computed, method, shorthand;
        Expression key;
        Node value;
        PropertyKind kind;
        if (isPattern)
        {
            var oldBindingPatternDepth = _bindingPatternDepth;
            _bindingPatternDepth = 0;
            key = ParsePropertyName(isPattern, out computed);
            _bindingPatternDepth = oldBindingPatternDepth;

            isAsync = false;

            value = ParsePropertyValue(ref key, ref computed, out kind, out method, out shorthand, isPattern: true, isGenerator, isAsync,
                containsEsc, objectStartIndex, startMarker, ref destructuringErrors);
        }
        else
        {
            oldSuppressOnNode = _suppressOnNode;
            _suppressOnNode = false;
            key = ParsePropertyName(isPattern, out computed);
            _suppressOnNode = oldSuppressOnNode;

            if (!containsEsc && !isGenerator && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8 && IsAsyncProperty(key, computed))
            {
                isAsync = true;
                isGenerator = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES9 && Eat(TokenType.Star);

                oldSuppressOnNode = _suppressOnNode;
                _suppressOnNode = false;
                key = ParsePropertyName(isPattern, out computed);
                _suppressOnNode = oldSuppressOnNode;
            }
            else
            {
                isAsync = false;
            }

            value = ParsePropertyValue(ref key, ref computed, out kind, out method, out shorthand, isPattern: false, isGenerator, isAsync,
            containsEsc, objectStartIndex, startMarker, ref destructuringErrors);
        }

        Debug.Assert(!isPattern || kind == PropertyKind.Init);

        return FinishNode<Property>(propertyStartMarker, isPattern
            ? new AssignmentProperty(key, value, computed, shorthand)
            : new ObjectProperty(kind, key, value, computed, shorthand, method));
    }

    private FunctionExpression ParseGetterSetter(ref Expression key, ref bool computed, PropertyKind kind)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseGetterSetter = function`

        key = ParsePropertyName(isPattern: false, out computed);
        var value = ParseMethod(isGenerator: false);

        if (kind == PropertyKind.Get)
        {
            if (value.Params.Count != 0)
            {
                // RaiseRecoverable(value.Start, "getter should have no params"); // original acornjs error reporting
                Raise(value.Start, BadGetterArity);
            }
        }
        else
        {
            if (value.Params.Count != 1)
            {
                // RaiseRecoverable(value.Start, "setter should have exactly one param"); // original acornjs error reporting
                Raise(value.Start, BadSetterArity);
            }
            else if (value.Params[0] is RestElement)
            {
                // RaiseRecoverable(value.Params[0].Start, "Setter cannot use rest params"); // original acornjs error reporting
                Raise(value.Start, BadSetterRestParameter);
            }
        }

        return value;
    }

    [MethodImpl((MethodImplOptions)512  /* AggressiveOptimization */)]
    private Node ParsePropertyValue(ref Expression key, ref bool computed, out PropertyKind kind, out bool method, out bool shorthand, bool isPattern, bool isGenerator, bool isAsync,
        bool containsEsc, int objectStartIndex, in Marker startMarker, ref DestructuringErrors destructuringErrors)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parsePropertyValue = function`

        if ((isGenerator || isAsync) && _tokenizer._type == TokenType.Colon)
        {
            Unexpected();
        }

        Node value;
        bool oldSuppressOnNode;

        if (Eat(TokenType.Colon))
        {
            value = isPattern ? ParseMaybeDefault(startMarker) : ParseMaybeAssign(ref destructuringErrors, ExpressionContext.Default);
            kind = PropertyKind.Init;
            method = shorthand = false;
        }
        else if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6 && _tokenizer._type == TokenType.ParenLeft)
        {
            if (isPattern)
            {
                // Unexpected(); // original acornjs error reporting
                Raise(key.Start, InvalidDestructuringTarget);
            }

            kind = PropertyKind.Init;
            method = true;
            shorthand = false;

            oldSuppressOnNode = _suppressOnNode;
            _suppressOnNode = false;
            value = ParseMethod(isGenerator, isAsync);
            _suppressOnNode = oldSuppressOnNode;
        }
        else if (!isPattern && !containsEsc && !computed
            && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES5 && key is Identifier { Name: "get" or "set" } identifier
            && _tokenizer._type != TokenType.Comma && _tokenizer._type != TokenType.BraceRight && _tokenizer._type != TokenType.Eq)
        {
            if (isGenerator || isAsync)
            {
                Unexpected();
            }

            kind = identifier.Name[0] == 'g' ? PropertyKind.Get : PropertyKind.Set;
            method = shorthand = false;

            oldSuppressOnNode = _suppressOnNode;
            _suppressOnNode = false;
            value = ParseGetterSetter(ref key, ref computed, kind);
            _suppressOnNode = oldSuppressOnNode;
        }
        else if (!computed && _tokenizerOptions._ecmaVersion >= EcmaVersion.ES6 && key is Identifier keyIdentifier)
        {
            if (isGenerator || isAsync)
            {
                Unexpected();
            }

            var oldBindingPatternDepth = _bindingPatternDepth;
            _bindingPatternDepth = 0;
            CheckUnreserved(keyIdentifier);
            _bindingPatternDepth = oldBindingPatternDepth;

            if (keyIdentifier.Name == "await" && _awaitIdentifierPosition == 0)
            {
                _awaitIdentifierPosition = startMarker.Index;
            }

            kind = PropertyKind.Init;
            if (isPattern)
            {
                value = ParseMaybeDefault(startMarker, key);
            }
            else if (_tokenizer._type == TokenType.Eq)
            {
                // We deviate a bit from the original acornjs implementation here to bring error reporting behavior closer to V8.

                var assignPosition = _tokenizer._start;

                Next();

                oldSuppressOnNode = _suppressOnNode;
                _suppressOnNode = false;
                var right = ParseMaybeAssign(ref NullRef<DestructuringErrors>());
                _suppressOnNode = oldSuppressOnNode;

                if (IsNullRef(ref destructuringErrors))
                {
                    Raise(assignPosition, InvalidCoverInitializedName);
                }

                if (destructuringErrors.ShorthandAssign < objectStartIndex)
                {
                    destructuringErrors.ShorthandAssign = assignPosition;
                }

                value = FinishNode(startMarker, new AssignmentPattern(key, right));
            }
            else
            {
                value = key;
            }
            method = false;
            shorthand = true;
        }
        else
        {
            Unexpected();
            SkipInit(out value);
            SkipInit(out kind);
            SkipInit(out method);
            SkipInit(out shorthand);
        }

        return value;
    }

    private Expression ParsePropertyName(bool isPattern, out bool computed)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parsePropertyName = function`

        Expression key;

        if (_tokenizerOptions._ecmaVersion >= EcmaVersion.ES6 && Eat(TokenType.BracketLeft))
        {
            computed = true;
            key = ParseMaybeAssign(ref NullRef<DestructuringErrors>());
            Expect(TokenType.BracketRight);
        }
        else
        {
            computed = false;
            key = _tokenizer._type.Kind is TokenKind.StringLiteral or TokenKind.NumericLiteral or TokenKind.BigIntLiteral
                ? ParseExprAtom(ref NullRef<DestructuringErrors>())
                : ParseIdentifier(liberal: _options._allowReserved != AllowReservedOption.Never);
        }

        return key;
    }

    // Parse object or class method.
    private FunctionExpression ParseMethod(bool isGenerator, bool isAsync = false, ScopeFlags superFlags = ScopeFlags.Super)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseMethod = function`

        Debug.Assert(!isGenerator || _tokenizerOptions._ecmaVersion >= EcmaVersion.ES6);
        Debug.Assert(!isAsync || _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8);
        Debug.Assert((superFlags & ~(ScopeFlags.Super | ScopeFlags.DirectSuper)) == 0);

        var startMarker = StartNode();

        var oldYieldPos = _yieldPosition;
        var oldAwaitPos = _awaitPosition;
        var oldAwaitIdentPos = _awaitIdentifierPosition;
        _yieldPosition = _awaitPosition = _awaitIdentifierPosition = 0;

        EnterScope(FunctionFlags(isAsync, isGenerator) | superFlags);

        Expect(TokenType.ParenLeft);

        NodeList<Node> parameters = ParseBindingList(close: TokenType.ParenRight, allowEmptyElement: false, allowTrailingComma: _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8)!;
        CheckYieldAwaitInDefaultParams();
        var scope = ParseFunctionBody(id: null, parameters, isArrowFunction: false, isMethod: true, ExpressionContext.Default, out var body);

        _yieldPosition = oldYieldPos;
        _awaitPosition = oldAwaitPos;
        _awaitIdentifierPosition = oldAwaitIdentPos;

        return FinishNode(startMarker, new FunctionExpression(id: null, parameters, (FunctionBody)body, isGenerator, isAsync), scope);
    }

    // Parse arrow function expression with given parameters.

    private ArrowFunctionExpression ParseArrowExpression(in Marker startMarker, in NodeList<Node> parameters, bool isAsync, ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseArrowExpression = function`

        Debug.Assert(!isAsync || _tokenizerOptions._ecmaVersion >= EcmaVersion.ES8);

        var oldYieldPos = _yieldPosition;
        var oldAwaitPos = _awaitPosition;
        var oldAwaitIdentPos = _awaitIdentifierPosition;
        _yieldPosition = _awaitPosition = _awaitIdentifierPosition = 0;

        EnterScope(FunctionFlags(isAsync, generator: false) | ScopeFlags.Arrow);

        NodeList<Node> paramList = ToAssignableList(parameters!, isBinding: true)!;
        var scope = ParseFunctionBody(id: null, paramList, isArrowFunction: true, isMethod: false, context, out var body);

        _yieldPosition = oldYieldPos;
        _awaitPosition = oldAwaitPos;
        _awaitIdentifierPosition = oldAwaitIdentPos;

        return FinishNode(startMarker, new ArrowFunctionExpression(paramList, body, isAsync), scope);
    }

    // Parse function body and check parameters.
    private ReadOnlyRef<Scope> ParseFunctionBody(Identifier? id, in NodeList<Node> parameters, bool isArrowFunction, bool isMethod, ExpressionContext context,
        out StatementOrExpression body)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseFunctionBody = function`

        var expression = isArrowFunction && _tokenizer._type != TokenType.BraceLeft;
        if (expression)
        {
            CheckParams(parameters, allowDuplicates: false);
            body = ParseMaybeAssign(ref NullRef<DestructuringErrors>(), context);
        }
        else
        {
            var startMarker = StartNode();

            var nonSimple = _tokenizerOptions._ecmaVersion >= EcmaVersion.ES7 && !IsSimpleParamList(parameters);

            var oldStrict = _strict;
            Expect(TokenType.BraceLeft);
            var statements = ParseDirectivePrologue(allowStrictDirective: !nonSimple);
            var strict = _strict;

            // Add the params to varDeclaredNames to ensure that an error is thrown
            // if a let/const declaration in the function clashes with one of the params.
            CheckParams(parameters, allowDuplicates: !oldStrict && !strict && !isArrowFunction && !isMethod && IsSimpleParamList(parameters));

            // Ensure the function name isn't a forbidden identifier in strict mode, e.g. 'eval'
            if (strict && id is not null)
            {
                CheckLValSimple(id, BindingType.Outside);
            }

            // Start a new scope with regard to labels and the `inFunction`
            // flag (restore them to their old value afterwards).
            var oldLabels = _labels;
            _labels = new ArrayList<Label>();
            var scope = ParseBlock(ref statements, createNewLexicalScope: false, exitStrict: strict && !oldStrict);
            _labels = oldLabels;

            body = FinishNode(startMarker, new FunctionBody(NodeList.From(ref statements), strict), scope);
        }

        return ExitScope();
    }

    private static bool IsSimpleParamList(in NodeList<Node> parameters)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.isSimpleParamList = function`

        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].Type != NodeType.Identifier)
            {
                return false;
            }
        }

        return true;
    }

    // Checks function params for various disallowed patterns such as using "eval"
    // or "arguments" and duplicate parameters.
    private void CheckParams(in NodeList<Node> parameters, bool allowDuplicates)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.checkParams = function`

        if (parameters.Count > 0)
        {
            var nameHash = allowDuplicates ? null : new HashSet<string>();
            var i = 0;
            do
            {
                var param = parameters[i];
                Debug.Assert(param is not null);
                CheckLValInnerPattern(param!, BindingType.Var, checkClashes: nameHash);
            }
            while (++i < parameters.Count);
        }

        ref var varList = ref CurrentScope._var;
        varList.ParamCount = varList.Count;
    }

    // Parses a comma-separated list of expressions, and returns them as
    // an array. `close` is the token type that ends the list, and
    // `allowEmpty` can be turned on to allow subsequent commas with
    // nothing in between them to be parsed as `null` (which is needed
    // for array literals).
    private NodeList<Expression?> ParseExprList(TokenType close, bool allowTrailingComma, bool allowEmptyItem, ref DestructuringErrors destructuringErrors)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseExprList = function`

        var elements = new ArrayList<Expression?>();
        var first = true;
        while (!Eat(close))
        {
            if (!first)
            {
                // Expect(TokenType.Comma); // original acornjs error reporting
                if (!Eat(TokenType.Comma))
                {
                    CheckExpressionErrors(ref destructuringErrors, andThrow: true);
                    Unexpected();
                }

                // We deviate a bit from the original acornjs implementation here to make trailing comma errors recoverable.
                if (AfterTrailingComma(close, allowTrailingComma))
                {
                    break;
                }
            }
            else
            {
                first = false;
            }

            Expression? element;
            if (allowEmptyItem && _tokenizer._type == TokenType.Comma)
            {
                element = null;
            }
            else if (_tokenizer._type == TokenType.Ellipsis)
            {
                element = ParseSpread(ref destructuringErrors);

                if (!IsNullRef(ref destructuringErrors) && _tokenizer._type == TokenType.Comma && destructuringErrors.GetTrailingComma() < 0)
                {
                    // As opposed to the original acornjs implementation, we report the position of the rest element.
                    destructuringErrors.SetTrailingComma(element.As<SpreadElement>().Argument.Start, isParam: close == TokenType.ParenRight);
                }
            }
            else
            {
                element = ParseMaybeAssign(ref destructuringErrors, ExpressionContext.Default);
            }

            elements.Add(element);
        }

        return NodeList.From(ref elements);
    }

    private void CheckUnreserved(Identifier id)
    {
        // https://github.com/acornjs/acorn/blob/ffadf59c5716832a93cf2ecfb868c0a523bc5623/acorn/src/expression.js > `pp.checkUnreserved = function`

        var name = id.Name;
        var nameSpan = name.AsSpan();

        if (InGenerator && name == "yield")
        {
            // RaiseRecoverable(id.Start, "Can not use 'yield' as identifier inside a generator"); // original acornjs error reporting
            if (_bindingPatternDepth > 1)
            {
                Raise(id.Start, InvalidDestructuringTarget);
            }
            else if (!_isReservedWord(nameSpan, _strict))
            {
                Unexpected(id.Start, TokenType.Name, name);
            }
            else
            {
                goto ReservedWord;
            }
        }

        if (InAsync && name == "await")
        {
            // RaiseRecoverable(id.Start, "Can not use 'await' as identifier inside an async function"); // original acornjs error reporting
            if (_bindingPatternDepth > 1)
            {
                Raise(id.Start, InvalidDestructuringTarget);
            }
            else
            {
                goto ReservedWord;
            }
        }

        if (InClassStaticBlockOrFieldInitOrNestedArrow
            && name == "arguments" && (id.Start != _statementStart || _tokenizer._type != TokenType.Colon))
        {
            // RaiseRecoverable(id.Start, "Cannot use 'arguments' in class field initializer"); // original acornjs error reporting
            Raise(id.Start, ArgumentsDisallowedInInitializerAndStaticBlock);
        }

        if (InClassStaticBlock && name == "await")
        {
            // Raise(id.Start, $"Cannot use {name} in class static initialization block"); // original acornjs error reporting
            Raise(id.Start, UnexpectedReserved);
        }

        if (IsKeyword(nameSpan, _tokenizerOptions._ecmaVersion, out var tokenType))
        {
            // Raise(id.Start, $"Unexpected keyword '{name}'"); // original acornjs error reporting
            Unexpected(id.Start, tokenType, tokenType.Label);
        }

        if (_tokenizerOptions._ecmaVersion < EcmaVersion.ES6 && _tokenizer._input.SliceBetween(id.Start, id.End).IndexOf('\\') >= 0
            || !_isReservedWord(nameSpan, _strict))
        {
            return;
        }

#pragma warning disable format
        // We deviate a bit from the original acornjs implementation here to match the error reporting behavior of V8.
        //if (!InAsync() && name == "await")
        //{
        //    RaiseRecoverable(id.Start, "Can not use keyword 'await' outside an async function"); // original acornjs error reporting
        //}
#pragma warning restore format

    ReservedWord:
        // RaiseRecoverable(id.Start, $"The keyword '{name}' is reserved"); // original acornjs error reporting
        HandleReservedWordError(id);
    }

    // Parse the next token as an identifier. If `liberal` is true (used
    // when parsing properties), it will also convert keywords into
    // identifiers.
    private Identifier ParseIdentifier(bool liberal = false)
    {
        // https://github.com/acornjs/acorn/blob/8.19.2/acorn/src/expression.js > `pp.parseIdent = function`, `pp.parseIdentNode = function`

        // NOTE: `parseIdentNode` was merged into this method.

        var startMarker = StartNode();

        string name;
        if (_tokenizer._type == TokenType.Name)
        {
            name = (string)_tokenizer._value.Value!;
        }
        else if (_tokenizer._type.Keyword is not null)
        {
            name = _tokenizer._type.Label;

            if (_tokenizer._trackRegExpContext)
            {
                if (!liberal && _tokenizer._containsEscape)
                {
                    RaiseRecoverable(_tokenizer._start, InvalidEscapedReservedWord);
                }

                // To fix https://github.com/acornjs/acorn/issues/575
                // `class` and `function` keywords push new context into `_state.ContextStack`.
                // But there is no chance to pop the context if the keyword is consumed as an identifier such as a property name.
                // If the previous token is a dot or `?.`, this does not apply because the context-managing code already ignored
                // the keyword.
                if (_tokenizer._type.Keyword.Value is Keyword.Class or Keyword.Function
                    && _tokenizer._input.SliceBetween(_tokenizer._lastTokenStart, _tokenizer._lastTokenEnd) is not ("." or "?."))
                {
                    _tokenizer._contextStack.Pop();
                }
                _tokenizer._type = TokenType.Name;
            }
        }
        else
        {
            return Unexpected<Identifier>();
        }

        Next(ignoreEscapeSequenceInKeyword: liberal);

        var identifier = FinishNode(startMarker, new Identifier(name));

        if (!liberal)
        {
            CheckUnreserved(identifier);

            if (identifier.Name == "await" && _awaitIdentifierPosition == 0)
            {
                _awaitIdentifierPosition = startMarker.Index;
            }
        }

        return identifier;
    }

    private PrivateIdentifier ParsePrivateIdentifier()
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parsePrivateIdent = function`

        var startMarker = StartNode();

        var name = (string)_tokenizer._value.Value!;

        Next();
        var privateIdentifier = FinishNode(startMarker, new PrivateIdentifier(name));

        // For validating existence
        if (_options._checkPrivateFields)
        {
            if (_privateNameStack.Count == 0)
            {
                // Raise(privateIdentifier.Start, $"Private field '#{name}' must be declared in an enclosing class"); // original acornjs error reporting
                Raise(privateIdentifier.Start, InvalidPrivateFieldResolution, new object[] { '#'.ToStringCached() + name });
            }
            else
            {
                _privateNameStack.PeekRef().Used.Add(privateIdentifier);
            }
        }

        return privateIdentifier;
    }

    private YieldExpression ParseYield(ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseYield = function`

        if (_yieldPosition == 0)
        {
            _yieldPosition = _tokenizer._start;
        }

        var startMarker = StartNode();
        Next();

        bool @delegate;
        Expression? argument;
        if (_tokenizer._type == TokenType.Semicolon || CanInsertSemicolon()
            || !_tokenizer._type.StartsExpression && _tokenizer._type != TokenType.Star
                && !(_tokenizer._type == TokenType.Slash || _tokenizer._type == TokenType.Assign && "/=".Equals(_tokenizer._value.Value)))
        {
            @delegate = false;
            argument = null;
        }
        else
        {
            @delegate = Eat(TokenType.Star);
            argument = ParseMaybeAssign(ref NullRef<DestructuringErrors>(), context);
        }

        return FinishNode(startMarker, new YieldExpression(argument, @delegate));
    }

    private AwaitExpression ParseAwait(ExpressionContext context)
    {
        // https://github.com/acornjs/acorn/blob/8.11.3/acorn/src/expression.js > `pp.parseAwait = function`

        if (_awaitPosition == 0)
        {
            _awaitPosition = _tokenizer._start;
        }

        var startMarker = StartNode();
        Next();

        var argument = ParseMaybeUnary(sawUnary: true, incDec: false, ref NullRef<DestructuringErrors>(), context);
        return FinishNode(startMarker, new AwaitExpression(argument));
    }

    private Expression ParseDecoratedClassExpression(in Marker node)
    {
        var oldDecorators = _decorators;
        _decorators = ParseDecorators();
        if (_tokenizer._type != TokenType.Class)
        {
            Unexpected();
        }
        var expression = ParseExprAtom(ref NullRef<DestructuringErrors>());
        _decorators = oldDecorators;

        return FinishNode(node, expression);
    }

    private ArrayList<Decorator> ParseDecorators()
    {
        var decorators = new ArrayList<Decorator>();

        do
        {
            decorators.Add(ParseDecorator());
        }
        while (_tokenizer._type == TokenType.At);

        return decorators;
    }

    private Decorator ParseDecorator()
    {
        var startMarker = StartNode();

        Next();

        var expression = ParseExprSubscripts(ref NullRef<DestructuringErrors>(), ExpressionContext.Decorator);

        return FinishNode(startMarker, new Decorator(expression));
    }
}
