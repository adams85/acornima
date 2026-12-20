using System.Collections.Generic;
using System.Linq;
using Acornima.Jsx;
using TUnit.Core;
using Xunit;

namespace Acornima.Tests;

public class JsxTokenizerTests
{
    [Test]
    public void CanTokenizeAllJsxSyntax()
    {
        const string code = "<A.B x:y=\"s\" z='t' {...p} w={1}>t&amp;<c:d/>{/* e */}<></></A.B> / 2 || /a/";

        var tokenizer = new JsxTokenizer(code);
        var tokens = new List<(TokenKind Kind, string Value)>();
        Token token;
        do
        {
            token = tokenizer.GetToken();
            tokens.Add((token.Kind == TokenKind.Extension ? (TokenKind)~token.JsxTokenKind() : token.Kind, token.GetRawValue(code).ToString()));
        }
        while (token.Kind != TokenKind.EOF);

        const TokenKind jsxTokenKind_Identifier = (TokenKind)~JsxTokenKind.Identifier;
        const TokenKind jsxTokenKind_Text = (TokenKind)~JsxTokenKind.Text;

        var expectedTokens = new (TokenKind, string)[]
        {
            (TokenKind.Punctuator, "<"), (jsxTokenKind_Identifier, "A"), (TokenKind.Punctuator, "."), (jsxTokenKind_Identifier, "B"),
            (jsxTokenKind_Identifier, "x"), (TokenKind.Punctuator, ":"), (jsxTokenKind_Identifier, "y"), (TokenKind.Punctuator, "="), (TokenKind.StringLiteral, "\"s\""),
            (jsxTokenKind_Identifier, "z"), (TokenKind.Punctuator, "="), (TokenKind.StringLiteral, "'t'"),
            (TokenKind.Punctuator, "{"), (TokenKind.Punctuator, "..."), (TokenKind.Identifier, "p"), (TokenKind.Punctuator, "}"),
            (jsxTokenKind_Identifier, "w"), (TokenKind.Punctuator, "="), (TokenKind.Punctuator, "{"), (TokenKind.NumericLiteral, "1"), (TokenKind.Punctuator, "}"),
            (TokenKind.Punctuator, ">"),
            (jsxTokenKind_Text, "t&amp;"),
            (TokenKind.Punctuator, "<"), (jsxTokenKind_Identifier, "c"), (TokenKind.Punctuator, ":"), (jsxTokenKind_Identifier, "d"), (TokenKind.Punctuator, "/"), (TokenKind.Punctuator, ">"),
            (TokenKind.Punctuator, "{"), (TokenKind.Punctuator, "}"),
            (TokenKind.Punctuator, "<"), (TokenKind.Punctuator, ">"),
            (TokenKind.Punctuator, "<"), (TokenKind.Punctuator, "/"), (TokenKind.Punctuator, ">"),
            (TokenKind.Punctuator, "<"), (TokenKind.Punctuator, "/"), (jsxTokenKind_Identifier, "A"), (TokenKind.Punctuator, "."), (jsxTokenKind_Identifier, "B"), (TokenKind.Punctuator, ">"),
            (TokenKind.Punctuator, "/"), (TokenKind.NumericLiteral, "2"), (TokenKind.Punctuator, "||"), (TokenKind.RegExpLiteral, "/a/"),
            (TokenKind.EOF, ""),
        };

        Assert.Equal(expectedTokens, tokens);
    }

    [Test]
    public void CanResetTokenizer()
    {
        var comments = new List<Comment>();
        var tokens = new List<Token>();
        var tokensDirect = new List<Token>();

        const string code = "(/* c1 */ <a b=\"1\">{x /* c2 */}</a>) // c3";

        var tokenizer = new JsxTokenizer(code, new JsxTokenizerOptions
        {
            OnComment = (in comment) => comments.Add(comment),
            OnToken = (in token) => tokens.Add(token)
        });

        for (var n = 0; n < 3; n++, tokenizer.Reset(code, 0, code.Length))
        {
            comments.Clear();
            tokens.Clear();
            tokensDirect.Clear();

            Token token;
            do
            {
                token = tokenizer.GetToken();
                tokensDirect.Add(token);
            }
            while (token.Kind != TokenKind.EOF);

            Assert.Equal(new string[] { "(", "<", "a", "b", "=", "\"1\"", ">", "{", "x", "}", "<", "/", "a", ">", ")", "" }, tokens.Select(t => t.GetRawValue(code).ToString()));
            Assert.Equal(tokens, tokensDirect);

            Assert.Equal(new string[] { "/* c1 */", "/* c2 */", "// c3" }, comments.Select(c => c.GetRawValue(code).ToString()));
        }
    }

    [Test]
    public void CanResetTokenizerToCustomPosition()
    {
        var comments = new List<Comment>();
        var tokens = new List<Token>();
        var tokensDirect = new List<Token>();

        const string code = "(/* c1 */ <a b=\"1\">{x /* c2 */}</a>) // c3";

        var tokenizer = new JsxTokenizer(code, new JsxTokenizerOptions
        {
            OnComment = (in comment) => comments.Add(comment),
            OnToken = (in token) => tokens.Add(token)
        });

        tokenizer.Reset(code, 1, code.Length - 1);

        comments.Clear();
        tokens.Clear();
        tokensDirect.Clear();

        Token token;
        do
        {
            token = tokenizer.GetToken();
            tokensDirect.Add(token);
        }
        while (token.Kind != TokenKind.EOF);

        Assert.Equal(new string[] { "<", "a", "b", "=", "\"1\"", ">", "{", "x", "}", "<", "/", "a", ">", ")", "" }, tokens.Select(t => t.GetRawValue(code).ToString()));
        Assert.Equal(tokens, tokensDirect);

        Assert.Equal(new string[] { "/* c1 */", "/* c2 */", "// c3" }, comments.Select(c => c.GetRawValue(code).ToString()));
    }
}
