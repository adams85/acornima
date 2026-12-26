#pragma warning disable CS0162 // Unreachable code detected

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Acornima.Ast;
using Acornima.Jsx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TUnit.Core;
using Xunit;

namespace Acornima.Tests;

public partial class ParserTests
{
    // Do manually set it to true to update local test files with the current results.
    // Only use this when the test is deemed wrong.
    private const bool WriteBackExpectedTree = false;

    internal const string FixturesDirName = "Fixtures.Parser";

    private static JsonSerializerSettings JsonDeserializationSettings { get; } = new() { MaxDepth = 256 };

    internal static Lazy<Dictionary<string, FixtureMetadata>> Metadata { get; } = new(FixtureMetadata.ReadMetadata);

    internal static string GetFixturesPath()
    {
#if NETFRAMEWORK
        var assemblyPath = new Uri(typeof(RegExpTests).GetTypeInfo().Assembly.CodeBase).LocalPath;
#else
        var assemblyPath = typeof(RegExpTests).GetTypeInfo().Assembly.Location;
#endif
        var assemblyDirectory = new FileInfo(assemblyPath).Directory;
        var root = assemblyDirectory?.Parent?.Parent?.Parent?.FullName;
        return root ?? "";
    }

    public static IEnumerable<string> Fixtures(string relativePath)
    {
        var fixturesPath = Path.GetFullPath(Path.Combine(GetFixturesPath(), relativePath));

        var files = Directory.GetFiles(fixturesPath, "*.js", SearchOption.AllDirectories);

        return files
            .Select(x => x.Substring(fixturesPath.Length + 1))
            .ToList();
    }

    private static readonly Regex s_dummyRegex = new Regex("");

    [Test]
    [MethodDataSource(nameof(Fixtures), Arguments = [FixturesDirName])]
    public void ExecuteTestCase(string fixture)
    {
        static T CreateParserOptions<T>(bool tolerant, bool skipRegExp, EcmaVersion ecmaVersion, ExperimentalESFeatures experimentalESFeatures) where T : ParserOptions, new() => new T
        {
            EcmaVersion = ecmaVersion,
            Tolerant = tolerant,
            OnRegExp = !skipRegExp ? (in context) => { context.Validate(); return RegExpParseResult.ForSuccess(s_dummyRegex); } : (in _) => default,
            AllowReturnOutsideFunction = tolerant,
            ExperimentalESFeatures = experimentalESFeatures,
        };

        var (parserOptionsFactory, parserFactory, conversionDefaultOptions) = fixture.StartsWith("JSX", StringComparison.Ordinal)
            ? (CreateParserOptions<JsxParserOptions>,
                opts => new JsxParser((JsxParserOptions)opts),
                JsxAstToJsonOptions.Default)
            : (new Func<bool, bool, EcmaVersion, ExperimentalESFeatures, ParserOptions>(CreateParserOptions<ParserOptions>),
                new Func<ParserOptions, IParser>(opts => new Parser(opts)),
                AstToJsonOptions.Default);

        string treeFilePath, failureFilePath, moduleFilePath;
        var jsFilePath = Path.Combine(GetFixturesPath(), FixturesDirName, fixture);

        if (!Metadata.Value.TryGetValue(jsFilePath, out var metadata))
        {
            metadata = FixtureMetadata.Default;
        }

        if (metadata.Skip)
        {
            return;
        }

        var jsFileDirectoryName = Path.GetDirectoryName(jsFilePath)!;
        if (jsFilePath.EndsWith(".source.js", StringComparison.Ordinal))
        {
            treeFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".tree.json";
            failureFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".failure.json";
            moduleFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".module.json";
        }
        else
        {
            treeFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".tree.json";
            failureFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".failure.json";
            moduleFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".module.json";
        }

        var script = File.ReadAllText(jsFilePath);
        if (jsFilePath.EndsWith(".source.js", StringComparison.Ordinal))
        {
            var parser = new Parser();
            var program = parser.ParseScript(script);
            var source = program.Body.First().As<VariableDeclaration>().Declarations.First().As<VariableDeclarator>().Init!.As<StringLiteral>().Value;
            script = source;
        }

        var expected = "";
        var invalid = false;

        var filename = Path.GetFileNameWithoutExtension(jsFilePath);

        var isModule =
            filename.Contains("module")
            || filename.Contains("export")
            || filename.Contains("import");

        if (!filename.Contains(".module"))
        {
            isModule &= !jsFilePath.Contains("dynamic-import") && !jsFilePath.Contains("script");
        }

        var sourceType = isModule
            ? SourceType.Module
            : SourceType.Script;

        var ecmaVersion = metadata.EcmaVersion ?? ParserOptions.Default.EcmaVersion;
        var experimentalESFeatures = metadata.EcmaVersion is null && jsFilePath.Contains("experimental")
            ? ExperimentalESFeatures.All
            : ExperimentalESFeatures.None;

        var parserOptions = parserOptionsFactory(false, metadata.IgnoresRegex, ecmaVersion, experimentalESFeatures);

        var conversionOptions = metadata.CreateConversionOptions(conversionDefaultOptions);
        if (File.Exists(moduleFilePath))
        {
            sourceType = SourceType.Module;
            expected = File.ReadAllText(moduleFilePath);
            if (WriteBackExpectedTree)
            {
                var actual = ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions, metadata.Minimize);
                if (!CompareTrees(actual, expected))
                    File.WriteAllText(moduleFilePath, actual);
            }
        }
        else if (File.Exists(treeFilePath))
        {
            expected = File.ReadAllText(treeFilePath);
            if (WriteBackExpectedTree)
            {
                var actual = ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions, metadata.Minimize);
                if (!CompareTrees(actual, expected))
                    File.WriteAllText(treeFilePath, actual);
            }
        }
        else if (File.Exists(failureFilePath))
        {
            invalid = true;
            expected = File.ReadAllText(failureFilePath);
            if (WriteBackExpectedTree)
            {
                try
                {
                    ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions);
                }
                catch (SyntaxErrorException ex)
                {
                    var expectedJsonObject = JObject.Parse(expected);

                    var parseError = ex.Error!;
                    var actualJsonObject = new JObject
                    {
                        ["index"] = parseError.Index,
                        ["lineNumber"] = parseError.LineNumber,
                        ["column"] = parseError.Column,
                        ["message"] = ex.Message,
                        ["description"] = parseError.Description,
                    };

                    if (!JToken.DeepEquals(expectedJsonObject, actualJsonObject))
                        File.WriteAllText(failureFilePath, actualJsonObject.ToString(Formatting.None));
                }
            }
        }
        else
        {
            // cannot compare
            return;
        }

        var reportedNodeList = new List<Node>();
        OnNodeHandler onNode = (node, in _) => reportedNodeList.Add(node);

        invalid |=
            filename.Contains("error")
            || filename.Contains("invalid") && (!filename.Contains("invalid-yield-object-") && !filename.Contains("attribute-invalid-entity"));

        if (!invalid)
        {
            parserOptions = parserOptionsFactory(true, metadata.IgnoresRegex, parserOptions.EcmaVersion, parserOptions.ExperimentalESFeatures);

            var actual = ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions);
            CompareTreesAndAssert(actual, expected);

            parserOptions = parserOptions with { OnToken = delegate { }, OnNode = onNode };

            actual = ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions, minimize: false, out var root);
            CompareTreesAndAssert(actual, expected);

            Assert.True(IsValidReportingOrder(reportedNodeList, root));
        }
        else
        {
            parserOptions = parserOptionsFactory(false, metadata.IgnoresRegex, parserOptions.EcmaVersion, parserOptions.ExperimentalESFeatures);

            // TODO: check the accuracy of the message and of the location
            var ex = Assert.Throws<SyntaxErrorException>(() => ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions));

            parserOptions = parserOptions with { OnToken = delegate { }, OnNode = onNode };

            var ex2 = Assert.Throws<SyntaxErrorException>(() => ParseAndFormat(sourceType, script, parserOptions, parserFactory, conversionOptions));

            Assert.Equal(ex2.Message, ex.Message);
        }
    }

    private static string ParseAndFormat(SourceType sourceType, string source,
        ParserOptions parserOptions, Func<ParserOptions, IParser> parserFactory,
        AstToJsonOptions conversionOptions, bool minimize = false)
        => ParseAndFormat(sourceType, source, parserOptions, parserFactory, conversionOptions, minimize, out _);

    private static string ParseAndFormat(SourceType sourceType, string source,
        ParserOptions parserOptions, Func<ParserOptions, IParser> parserFactory,
        AstToJsonOptions conversionOptions, bool minimize, out Program root)
    {
        var parser = parserFactory(parserOptions);
        root = sourceType == SourceType.Script ? (Program)parser.ParseScript(source) : parser.ParseModule(source);

        var json = root.ToJson(conversionOptions, indent: "  ");
        if (minimize)
        {
            json = JsonConvert.DeserializeObject<JObject>(json, JsonDeserializationSettings)!.ToString(Formatting.None);
        }
        return json;
    }

    private static bool CompareTreesInternal(JObject? actualJObject, JObject? expectedJObject)
    {
        return JToken.DeepEquals(actualJObject, expectedJObject);
    }

    private static bool CompareTrees(string actual, string expected)
    {
        var actualJObject = JsonConvert.DeserializeObject<JObject>(actual, JsonDeserializationSettings);
        var expectedJObject = JsonConvert.DeserializeObject<JObject>(expected, JsonDeserializationSettings);

        return CompareTreesInternal(actualJObject, expectedJObject);
    }

    private static void CompareTreesAndAssert(string actual, string expected)
    {
        var actualJObject = JObject.Parse(actual);
        var expectedJObject = JObject.Parse(expected);

        var areEqual = CompareTreesInternal(actualJObject, expectedJObject);
        if (!areEqual)
        {
            var actualString = actualJObject.ToString();
            var expectedString = expectedJObject.ToString();

            var file1 = Path.GetTempFileName() + ".json";
            var file2 = Path.GetTempFileName() + ".json";
            File.WriteAllText(file1, expectedString);
            File.WriteAllText(file2, actualString);

#if !NETCOREAPP || NET8_0_OR_GREATER
            // TODO: verify
            DiffEngine.DiffRunner.Launch(file1, file2);
#endif

            Assert.Equal(expectedString, actualString);
        }
    }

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

    internal sealed class FixtureMetadata
    {
        public static readonly FixtureMetadata Default = new()
        {
            IncludesLocation = true,
            IncludesRange = true,
            IgnoresRegex = false,
            Skip = false,
            Minimize = false,
        };

        private sealed class Group
        {
            public EcmaVersion? EcmaVersion { get; init; }
            public HashSet<string> Flags { get; } = new();
            public HashSet<string> Files { get; } = new();
        }

        public static Dictionary<string, FixtureMetadata> ReadMetadata()
        {
            var fixturesDirPath = Path.Combine(GetFixturesPath(), FixturesDirName);
            var compatListFilePath = Path.Combine(fixturesDirPath, "fixtures-metadata.json");

            var baseUri = new Uri(fixturesDirPath + "/");

            Group[]? groups;
            using (var reader = new StreamReader(compatListFilePath))
                groups = (Group[]?)JsonSerializer.CreateDefault().Deserialize(reader, typeof(Group[]));

            return (groups ?? Array.Empty<Group>())
                .SelectMany(group =>
                {
                    var metadata = From(group);

                    return group.Files.Select(file =>
                    (
                        filePath: new Uri(baseUri, file).LocalPath,
                        metadata
                    ));
                })
                .ToDictionary(item => item.filePath, item => item.metadata);
        }

        private static FixtureMetadata From(Group group)
        {
            var flags = group.Flags;
            return new FixtureMetadata
            {
                EcmaVersion = group.EcmaVersion,
                IncludesLocation = flags.Contains("IncludesLocation"),
                IncludesRange = flags.Contains("IncludesRange"),
                IgnoresRegex = flags.Contains("IgnoresRegex"),
                Skip = flags.Contains("Skip"),
                Minimize = flags.Contains("Minimize"),
            };
        }

        private FixtureMetadata() { }

        public EcmaVersion? EcmaVersion { get; init; }
        public bool IncludesLocation { get; init; }
        public bool IncludesRange { get; init; }
        public bool IgnoresRegex { get; init; }
        public bool Skip { get; init; }
        public bool Minimize { get; init; }

        public AstToJsonOptions CreateConversionOptions(AstToJsonOptions defaultOptions) => defaultOptions with
        {
            IncludeLineColumn = IncludesLocation,
            IncludeRange = IncludesRange,
        };
    }
}
