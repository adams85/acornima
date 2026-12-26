using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Test262Harness;
using Xunit;

#pragma warning disable CA1822 // Mark members as static

namespace Acornima.Tests.Test262;

public abstract partial class Test262Test
{
    private static readonly EqualityComparer<Node> s_nodeComparer = EqualityComparer<Node>.Create(
        (x, y) => x!.Type == y!.Type && x.Range == y.Range,
        obj => HashCode.Combine(obj.Type, obj.Range));

    private static readonly EqualityComparer<Node> s_nodeTypeComparer = EqualityComparer<Node>.Create(
        (x, y) => x!.Type == y!.Type,
        obj => obj.Type.GetHashCode());

    private static readonly string[] s_testableExperimentalFeatures = new[]
    {
        "decorators",
        "source-phase-imports",
        "import-defer",
        "regexp-buffer-boundaries",
    };

    public static bool TestsExperimentalFeature(Test262File file)
    {
        return file.Features.ContainsAny(s_testableExperimentalFeatures);
    }

    private static Parser BuildTestExecutor(Test262File file, bool preserveParens = false, OnNodeHandler? onNode = null)
    {
        var options = new ParserOptions()
        {
            Tolerant = false,
            ExperimentalESFeatures = TestsExperimentalFeature(file) ? ExperimentalESFeatures.All : ExperimentalESFeatures.None,
            PreserveParens = preserveParens,
            OnNode = onNode,
        };
        return new Parser(options);
    }

    private static void ExecuteTest(Parser parser, Test262File file)
    {
        Ast.Program root = file.Type == ProgramType.Script
            ? parser.ParseScript(file.Program, strict: file.Strict)
            : parser.ParseModule(file.Program);

        if (!HasSyntaxError(file))
        {
            var reportedNodeList = new List<Node>();
            OnNodeHandler onNode = (node, in _) => reportedNodeList.Add(node);

            var parser2 = BuildTestExecutor(file, preserveParens: false, onNode);

            Ast.Program root2 = file.Type == ProgramType.Script
                ? parser2.ParseScript(file.Program, strict: file.Strict)
                : parser2.ParseModule(file.Program);

            Assert.True(IsValidReportingOrder(reportedNodeList, root2),
                $"Nodes reported by {nameof(ParserOptions.OnNode)} with {nameof(ParserOptions.PreserveParens)} disables do not match the final AST nodes.");

            var reportedNodeListForPreserveParens = new List<Node>();
            onNode = (node, in _) =>
            {
                if (node.Type != NodeType.ParenthesizedExpression)
                {
                    reportedNodeListForPreserveParens.Add(node);
                }
            };

            parser2 = BuildTestExecutor(file, preserveParens: true, onNode);

            root2 = file.Type == ProgramType.Script
                ? parser2.ParseScript(file.Program, strict: file.Strict)
                : parser2.ParseModule(file.Program);

            Assert.True(reportedNodeList.SequenceEqual(reportedNodeListForPreserveParens, s_nodeComparer),
                $"Nodes reported by {nameof(ParserOptions.OnNode)} with {nameof(ParserOptions.PreserveParens)} enabled do not match the final AST nodes.");

            var generatedScript = root.ToJavaScript(format: false);

            root2 = file.Type == ProgramType.Script
                ? parser.ParseScript(file.Program, strict: file.Strict)
                : parser.ParseModule(file.Program);

            Assert.True(root.DescendantNodesAndSelf().SequenceEqual(root.DescendantNodesAndSelf(), s_nodeTypeComparer),
                $"Nodes reparsed from unformatted generated code do not match the original AST nodes.");

            generatedScript = root.ToJavaScript(format: true);

            root2 = file.Type == ProgramType.Script
                ? parser.ParseScript(file.Program, strict: file.Strict)
                : parser.ParseModule(file.Program);

            Assert.True(root.DescendantNodesAndSelf().SequenceEqual(root.DescendantNodesAndSelf(), s_nodeTypeComparer),
                $"Nodes reparsed from formatted generated code do not match the original AST nodes.");
        }
    }

    private static bool HasSyntaxError(Test262File testCase)
    {
        return testCase.NegativeTestCase is { Phase: TestingPhase.Parse };
    }

    private partial bool ShouldThrow(Test262File testCase, bool strict) => HasSyntaxError(testCase);

    private static bool IsValidReportingOrder(List<Node> reportedNodeList, Node root)
    {
        var astNodeList = new List<Node>();
        FlattenPostOrder(root, astNodeList);

        static void FlattenPostOrder(Node node, List<Node> nodeList)
        {
            foreach (var childNode in node.ChildNodes)
            {
                FlattenPostOrder(childNode, nodeList);
            }

            nodeList.Add(node);
        }

        if (astNodeList.Count != reportedNodeList.Count)
        {
            return false;
        }

        if (astNodeList.SequenceEqual(reportedNodeList))
        {
            return true;
        }

        var reportedNodeIndexLookup = new Dictionary<Node, int>(capacity: reportedNodeList.Count);
        for (int i = 0, n = reportedNodeList.Count; i < n; i++)
        {
            try { reportedNodeIndexLookup.Add(reportedNodeList[i], i); }
            catch { return false; }
        }

        foreach (var astNode in astNodeList)
        {
            if (!reportedNodeIndexLookup.TryGetValue(astNode, out var reportedNodeIndex))
            {
                return false;
            }

            foreach (var astChildNode in astNode.ChildNodes)
            {
                if (!reportedNodeIndexLookup.TryGetValue(astChildNode, out var reportedChildNodeIndex) || reportedChildNodeIndex >= reportedNodeIndex)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
